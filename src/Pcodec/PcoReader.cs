// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Buffers;
using System.IO;
using Clast.Pcodec.Internal;

namespace Clast.Pcodec;

/// <summary>
/// Streaming pco decoder. Caller provides one buffer of complete encoded bytes
/// (e.g. an <see cref="ReadOnlyMemory{T}"/> over a memory-mapped file or a
/// <see cref="ReadOnlySequence{T}"/> assembled from pipeline reads); the reader
/// emits decoded numbers in batches into caller-provided <see cref="Span{T}"/>s
/// without ever allocating a full output array.
/// </summary>
/// <remarks>
/// The constructor parses the file header; each <see cref="ReadBatch"/> decodes
/// up to one internal batch (256 latents), applies the chunk's mode-specific
/// join, and copies up to <c>destination.Length</c> converted numbers, buffering
/// any leftover for the next call. Returns 0 only at end-of-stream.
/// </remarks>
public sealed class PcoReader<T> : IDisposable where T : unmanaged
{
    // BitReader is a ref struct, so we persist its state across method calls and
    // re-materialize it inside each public entry point.
    private readonly byte[] _buffer; // input bytes + trailing OvershootPadding zero bytes
    private readonly int _byteLength;
    private long _staleByteIdx;
    private uint _bitsPastByte;

    private readonly NumberType _expectedType;
    private readonly LatentType _numberLatentType;
    private readonly ulong _latentMask;
    private readonly StandaloneHeaderInfo _header;

    private ChunkMeta _chunkMeta;
    private PageDecoder? _pageDecoder;
    private bool _atEnd;

    private readonly ulong[] _primaryScratch = new ulong[Constants.FullBatchN];
    private readonly ulong[] _secondaryScratch = new ulong[Constants.FullBatchN];
    private readonly T[] _outputBuffer = new T[Constants.FullBatchN];
    private int _outputBufferLen;
    private int _outputBufferPos;

    public PcoReader(ReadOnlyMemory<byte> source) : this(source.Span) { }

    public PcoReader(ReadOnlySpan<byte> source)
    {
        _expectedType = NumberLatent.ResolveNumberType<T>();
        _numberLatentType = LatentTypes.ForNumberType(_expectedType);
        _latentMask = _numberLatentType == LatentType.U64
            ? ulong.MaxValue
            : (1UL << LatentTypes.BitWidth(_numberLatentType)) - 1UL;

        _buffer = new byte[source.Length + Constants.OvershootPadding];
        source.CopyTo(_buffer);
        _byteLength = source.Length;

        var reader = new BitReader(_buffer, _byteLength);
        _header = StandaloneHeader.Read(ref reader);
        if (_header.UniformType.HasValue && _header.UniformType.Value != _expectedType)
        {
            throw new InvalidDataException(
                $"Pco: file has uniform number type {_header.UniformType.Value} but caller requested {_expectedType}");
        }
        SaveReader(ref reader);
    }

    public PcoReader(ReadOnlySequence<byte> source) : this(source.ToArray().AsSpan())
    {
        // Multi-segment input is linearized once; BitReader's u64 loads need a
        // contiguous buffer.
    }

    /// <summary>
    /// Total element count from the file header's <c>n_hint</c>, or null if the
    /// writer didn't supply one. Useful for preallocating downstream buffers.
    /// </summary>
    public long? CountHint => _header.NHint > 0 ? (long?)_header.NHint : null;

    /// <summary>The file's uniform number type, or null for heterogeneous files.</summary>
    public NumberType? UniformType => _header.UniformType;

    /// <summary>
    /// Pco wrapped-format version (major.minor) declared in the file header.
    /// Useful for branching on format-major changes; we currently support
    /// reading versions through the v4.x line.
    /// </summary>
    public FormatVersion Version => _header.FormatVersion;

