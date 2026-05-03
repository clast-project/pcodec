// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Linq;
using Clast.Pcodec.Internal;
using Xunit;

namespace Clast.Pcodec.Tests;

/// <summary>
/// Tests targeting the statistical IntMult detector — particularly cases where
/// the previous majority-only detector failed (noisy bases, sparse signal).
/// </summary>
public sealed class IntMultDetectorTests
{
    private static ulong I32ToLatent(int v) => unchecked((ulong)(uint)(v ^ int.MinValue));
    private static ulong I64ToLatent(long v) => unchecked((ulong)(v ^ long.MinValue));

    [Fact]
    public void Detects_Clean_Multiples_Of_1000()
    {
        var values = Enumerable.Range(0, 1000).Select(i => I32ToLatent(i * 1000)).ToArray();
        ulong? detected = IntMultDetector.Detect(values);
        Assert.NotNull(detected);
        // Should be a positive multiple of 1000 (could be 1000 itself or a multiple).
        Assert.Equal(0UL, detected!.Value % 1000);
    }

    [Fact]
    public void Detects_Noisy_Multiples_Of_100()
    {
        // values = k * 100 + uniform[0, 5). Most triples have GCD=1, but the
        // ones where all three noise values coincide reveal the base. Old
        // majority-only detector missed this; statistical detector should
        // catch it via z-test. Needs realistic input size (Rust samples ~5%).
        var rng = new Random(Seed: 42);
        var values = new ulong[20_000];
        for (int i = 0; i < values.Length; i++)
        {
            int v = i * 100 + rng.Next(0, 5);
            values[i] = I32ToLatent(v);
        }
        ulong? detected = IntMultDetector.Detect(values);
        Assert.NotNull(detected);
        Assert.True(detected!.Value >= 5,
            $"Expected a meaningful base; got {detected}");
    }

    [Fact]
    public void Rejects_Random_Data()
    {
        var rng = new Random(Seed: 42);
        var values = new ulong[1000];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = (ulong)rng.Next();
        }
        ulong? detected = IntMultDetector.Detect(values);
        Assert.Null(detected);
    }

    [Fact]
    public void Rejects_Constant_Data()
    {
        // All same value → triple_gcd = 0 (all differences zero), filtered out.
        var values = Enumerable.Repeat(I32ToLatent(42), 1000).ToArray();
        ulong? detected = IntMultDetector.Detect(values);
        Assert.Null(detected);
    }

    [Fact]
    public void Detects_Multiples_Of_1M_With_Small_Noise()
    {
        // values = k * 1_000_000 + noise where noise ∈ [0, 5). Triple-GCD
        // requires all 3 noises to coincide; with 5-wide noise that's 1/25 per
        // triple, plenty of clean hits at sample-size 500 / 170 triples for
        // statistical significance against a base=1M null hypothesis.
        var rng = new Random(Seed: 7);
        var values = new ulong[20_000];
        for (int i = 0; i < values.Length; i++)
        {
            long v = (long)i * 1_000_000 + rng.Next(0, 5);
            values[i] = I64ToLatent(v);
        }
        ulong? detected = IntMultDetector.Detect(values);
        Assert.NotNull(detected);
        Assert.True(detected!.Value >= 1000,
            $"Expected a meaningful base for big-base data; got {detected}");
    }

    [Fact]
    public void Detects_Powers_Of_2_Pattern()
    {
        // All values are even → base 2 is detectable.
        var rng = new Random(Seed: 0);
        var values = new ulong[20_000];
        for (int i = 0; i < values.Length; i++)
        {
            int v = rng.Next(0, 100_000) * 2;
            values[i] = I32ToLatent(v);
        }
        ulong? detected = IntMultDetector.Detect(values);
        Assert.NotNull(detected);
        Assert.Equal(0UL, detected!.Value % 2);
    }
}
