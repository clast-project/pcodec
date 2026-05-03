// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Collections.Generic;
using System.IO;
using Clast.Pcodec.Internal;
using Xunit;

namespace Clast.Pcodec.Tests.Internal;

public sealed class StandaloneHeaderTests
{
    private const int Pad = Constants.OvershootPadding;

    private static byte[] Pad16(byte[] payload)
    {
        var buf = new byte[payload.Length + Pad];
        payload.CopyTo(buf, 0);
        return buf;
    }

    [Fact]
    public void Reads_V3_Header_With_Uniform_Type_And_NHint()
    {
        // Standalone v3, uniform type Int32 (=3), n_hint = 100, format version 4.1.
        //
        // n_hint = 100 fits in 7 bits (100 = 0b1100100), so the varint is:
        //   6 bits: power - 1 = 6   (-> power = 7)
        //   7 bits: 100
        //   3 bits: 0 (drain to byte boundary)
        // LSB-first packed across two bytes:
        //   byte 6 = 0b0000_0110 = 0x06   (low 6 bits = power-1, high 2 bits = low 2 of 100)
        //   byte 7 = 0b0001_1001 = 0x19   (low 5 bits = high 5 of 100, high 3 bits = drain zeros)
        var payload = new byte[]
        {
            0x70, 0x63, 0x6F, 0x21,   // "pco!"
            0x03,                     // standalone version = 3
            0x03,                     // uniform type = Int32
            0x06, 0x19,               // n_hint varint (power=7, value=100)
            0x04, 0x01,               // wrapped format version 4.1
        };

        var buf = Pad16(payload);
        var reader = new BitReader(buf, payload.Length);
        var info = StandaloneHeader.Read(ref reader);

        Assert.Equal(3, info.StandaloneVersion);
        Assert.Equal(NumberType.Int32, info.UniformType);
        Assert.Equal(100UL, info.NHint);
        Assert.Equal(new FormatVersion(4, 1), info.FormatVersion);
        // After reading the header, we should be byte-aligned at the first chunk byte.
        Assert.Equal(payload.Length, reader.AlignedByteIndex());
    }

    [Fact]
    public void Reads_V3_Header_With_Mixed_Types_And_Zero_NHint()
    {
        // Uniform type byte = 0x00 means "mixed". n_hint = 0 still uses a varint:
        //   6 bits: power - 1 = 0  (-> power = 1)
        //   1 bit:  0
        //   1 bit:  drain
        // Packed into one byte: 0x00.
        var payload = new byte[]
        {
            0x70, 0x63, 0x6F, 0x21,
            0x03,
            0x00,    // uniform type = mixed
            0x00,    // varint power=1 value=0
            0x04, 0x01,
        };

        var buf = Pad16(payload);
        var reader = new BitReader(buf, payload.Length);
        var info = StandaloneHeader.Read(ref reader);

        Assert.Equal(3, info.StandaloneVersion);
        Assert.Null(info.UniformType);
        Assert.Equal(0UL, info.NHint);
        Assert.Equal(new FormatVersion(4, 1), info.FormatVersion);
    }

    [Fact]
    public void Reads_Legacy_V0_Header_From_Minimal_File()
    {
        // The minimal pco file from the Rust doc example: magic + 0 + 0 (termination).
        // The byte after the magic is read as standalone_version=0, then rewound and
        // re-read by the format-version reader as the wrapped major version.
        // Major < 4 means no minor byte is consumed, so format version = 0.0.
        var payload = new byte[]
        {
            0x70, 0x63, 0x6F, 0x21,   // "pco!"
            0x00,                     // standalone version 0 (= wrapped major 0)
            0x00,                     // termination byte (not consumed by header parser)
        };

        var buf = Pad16(payload);
        var reader = new BitReader(buf, payload.Length);
        var info = StandaloneHeader.Read(ref reader);

        Assert.Equal(0, info.StandaloneVersion);
        Assert.Null(info.UniformType);
        Assert.Equal(0UL, info.NHint);
        Assert.Equal(new FormatVersion(0, 0), info.FormatVersion);
        Assert.Equal(5, reader.AlignedByteIndex()); // positioned at the termination byte
    }