    /// <summary>
    /// Decode up to <paramref name="destination"/>.Length numbers into the span.
    /// Returns the count actually written; returns 0 only when the stream is
    /// exhausted (terminator byte consumed).
    /// </summary>
    public int ReadBatch(Span<T> destination)
    {
        if (_atEnd) return 0;
        var reader = new BitReader(_buffer, _byteLength, _bitsPastByte);
        reader.StaleByteIdx = _staleByteIdx;
        int written;
        try
        {
            written = ReadBatchCore(ref reader, destination);
        }
        finally
        {
            SaveReader(ref reader);
        }
        return written;
    }

    private int ReadBatchCore(ref BitReader reader, Span<T> destination)
    {
        int written = 0;
        while (written < destination.Length)
        {
            int leftover = _outputBufferLen - _outputBufferPos;
            if (leftover > 0)
            {
                int toCopy = Math.Min(leftover, destination.Length - written);
                _outputBuffer.AsSpan(_outputBufferPos, toCopy).CopyTo(destination.Slice(written));
                _outputBufferPos += toCopy;
                written += toCopy;
                continue;
            }

            if (_pageDecoder is null || _pageDecoder.IsFinished)
            {
                if (!TryAdvanceToNextChunk(ref reader))
                {
                    _atEnd = true;
                    break;
                }
            }
            int batchN = _pageDecoder!.ReadBatch(ref reader, _primaryScratch, _secondaryScratch);
            if (batchN == 0) continue;
            ConvertBatch(batchN);
            _outputBufferLen = batchN;
            _outputBufferPos = 0;
        }
        return written;
    }

    /// <summary>Releases internal references. The reader can't be used after this.</summary>
    public void Dispose()
    {
        _atEnd = true;
        _pageDecoder = null;
    }

    private bool TryAdvanceToNextChunk(ref BitReader reader)
    {
        byte typeByte = reader.ReadAlignedBytes(1)[0];
        if (typeByte == Constants.MagicTerminationByte) return false;

        NumberType chunkType = StandaloneHeader.ParseNumberType(typeByte);
        if (chunkType != _expectedType)
        {
            throw new InvalidDataException(
                $"Pco: chunk's number type {chunkType} does not match caller's {_expectedType}");
        }

        int n = (int)reader.ReadBitsToUInt32(Constants.BitsToEncodeNEntries) + 1;
        _chunkMeta = ChunkMetaParser.Read(ref reader, _header.FormatVersion, _numberLatentType);
        if (_chunkMeta.Mode.Variant != ModeVariant.Dict
            && _chunkMeta.PrimaryLatentVar.LatentType != _numberLatentType)
        {
            throw new InvalidDataException(
                $"Pco: chunk's primary latent type {_chunkMeta.PrimaryLatentVar.LatentType} does not match {_numberLatentType} expected for {_expectedType}");
        }
        PageMeta pageMeta = PageMetaParser.Read(ref reader, _chunkMeta);
        _pageDecoder = new PageDecoder(_chunkMeta, pageMeta, n);
        return true;
    }

    private void ConvertBatch(int batchN)
    {
        ModeVariant modeVariant = _chunkMeta.Mode.Variant;
        ulong multBase = _chunkMeta.Mode.MultBase;
        int floatQuantK = _chunkMeta.Mode.FloatQuantK;
        ulong[]? dictValues = _chunkMeta.Mode.DictValues;
        bool hasSecondary = _pageDecoder!.HasSecondary;

        if (modeVariant == ModeVariant.Classic)
        {
            for (int i = 0; i < batchN; i++)
            {
                _outputBuffer[i] = NumberLatent.LatentToNumber<T>(_primaryScratch[i]);
            }
        }
        else
        {
            for (int i = 0; i < batchN; i++)
            {
                ulong combined = NumberLatent.JoinLatents<T>(
                    modeVariant,
                    _primaryScratch[i],
                    hasSecondary ? _secondaryScratch[i] : 0,
                    multBase,
                    floatQuantK,
                    dictValues,
                    _latentMask);
                _outputBuffer[i] = NumberLatent.LatentToNumber<T>(combined);
            }
        }
    }

    private void SaveReader(ref BitReader reader)
    {
        _staleByteIdx = reader.StaleByteIdx;
        _bitsPastByte = reader.BitsPastByte;
    }
}
