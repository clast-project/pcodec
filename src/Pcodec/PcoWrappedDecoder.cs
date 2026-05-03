// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.IO;
using Clast.Pcodec.Internal;

namespace Clast.Pcodec;

/// <summary>
/// Decoder for the pco <i>wrapped</i> format. The host (e.g. Vortex, parquet's
/// pco extension) supplies the header, chunk-metadata, and page bytes as
/// separately-addressable buffers — pco itself never sees the surrounding
/// framing — and the host tracks page element counts in its own metadata.
/// </summary>
/// <remarks>
/// <para>
/// Pipeline:
/// <list type="number">
///   <item>Construct <see cref="PcoWrappedDecoder{T}"/> with the file header
///         (just the format version, 1–2 bytes).</item>
///   <item>For each chunk, call <see cref="BeginChunk"/> with that chunk's
///         metadata bytes. The returned <see cref="ChunkHandle"/> can be used
///         for any number of <see cref="DecodePage"/> calls (re-bind the
///         handle per-chunk; don't reuse across chunks).</item>
///   <item>For each page, call <see cref="DecodePage"/> with the page bytes
///         (page-meta + page-body, contiguous), the host-tracked element count,
///         and a destination span large enough to hold them.</item>
/// </list>
/// </para>
/// <para>
/// For the standalone format (a self-contained .pco file with magic bytes,
/// n_hint, and a terminator), use <see cref="Pco.Decompress{T}"/> or
/// <see cref="PcoReader{T}"/> instead.
/// </para>
/// </remarks>
public sealed class PcoWrappedDecoder<T> where T : unmanaged
{
    private readonly NumberType _numberType;
    private readonly LatentType _numberLatentType;
    private readonly ulong _latentMask;
    private readonly FormatVersion _formatVersion;

    /// <summary>
    /// Construct from a header buffer. Header is 1–2 bytes:
    /// <c>major</c> (always), then <c>minor</c> if <c>major &gt;= 4</c>.
    /// </summary>
    public PcoWrappedDecoder(ReadOnlySpan<byte> header)
    {
        if (header.IsEmpty)
        {
            throw new ArgumentException("Pco: wrapped header must contain at least the format major version", nameof(header));
        }

        _numberType = NumberLatent.ResolveNumberType<T>();
        _numberLatentType = LatentTypes.ForNumberType(_numberType);
        _latentMask = _numberLatentType == LatentType.U64
            ? ulong.MaxValue
            : (1UL << LatentTypes.BitWidth(_numberLatentType)) - 1UL;

        byte major = header[0];
        byte minor = major >= 4 ? (header.Length >= 2 ? header[1] : (byte)0) : (byte)0;
        if (major >= 4 && header.Length < 2)
        {
            throw new ArgumentException(
                $"Pco: wrapped header for major v{major} requires 2 bytes (got {header.Length})",
                nameof(header));
        }
        if (major > Constants.CurrentFormatMajor)
        {
            throw new InvalidDataException(
                $"Pco: wrapped header's format version ({major}.{minor}) cannot be decompressed; library supports up to {Constants.CurrentFormatMajor}.{Constants.CurrentFormatMinor}");
        }
        _formatVersion = new FormatVersion(major, minor);
    }

    /// <summary>The format version declared in the header.</summary>
    public FormatVersion FormatVersion => _formatVersion;

    /// <summary>Number of header bytes consumed (1 if format major &lt; 4, otherwise 2).</summary>
    public static int HeaderSize(byte major) => major >= 4 ? 2 : 1;

    /// <summary>
    /// Parse one chunk's metadata bytes into a <see cref="ChunkHandle"/> that
    /// can drive subsequent <see cref="DecodePage"/> calls for that chunk.
    /// </summary>
    public ChunkHandle BeginChunk(ReadOnlySpan<byte> chunkMetaBytes)
    {
        var buffer = AllocPaddedCopy(chunkMetaBytes);
        var reader = new BitReader(buffer, chunkMetaBytes.Length);
        ChunkMeta meta = ChunkMetaParser.Read(ref reader, _formatVersion, _numberLatentType);
        if (meta.Mode.Variant != ModeVariant.Dict
            && meta.PrimaryLatentVar.LatentType != _numberLatentType)
        {
            throw new InvalidDataException(
                $"Pco: chunk's primary latent type {meta.PrimaryLatentVar.LatentType} does not match {_numberLatentType} expected for {_numberType}");
        }
        return new ChunkHandle(meta);
    }

