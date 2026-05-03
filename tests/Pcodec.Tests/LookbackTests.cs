// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Linq;
using Clast.Pcodec.Internal;
using Xunit;

namespace Clast.Pcodec.Tests;

/// <summary>
/// Lookback delta encoding tests. Calls the internal <see cref="Encoder"/>
/// directly with explicit window/state config since the auto-picker doesn't
/// yet propose Lookback.
/// </summary>
public sealed class LookbackTests
{
    private static byte[] EncodeLookbackI32(int[] values, int windowNLog = 4, int stateNLog = 1)
    {
        var latents = new ulong[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            latents[i] = unchecked((ulong)(uint)(values[i] ^ int.MinValue));
        }
        return Encoder.Encode(latents, NumberType.Int32, LatentType.U32, new Encoder.ChunkOptions
        {
            Mode = ModeVariant.Classic,
            LookbackWindowNLog = windowNLog,
            LookbackStateNLog = stateNLog,
        });
    }

    [Fact]
    public void Periodic_Pattern_RoundTrips()
    {
        // Pattern with period 4 — Lookback should pick lookback=4 for most elements.
        var values = Enumerable.Range(0, 100).Select(i => i % 4 * 1000).ToArray();
        byte[] encoded = EncodeLookbackI32(values, windowNLog: 4, stateNLog: 2);
        int[] decoded = Pco.Decompress<int>(encoded);
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Constant_Followed_By_Spike_RoundTrips()
    {
        // From Rust's test_lookback_encode_decode.
        var values = Enumerable.Repeat(100, 100).ToArray();
        values[1] = 200;
        values[2] = 201;
        values[3] = 202;
        values[5] = 203;
        values[15] = 204;
        values[50] = 205;
        byte[] encoded = EncodeLookbackI32(values, windowNLog: 4, stateNLog: 1);
        int[] decoded = Pco.Decompress<int>(encoded);
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Random_RoundTrips()
    {
        var rng = new Random(Seed: 42);
        var values = Enumerable.Range(0, 500).Select(_ => rng.Next(0, 1000)).ToArray();
        byte[] encoded = EncodeLookbackI32(values, windowNLog: 8, stateNLog: 4);
        int[] decoded = Pco.Decompress<int>(encoded);
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Multi_Batch_RoundTrips()
    {
        // > 256 elements forces multiple batches.
        var values = Enumerable.Range(0, 500).Select(i => (i / 5) * 100 + (i % 5)).ToArray();
        byte[] encoded = EncodeLookbackI32(values, windowNLog: 5, stateNLog: 2);
        int[] decoded = Pco.Decompress<int>(encoded);
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Lookback_Beats_Classic_On_Periodic_Data()
    {
        // 1000 elements with period-7 repeating values. Lookback(7) should be
        // tiny; Classic must encode each element fully.
        var values = Enumerable.Range(0, 1000).Select(i => (i % 7) * 1_000_000).ToArray();
        byte[] classicEncoded = Pco.Compress<int>(values, new CompressOptions { FixedDeltaOrder = 0 });
        byte[] lookbackEncoded = EncodeLookbackI32(values, windowNLog: 4, stateNLog: 3);
        Assert.True(lookbackEncoded.Length * 4 < classicEncoded.Length,
            $"Expected Lookback to beat Classic by 4x: classic={classicEncoded.Length}, lookback={lookbackEncoded.Length}");
    }
}
