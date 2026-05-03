// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Linq;
using Xunit;

namespace Clast.Pcodec.Tests.Fixtures;

/// <summary>
/// Tests against bytes produced by the upstream pcodec/pcodec Rust reference
/// implementation. Fixtures are emitted by D:\src\pcodec-fixture-gen and pasted
/// here as hex literals — they're tiny so embedding them keeps the test repo
/// self-contained.
/// </summary>
public sealed class RustFixturesTests
{
    private static byte[] HexToBytes(string hex)
    {
        var bytes = new byte[hex.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = TestPolyfills.ParseHexByte(hex, i * 2);
        }
        return bytes;
    }

    private const string EmptyI32 =
        "70636F21030000040100";

    private const string U32Repeated50 =
        "70636F210300850C04010131000000100050010000000000";

    private const string I32Ascending100 =
        "70636F2103000619040103630000001000000000003C008080604028180E888462C168381E90886442A9582E988C66C3E9783EA09068442A994EA8946AC56AB95EB0986C46ABD96EB89C6EC7EBF97EC0A070482C1A8FC8A472C96C3A9FD0A8744AAD5AAFD8AC76CBED7ABFE0B0780C00";

    private const string I32Mixed10 =
        "70636F2103008302040103090000001000E0FCFFFF43005F616465666B6F71C80000";

    private const string U32Ascending100 =
        "70636F21030006190401016300000010000000000038008080604028180E888462C168381E90886442A9582E988C66C3E9783EA09068442A994EA8946AC56AB95EB0986C46ABD96EB89C6EC7EBF97EC0A070482C1A8FC8A472C96C3A9FD0A8744AAD5AAFD8AC76CBED7ABFE0B0780C00";

    private const string I32_300_TwoBatches =
        "70636F210300084B0401032B010000280040C0E0FFFF33ECBDF8FFFF163232646484586BEDDE8CC10370381537AA31FE03E0000EA8000746A08218E0E00746680215B6208634C0E10E7E28042326A18950A0E215B6E8053196218D6C80E31CEEA8073F06A2908860E4232669094D762294A440E52A5E290B5BE6A297C020E63196E90C6956239BDC00E738CEA90E77C6A39EF8E0E73F066A10853624A214C1E8463E2A1293A6A4A530A1E94D76EA13A11625A94C81EA54AEAA15AF86A5AC6861EB5BE66A17BDF625B08441EC621E2B19CB66A6B3A021ED6956EB1AD9D626B7BC01EE708EAB1CE746A7BAD8E1EE77C66B1EF5B627BEF4C1EF7EFE2B200327A8C110A2F08536EC21119728C52C82F18C6EAC231F07A9C84862F293A66C252D7729CC6442F39ADE2C273BE7A9CF8022F4A116ED2849572AD39C02F5A84EAD2A57C7AAD6B8E2F5AF866D2C65372BDAD4C2F6B6BE2D2E73A7ABDDF0A2F7BDF6ED2F81172CE10C83F8C42EAE318F87ACE42863F9CB666E339DF72CE84443FAD29E2E35AB67ADEB6023FBD9D6EE36B9D72DEF7C03FCE00EAF38C747AEF298E3FCE7466F3AD5B72EF6B4C3FDEE7E2F3CE327AFF9D0A3FEF5B6EF3DF1972FFDEC83FFFC00";

    // Consecutive delta fixtures.
    private const string Hex_I32_Ascending_50_Delta1 =
        "70636F210300850C0401033100001001018000000040000000008000";
    private const string Hex_I32_Ascending_1000_To_1099_Delta1 =
        "70636F2103000619040103630000100101800000004000E803008000";
    private const string Hex_I32_Squares_50_Delta2 =
        "70636F210300850C040103310000100201000100004000000000800100000000";
    private const string Hex_I32_300_Delta1_TwoBatches =
        "70636F210300084B0401032B01001001018001000040000000008000";