    /// <summary>
    /// Decode one page. <paramref name="pageBytes"/> is the page-meta + page-body
    /// concatenation; <paramref name="pageElementCount"/> is the number of values
    /// the host's metadata says this page contains; <paramref name="destination"/>
    /// must have at least that many slots. Returns the element count actually
    /// written (always equals <paramref name="pageElementCount"/> on success).
    /// </summary>
    public int DecodePage(ChunkHandle chunk, ReadOnlySpan<byte> pageBytes, int pageElementCount, Span<T> destination)
    {
        if (chunk is null) throw new ArgumentNullException(nameof(chunk));
        if (pageElementCount < 0) throw new ArgumentOutOfRangeException(nameof(pageElementCount));
        if (destination.Length < pageElementCount)
        {
            throw new ArgumentException(
                $"Pco: destination span has {destination.Length} slots; page needs {pageElementCount}",
                nameof(destination));
        }
        if (pageElementCount == 0) return 0;

        ChunkMeta chunkMeta = chunk.Meta;
        var buffer = AllocPaddedCopy(pageBytes);
        var reader = new BitReader(buffer, pageBytes.Length);
        PageMeta pageMeta = PageMetaParser.Read(ref reader, chunkMeta);
        var pageDecoder = new PageDecoder(chunkMeta, pageMeta, pageElementCount);

        // Heap arrays (not stackalloc): PageDecoder.ReadBatch takes Span<ulong>
        // and the ref-struct-escape rules forbid passing stackalloc spans
        // alongside a `ref BitReader` parameter that's also a ref struct.
        var primaryScratch = new ulong[Constants.FullBatchN];
        var secondaryScratch = new ulong[Constants.FullBatchN];
        ModeVariant modeVariant = chunkMeta.Mode.Variant;
        ulong multBase = chunkMeta.Mode.MultBase;
        int floatQuantK = chunkMeta.Mode.FloatQuantK;
        ulong[]? dictValues = chunkMeta.Mode.DictValues;
        int written = 0;
        while (written < pageElementCount)
        {
            int batchN = pageDecoder.ReadBatch(ref reader, primaryScratch, secondaryScratch);
            if (batchN == 0) break;
            bool hasSecondary = pageDecoder.HasSecondary;
            if (modeVariant == ModeVariant.Classic)
            {
                for (int i = 0; i < batchN; i++)
                {
                    destination[written + i] = NumberLatent.LatentToNumber<T>(primaryScratch[i]);
                }
            }
            else
            {
                for (int i = 0; i < batchN; i++)
                {
                    ulong combined = NumberLatent.JoinLatents<T>(
                        modeVariant,
                        primaryScratch[i],
                        hasSecondary ? secondaryScratch[i] : 0,
                        multBase,
                        floatQuantK,
                        dictValues,
                        _latentMask);
                    destination[written + i] = NumberLatent.LatentToNumber<T>(combined);
                }
            }
            written += batchN;
        }
        return written;
    }

    private static byte[] AllocPaddedCopy(ReadOnlySpan<byte> src)
    {
        // BitReader does aligned u64 loads near the tail and needs OvershootPadding
        // bytes of safe-to-read space past the unpadded length.
        var buf = new byte[src.Length + Constants.OvershootPadding];
        src.CopyTo(buf);
        return buf;
    }
}

/// <summary>
/// Opaque handle returned by <see cref="PcoWrappedDecoder{T}.BeginChunk"/>.
/// Holds parsed bin tables, ANS distribution, and delta encoding for a single
/// chunk; reuse it across that chunk's pages, then discard.
/// </summary>
public sealed class ChunkHandle
{
    internal ChunkMeta Meta { get; }

    internal ChunkHandle(ChunkMeta meta) => Meta = meta;
}
