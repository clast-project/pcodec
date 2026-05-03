// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Linq;
using Clast.Pcodec.Internal;
using Xunit;

namespace Clast.Pcodec.Tests;

/// <summary>
/// Confirms <see cref="Pco.Compress{T}"/>'s auto-picker actually selects
/// Lookback for periodic data and Conv1 for autoregressive data, in addition
/// to Consecutive for monotonic data.
/// </summary>
public sealed class AutoPickerLookbackConv1Tests
{
    /// <summary>
    /// Compress with auto, then with Consecutive-only-Classic-Mode equivalents,
    /// and confirm auto beats both Consecutive and uncompressed-classic by a
    /// reasonable margin — implying the picker found Lookback or Conv1.
    /// </summary>
    [Fact]
    public void Periodic_I32_Auto_Beats_Best_Consecutive()
    {
        // Period-7 repeating pattern, 1000 elements. Consecutive deltas don't
        // help (any order leaves big residuals); Lookback(period=7) is near-zero.
        var values = Enumerable.Range(0, 1000).Select(i => (i % 7) * 1_000_000).ToArray();
        byte[] auto = Pco.Compress<int>(values);
        // Compare against the best of Consecutive(0..7) — these are the
        // alternatives the picker would have without Lookback/Conv1.
        int bestConsecutive = int.MaxValue;
        for (int order = 0; order <= 7; order++)
        {
            int len = Pco.Compress<int>(values, new CompressOptions { FixedDeltaOrder = order }).Length;
            if (len < bestConsecutive) bestConsecutive = len;
        }
        // Any beat over the best Consecutive option means Lookback (or Conv1)
        // was selected. For period-7 the margin is ~30%+.
        Assert.True(auto.Length < bestConsecutive,
            $"Expected auto to beat best Consecutive: auto={auto.Length}, bestConsecutive={bestConsecutive}");
        // Round-trip check.
        Assert.Equal(values, Pco.Decompress<int>(auto));
    }

    [Fact]
    public void AR2_I32_Auto_Beats_Consecutive()
    {
        // x[i] = 1.5*x[i-1] - 0.6*x[i-2] + tiny noise. Consecutive(1..2) help
        // somewhat but Conv1(order=2) tracks the recurrence, hitting near-zero
        // residuals.
        var rng = new Random(Seed: 7);
        var values = new int[1000];
        values[0] = 1000;
        values[1] = 1100;
        for (int i = 2; i < values.Length; i++)
        {
            double pred = 1.5 * values[i - 1] - 0.6 * values[i - 2];
            values[i] = (int)pred + rng.Next(-10, 10);
        }
        byte[] auto = Pco.Compress<int>(values);
        int bestConsecutive = int.MaxValue;
        for (int order = 0; order <= 7; order++)
        {
            int len = Pco.Compress<int>(values, new CompressOptions { FixedDeltaOrder = order }).Length;
            if (len < bestConsecutive) bestConsecutive = len;
        }
        // Consecutive(2) approximates AR(2) reasonably well; Conv1 should still
        // beat it by a small margin on this data.
        Assert.True(auto.Length < bestConsecutive,
            $"Expected auto (Conv1) to beat best Consecutive: auto={auto.Length}, bestConsecutive={bestConsecutive}");
        Assert.Equal(values, Pco.Decompress<int>(auto));
    }

    [Fact]
    public void Monotonic_Picker_Still_Picks_Consecutive()
    {
        // Sanity: ascending data should still pick Consecutive(1), not regress
        // because Lookback/Conv1 are now in the candidate set.
        var values = Enumerable.Range(0, 100_000).ToArray();
        byte[] bytes = Pco.Compress<int>(values);
        // Was 29 bytes pre-Lookback/Conv1; allow tiny growth for the search itself.
        Assert.True(bytes.Length < 100,
            $"Expected ascending integers to compress to ~29 bytes; got {bytes.Length}");
        Assert.Equal(values, Pco.Decompress<int>(bytes));
    }
}
