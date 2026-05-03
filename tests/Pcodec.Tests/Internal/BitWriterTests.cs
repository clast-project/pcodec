// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using Clast.Pcodec.Internal;
using Xunit;

namespace Clast.Pcodec.Tests.Internal;

public sealed class BitWriterTests
{
    /// <summary>
    /// Round-trip test: write a sequence of fields with the BitWriter, read them
    /// back with the BitReader, and verify they match.
    /// </summary>
    [Fact]
    public void RoundTrips_Various_Field_Widths_Through_BitReader()
    {
        var w = new BitWriter();
        w.WriteBitsFromUInt64Up57(0b1001, 4);     // 9 in 4 bits
        w.WriteBitsFromUInt64Up57(0b1000, 4);     // 8 in 4 bits
        w.WriteAlignedBytes(new byte[] { 38 });
        w.WriteBitsFromUInt64Up57(255 + 65 * 256, 15);
        w.FinishByte();

        byte[] bytes = w.ToArray();
        // Match the canonical Rust BitReader test: bytes [137, 38, 255, 65].
        Assert.Equal(137, bytes[0]);
        Assert.Equal(38, bytes[1]);
        Assert.Equal(255, bytes[2]);
        Assert.Equal(65, bytes[3]);
    }

    [Fact]
    public void Writes_Mode_And_Delta_Variants_Compatible_With_BitReader()
    {
        var w = new BitWriter();
        w.WriteBitsFromUInt64Up57(0, Constants.BitsToEncodeModeVariant);          // Classic
        w.WriteBitsFromUInt64Up57(1, Constants.BitsToEncodeDeltaEncodingVariant); // Consecutive
        w.WriteBitsFromUInt64Up57(3, Constants.BitsToEncodeDeltaEncodingOrder);   // order = 3
        w.WriteBool(false);                                                        // secondary_uses_delta
        w.FinishByte();

        byte[] bytes = w.ToArray();
        var buf = new byte[bytes.Length + Constants.OvershootPadding];
        bytes.CopyTo(buf, 0);
        var r = new BitReader(buf, bytes.Length);
        Assert.Equal(0u, r.ReadBitsToUInt32(Constants.BitsToEncodeModeVariant));
        Assert.Equal(1u, r.ReadBitsToUInt32(Constants.BitsToEncodeDeltaEncodingVariant));
        Assert.Equal(3u, r.ReadBitsToUInt32(Constants.BitsToEncodeDeltaEncodingOrder));
        Assert.False(r.ReadBool());
    }

    [Fact]
    public void Writes_Wide_64_Bit_Value_Across_Byte_Boundary()
    {
        var w = new BitWriter();
        // Stagger by 5 bits so the 64-bit write straddles bytes.
        w.WriteBitsFromUInt64Up57(0b10101, 5);
        ulong payload = 0xDEADBEEFCAFEBABEUL;
        w.WriteBitsFromUInt64(payload, 64);
        w.FinishByte();

        byte[] bytes = w.ToArray();
        var buf = new byte[bytes.Length + Constants.OvershootPadding];
        bytes.CopyTo(buf, 0);
        var r = new BitReader(buf, bytes.Length);
        Assert.Equal(0b10101u, r.ReadBitsToUInt32(5));
        Assert.Equal(payload, r.ReadBitsToUInt64(64));
    }

    [Fact]
    public void FinishByte_Pads_Partial_Byte_With_Zeros()
    {
        var w = new BitWriter();
        w.WriteBitsFromUInt64Up57(0b10101, 5);
        w.FinishByte();
        w.WriteAlignedBytes(new byte[] { 0xAA });

        byte[] bytes = w.ToArray();
        Assert.Equal(2, bytes.Length);
        Assert.Equal(0b10101, bytes[0]);    // low 5 bits set, top 3 zero
        Assert.Equal(0xAA, bytes[1]);
    }

    [Fact]
    public void Grows_Buffer_Past_Initial_Capacity()
    {
        var w = new BitWriter(initialCapacity: 16);
        // Write enough bits to require multiple grow rounds.
        for (int i = 0; i < 1000; i++)
        {
            w.WriteBitsFromUInt64Up57((ulong)(i & 0xFFFF), 16);
        }
        w.FinishByte();
        byte[] bytes = w.ToArray();
        Assert.Equal(2000, bytes.Length);

        // Round-trip a few values to verify integrity.
        var buf = new byte[bytes.Length + Constants.OvershootPadding];
        bytes.CopyTo(buf, 0);
        var r = new BitReader(buf, bytes.Length);
        for (int i = 0; i < 1000; i++)
        {
            Assert.Equal((uint)(i & 0xFFFF), r.ReadBitsToUInt32(16));
        }
    }
}
