// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using Clast.Pcodec.Internal;

namespace Clast.Pcodec.Tests.Internal;

/// <summary>
/// Slow but obviously-correct LSB-first bit writer used by tests to build
/// chunk-metadata fixtures. Not for production use.
/// </summary>
internal sealed class TestBitWriter
{
    private byte[] _buf = new byte[64];
    private int _byteIdx;
    private int _bitsPastByte;

    public int BitCount => _byteIdx * 8 + _bitsPastByte;

    public void WriteBits(ulong value, int n)
    {
        for (int i = 0; i < n; i++)
        {
            EnsureByte();
            int bit = (int)((value >> i) & 1UL);
            _buf[_byteIdx] |= (byte)(bit << _bitsPastByte);
            if (++_bitsPastByte == 8)
            {
                _byteIdx++;
                _bitsPastByte = 0;
            }
        }
    }

    public void WriteBool(bool b) => WriteBits(b ? 1UL : 0UL, 1);

    public void Drain()
    {
        if (_bitsPastByte > 0)
        {
            _byteIdx++;
            _bitsPastByte = 0;
        }
    }

    /// <summary>Returns the written bytes plus <see cref="Constants.OvershootPadding"/> trailing zero bytes.</summary>
    public byte[] ToPaddedArray()
    {
        Drain();
        var result = new byte[_byteIdx + Constants.OvershootPadding];
        Array.Copy(_buf, result, _byteIdx);
        return result;
    }

    /// <summary>Length of the written data in bytes (without padding).</summary>
    public int UnpaddedLength
    {
        get
        {
            int len = _byteIdx + (_bitsPastByte > 0 ? 1 : 0);
            return len;
        }
    }

    private void EnsureByte()
    {
        if (_byteIdx >= _buf.Length)
        {
            Array.Resize(ref _buf, _buf.Length * 2);
        }
    }
}
