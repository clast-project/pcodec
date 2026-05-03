// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Linq;
using Xunit;

namespace Clast.Pcodec.Tests;

/// <summary>
/// Self-round-trip tests: encode → decode produces the original numbers.
/// Cross-validation (our encode → Rust decode) lives in a separate fixture-gen
/// step driven by tools/pcodec-fixture-gen.
/// </summary>
public sealed class CompressTests
{
    private static void RoundTrip<T>(T[] values) where T : unmanaged, IEquatable<T>
    {
        byte[] encoded = Pco.Compress<T>(values);
        T[] decoded = Pco.Decompress<T>(encoded);
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Empty_Array_RoundTrips() => RoundTrip(Array.Empty<int>());

    [Fact]
    public void Single_Int_RoundTrips() => RoundTrip(new[] { 42 });

    [Fact]
    public void Constant_Array_RoundTrips() =>
        RoundTrip(Enumerable.Repeat(7, 100).ToArray());

    [Fact]
    public void I32_Mixed_Signs_RoundTrips() =>
        RoundTrip(new[] { -5, -3, 0, 1, 2, 7, 11, 13, 100, -100, int.MinValue, int.MaxValue });

    [Fact]
    public void U32_Ascending_RoundTrips() =>
        RoundTrip(Enumerable.Range(0, 100).Select(i => (uint)i).ToArray());

    [Fact]
    public void U64_Range_RoundTrips() =>
        RoundTrip(new ulong[] { 0, 1, 1_000_000_000_000, ulong.MaxValue, ulong.MaxValue / 2 });

    [Fact]
    public void I64_Mixed_RoundTrips() =>
        RoundTrip(new long[] { long.MinValue, -1_000_000, 0, 42, 1_000_000, long.MaxValue });

    [Fact]
    public void Byte_All_Values_RoundTrips() =>
        RoundTrip(Enumerable.Range(0, 256).Select(i => (byte)i).ToArray());

    [Fact]
    public void SByte_All_Values_RoundTrips() =>
        RoundTrip(Enumerable.Range(-128, 256).Select(i => (sbyte)i).ToArray());

    [Fact]
    public void UInt16_Sample_RoundTrips() =>
        RoundTrip(Enumerable.Range(0, 1000).Select(i => (ushort)(i * 65)).ToArray());

    [Fact]
    public void Int16_Sample_RoundTrips() =>
        RoundTrip(Enumerable.Range(-500, 1001).Select(i => (short)i).ToArray());

    [Fact]
    public void Float_Mixed_RoundTrips()
    {
        var values = new[] { -1.5f, -0.0f, 0.0f, 0.5f, 1.0f, 1e10f, -1e-10f, float.MaxValue, float.MinValue };
        byte[] encoded = Pco.Compress<float>(values);
        float[] decoded = Pco.Decompress<float>(encoded);
        Assert.Equal(values.Length, decoded.Length);
        for (int i = 0; i < values.Length; i++)
        {
            // Compare bit patterns so +0/-0 are distinguishable.
            Assert.Equal(TestPolyfills.SingleToInt32Bits(values[i]), TestPolyfills.SingleToInt32Bits(decoded[i]));
        }
    }

    [Fact]
    public void Double_Mixed_RoundTrips()
    {
        var values = new[] { -1e10, -1.0, -0.0, 0.0, 1.0, 1e10, 1e-10, 3.141592653589793, double.MaxValue, double.MinValue };
        byte[] encoded = Pco.Compress<double>(values);
        double[] decoded = Pco.Decompress<double>(encoded);
        Assert.Equal(values.Length, decoded.Length);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(values[i]), BitConverter.DoubleToInt64Bits(decoded[i]));
        }
    }

#if NET5_0_OR_GREATER
    [Fact]
    public void Half_Mixed_RoundTrips()
    {
        var values = new[] { (Half)(-1.5f), (Half)(-0.0f), (Half)0.0f, (Half)0.5f, (Half)1.0f };
        byte[] encoded = Pco.Compress<Half>(values);
        Half[] decoded = Pco.Decompress<Half>(encoded);
        Assert.Equal(values.Length, decoded.Length);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(TestPolyfills.HalfToInt16Bits(values[i]), TestPolyfills.HalfToInt16Bits(decoded[i]));
        }
    }