    // Other integer types.
    private const string Hex_U8_10_Values =
        "70636F210300830204010A09000000100050380005C58392F18C502D00";
    private const string Hex_I8_Mixed_9 =
        "70636F210300430204010B08000000100000400040607F8081A0C0FF00";
    private const string Hex_U16_40_Centennials =
        "70636F210300050A040107270000001000000060004006C8C01290411F58C22B204338E8C344B0445178C55D40466A08C776D0478398C88F60499C28CAA8F04AB5B8CBC1804CCE48CDDA104EE7D8CEF300";
    private const string Hex_I16_Neg50_To_Pos50_Delta1 =
        "70636F210300061904010863000010010180004000CE7F00";
    private const string Hex_U64_30_Terras =
        "70636F21030084070401021D00000010000000000000000000680100000000000000A2941A1D008028A546070098F73E5D01004429353A00A0724E18090098F73E5D01801B84EE32008028A5460700B239EF050180CA39612400D88B91000500CC7B9FAE00A0C398A51700B841E82E03805FAD236D0000514A8D0E00C2DEC3EE01806CCE7B41001820E4A3080054CE092301A014E3322600D88B91000580A3D658A7008079EFD31500D28398D702800E63965E0058B436470C00DC20749701A0652DC03400";
    private const string Hex_I64_30_Terras_Delta1 =
        "70636F21030084070401041D0000100101000088526A74000040000010548A5BF2FF7F00";

    // Floats (Classic mode, NoOp delta).
    private const string Hex_F32_8_Simple =
        "70636F2103000302040105070000001000000000F8CD00000000000000010000030000080000120000280000580000C000";
    private const string Hex_F32_8_Mixed_Signs =
        "70636F2103000302040105070000003300D0FFFF4D8F96FFFFFFBF40000000BF1A2D092F0000200C0080BC0000000000000300803C00000000";
    private const string Hex_F32_50_Quarters =
        "70636F210300850C04010531000000260020000000003D1D0000F03703000000992200000000000000FA0000003F0000D00F0000000000040000100000300000800000200100800200800500000C00001A0000380000780000000100100200400400C00800001200002500004C00009C0000400100900200400500C00A00001600002D00005C0000BC0000800100080300200600600C0000190080320000660000CE0000A00100480300A00600600D00001B00803600006E0000DE0000C00100880300";
    private const string Hex_F64_8_Mixed =
        "70636F2103000302040106070000007300C0FFFFFF37E8577F0F00FFFFFFFFFFFF0F4080FCFFFFFFFFFFFFFF05B0DB7B9DFDCDB7DD0B00000000000000FC2F00182D4454FB2109C000000000807C810A080300E80F19028000";
    private const string Hex_F64_30_Sqrts =
        "70636F21030084070401061D00000024000000000000000000409F37EFFC997982DAFFD60000EEEE0000000000000000000000000000FC0F000000000000BA21B203B92BCA0C316066D857DAC6C5A8C9165A61E589ADEFF7ACA3776A283CD1010000000000C01962C0CCB0AF68F8B1459DBB2ACF66FC5AA8CF6737447620774535F110EF66BCB17C03E9AA4B4EB761025A09680BCF100366867D659D581880B8EECC100366867DA55924CA9BC99DF5362E464DB6D0C615AF94829FDDDA1AD5F25D223C09F9DE01CA91879527B6BEDFF31962C0CCB0AF9E422F896F4CDC67FB858F7B507C47EFD45078A237F14CF1514EF700";

    // IntMult mode.
    private const string Hex_I64_40_Thousands_IntMult =
        "70636F210300050A040104270000813E000000000000001000189F1A2FDD2406013040000065000000000000000040200C44611C48A22C4CE33C50244D54655D58A66D5CE77D60288E64699E00";
    private const string Hex_I32_40_Seven_Mults_IntMult =
        "70636F210300050A04010327000071000000001000F023499230200010000000200040200C44611C48A22C4CE33C50244D54655D58A66D5CE77D60288E64699E2449922449922449922400";
    private const string Hex_U32_30_Kilo_Mults_IntMult =
        "70636F21030084070401011D000001400000001000000000002820000000000020002088418A3928A9C59A7B30CA49ABBD38EBCD3B393939393939390100";

