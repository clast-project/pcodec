// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Buffers;
using Clast.Pcodec.Internal;

namespace Clast.Pcodec;

/// <summary>
/// Streaming pco encoder. Buffers up to <c>ChunkSize</c> values, then flushes
/// them as a single chunk to the underlying <see cref="IBufferWriter{T}"/>.
/// </summary>
/// <remarks>
/// <para>
/// The header is emitted on the first <see cref="Write"/> call; the format
/// terminator is emitted on <see cref="Dispose"/>. Calling <see cref="Flush"/>
/// emits any buffered partial chunk but doesn't end the stream.
/// </para>
/// <para>
/// <b>Auto vs. fixed delta order:</b> when constructed with
/// <c>consecutiveDeltaOrder = </c><see cref="Pco.AutoConsecutiveDeltaOrder"/>
/// (the default), each chunk is encoded with auto mode-and-delta selection
/// (slower per chunk but better ratio on heterogeneous data). Pass an explicit
/// non-negative order to skip detection and encode every chunk in Classic mode
/// with that order — much faster for high-throughput streaming.
/// </para>
/// </remarks>
public sealed class PcoWriter<T> : IDisposable where T : unmanaged
{
    private readonly IBufferWriter<byte> _output;
    private readonly NumberType _numberType;
    private readonly LatentType _latentType;
    private readonly int? _fixedDeltaOrder;
    private readonly int _nHint;

    private readonly T[] _buffer;
    private int _bufferLen;
    private bool _headerWritten;
    private bool _disposed;

    /// <param name="output">Sink for encoded bytes. The writer copies into spans
    /// returned by <see cref="IBufferWriter{T}.GetSpan"/> + <c>Advance</c>.</param>
    /// <param name="options">Encoding options. <c>default</c> means full auto
    /// mode/delta selection with the default chunk size; see
    /// <see cref="CompressOptions"/> for the knobs.</param>
    /// <param name="totalCountHint">Best-effort total element count to write into
    /// the file header for decoder preallocation. Pass null if unknown.</param>
    public PcoWriter(
        IBufferWriter<byte> output,
        CompressOptions options = default,
        long? totalCountHint = null)
    {
        if (output is null) throw new ArgumentNullException(nameof(output));
        Pco.ValidateOptions(options);
        int chunkSize = options.EffectiveChunkSize;
        if (chunkSize > 1 << Constants.BitsToEncodeNEntries)
        {
            throw new ArgumentOutOfRangeException(nameof(options),
                $"ChunkSize cannot exceed {1 << Constants.BitsToEncodeNEntries}");
        }

        _output = output;
        _numberType = NumberLatent.ResolveNumberType<T>();
        _latentType = LatentTypes.ForNumberType(_numberType);
        _fixedDeltaOrder = options.FixedDeltaOrder;
        _nHint = totalCountHint.HasValue
            ? (int)Math.Min(totalCountHint.Value, int.MaxValue)
            : 0;
        _buffer = new T[chunkSize];
    }

    /// <summary>Append <paramref name="values"/>. Encoded chunks are emitted to the
    /// underlying buffer writer as the internal buffer fills.</summary>
    public void Write(ReadOnlySpan<T> values)
    {
        EnsureNotDisposed();
        EnsureHeader();
        int srcOffset = 0;
        while (srcOffset < values.Length)
        {
            int spaceLeft = _buffer.Length - _bufferLen;
            int toCopy = Math.Min(spaceLeft, values.Length - srcOffset);
            values.Slice(srcOffset, toCopy).CopyTo(_buffer.AsSpan(_bufferLen, toCopy));
            _bufferLen += toCopy;
            srcOffset += toCopy;
            if (_bufferLen == _buffer.Length)
            {
                FlushBufferedChunk();
            }
        }
    }

    /// <summary>Force-emit any buffered values as a partial chunk.</summary>
    public void Flush()
    {
        EnsureNotDisposed();
        EnsureHeader();
        if (_bufferLen > 0) FlushBufferedChunk();
    }

    /// <summary>Flush any pending data and emit the format terminator.
    /// Required to produce a valid pco byte stream.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        EnsureHeader();
        if (_bufferLen > 0) FlushBufferedChunk();
        var span = _output.GetSpan(1);
        span[0] = Constants.MagicTerminationByte;
        _output.Advance(1);
    }

    private void EnsureHeader()
    {
        if (_headerWritten) return;
        var bw = new BitWriter(initialCapacity: 32);
        Encoder.WriteStandaloneHeaderPublic(bw, _numberType, _nHint);
        WriteToOutput(bw.WrittenBytes());
        _headerWritten = true;
    }

    private void FlushBufferedChunk()
    {
        int n = _bufferLen;
        var latents = new ulong[n];
        for (int i = 0; i < n; i++) latents[i] = NumberLatent.NumberToLatent<T>(_buffer[i]);

        Encoder.ChunkOptions options = _fixedDeltaOrder is int order
            ? new Encoder.ChunkOptions { Mode = ModeVariant.Classic, ConsecutiveDeltaOrder = order }
            : PickAutoOptions(latents);

        var bw = new BitWriter(initialCapacity: Math.Max(64, 16 + n * 8));
        Encoder.WriteChunkPublic(bw, latents, _numberType, _latentType, options);
        WriteToOutput(bw.WrittenBytes());
        _bufferLen = 0;
    }

    /// <summary>
    /// Per-chunk auto-pick: trial-encode each (mode, delta) candidate and keep
    /// the options that produced the smallest chunk body. Same algorithm as
    /// <see cref="Pco.Compress{T}"/>'s auto path applied to one chunk.
    /// </summary>
    private Encoder.ChunkOptions PickAutoOptions(ulong[] latents)
    {
        var candidates = AutoPickerCandidates.Enumerate(latents, _numberType, _latentType);
        Encoder.ChunkOptions bestOptions = candidates[0];
        int bestSize = int.MaxValue;
        foreach (var opts in candidates)
        {
            ulong[] copy = (ulong[])latents.Clone();
            var bw = new BitWriter(initialCapacity: Math.Max(64, 16 + copy.Length * 8));
            Encoder.WriteChunkPublic(bw, copy, _numberType, _latentType, opts);
            int size = bw.WrittenBytes().Length;
            if (size < bestSize)
            {
                bestSize = size;
                bestOptions = opts;
            }
        }
        return bestOptions;
    }

    private void WriteToOutput(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return;
        var dst = _output.GetSpan(bytes.Length);
        bytes.CopyTo(dst);
        _output.Advance(bytes.Length);
    }

    private void EnsureNotDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PcoWriter<T>));
    }
}
