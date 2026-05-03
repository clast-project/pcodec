// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Linq;
using Clast.Pcodec.Internal;
using Xunit;

namespace Clast.Pcodec.Tests;

/// <summary>
/// FloatQuant mode encoder tests. Calls the internal <see cref="Encoder"/>
/// directly with FloatQuant mode + a known k.
/// </summary>
public sealed class FloatQuantTests
{
    private static byte[] EncodeFloatQuantF64(double[] values, int k)
    {
        var latents = new ulong[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            latents[i] = FloatLatent.ToLatentOrderedF64(values[i]);
        }
        return Encoder.Encode(latents, NumberType.Float64, LatentType.U64, new Encoder.ChunkOptions
        {
            Mode = ModeVariant.FloatQuant,
            FloatQuantK = k,
        });
    }

    private static byte[] EncodeFloatQuantF32(float[] values, int k)
    {
        var latents = new ulong[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            latents[i] = FloatLatent.ToLatentOrderedF32(values[i]);
        }
        return Encoder.Encode(latents, NumberType.Float32, LatentType.U32, new Encoder.ChunkOptions
        {
            Mode = ModeVariant.FloatQuant,
            FloatQuantK = k,
        });
    }

    [Fact]
    public void F64_From_F32_Upcast_RoundTrip()
    {
        // F32 values upcast to F64 — low 29 mantissa bits should be zero.
        var f32Values = Enumerable.Range(0, 100).Select(i => i * 0.125f).ToArray();
        var f64Values = f32Values.Select(v => (double)v).ToArray();
        // k = 53 - 23 = 29 (precision diff between f32 and f64 mantissas).
        byte[] encoded = EncodeFloatQuantF64(f64Values, k: 29);
        double[] decoded = Pco.Decompress<double>(encoded);
        Assert.Equal(f64Values.Length, decoded.Length);
        for (int i = 0; i < f64Values.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(f64Values[i]), BitConverter.DoubleToInt64Bits(decoded[i]));
        }
    }

    [Fact]
    public void F64_With_Mixed_Signs_RoundTrip()
    {
        // Includes negatives — exercises the sign-flip path on secondary.
        var f32Values = Enumerable.Range(-50, 100).Select(i => i * 0.5f).ToArray();
        var f64Values = f32Values.Select(v => (double)v).ToArray();
        byte[] encoded = EncodeFloatQuantF64(f64Values, k: 29);
        double[] decoded = Pco.Decompress<double>(encoded);
        for (int i = 0; i < f64Values.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(f64Values[i]), BitConverter.DoubleToInt64Bits(decoded[i]));
        }
    }

    [Fact]
    public void F32_With_K10_RoundTrip()
    {
        // Synthetic: all values have lowest 10 mantissa bits zero.
        var values = new float[100];
        var rng = new Random(Seed: 7);
        for (int i = 0; i < values.Length; i++)
        {
            uint bits = (uint)rng.Next() & 0xFFFF_FC00u; // clear low 10 bits
            values[i] = TestPolyfills.Int32BitsToSingle((int)bits);
            // Skip NaN/Inf for clean test.
            if (float.IsNaN(values[i]) || float.IsInfinity(values[i])) values[i] = 0f;
        }
        byte[] encoded = EncodeFloatQuantF32(values, k: 10);
        float[] decoded = Pco.Decompress<float>(encoded);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(TestPolyfills.SingleToInt32Bits(values[i]), TestPolyfills.SingleToInt32Bits(decoded[i]));
        }
    }

    [Fact]
    public void FloatQuant_Beats_Classic_On_Upcast_Floats()
    {
        var f32Values = Enumerable.Range(0, 1000).Select(i => i * 1.25f).ToArray();
        var f64Values = f32Values.Select(v => (double)v).ToArray();
        byte[] classicEncoded = Pco.Compress<double>(f64Values, new CompressOptions { FixedDeltaOrder = 0 });
        byte[] quantEncoded = EncodeFloatQuantF64(f64Values, k: 29);
        // Classic encodes ~64 bits/elem; FloatQuant moves 29 bits to a near-zero
        // secondary so we should beat Classic substantially.
        Assert.True(quantEncoded.Length * 2 < classicEncoded.Length,
            $"Expected FloatQuant to beat Classic by 2x: classic={classicEncoded.Length}, quant={quantEncoded.Length}");
    }

    [Fact]
    public void Multi_Batch_RoundTrip()
    {
        var f32Values = Enumerable.Range(-200, 500).Select(i => i * 0.25f).ToArray();
        var f64Values = f32Values.Select(v => (double)v).ToArray();
        byte[] encoded = EncodeFloatQuantF64(f64Values, k: 29);
        double[] decoded = Pco.Decompress<double>(encoded);
        for (int i = 0; i < f64Values.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(f64Values[i]), BitConverter.DoubleToInt64Bits(decoded[i]));
        }
    }

    [Fact]
    public void Detector_Picks_K17_For_F32_Integers_0_To_99()
    {
        // Mirrors Rust's reference test: (0..100) cast to f32 has min trailing
        // mantissa zeros = 17 (e.g., 99 = 1.100011 × 2^6, mantissa = 100011 + 17
        // zeros). Detector should pick k=17 with bits_saved = 17.
        var values = Enumerable.Range(0, 100).Select(i => (float)i).ToArray();
        var latents = new ulong[values.Length];
        for (int i = 0; i < values.Length; i++) latents[i] = FloatLatent.ToLatentOrderedF32(values[i]);
        int? k = FloatQuantDetector.DetectF32(latents);
        Assert.Equal(17, k);
    }

    [Fact]
    public void Detector_Picks_Reasonable_K_For_Upcast_F32_To_F64()
    {
        // i * 1.25 + 0.5 as f32 cast to f64. Every value has ≥ 29 trailing zeros
        // due to the f32→f64 mantissa pad, so detector should pick something
        // meaningful in [29, 52].
        var f32Values = Enumerable.Range(0, 1000).Select(i => i * 1.25f + 0.5f).ToArray();
        var f64Values = f32Values.Select(v => (double)v).ToArray();
        var latents = new ulong[f64Values.Length];
        for (int i = 0; i < f64Values.Length; i++) latents[i] = FloatLatent.ToLatentOrderedF64(f64Values[i]);
        int? k = FloatQuantDetector.DetectF64(latents);
        Assert.NotNull(k);
        Assert.InRange(k!.Value, 29, 52);
    }

    [Fact]
    public void Detector_Returns_Null_For_Random_F64()
    {
        var rng = new Random(Seed: 42);
        var values = new double[1000];
        for (int i = 0; i < values.Length; i++) values[i] = rng.NextDouble();
        var latents = new ulong[values.Length];
        for (int i = 0; i < values.Length; i++) latents[i] = FloatLatent.ToLatentOrderedF64(values[i]);
        int? k = FloatQuantDetector.DetectF64(latents);
        Assert.Null(k);
    }
}