    // FloatMult mode.
    private const string Hex_F64_30_Tenths_FloatMult =
        "70636F21030084070401061D0000A2999999999999FB0B100000000000000000002C4000000000000000000010002088418A3928A9C59A7B30CA49ABBD38EBCD3B00";
    private const string Hex_F32_30_Sevenths_FloatMult =
        "70636F21030084070401051D0000529224E10B1000000000002C20000000000008002088418A3928A9C59A7B30CA49ABBD38EBCD3B00";

    // FloatQuant mode.
    private const string Hex_F32_40_Halves_Quant20 =
        "70636F210300050A040105270000430126002000100000149D7F0100A03002400A000000000800000400C003008000000800000C0000E7792E008C276D0100F8F107C420C59A7B30CA4969ADD6DE8B71CE5AEFCD39E7BDF75EC5397932260000";
    private const string Hex_F64_30_Quant30 =
        "70636F21030084070401061D0000E3011000000000FE17000000284000000000000000000000002088418A3928A9C59A7B30CA49ABBD38EBCD3B00";

    // Lookback delta.
    private const string Hex_U32_90_Lookback_3Periodic =
        "70636F210300861604010159000020069C00401000000000F007000000801300F003000000050119000020000080DB4D06000090C960B12E8A4D2449922449922449922449922449922449922449922400";
    private const string Hex_I32_105_Lookback_7Periodic =
        "70636F210300461A04010368000020069C00C01000000010E00F000000801B0008C4FFFFFF083C0000002030A00000002C00818046A3000000A8C968321177EE0FBCCEEF9D03005E810200";
    private const string Hex_I64_300_Lookback_5Periodic_TwoBatches =
        "70636F210300084B0401042B01002008A000402000000000E02F000000005000C01F000000000000000810401F0000000000000400999999990000000000000080676767676DDBA2E0BAEE0A00";

    // Conv1 delta.
    private const string Hex_I32_50_Quadratic_Conv1_Order2 =
        "70636F210300850C04010331000030FC0F3F000400000030000000C0010000804200000000001000000000800200008000";
    private const string Hex_U32_40_Cubic_Conv1_Order3 =
        "70636F210300050A040101270000305BFEFFFF050000005004000020FEFFFF9F050000604200000000003000000000000100000008000000010000000000";
    private const string Hex_I32_300_Conv1_TwoBatches =
        "70636F210300084B0401032B010030FECD163436CEA90030B0A2DC842AE9F87A420020000000300000000080CEFFFF7FFF63EF5A7BFEFF8CBD6AEDF9FF30F6AAB5E7FFC1D8ABD69EFF0F63AF5A7BFEFF8CBD6BEDF90300";

    // Dict mode.
    private const string Hex_U32_200_Dict_5Values =
        "70636F2103000732040101C7000054000000E80300000A0000006400000010270000A0860100600200190000004060080000000079B00BD46CABBABEBDFD7EB5D4EEAFBF6F69C9BE407272727272727272727272727272727272727272727272727272727272727272727272727272723200";
    private const string Hex_I64_150_Dict_5Values =
        "70636F210300872504010495000054000000807BE1FFFFFFFF7F000000000000008040420F000000008080841E0000000080C0BDF0FFFFFFFF7F60020019000000406008000000000831ABEF6F7FBF5D35DBEBEBD755E55F484B4B4B4B4B4B4B4B4B4B4B4B4B4B4B4B4B4B4B4B4B4B4B4B4B4B4B4B4B0300";

    // Half (f16). Note: my fixture-gen run after adding Dict was different from
    // the earlier run, so the Dict hexes are slightly reordered above (regenerated).
    private const string Hex_F16_8_Simple =
        "70636F210300030204010907000000100000C0650000400006800009A0000BC000";
    private const string Hex_F16_8_Mixed_Signs =
        "70636F2103000302040109070000001000F84D814018401E40564156418E419481AC000000";
    private const string Hex_F16_30_Quarters =
        "70636F21030084070401091D0000002400000040E700B80C00EEEE0000000D000002400005600007808008908009A0800AB0800BC0400CC8C00CD0400DD8C00DE0400EE8C00EF0400F00";

