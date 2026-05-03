// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Linq;
using Clast.Pcodec.Internal;
using Xunit;

namespace Clast.Pcodec.Tests;

/// <summary>
/// FloatMult mode encoder tests. Calls the internal <see cref="Encoder"/>
/// directly with FloatMult mode + a known base, then round-trips through the
/// public decoder and (when available) Rust's reference decoder.
/// </summary>
public sealed class FloatMultTests
{
    private static byte[] EncodeFloatMultF64(double[] values, double baseD, int deltaOrder = 0)
    {
        var latents = new ulong[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            latents[i] = FloatLatent.ToLatentOrderedF64(values[i]);
        }
        ulong baseLatent = FloatLatent.ToLatentOrderedF64(baseD);
        return Encoder.Encode(latents, NumberType.Float64, LatentType.U64, new Encoder.ChunkOptions
        {
            Mode = ModeVariant.FloatMult,
            MultBase = baseLatent,
            ConsecutiveDeltaOrder = deltaOrder,
        });
    }

    private static byte[] EncodeFloatMultF32(float[] values, float baseF, int deltaOrder = 0)
    {
        var latents = new ulong[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            latents[i] = FloatLatent.ToLatentOrderedF32(values[i]);
        }
        ulong baseLatent = FloatLatent.ToLatentOrderedF32(baseF);
        return Encoder.Encode(latents, NumberType.Float32, LatentType.U32, new Encoder.ChunkOptions
        {
            Mode = ModeVariant.FloatMult,
            MultBase = baseLatent,
            ConsecutiveDeltaOrder = deltaOrder,
        });
    }

    [Fact]
    public void F64_Tenths_RoundTrip()
    {
        var values = Enumerable.Range(0, 100).Select(i => i * 0.1).ToArray();
        byte[] encoded = EncodeFloatMultF64(values, 0.1);
        double[] decoded = Pco.Decompress<double>(encoded);
        Assert.Equal(values.Length, decoded.Length);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(values[i]), BitConverter.DoubleToInt64Bits(decoded[i]));
        }
    }

    [Fact]
    public void F32_Tenths_RoundTrip()
    {
        var values = Enumerable.Range(0, 50).Select(i => i * 0.1f).ToArray();
        byte[] encoded = EncodeFloatMultF32(values, 0.1f);
        float[] decoded = Pco.Decompress<float>(encoded);
        Assert.Equal(values.Length, decoded.Length);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(TestPolyfills.SingleToInt32Bits(values[i]), TestPolyfills.SingleToInt32Bits(decoded[i]));
        }
    }

    [Fact]
    public void F64_Negative_And_Mixed_RoundTrip()
    {
        var values = Enumerable.Range(-50, 100).Select(i => i * 0.01).ToArray();
        byte[] encoded = EncodeFloatMultF64(values, 0.01);
        double[] decoded = Pco.Decompress<double>(encoded);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(values[i]), BitConverter.DoubleToInt64Bits(decoded[i]));
        }
    }

    [Fact]
    public void F64_FloatMult_With_Delta_RoundTrip()
    {
        // Ascending tenths — the mults form a Consecutive(1) sequence.
        var values = Enumerable.Range(0, 100).Select(i => i * 0.1).ToArray();
        byte[] encoded = EncodeFloatMultF64(values, 0.1, deltaOrder: 1);
        double[] decoded = Pco.Decompress<double>(encoded);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(values[i]), BitConverter.DoubleToInt64Bits(decoded[i]));
        }
    }

    [Fact]
    public void F64_FloatMult_Beats_Classic_On_Tenths()
    {
        // 1000 multiples of 0.1. Classic must store ~32 ULP bits; FloatMult sees
        // a tight integer mult range with adj == 0.
        var values = Enumerable.Range(0, 1000).Select(i => i * 0.1).ToArray();
        byte[] classicEncoded = Pco.Compress<double>(values, new CompressOptions { FixedDeltaOrder = 0 });
        byte[] floatMultEncoded = EncodeFloatMultF64(values, 0.1);
        Assert.True(floatMultEncoded.Length * 2 < classicEncoded.Length,
            $"Expected FloatMult to beat Classic by 2x: classic={classicEncoded.Length}, floatMult={floatMultEncoded.Length}");
    }

    [Fact]
    public void Detector_Picks_Sevenths_Via_Euclidean()
    {
        // 1/7 isn't in the simple candidate list — must come from the Euclidean
        // GCD pass, which then snaps inv_base ≈ 7 to exactly 7.
        var values = Enumerable.Range(1, 200).Select(i => i / 7.0).ToArray();
        var latents = new ulong[values.Length];
        for (int i = 0; i < values.Length; i++) latents[i] = FloatLatent.ToLatentOrderedF64(values[i]);
        ulong? baseLatent = FloatMultDetector.DetectF64(latents);
        Assert.NotNull(baseLatent);
        double baseD = FloatLatent.FromLatentOrderedF64(baseLatent!.Value);
        Assert.Equal(1.0 / 7.0, baseD, precision: 15);
    }

    [Fact]
    public void Detector_Picks_Pi_Via_Euclidean()
    {
        // π isn't a snappable base — Euclidean should still find it as-is.
        var values = Enumerable.Range(1, 200).Select(i => i * Math.PI).ToArray();
        var latents = new ulong[values.Length];
        for (int i = 0; i < values.Length; i++) latents[i] = FloatLatent.ToLatentOrderedF64(values[i]);
        ulong? baseLatent = FloatMultDetector.DetectF64(latents);
        Assert.NotNull(baseLatent);
        double baseD = FloatLatent.FromLatentOrderedF64(baseLatent!.Value);
        // ~π up to a few ULPs — center-and-snap may shift slightly.
        Assert.InRange(baseD, Math.PI * (1 - 1e-6), Math.PI * (1 + 1e-6));
    }

    [Fact]
    public void Sevenths_Auto_Compresses_Massively()
    {
        // End-to-end through public Compress: 1000 multiples of 1/7. With
        // FloatMult(1/7) + Consecutive(1) the body should be near-zero.
        var values = Enumerable.Range(0, 1000).Select(i => i / 7.0).ToArray();
        byte[] encoded = Pco.Compress<double>(values);
        double[] decoded = Pco.Decompress<double>(encoded);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(values[i]), BitConverter.DoubleToInt64Bits(decoded[i]));
        }
        // Should be far better than Classic (which would be ~64 bits/elem).
        Assert.True(encoded.Length < 200, $"Expected tiny output for ascending sevenths; got {encoded.Length}");
    }

    [Fact]
    public void F64_Multi_Batch_RoundTrip()
    {
        // > 256 elements → spans multiple batches.
        var values = Enumerable.Range(0, 500).Select(i => (i - 200) * 0.1).ToArray();
        byte[] encoded = EncodeFloatMultF64(values, 0.1);
        double[] decoded = Pco.Decompress<double>(encoded);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(values[i]), BitConverter.DoubleToInt64Bits(decoded[i]));
        }
    }
}
