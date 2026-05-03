// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;

namespace Clast.Pcodec.Internal;

/// <summary>
/// LSB-first bit reader matching the pco wire format.
/// </summary>
/// <remarks>
/// The source span MUST have at least <see cref="Constants.OvershootPadding"/> trailing bytes
/// after the unpadded region: each <see cref="ReadBitsToUInt32"/> touches up to 4 bytes,
/// each <see cref="ReadBitsToUInt64Up57"/> up to 8, and each <see cref="ReadBitsToUInt64"/>
/// up to 15. Callers are responsible for the padding; reads past the end of the span
/// raise <see cref="ArgumentOutOfRangeException"/> from the underlying slice operations.
///
/// State invariant after every public operation: <c>bitsPastByte ∈ [0, 8)</c> may not hold
/// (it can grow beyond 8 between refills); <see cref="Refill"/> normalizes it.
/// </remarks>
internal ref struct BitReader
{
    private readonly ReadOnlySpan<byte> _src;
    private readonly long _unpaddedBitSize;

    public long StaleByteIdx;
    public uint BitsPastByte;

    public BitReader(ReadOnlySpan<byte> src, long unpaddedByteCount, uint bitsPastByte = 0)
    {
        _src = src;
        _unpaddedBitSize = unpaddedByteCount * 8;
        StaleByteIdx = 0;
        BitsPastByte = bitsPastByte;
    }

    public long BitIndex => StaleByteIdx * 8 + BitsPastByte;

    public long ByteIndex => BitIndex / 8;

    /// <summary>The source span; exposed so vectorized batch readers can do
    /// state-free reads at precomputed bit positions.</summary>
    public ReadOnlySpan<byte> Source => _src;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Refill()
    {
        StaleByteIdx += BitsPastByte / 8;
        BitsPastByte &= 7;
    }

    /// <summary>
    /// Read <paramref name="n"/> bits, n in [0, 25], into a uint. For wider reads use
    /// <see cref="ReadBitsToUInt64Up57"/>: this method reads only 4 bytes from the source,
    /// so when <c>BitsPastByte &gt; 0</c> the maximum number of usable result bits is 25.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint ReadBitsToUInt32(int n)
    {
        Refill();
        uint word = BinaryPrimitives.ReadUInt32LittleEndian(_src.Slice((int)StaleByteIdx, 4));
        uint mask = n == 32 ? uint.MaxValue : (1u << n) - 1u;
        uint result = (word >> (int)BitsPastByte) & mask;
        BitsPastByte += (uint)n;
        return result;
    }

    /// <summary>Read <paramref name="n"/> bits, n in [0, 57], into a ulong.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong ReadBitsToUInt64Up57(int n)
    {
        Refill();
        ulong word = BinaryPrimitives.ReadUInt64LittleEndian(_src.Slice((int)StaleByteIdx, 8));
        ulong mask = (1UL << n) - 1UL;
        ulong result = (word >> (int)BitsPastByte) & mask;
        BitsPastByte += (uint)n;
        return result;
    }

    /// <summary>Read <paramref name="n"/> bits, n in [0, 64], into a ulong.</summary>
    public ulong ReadBitsToUInt64(int n)
    {
        if (n <= 57)
        {
            return ReadBitsToUInt64Up57(n);
        }

        Refill();
        ulong first = BinaryPrimitives.ReadUInt64LittleEndian(_src.Slice((int)StaleByteIdx, 8)) >> (int)BitsPastByte;
        ulong second = BinaryPrimitives.ReadUInt64LittleEndian(_src.Slice((int)StaleByteIdx + 7, 8)) << (int)(56u - BitsPastByte);
        ulong combined = first | second;
        ulong result = n >= 64 ? combined : combined & ((1UL << n) - 1UL);
        BitsPastByte += (uint)n;
        return result;
    }

    public bool ReadBool()
    {
        Refill();
        bool result = (_src[(int)StaleByteIdx] & (1 << (int)BitsPastByte)) != 0;
        BitsPastByte += 1;
        return result;
    }

    public ReadOnlySpan<byte> ReadAlignedBytes(int n)
    {
        long byteIdx = AlignedByteIndex();
        int start = (int)byteIdx;
        StaleByteIdx = byteIdx + n;
        BitsPastByte = 0;
        return _src.Slice(start, n);
    }

    public long AlignedByteIndex()
    {
        if ((BitsPastByte & 7) != 0)
        {
            throw new InvalidDataException(
                $"Pco: cannot get aligned byte index on misaligned bit reader (byte {StaleByteIdx} + {BitsPastByte} bits)");
        }
        return ByteIndex;
    }

    /// <summary>
    /// Skip the rest of the current byte, asserting the remaining bits are all zero.
    /// Pco section boundaries are byte-aligned and zero-padded.
    /// </summary>
    public void DrainEmptyByte(string sectionName)
    {
        CheckInBounds();
        Refill();
        if (BitsPastByte != 0)
        {
            byte b = _src[(int)StaleByteIdx];
            if ((b >> (int)BitsPastByte) > 0)
            {
                throw new InvalidDataException($"Pco: corrupt - non-zero padding bits in {sectionName}");
            }
            BitsPastByte = 8;
        }
    }

    public void CheckInBounds()
    {
        if (BitIndex > _unpaddedBitSize)
        {
            throw new EndOfStreamException(
                $"Pco: out of bounds at bit {BitIndex} / {_unpaddedBitSize}");
        }
    }
}