    [Fact]
    public void Empty_File_Decodes_To_Empty_Array()
    {
        byte[] bytes = HexToBytes(EmptyI32);
        int[] result = Pco.Decompress<int>(bytes);
        Assert.Empty(result);
    }

    [Fact]
    public void U32_Repeated_50_Decodes_To_Fifty_42s()
    {
        byte[] bytes = HexToBytes(U32Repeated50);
        uint[] result = Pco.Decompress<uint>(bytes);
        Assert.Equal(50, result.Length);
        for (int i = 0; i < 50; i++)
        {
            Assert.Equal(42u, result[i]);
        }
    }

    [Fact]
    public void I32_Ascending_100_Round_Trips()
    {
        byte[] bytes = HexToBytes(I32Ascending100);
        int[] result = Pco.Decompress<int>(bytes);
        Assert.Equal(100, result.Length);
        Assert.Equal(Enumerable.Range(0, 100).ToArray(), result);
    }

    [Fact]
    public void U32_Ascending_100_Round_Trips()
    {
        byte[] bytes = HexToBytes(U32Ascending100);
        uint[] result = Pco.Decompress<uint>(bytes);
        Assert.Equal(100, result.Length);
        Assert.Equal(Enumerable.Range(0, 100).Select(i => (uint)i).ToArray(), result);
    }

    [Fact]
    public void I32_Mixed_10_Round_Trips()
    {
        byte[] bytes = HexToBytes(I32Mixed10);
        int[] result = Pco.Decompress<int>(bytes);
        Assert.Equal(new int[] { -5, -3, 0, 1, 2, 7, 11, 13, 100, -100 }, result);
    }

    [Fact]
    public void I32_300_Spans_Two_Batches()
    {
        // Generated as (0..300).map(|x| x * 7 - 1000) -> 300 ascending values from -1000 to 1093.
        byte[] bytes = HexToBytes(I32_300_TwoBatches);
        int[] result = Pco.Decompress<int>(bytes);
        Assert.Equal(300, result.Length);
        var expected = Enumerable.Range(0, 300).Select(i => i * 7 - 1000).ToArray();
        Assert.Equal(expected, result);
    }

    // ---------- Consecutive delta tests ----------

    [Fact]
    public void I32_Ascending_50_Delta1()
    {
        int[] result = Pco.Decompress<int>(HexToBytes(Hex_I32_Ascending_50_Delta1));
        Assert.Equal(Enumerable.Range(0, 50).ToArray(), result);
    }

    [Fact]
    public void I32_Ascending_1000_To_1099_Delta1()
    {
        int[] result = Pco.Decompress<int>(HexToBytes(Hex_I32_Ascending_1000_To_1099_Delta1));
        Assert.Equal(Enumerable.Range(1000, 100).ToArray(), result);
    }

    [Fact]
    public void I32_Squares_50_Delta2()
    {
        int[] result = Pco.Decompress<int>(HexToBytes(Hex_I32_Squares_50_Delta2));
        Assert.Equal(Enumerable.Range(0, 50).Select(i => i * i).ToArray(), result);
    }

    [Fact]
    public void I32_300_Delta1_Spans_Two_Batches_With_Garbage_Tail()
    {
        // Last batch (n_remaining=44, order=1) has 43 real post-delta latents +
        // 1 garbage slot at the tail; this exercises the moment-evolution path
        // through the garbage.
        int[] result = Pco.Decompress<int>(HexToBytes(Hex_I32_300_Delta1_TwoBatches));
        Assert.Equal(Enumerable.Range(0, 300).Select(i => i * 3).ToArray(), result);
    }

