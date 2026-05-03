// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.IO;
using Clast.Pcodec.Internal;
using Xunit;

namespace Clast.Pcodec.Tests.Internal;

public sealed class BitReaderTests
{
    // Mirrors the Rust pco::bit_reader::tests::test_bit_reader case.
    // Bits in comments are written backwards (LSB first):
    //   137 = 10010001  ->  read 4 bits = 1001 = 9, next 4 bits = 1000 = 8
    //   38  = 01100100  ->  read as aligned byte = 38
    //   255 65 0 ...    ->  read 15 bits = 255 + 65*256 = 16895
    [Fact]
    public void Reads_LSB_First_Across_Boundaries()
    {
        Span<byte> buf = stackalloc byte[32];
        buf[0] = 137;
        buf[1] = 38;
        buf[2] = 255;
        buf[3] = 65;
        // bytes [4..32) stay zero (acts as the meaningful trailing zero byte plus padding)

        var reader = new BitReader(buf, unpaddedByteCount: 5);

        Assert.Equal(9u, reader.ReadBitsToUInt32(4));
        try
        {
            _ = reader.AlignedByteIndex();
            Assert.Fail("expected InvalidDataException");
        }
        catch (InvalidDataException) { }

        Assert.Equal(8u, reader.ReadBitsToUInt32(4));

        ReadOnlySpan<byte> aligned = reader.ReadAlignedBytes(1);
        Assert.Equal(1, aligned.Length);
        Assert.Equal(38, aligned[0]);

        Assert.Equal(255u + 65u * 256u, reader.ReadBitsToUInt32(15));

        reader.DrainEmptyByte("should be empty");
        Assert.Equal(4, reader.AlignedByteIndex());
    }

    [Fact]
    public void DrainEmptyByte_Throws_On_NonZero_Padding_Bits()
    {
        Span<byte> buf = stackalloc byte[32];
        // First byte = 0b1111_0000. Read low 4 bits (= 0), then drain - the high 4
        // bits are 1 so the drain must error out.
        buf[0] = 0xF0;

        var reader = new BitReader(buf, unpaddedByteCount: 1);
        Assert.Equal(0u, reader.ReadBitsToUInt32(4));

        try
        {
            reader.DrainEmptyByte("trailing bits");
            Assert.Fail("expected InvalidDataException");
        }
        catch (InvalidDataException) { }
    }

    [Fact]
    public void ReadBitsToUInt64_Up57_Works_At_Boundary()
    {
        Span<byte> buf = stackalloc byte[32];
        // Byte 0 low 7 bits: 1, then 57 bits of 1s starting at bit 7.
        // Easier: lay out raw u64 = 0xAAAAAAAAAAAAAAAA, read 4 bits then 57 bits.
        ulong raw = 0xAAAAAAAAAAAAAAAAUL; // 1010 1010 ... pattern
        for (int i = 0; i < 8; i++)
        {
            buf[i] = (byte)((raw >> (8 * i)) & 0xFF);
        }

        var reader = new BitReader(buf, unpaddedByteCount: 8);
        ulong first4 = reader.ReadBitsToUInt64Up57(4);
        ulong rest57 = reader.ReadBitsToUInt64Up57(57);

        // Reconstruct: first4 in low 4 bits, rest57 shifted up by 4. Top 3 bits of
        // raw are dropped because we only read 4 + 57 = 61 bits.
        Assert.Equal(raw & 0x1FFFFFFFFFFFFFFFUL, first4 | (rest57 << 4));
    }

    [Fact]
    public void ReadBitsToUInt64_Wide_Reads_64_Bits()
    {
        Span<byte> buf = stackalloc byte[32];
        ulong raw = 0xDEADBEEFCAFEBABEUL;
        for (int i = 0; i < 8; i++)
        {
            buf[i] = (byte)((raw >> (8 * i)) & 0xFF);
        }

        var reader = new BitReader(buf, unpaddedByteCount: 8);
        Assert.Equal(raw, reader.ReadBitsToUInt64(64));
    }

    [Fact]
    public void ReadBitsToUInt64_Wide_Reads_64_Bits_With_Bit_Offset()
    {
        Span<byte> buf = stackalloc byte[32];
        // Set up: 5 leading bits (= 0b10101 = 21), then 64 bits = 0xDEADBEEFCAFEBABE,
        // packed LSB-first.
        ulong leading = 0b10101UL;
        ulong payload = 0xDEADBEEFCAFEBABEUL;
        ulong combined0 = leading | (payload << 5);                         // bits 0..63
        ulong combined1 = payload >> (64 - 5);                              // bits 64..68 in low 5
        for (int i = 0; i < 8; i++)
        {
            buf[i] = (byte)((combined0 >> (8 * i)) & 0xFF);
            buf[8 + i] = (byte)((combined1 >> (8 * i)) & 0xFF);
        }

        var reader = new BitReader(buf, unpaddedByteCount: 16);
        Assert.Equal(21u, reader.ReadBitsToUInt32(5));
        Assert.Equal(payload, reader.ReadBitsToUInt64(64));
    }

    [Fact]
    public void ReadBool_Reads_Single_Bits_LSB_First()
    {
        Span<byte> buf = stackalloc byte[32];
        buf[0] = 0b0000_0101; // bits 0,2 = 1; bits 1,3..7 = 0

        var reader = new BitReader(buf, unpaddedByteCount: 1);
        Assert.True(reader.ReadBool());
        Assert.False(reader.ReadBool());
        Assert.True(reader.ReadBool());
        Assert.False(reader.ReadBool());
    }

    [Fact]
    public void Read_Past_Unpadded_Throws_From_CheckInBounds()
    {
        Span<byte> buf = stackalloc byte[32];
        var reader = new BitReader(buf, unpaddedByteCount: 1);
        // Read all 8 bits of the meaningful byte - still in bounds.
        _ = reader.ReadBitsToUInt32(8);
        reader.CheckInBounds();
        // Read one more bit past the unpadded region - now out of bounds.
        _ = reader.ReadBitsToUInt32(1);
        try
        {
            reader.CheckInBounds();
            Assert.Fail("expected EndOfStreamException");
        }
        catch (EndOfStreamException) { }
    }
}
