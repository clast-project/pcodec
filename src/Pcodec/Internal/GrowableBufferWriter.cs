// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Buffers;

namespace Clast.Pcodec.Internal;

/// <summary>
/// Minimal <see cref="IBufferWriter{T}"/> for <see cref="byte"/> backed by an
/// auto-growing array. Substitutes for <c>ArrayBufferWriter&lt;byte&gt;</c>,
/// which isn't available on netstandard2.0.
/// </summary>
internal sealed class GrowableBufferWriter : IBufferWriter<byte>
{
    private byte[] _buffer;
    private int _written;

    public GrowableBufferWriter(int initialCapacity = 256)
    {
        _buffer = new byte[Math.Max(1, initialCapacity)];
    }

    public int Length => _written;

    public ReadOnlySpan<byte> WrittenSpan => new ReadOnlySpan<byte>(_buffer, 0, _written);

    public byte[] ToArray()
    {
        var result = new byte[_written];
        Array.Copy(_buffer, result, _written);
        return result;
    }

    public void Advance(int count)
    {
        if (count < 0 || _written + count > _buffer.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }
        _written += count;
    }

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        return new Memory<byte>(_buffer, _written, _buffer.Length - _written);
    }

    public Span<byte> GetSpan(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        return new Span<byte>(_buffer, _written, _buffer.Length - _written);
    }

    private void EnsureCapacity(int sizeHint)
    {
        if (sizeHint <= 0) sizeHint = 1;
        int needed = _written + sizeHint;
        if (needed <= _buffer.Length) return;
        int newSize = _buffer.Length;
        while (newSize < needed) newSize *= 2;
        Array.Resize(ref _buffer, newSize);
    }
}