    [Fact]
    public void U8_10_Values()
    {
        byte[] result = Pco.Decompress<byte>(HexToBytes(Hex_U8_10_Values));
        Assert.Equal(new byte[] { 10, 20, 30, 40, 50, 60, 70, 80, 90, 100 }, result);
    }

    [Fact]
    public void I8_Mixed_9()
    {
        sbyte[] result = Pco.Decompress<sbyte>(HexToBytes(Hex_I8_Mixed_9));
        Assert.Equal(new sbyte[] { -128, -64, -32, -1, 0, 1, 32, 64, 127 }, result);
    }

    [Fact]
    public void U16_40_Centennials()
    {
        ushort[] result = Pco.Decompress<ushort>(HexToBytes(Hex_U16_40_Centennials));
        Assert.Equal(Enumerable.Range(0, 40).Select(i => (ushort)(i * 100)).ToArray(), result);
    }

    [Fact]
    public void I16_Neg50_To_Pos50_Delta1()
    {
        short[] result = Pco.Decompress<short>(HexToBytes(Hex_I16_Neg50_To_Pos50_Delta1));
        Assert.Equal(Enumerable.Range(-50, 100).Select(i => (short)i).ToArray(), result);
    }

    [Fact]
    public void U64_30_Terras()
    {
        ulong[] result = Pco.Decompress<ulong>(HexToBytes(Hex_U64_30_Terras));
        Assert.Equal(Enumerable.Range(0, 30).Select(i => (ulong)i * 1_000_000_000_000UL).ToArray(), result);
    }

    [Fact]
    public void I64_30_Terras_Delta1()
    {
        long[] result = Pco.Decompress<long>(HexToBytes(Hex_I64_30_Terras_Delta1));
        Assert.Equal(Enumerable.Range(-15, 30).Select(i => (long)i * 1_000_000_000_000L).ToArray(), result);
    }

    // ---------- Float tests ----------

    [Fact]
    public void F32_8_Simple()
    {
        float[] result = Pco.Decompress<float>(HexToBytes(Hex_F32_8_Simple));
        Assert.Equal(new float[] { 0.5f, 1.0f, 1.5f, 2.0f, 2.5f, 3.0f, 3.5f, 4.0f }, result);
    }

    [Fact]
    public void F32_8_Mixed_Signs()
    {
        // Includes -0.0 and +0.0 distinct entries; pco's float ordering preserves the
        // distinction in the bit pattern.
        float[] result = Pco.Decompress<float>(HexToBytes(Hex_F32_8_Mixed_Signs));
        var expected = new float[] { -1.5f, -0.5f, -0.0f, 0.0f, 0.5f, 1.5f, 100.0f, -100.0f };
        Assert.Equal(expected.Length, result.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(TestPolyfills.SingleToInt32Bits(expected[i]), TestPolyfills.SingleToInt32Bits(result[i]));
        }
    }

    [Fact]
    public void F32_50_Quarters()
    {
        float[] result = Pco.Decompress<float>(HexToBytes(Hex_F32_50_Quarters));
        Assert.Equal(Enumerable.Range(0, 50).Select(i => i * 0.25f).ToArray(), result);
    }