#endif

    [Fact]
    public void Larger_I32_Spanning_Two_Batches_RoundTrips()
    {
        // 300 elements > 256 → two batches.
        var values = Enumerable.Range(-150, 300).Select(i => i * 13).ToArray();
        RoundTrip(values);
    }

    [Fact]
    public void Larger_F64_RoundTrips()
    {
        var values = Enumerable.Range(0, 500).Select(i => i * 0.001 - 100.0).ToArray();
        byte[] encoded = Pco.Compress<double>(values);
        double[] decoded = Pco.Decompress<double>(encoded);
        Assert.Equal(values.Length, decoded.Length);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(values[i]), BitConverter.DoubleToInt64Bits(decoded[i]));
        }
    }

    // ---------- Consecutive delta encoding ----------

    private static void RoundTripWithDelta<T>(T[] values, int order) where T : unmanaged, IEquatable<T>
    {
        byte[] encoded = Pco.Compress<T>(values, new CompressOptions { FixedDeltaOrder = order });
        T[] decoded = Pco.Decompress<T>(encoded);
        Assert.Equal(values, decoded);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    public void I32_Ascending_With_Delta_RoundTrips(int order) =>
        RoundTripWithDelta(Enumerable.Range(0, 100).ToArray(), order);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void I32_Quadratic_With_Delta_RoundTrips(int order) =>
        RoundTripWithDelta(Enumerable.Range(0, 50).Select(i => i * i + 7 * i - 3).ToArray(), order);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void U64_Large_With_Delta_RoundTrips(int order) =>
        RoundTripWithDelta(Enumerable.Range(0, 80).Select(i => (ulong)i * 1_000_000_000_000UL).ToArray(), order);

    [Fact]
    public void I64_Negatives_With_Delta_RoundTrips()
    {
        var values = Enumerable.Range(-50, 100).Select(i => (long)i * 1_000_000).ToArray();
        RoundTripWithDelta(values, 1);
    }

    [Fact]
    public void Delta_With_N_Less_Than_Order_RoundTrips()
    {
        // Order 5 with only 3 elements — degenerate but should still work.
        RoundTripWithDelta(new[] { 100, 200, 300 }, 5);
    }

    [Fact]
    public void Delta_Compresses_Ascending_I32_Significantly_Smaller()
    {
        var values = Enumerable.Range(0, 1000).ToArray();
        byte[] noDelta = Pco.Compress<int>(values, new CompressOptions { FixedDeltaOrder = 0 });
        byte[] withDelta = Pco.Compress<int>(values, new CompressOptions { FixedDeltaOrder = 1 });
        // Without delta: each int needs ~10 bits of offset (since range 0..999) →
        // ~10 bits × 1000 = 1250 bytes. With delta(1): all deltas are 1, range
        // is 0 → ~0 bits per element → tiny compressed size.
        Assert.True(withDelta.Length < noDelta.Length / 4,
            $"Expected delta to compress significantly: {withDelta.Length} vs {noDelta.Length}");
    }

    [Fact]
    public void Delta_Multi_Batch_RoundTrips()
    {
        // 300 elements > 256 → spans two batches with delta order=1 → garbage tail
        // on the last batch.
        var values = Enumerable.Range(-150, 300).Select(i => i * 13 + 7).ToArray();
        RoundTripWithDelta(values, 1);
    }

    [Fact]
    public void Float_With_Delta_RoundTrips()
    {
        // Floats with delta is wonky (latent space ordering), but the format
        // permits it — primarily useful for reordered float bit patterns.
        var values = Enumerable.Range(0, 50).Select(i => (float)(i * 0.5)).ToArray();
        byte[] encoded = Pco.Compress<float>(values, new CompressOptions { FixedDeltaOrder = 1 });
        float[] decoded = Pco.Decompress<float>(encoded);
        Assert.Equal(values.Length, decoded.Length);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(TestPolyfills.SingleToInt32Bits(values[i]), TestPolyfills.SingleToInt32Bits(decoded[i]));
        }
    }

    // ---------- Multi-bin tANS compression effect ----------

    [Fact]
    public void MultiBin_Compresses_Skewed_Data_Better_Than_Theoretical_SingleBin()
    {
        // Skewed: most values cluster in [0, 16), a few outliers up to 1M.
        var rng = new Random(Seed:42);
        var values = new int[1000];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = rng.Next(0, 100) < 90 ? rng.Next(0, 16) : rng.Next(0, 1_000_000);
        }
        byte[] encoded = Pco.Compress<int>(values);
        int[] decoded = Pco.Decompress<int>(encoded);
        Assert.Equal(values, decoded);

        // Theoretical single-bin cost: each element needs ~20 bits offset (since
        // outliers go to ~1e6). 1000 * 20 / 8 = 2500 bytes. Multi-bin should
        // do significantly better by isolating the outliers in a separate bin.
        int singleBinTheoretical = 1000 * 20 / 8;
        Assert.True(encoded.Length < singleBinTheoretical,
            $"Expected multi-bin to beat single-bin theoretical: {encoded.Length} vs {singleBinTheoretical}");
    }

    [Fact]
    public void MultiBin_Bimodal_Compresses_Significantly_Below_Raw()
    {
        // Two tight clusters: 800 elements near 100, 200 elements near 1_000_000.
        var rng = new Random(Seed:1);
        var values = new long[1000];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = i < 800 ? 100 + rng.Next(0, 8) : 1_000_000 + rng.Next(0, 8);
        }
        byte[] encoded = Pco.Compress<long>(values);
        long[] decoded = Pco.Decompress<long>(encoded);
        Assert.Equal(values, decoded);

        // Raw would be 8000 bytes. Multi-bin should be much smaller.
        Assert.True(encoded.Length < 2000,
            $"Bimodal data should compress below 2KB; got {encoded.Length} bytes");
    }
}
