// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;

namespace Clast.Pcodec.Internal;

/// <summary>
/// Encoder-side bin selection. Builds a count-balanced histogram with constant-run
/// isolation, then runs an O(n²) DP to merge adjacent histogram bins into the
/// optimal partitioning that minimizes total encoded cost
/// (ans_cost + offset_cost + per-bin metadata).
/// </summary>
/// <remarks>
/// Mirrors Rust's <c>histograms::histogram</c> + <c>bin_optimization::optimize_bins</c>.
/// </remarks>
internal static class BinSelection
{
    /// <summary>Maximum log2 of unoptimized histogram bin count. Rust caps the same value at 8 for default compression level.</summary>
    private const int MaxUnoptimizedBinsLog = 8;

    /// <summary>Headroom over <c>n_bins_log</c> to allow well-quantized ANS weights.</summary>
    private const int AnsSizeLogHeadroom = 2;

    /// <summary>
    /// One unoptimized histogram bin: tight range covering a contiguous run of
    /// equal-count or constant elements in sorted order.
    /// </summary>
    private struct HistogramBin
    {
        public int Count;
        public ulong Lower;
        public ulong Upper;
    }

    /// <summary>
    /// Select bins for the given latents. Returns:
    ///   - <c>bins</c>: each with raw count <c>Weight</c>, <c>Lower</c>, and <c>OffsetBits</c>;
    ///                  the caller must quantize weights to a power-of-2 sum.
    ///   - <c>binIndices[i]</c>: the bin that <c>latents[i]</c> belongs to, in original order.
    ///   - <c>estimatedAnsSizeLog</c>: target ANS table size log used by the DP cost model;
    ///                                 the caller passes this to <see cref="QuantizeWeights"/>.
    /// </summary>
    public static (Bin[] bins, int[] binIndices, int estimatedAnsSizeLog) Select(ReadOnlySpan<ulong> latents, int latentBits)
    {
        int n = latents.Length;
        if (n == 0)
        {
            return (new[] { new Bin { Weight = 1, Lower = 0, OffsetBits = 0 } }, Array.Empty<int>(), 0);
        }

        // Sort latents (without disturbing the input span — copy).
        var sorted = new ulong[n];
        latents.CopyTo(sorted);
        Array.Sort(sorted);

        int nLogCeil = n <= 1 ? 0 : BitMath.FloorLog2((uint)(n - 1)) + 1;
        int nBinsLog = Math.Min(MaxUnoptimizedBinsLog, nLogCeil);
        int estimatedAnsSizeLog = Math.Min(Math.Min(nBinsLog + AnsSizeLogHeadroom, Constants.MaxAnsBits), nLogCeil);

        HistogramBin[] histogram = BuildHistogram(sorted, nBinsLog);

        // DP partitioning over histogram bins. Cost units = bits.
        // bin_meta_cost = sizeLog (weight field) + latentBits (lower) + offset_bits_field_width.
        int offsetBitsFieldWidth = LatentTypes.OffsetBitsFieldWidth(BitWidthToLatentType(latentBits));
        float binMetaCost = estimatedAnsSizeLog + latentBits + offsetBitsFieldWidth;
        Bin[] bins = OptimizeBins(histogram, binMetaCost);

        // Map each original-position latent to its bin via binary search on Lower.
        var binIndices = new int[n];
        for (int i = 0; i < n; i++)
        {
            binIndices[i] = FindBin(latents[i], bins);
        }
        return (bins, binIndices, estimatedAnsSizeLog);
    }

