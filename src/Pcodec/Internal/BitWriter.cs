// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Clast.Pcodec.Internal;

/// <summary>
/// LSB-first bit writer producing a growable <see cref="byte"/> buffer in the
/// pco wire format. Mirror of <see cref="BitReader"/>.
/// </summary>
/// <remarks>
/// Each <c>WriteBits*</c> call reads the existing u64 at the current byte index,
/// ORs in the new value shifted by <see cref="BitsPastByte"/>, and writes the
/// result back. The OR pattern (vs Rust's plain overwrite) makes the writer
/// safe to call in arbitrary order — including overlapping wide writes — so
/// long as each output bit position is written exactly once.
/// </remarks>
internal sealed class BitWriter
{
    private byte[] _buf;
    public int ByteIdx;
    public uint BitsPastByte;

    public BitWriter(int initialCapacity = 256)
    {
        _buf = new byte[Math.Max(initialCapacity, 64) + Constants.OvershootPadding];
    }

    public long BitIndex => (long)ByteIdx * 8 + BitsPastByte;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Refill()
    {
        ByteIdx += (int)(BitsPastByte >> 3);
        BitsPastByte &= 7;
    }

    private void EnsureCapacity(int neededAdditionalBytes)
    {
        int required = ByteIdx + neededAdditionalBytes + Constants.OvershootPadding;
        if (_buf.Length < required)
        {
            int newSize = Math.Max(_buf.Length * 2, required);
            Array.Resize(ref _buf, newSize);
        }
    }

    /// <summary>Write <paramref name="n"/> bits of <paramref name="value"/>; n in [0, 57].</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBitsFromUInt64Up57(ulong value, int n)
    {
        Refill();
        EnsureCapacity(8);
        var span = _buf.AsSpan(ByteIdx, 8);
        ulong existing = BinaryPrimitives.ReadUInt64LittleEndian(span);
        ulong mask = (1UL << n) - 1UL;
        ulong combined = existing | ((value & mask) << (int)BitsPastByte);
        BinaryPrimitives.WriteUInt64LittleEndian(span, combined);
        BitsPastByte += (uint)n;
    }

    /// <summary>Write <paramref name="n"/> bits, n in [0, 64].</summary>
    public void WriteBitsFromUInt64(ulong value, int n)
    {
        if (n <= 57)
        {
            WriteBitsFromUInt64Up57(value, n);
            return;
        }
        Refill();
        EnsureCapacity(15);

        // First u64 at byteIdx: bits 0..(64-bp-1) of value go to buf bits bp..63.
        var span0 = _buf.AsSpan(ByteIdx, 8);
        ulong existing0 = BinaryPrimitives.ReadUInt64LittleEndian(span0);
        ulong combined0 = existing0 | (value << (int)BitsPastByte);
        BinaryPrimitives.WriteUInt64LittleEndian(span0, combined0);

        // Second u64 at byteIdx+7: covers buf bits 56..119. Place (value >> (56-bp))
        // here. Low 8 bits of that overlap with what the first write put at buf
        // bits 56..63 — they're identical, so OR is a no-op for the overlap and
        // adds the high (value bits 64..) for the remainder.
        int shiftAmount = 56 - (int)BitsPastByte;
        var span7 = _buf.AsSpan(ByteIdx + 7, 8);
        ulong existing7 = BinaryPrimitives.ReadUInt64LittleEndian(span7);
        ulong combined7 = existing7 | (value >> shiftAmount);
        BinaryPrimitives.WriteUInt64LittleEndian(span7, combined7);

        BitsPastByte += (uint)n;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBool(bool b) => WriteBitsFromUInt64Up57(b ? 1UL : 0UL, 1);

    public void WriteAlignedBytes(ReadOnlySpan<byte> bytes)
    {
        Refill();
        if (BitsPastByte != 0)
        {
            throw new InvalidOperationException(
                $"Pco: cannot write aligned bytes when {BitsPastByte} bits past byte");
        }
        EnsureCapacity(bytes.Length);
        bytes.CopyTo(_buf.AsSpan(ByteIdx));
        ByteIdx += bytes.Length;
    }

    /// <summary>Pad the current bit position up to the next byte boundary.</summary>
    public void FinishByte()
    {
        if (BitsPastByte > 0)
        {
            ByteIdx += ((int)BitsPastByte + 7) >> 3;
            BitsPastByte = 0;
        }
    }

    /// <summary>Returns a fresh <c>byte[]</c> containing the bytes written so far,
    /// rounded up to a whole byte if the writer is mid-byte.</summary>
    public byte[] ToArray()
    {
        Refill();
        int written = ByteIdx + (BitsPastByte > 0 ? 1 : 0);
        var result = new byte[written];
        Array.Copy(_buf, result, written);
        return result;
    }

    /// <summary>
    /// Returns the bytes written so far as a <see cref="ReadOnlySpan{T}"/> over
    /// the writer's internal buffer — no copy. The caller must consume the span
    /// before the next write (which may grow the buffer and invalidate it).
    /// </summary>
    public ReadOnlySpan<byte> WrittenBytes()
    {
        Refill();
        int written = ByteIdx + (BitsPastByte > 0 ? 1 : 0);
        return new ReadOnlySpan<byte>(_buf, 0, written);
    }
}