    [Fact]
    public void Throws_On_Bad_Magic()
    {
        var payload = new byte[] { 0x00, 0x00, 0x00, 0x00, 0x03, 0x03, 0x00, 0x04, 0x01, 0x00 };
        var buf = Pad16(payload);
        var reader = new BitReader(buf, payload.Length);
        try
        {
            _ = StandaloneHeader.Read(ref reader);
            Assert.Fail("expected InvalidDataException");
        }
        catch (InvalidDataException ex)
        {
            Assert.Contains("magic header", ex.Message);
        }
    }

    [Fact]
    public void Throws_On_Future_Standalone_Version()
    {
        // Standalone version 200 > CurrentStandaloneVersion (3).
        var payload = new byte[]
        {
            0x70, 0x63, 0x6F, 0x21,
            200,                      // future standalone version
            0x00, 0x00, 0x04, 0x01,
        };
        var buf = Pad16(payload);
        var reader = new BitReader(buf, payload.Length);
        try
        {
            _ = StandaloneHeader.Read(ref reader);
            Assert.Fail("expected InvalidDataException");
        }
        catch (InvalidDataException ex)
        {
            Assert.Contains("standalone version", ex.Message);
        }
    }

    [Fact]
    public void Throws_On_Future_Format_Version()
    {
        // Standalone v3, mixed types, n_hint=0, wrapped format version 200.x.
        var payload = new byte[]
        {
            0x70, 0x63, 0x6F, 0x21,
            0x03,
            0x00,
            0x00,
            200, 0x00,    // future format version 200.0
        };
        var buf = Pad16(payload);
        var reader = new BitReader(buf, payload.Length);
        try
        {
            _ = StandaloneHeader.Read(ref reader);
            Assert.Fail("expected InvalidDataException");
        }
        catch (InvalidDataException ex)
        {
            Assert.Contains("format version", ex.Message);
        }
    }

    [Fact]
    public void Throws_On_Unknown_Uniform_Type_Byte()
    {
        var payload = new byte[]
        {
            0x70, 0x63, 0x6F, 0x21,
            0x03,
            99,           // unknown number type
            0x00,
            0x04, 0x01,
        };
        var buf = Pad16(payload);
        var reader = new BitReader(buf, payload.Length);
        try
        {
            _ = StandaloneHeader.Read(ref reader);
            Assert.Fail("expected InvalidDataException");
        }
        catch (InvalidDataException ex)
        {
            Assert.Contains("number type byte", ex.Message);
        }
    }

    [Theory]
    [MemberData(nameof(NumberTypeBytes))]
    public void All_NumberType_Discriminants_Round_Trip(byte discriminant, NumberType expected)
    {
        Assert.Equal(expected, StandaloneHeader.ParseNumberType(discriminant));
        Assert.Equal(discriminant, (byte)expected);
    }

    public static IEnumerable<object[]> NumberTypeBytes()
    {
        yield return new object[] { (byte)1, NumberType.UInt32 };
        yield return new object[] { (byte)2, NumberType.UInt64 };
        yield return new object[] { (byte)3, NumberType.Int32 };
        yield return new object[] { (byte)4, NumberType.Int64 };
        yield return new object[] { (byte)5, NumberType.Float32 };
        yield return new object[] { (byte)6, NumberType.Float64 };
        yield return new object[] { (byte)7, NumberType.UInt16 };
        yield return new object[] { (byte)8, NumberType.Int16 };
        yield return new object[] { (byte)9, NumberType.Float16 };
        yield return new object[] { (byte)10, NumberType.UInt8 };
        yield return new object[] { (byte)11, NumberType.Int8 };
    }
}
