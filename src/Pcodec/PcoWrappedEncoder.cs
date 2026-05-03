// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using Clast.Pcodec.Internal;

namespace Clast.Pcodec;

/// <summary>
/// Encoder for the pco <i>wrapped</i> format. Produces the header, plus
/// per-chunk metadata + page bytes as separately-addressable buffers so the
/// host (Vortex, parquet, ClickHouse) can interleave them with its own
/// framing.
/// </summary>
/// <remarks>
/// <para>
/// Pipeline:
/// <list type="number">
///   <item>Construct a <see cref="PcoWrappedEncoder{T}"/>; <see cref="Header"/>
///         is the 1–2 bytes the host should persist alongside the array.</item>
///   <item>For each chunk, call <see cref="EncodeChunk"/>; the result holds
///         (a) chunk-metadata bytes the host stores once per chunk, and
///         (b) page bytes the host stores once per page (this encoder produces
///         exactly one page per chunk).</item>
/// </list>
/// </para>
/// <para>
/// For the standalone format (a self-contained .pco file), use
/// <see cref="Pco.Compress{T}"/> or <see cref="PcoWriter{T}"/>.
/// </para>
/// </remarks>
public sealed class PcoWrappedEncoder<T> where T : unmanaged
{
    private readonly NumberType _numberType;
    private readonly LatentType _latentType;
    private readonly byte[] _header;

    public PcoWrappedEncoder()
    {
        _numberType = NumberLatent.ResolveNumberType<T>();
        _latentType = LatentTypes.ForNumberType(_numberType);
        // Wrapped header for major >= 4 is two bytes: major then minor.
        _header = new byte[] { (byte)Constants.CurrentFormatMajor, (byte)Constants.CurrentFormatMinor };
    }

    /// <summary>The wrapped header bytes (1–2 bytes) the host should persist alongside the array.</summary>
    public ReadOnlySpan<byte> Header => _header;

    /// <summary>
    /// Encode one chunk's worth of values. Returns separate buffers for the
    /// chunk metadata (stored once per chunk) and the page bytes (stored once
    /// per page; this encoder emits exactly one page per chunk).
    /// </summary>
    public WrappedChunkBytes EncodeChunk(ReadOnlySpan<T> values, CompressOptions options = default)
    {
        Pco.ValidateOptions(options);
        var latents = new ulong[values.Length];
        for (int i = 0; i < values.Length; i++) latents[i] = NumberLatent.NumberToLatent<T>(values[i]);

        Encoder.ChunkOptions encOptions = options.FixedDeltaOrder is int order
            ? new Encoder.ChunkOptions { Mode = ModeVariant.Classic, ConsecutiveDeltaOrder = order }
            : PickAutoOptions(latents);

        var state = Encoder.BuildChunkEncoders(latents, _numberType, _latentType, encOptions);

        var chunkMetaWriter = new BitWriter(initialCapacity: 64);
        Encoder.EmitChunkMeta(chunkMetaWriter, state);

        var pageWriter = new BitWriter(initialCapacity: Math.Max(64, 16 + values.Length * 8));
        Encoder.EmitPage(pageWriter, state);

        return new WrappedChunkBytes(chunkMetaWriter.ToArray(), pageWriter.ToArray());
    }

    /// <summary>Per-chunk auto-pick: trial all detected (mode, delta) candidates and keep the smallest chunk-meta+page.</summary>
    private Encoder.ChunkOptions PickAutoOptions(ulong[] latents)
    {
        var candidates = AutoPickerCandidates.Enumerate(latents, _numberType, _latentType);
        Encoder.ChunkOptions bestOptions = candidates[0];
        int bestSize = int.MaxValue;
        foreach (var opts in candidates)
        {
            ulong[] copy = (ulong[])latents.Clone();
            var state = Encoder.BuildChunkEncoders(copy, _numberType, _latentType, opts);
            // Trial-emit into trash bit writers just to measure; we only care
            // about (chunk-meta + page) byte-sum as the cost metric.
            var bw1 = new BitWriter(initialCapacity: 64);
            Encoder.EmitChunkMeta(bw1, state);
            var bw2 = new BitWriter(initialCapacity: Math.Max(64, 16 + copy.Length * 8));
            Encoder.EmitPage(bw2, state);
            int size = bw1.WrittenBytes().Length + bw2.WrittenBytes().Length;
            if (size < bestSize) { bestSize = size; bestOptions = opts; }
        }
        return bestOptions;
    }
}

/// <summary>
/// Encoded byte buffers for one wrapped-format chunk: <see cref="ChunkMeta"/>
/// is persisted once per chunk; <see cref="Page"/> is persisted once per page
/// (one page per chunk in this encoder). Both are independent contiguous byte
/// buffers — the host stores them alongside its own framing.
/// </summary>
public readonly struct WrappedChunkBytes
{
    public byte[] ChunkMeta { get; }
    public byte[] Page { get; }

    internal WrappedChunkBytes(byte[] chunkMeta, byte[] page)
    {
        ChunkMeta = chunkMeta;
        Page = page;
    }
}