    [Fact]
    public void F64_8_Mixed()
    {
        double[] result = Pco.Decompress<double>(HexToBytes(Hex_F64_8_Mixed));
        var expected = new double[] { -1e10, -1.0, -0.0, 0.0, 1.0, 1e10, 1e-10, 3.141592653589793 };
        Assert.Equal(expected.Length, result.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(expected[i]), BitConverter.DoubleToInt64Bits(result[i]));
        }
    }

    [Fact]
    public void F64_30_Sqrts()
    {
        double[] result = Pco.Decompress<double>(HexToBytes(Hex_F64_30_Sqrts));
        var expected = Enumerable.Range(0, 30).Select(i => Math.Sqrt(i)).ToArray();
        Assert.Equal(expected, result);
    }

    // ---------- IntMult mode tests ----------

    [Fact]
    public void I64_40_Thousands_IntMult()
    {
        long[] result = Pco.Decompress<long>(HexToBytes(Hex_I64_40_Thousands_IntMult));
        var expected = Enumerable.Range(0, 40).Select(i => (long)((i - 20) * 1000)).ToArray();
        Assert.Equal(expected, result);
    }

    [Fact]
    public void I32_40_Seven_Mults_IntMult()
    {
        int[] result = Pco.Decompress<int>(HexToBytes(Hex_I32_40_Seven_Mults_IntMult));
        var expected = Enumerable.Range(0, 40).Select(i => (i - 20) * 7 + (i % 3) - 1).ToArray();
        Assert.Equal(expected, result);
    }

    [Fact]
    public void U32_30_Kilo_Mults_IntMult()
    {
        uint[] result = Pco.Decompress<uint>(HexToBytes(Hex_U32_30_Kilo_Mults_IntMult));
        var expected = Enumerable.Range(0, 30).Select(i => (uint)i * 1024u + (uint)(i % 4)).ToArray();
        Assert.Equal(expected, result);
    }

    // ---------- FloatMult mode tests ----------

    [Fact]
    public void F64_30_Tenths_FloatMult()
    {
        double[] result = Pco.Decompress<double>(HexToBytes(Hex_F64_30_Tenths_FloatMult));
        var expected = Enumerable.Range(0, 30).Select(i => i * 0.1).ToArray();
        Assert.Equal(expected.Length, result.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(expected[i]), BitConverter.DoubleToInt64Bits(result[i]));
        }
    }

    [Fact]
    public void F32_30_Sevenths_FloatMult()
    {
        float[] result = Pco.Decompress<float>(HexToBytes(Hex_F32_30_Sevenths_FloatMult));
        var expected = Enumerable.Range(0, 30).Select(i => i * (1.0f / 7.0f)).ToArray();
        Assert.Equal(expected.Length, result.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(TestPolyfills.SingleToInt32Bits(expected[i]), TestPolyfills.SingleToInt32Bits(result[i]));
        }
    }

    // ---------- FloatQuant mode tests ----------

    [Fact]
    public void F32_40_Halves_Quant20()
    {
        float[] result = Pco.Decompress<float>(HexToBytes(Hex_F32_40_Halves_Quant20));
        var expected = Enumerable.Range(0, 40).Select(i => i * 0.5f).ToArray();
        Assert.Equal(expected, result);
    }

    [Fact]
    public void F64_30_Quant30()
    {
        // Built as f64::from_bits(1.0f64.to_bits() + (i << 30)) for i in 0..30.
        double[] result = Pco.Decompress<double>(HexToBytes(Hex_F64_30_Quant30));
        ulong baseBits = unchecked((ulong)BitConverter.DoubleToInt64Bits(1.0));
        var expected = Enumerable.Range(0, 30).Select(i => TestPolyfills.UInt64BitsToDouble(baseBits + ((ulong)i << 30))).ToArray();
        Assert.Equal(expected.Length, result.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(expected[i]), BitConverter.DoubleToInt64Bits(result[i]));
        }
    }

    // ---------- Lookback delta tests ----------

    [Fact]
    public void U32_90_Lookback_3Periodic()
    {
        uint[] result = Pco.Decompress<uint>(HexToBytes(Hex_U32_90_Lookback_3Periodic));
        var expected = new uint[90];
        for (uint cycle = 0; cycle < 30; cycle++)
        {
            expected[cycle * 3 + 0] = 100 + cycle;
            expected[cycle * 3 + 1] = 200 + cycle * 2;
            expected[cycle * 3 + 2] = 300 + cycle * 3;
        }
        Assert.Equal(expected, result);
    }

    [Fact]
    public void I32_105_Lookback_7Periodic()
    {
        int[] result = Pco.Decompress<int>(HexToBytes(Hex_I32_105_Lookback_7Periodic));
        var pattern = new int[] { 10, -20, 30, -40, 50, -60, 70 };
        var expected = Enumerable.Range(0, 105).Select(i => pattern[i % 7]).ToArray();
        Assert.Equal(expected, result);
    }

    [Fact]
    public void I64_300_Lookback_Two_Batches()
    {
        long[] result = Pco.Decompress<long>(HexToBytes(Hex_I64_300_Lookback_5Periodic_TwoBatches));
        var expected = Enumerable.Range(0, 300).Select(i => (long)((i % 5) * 1000 + i / 5)).ToArray();
        Assert.Equal(expected, result);
    }

    // ---------- Conv1 delta tests ----------

    [Fact]
    public void I32_50_Quadratic_Conv1_Order2()
    {
        int[] result = Pco.Decompress<int>(HexToBytes(Hex_I32_50_Quadratic_Conv1_Order2));
        var expected = Enumerable.Range(0, 50).Select(i => i * i + i).ToArray();
        Assert.Equal(expected, result);
    }

    [Fact]
    public void U32_40_Cubic_Conv1_Order3()
    {
        uint[] result = Pco.Decompress<uint>(HexToBytes(Hex_U32_40_Cubic_Conv1_Order3));
        var expected = Enumerable.Range(0, 40).Select(i => (uint)(i * i * i)).ToArray();
        Assert.Equal(expected, result);
    }

    [Fact]
    public void I32_300_Conv1_Two_Batches()
    {
        int[] result = Pco.Decompress<int>(HexToBytes(Hex_I32_300_Conv1_TwoBatches));
        var expected = Enumerable.Range(0, 300).Select(i => i * i / 100 - i * 50).ToArray();
        Assert.Equal(expected, result);
    }

    // ---------- Dict mode tests ----------

    [Fact]
    public void U32_200_Dict_5Values()
    {
        uint[] result = Pco.Decompress<uint>(HexToBytes(Hex_U32_200_Dict_5Values));
        var dict = new uint[] { 10, 100, 1000, 10000, 100000 };
        var expected = Enumerable.Range(0, 200).Select(i => dict[i % dict.Length]).ToArray();
        Assert.Equal(expected, result);
    }

    [Fact]
    public void I64_150_Dict_5Values()
    {
        long[] result = Pco.Decompress<long>(HexToBytes(Hex_I64_150_Dict_5Values));
        var dict = new long[] { -1_000_000, 0, 1_000_000, 2_000_000, -2_000_000 };
        var expected = Enumerable.Range(0, 150).Select(i => dict[(i * 7) % dict.Length]).ToArray();
        Assert.Equal(expected, result);
    }

    // ---------- Half (f16) tests ----------
    // Half exists only on .NET 5+; net472 doesn't have the type.