    /// <summary>
    /// Build a count-balanced histogram from sorted latents. Up to <c>2^nBinsLog</c>
    /// output bins; constant runs that straddle a quantile boundary are split into
    /// their own (lower == upper, offset_bits=0) bin so the DP can isolate them.
    /// </summary>
    private static HistogramBin[] BuildHistogram(ulong[] sorted, int nBinsLog)
    {
        int n = sorted.Length;
        int nBins = 1 << nBinsLog;
        var bins = new System.Collections.Generic.List<HistogramBin>(Math.Min(n, nBins));

        int i = 0;
        while (i < n)
        {
            int binIdx = (int)(((long)i << nBinsLog) / n);
            long targetEndCount = ((long)(binIdx + 1) * n + nBins - 1) >> nBinsLog;
            int targetEnd = (int)Math.Min(targetEndCount, (long)n);
            if (targetEnd <= i) targetEnd = i + 1;

            // Identify a constant run that contains sorted[targetEnd - 1].
            ulong x = sorted[targetEnd - 1];
            int l = targetEnd - 1;
            int r = targetEnd;
            while (l > i && sorted[l - 1] == x) l--;
            while (r < n && sorted[r] == x) r++;

            if (l > i)
            {
                // Mixed-value chunk before the run.
                bins.Add(new HistogramBin { Count = l - i, Lower = sorted[i], Upper = sorted[l - 1] });
                i = l;
            }
            // The constant run as its own bin (or the final mixed chunk if no run).
            bins.Add(new HistogramBin { Count = r - l, Lower = x, Upper = x });
            i = r;
        }
        return bins.ToArray();
    }

    /// <summary>
    /// O(n²) DP that picks the optimal partitioning of consecutive histogram bins
    /// to minimize total encoded bit cost. Returns the optimized bins (with raw
    /// element counts as weights, ready for <see cref="QuantizeWeights"/>).
    /// </summary>
    private static Bin[] OptimizeBins(HistogramBin[] histogram, float binMetaCost)
    {
        int m = histogram.Length;
        if (m == 0)
        {
            return new[] { new Bin { Weight = 1, Lower = 0, OffsetBits = 0 } };
        }

        // Cumulative counts: cCounts[i] = sum of histogram[0..i-1].Count.
        var cCounts = new uint[m + 1];
        for (int i = 0; i < m; i++) cCounts[i + 1] = cCounts[i] + (uint)histogram[i].Count;
        uint totalCount = cCounts[m];
        float totalCountLog2 = Log2f(totalCount);

        // bestCosts[i] = minimum cost for partitioning histogram[0..i-1].
        var bestCosts = new float[m + 1];
        bestCosts[0] = 0f;
        var bestJs = new int[m];

        for (int i = 0; i < m; i++)
        {
            float bestCost = float.MaxValue;
            int bestJ = 0;
            ulong upper = histogram[i].Upper;
            uint cAfterI = cCounts[i + 1];
            for (int j = i; j >= 0; j--)
            {
                ulong lower = histogram[j].Lower;
                uint count = cAfterI - cCounts[j];
                float ansCost = totalCountLog2 - Log2f(count);
                int offsetBits = ComputeBitsToEncode(upper - lower);
                float cost = bestCosts[j] + binMetaCost + (ansCost + offsetBits) * count;
                if (cost < bestCost)
                {
                    bestCost = cost;
                    bestJ = j;
                }
            }
            bestCosts[i + 1] = bestCost;
            bestJs[i] = bestJ;
        }

        // Rewind partitioning.
        var partitioning = new System.Collections.Generic.List<(int j, int i)>();
        int idx = m - 1;
        while (idx >= 0)
        {
            int j = bestJs[idx];
            partitioning.Add((j, idx));
            if (j == 0) break;
            idx = j - 1;
        }
        partitioning.Reverse();

        // Build optimized bins.
        var bins = new Bin[partitioning.Count];
        for (int k = 0; k < partitioning.Count; k++)
        {
            (int j, int i) = partitioning[k];
            uint count = cCounts[i + 1] - cCounts[j];
            ulong lower = histogram[j].Lower;
            ulong upper = histogram[i].Upper;
            bins[k] = new Bin
            {
                Weight = count,
                Lower = lower,
                OffsetBits = ComputeBitsToEncode(upper - lower),
            };
        }
        return bins;
    }

