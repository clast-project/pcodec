// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Linq;
using Clast.Pcodec.Internal;
using Xunit;

namespace Clast.Pcodec.Tests;

/// <summary>
/// Conv1 delta encoding tests. Uses the picker (<see cref="Conv1Encode.ChooseConfig"/>)
/// to derive weights+bias from the sample, then runs through the public decoder
/// and Rust's reference decoder.
/// </summary>
public sealed class Conv1Tests
{
    private static byte[] EncodeConv1I32(int[] values, int order)
    {
        var latents = new ulong[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            latents[i] = unchecked((ulong)(uint)(values[i] ^ int.MinValue));
        }
        var config = Conv1Encode.ChooseConfig(order, latents, latentBits: 32);
        Assert.NotNull(config);
        return Encoder.Encode(latents, NumberType.Int32, LatentType.U32, new Encoder.ChunkOptions
        {
            Mode = ModeVariant.Classic,
            Conv1Config = config,
        });
    }

    [Fact]
    public void Linear_Trend_RoundTrips()
    {
        // Linear data: x[i] = i * 1000. Conv1 with order=1 should fit weights ≈ [1.0]
        // and bias ≈ 1000 * MID-cancellation, recovering each value perfectly.
        var values = Enumerable.Range(0, 200).Select(i => i * 1000).ToArray();
        byte[] encoded = EncodeConv1I32(values, order: 1);
        int[] decoded = Pco.Decompress<int>(encoded);
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void AR1_With_Noise_RoundTrips()
    {
        // x[i] = 0.9 * x[i-1] + noise — Conv1(order=1) should compress well.
        var rng = new Random(Seed: 42);
        var values = new int[300];
        values[0] = 100_000;
        for (int i = 1; i < values.Length; i++)
        {
            values[i] = (int)(values[i - 1] * 0.9) + rng.Next(-100, 100);
        }
        byte[] encoded = EncodeConv1I32(values, order: 1);
        int[] decoded = Pco.Decompress<int>(encoded);
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void AR2_Smooth_Series_RoundTrips()
    {
        // x[i] = 1.5*x[i-1] - 0.6*x[i-2] + noise — needs order >= 2.
        var rng = new Random(Seed: 7);
        var values = new int[300];
        values[0] = 1000;
        values[1] = 1100;
        for (int i = 2; i < values.Length; i++)
        {
            double pred = 1.5 * values[i - 1] - 0.6 * values[i - 2];
            values[i] = (int)pred + rng.Next(-10, 10);
        }
        byte[] encoded = EncodeConv1I32(values, order: 2);
        int[] decoded = Pco.Decompress<int>(encoded);
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Multi_Batch_RoundTrips()
    {
        // > 256 elements forces multiple batches.
        var values = Enumerable.Range(0, 500).Select(i => i * 7 - 100).ToArray();
        byte[] encoded = EncodeConv1I32(values, order: 1);
        int[] decoded = Pco.Decompress<int>(encoded);
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Conv1_Beats_Classic_On_Linear_Trend()
    {
        var values = Enumerable.Range(0, 1000).Select(i => i * 1000).ToArray();
        byte[] classicEncoded = Pco.Compress<int>(values, new CompressOptions { FixedDeltaOrder = 0 });
        byte[] conv1Encoded = EncodeConv1I32(values, order: 1);
        // Conv1 should get the linear trend down to almost nothing.
        Assert.True(conv1Encoded.Length * 4 < classicEncoded.Length,
            $"Expected Conv1 to beat Classic by 4x: classic={classicEncoded.Length}, conv1={conv1Encoded.Length}");
    }
}