#if NET5_0_OR_GREATER
    [Fact]
    public void F16_8_Simple()
    {
        Half[] result = Pco.Decompress<Half>(HexToBytes(Hex_F16_8_Simple));
        var expected = new Half[]
        {
            (Half)0.5f, (Half)1.0f, (Half)1.5f, (Half)2.0f,
            (Half)2.5f, (Half)3.0f, (Half)3.5f, (Half)4.0f,
        };
        Assert.Equal(expected, result);
    }

    [Fact]
    public void F16_8_Mixed_Signs()
    {
        Half[] result = Pco.Decompress<Half>(HexToBytes(Hex_F16_8_Mixed_Signs));
        var expected = new Half[]
        {
            (Half)(-1.5f), (Half)(-0.5f), (Half)(-0.0f), (Half)0.0f,
            (Half)0.5f, (Half)1.5f, (Half)100.0f, (Half)(-100.0f),
        };
        Assert.Equal(expected.Length, result.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            // Compare bit patterns so +0 and -0 are distinguishable.
            Assert.Equal(TestPolyfills.HalfToInt16Bits(expected[i]), TestPolyfills.HalfToInt16Bits(result[i]));
        }
    }

    [Fact]
    public void F16_30_Quarters()
    {
        Half[] result = Pco.Decompress<Half>(HexToBytes(Hex_F16_30_Quarters));
        var expected = Enumerable.Range(0, 30).Select(i => (Half)(i * 0.25f)).ToArray();
        Assert.Equal(expected, result);
    }
#endif
}