    /// <summary>
    /// Quantize raw weights to a power-of-2 sum. Returns (sizeLog, weights)
    /// where <c>sum(weights) == 1 &lt;&lt; sizeLog</c>. Mirrors Rust's
    /// <c>quantize_weights</c>.
    /// </summary>
    public static (int sizeLog, uint[] weights) QuantizeWeights(int[] counts, int totalCount, int targetSizeLog)
    {
        if (counts.Length == 1)
        {
            return (0, new uint[] { 1 });
        }

        int minSizeLog = BitMath.FloorLog2((uint)(counts.Length - 1)) + 1;
        int sizeLog = Math.Min(Math.Max(minSizeLog, targetSizeLog), Constants.MaxAnsBits);
        if ((1 << sizeLog) < counts.Length)
        {
            throw new ArgumentException(
                $"Pco: cannot fit {counts.Length} bins in ANS table of size {1 << sizeLog} (max ans_size_log = {Constants.MaxAnsBits})");
        }

        var weights = QuantizeWeightsTo(counts, totalCount, sizeLog);

        // If every weight is divisible by 2^k, shrink the table.
        int powerOf2 = int.MaxValue;
        for (int i = 0; i < weights.Length; i++)
        {
            int tz = TrailingZeros(weights[i]);
            if (tz < powerOf2) powerOf2 = tz;
        }
        if (powerOf2 == int.MaxValue) powerOf2 = 0;
        sizeLog -= powerOf2;
        for (int i = 0; i < weights.Length; i++) weights[i] >>= powerOf2;
        return (sizeLog, weights);
    }

    private static uint[] QuantizeWeightsTo(int[] counts, int totalCount, int sizeLog)
    {
        if (sizeLog == 0)
        {
            return new uint[] { 1 };
        }
        int requiredSum = 1 << sizeLog;
        float multiplier = (float)requiredSum / totalCount;

        var desiredSurplus = new float[counts.Length];
        float totalDesiredSurplus = 0f;
        for (int i = 0; i < counts.Length; i++)
        {
            float surplus = counts[i] * multiplier - 1f;
            desiredSurplus[i] = surplus > 0f ? surplus : 0f;
            totalDesiredSurplus += desiredSurplus[i];
        }
        int requiredSurplus = requiredSum - counts.Length;
        float surplusMult = totalDesiredSurplus == 0f ? 0f : requiredSurplus / totalDesiredSurplus;

        var floatWeights = new float[counts.Length];
        for (int i = 0; i < counts.Length; i++)
        {
            floatWeights[i] = 1f + desiredSurplus[i] * surplusMult;
        }

        var weights = new uint[counts.Length];
        long weightSum = 0;
        for (int i = 0; i < counts.Length; i++)
        {
            weights[i] = (uint)Math.Round(floatWeights[i]);
            weightSum += weights[i];
        }

        // Rounding may have made the sum off by a few; fix it up.
        int idx = 0;
        while (weightSum > requiredSum)
        {
            if (weights[idx] > 1 && weights[idx] > floatWeights[idx])
            {
                weights[idx]--;
                weightSum--;
            }
            idx = (idx + 1) % counts.Length;
        }
        idx = 0;
        while (weightSum < requiredSum)
        {
            if (weights[idx] < floatWeights[idx])
            {
                weights[idx]++;
                weightSum++;
            }
            idx = (idx + 1) % counts.Length;
        }
        return weights;
    }

    private static int FindBin(ulong value, Bin[] bins)
    {
        // Binary search: largest k such that bins[k].Lower <= value.
        int lo = 0, hi = bins.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (bins[mid].Lower <= value) lo = mid;
            else hi = mid - 1;
        }
        return lo;
    }

    private const double InvLn2 = 1.4426950408889634;

    private static float Log2f(float x) => (float)(Math.Log(x) * InvLn2);

    internal static int ComputeBitsToEncode(ulong range)
    {
        if (range == 0) return 0;
        if (range <= uint.MaxValue) return BitMath.FloorLog2((uint)range) + 1;
        return 32 + BitMath.FloorLog2((uint)(range >> 32)) + 1;
    }

    private static LatentType BitWidthToLatentType(int bits) => bits switch
    {
        8 => LatentType.U8,
        16 => LatentType.U16,
        32 => LatentType.U32,
        64 => LatentType.U64,
        _ => throw new ArgumentOutOfRangeException(nameof(bits), bits, "unknown latent bit width"),
    };

    private static int TrailingZeros(uint x)
    {
        if (x == 0) return 32;
        int n = 0;
        while ((x & 1u) == 0)
        {
            n++;
            x >>= 1;
        }
        return n;
    }
}
