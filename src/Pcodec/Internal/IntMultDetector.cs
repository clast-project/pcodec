// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Collections.Generic;

namespace Clast.Pcodec.Internal;

/// <summary>
/// Detects whether the integer latents have a hidden multiplicative base
/// (i.e., values look like <c>k * base + small_noise</c>). Returns the candidate
/// base, or null if no significant signal is found.
/// </summary>
/// <remarks>
/// Statistical scoring per Rust's <c>mode::int_mult</c>:
/// 1. Sample latents (Rust's MIN_SAMPLE + n/SAMPLE_RATIO sizing).
/// 2. Form triples and compute <c>gcd(b - a, c - a)</c> with a sorted; filter &gt; 1.
/// 3. Histogram the GCDs; for each unique GCD, score via z-test against the
///    null hypothesis that integers are uniform mod GCD (per-triple natural
///    probability ≈ <c>1/(ζ(2)·gcd²)</c>), then estimate worst-case bits saved.
/// 4. Pick the GCD with highest score; validate against the sample's per-num
///    bits-saved estimate.
/// </remarks>
internal static class IntMultDetector
{
    private const double ZetaOf2 = 1.6449340668482264; // π²/6
    private const double LcbRatio = 1.0;
    private const double RequiredBitsSavedPerNum = 0.5;
    private const int MinSample = 10;
    private const int SampleRatio = 40;
    /// <summary>2^CLASSIC_MEMORIZABLE_BINS_LOG; primaries with count &gt; sample_size/256 are treated as "memorized" bins.</summary>
    private const int ClassicMemorizableBins = 256;
    private const double MultRequiredBitsSavedPerNum = 0.5;

    public static ulong? Detect(ReadOnlySpan<ulong> latents)
    {
        int n = latents.Length;
        if (n < MinSample * 3) return null;

        // 1. Sample.
        ulong[] sample = ChooseSample(latents);
        if (sample.Length < MinSample) return null;

        // 2. Triple-GCD score.
        var (candidate, bitsSavedPerAdj) = ChooseCandidateBase(sample);
        if (candidate == 0) return null;

        // 3. Validate per-num bits saved using the unique-mults distribution.
        double estBits = EstBitsSavedPerNum(sample, candidate, bitsSavedPerAdj);
        if (estBits <= MultRequiredBitsSavedPerNum) return null;
        return candidate;
    }

    private static ulong[] ChooseSample(ReadOnlySpan<ulong> latents)
    {
        int n = latents.Length;
        int targetSampleSize = MinSample + (n - MinSample) / SampleRatio;
        if (targetSampleSize <= 0) return Array.Empty<ulong>();

        // Random sampling without replacement; deterministic seed for reproducibility.
        var rng = new Random(Seed: 0);
        var visited = new bool[n];
        var result = new List<ulong>(targetSampleSize);
        int maxIters = 4 * targetSampleSize;
        for (int iter = 0; iter < maxIters && result.Count < targetSampleSize; iter++)
        {
            int idx = rng.Next(n);
            if (!visited[idx])
            {
                visited[idx] = true;
                result.Add(latents[idx]);
            }
        }
        return result.ToArray();
    }

    private static (ulong gcd, double bitsSaved) ChooseCandidateBase(ulong[] sample)
    {
        // Triple-GCDs (each is gcd(b - a, c - a) with a < b < c, filtered > 1).
        int totalTriples = sample.Length / 3;
        if (totalTriples == 0) return (0, 0);

        var counts = new Dictionary<ulong, int>();
        for (int t = 0; t < totalTriples; t++)
        {
            ulong a = sample[3 * t];
            ulong b = sample[3 * t + 1];
            ulong c = sample[3 * t + 2];
            if (a > b) (a, b) = (b, a);
            if (b > c) (b, c) = (c, b);
            if (a > b) (a, b) = (b, a);
            ulong gcd = Gcd(b - a, c - a);
            if (gcd > 1)
            {
                counts.TryGetValue(gcd, out int prev);
                counts[gcd] = prev + 1;
            }
        }

        ulong bestGcd = 0;
        double bestScore = 0;
        foreach (KeyValuePair<ulong, int> kv in counts)
        {
            double? score = FilterScoreTripleGcd(kv.Key, kv.Value, totalTriples);
            if (score.HasValue && score.Value > bestScore)
            {
                bestScore = score.Value;
                bestGcd = kv.Key;
            }
        }
        return (bestGcd, bestScore);
    }

    /// <summary>
    /// Score a candidate GCD: z-test for significance against random-mod-GCD
    /// null hypothesis, lower confidence bound on triple congruence frequency,
    /// then worst-case entropy estimate. Returns bits-saved-per-adj if the
    /// candidate clears the threshold; null otherwise.
    /// </summary>
    private static double? FilterScoreTripleGcd(ulong gcd, int triplesWithGcd, int totalTriples)
    {
        double triplesWithGcdF = triplesWithGcd;
        double totalTriplesF = totalTriples;
        double probPerTriple = triplesWithGcdF / totalTriplesF;

        double gcdF = gcd;
        // 1. z-test against random null hypothesis. The "natural" per-triple
        //    probability of an exactly-matching GCD is 1/(ζ(2)·gcd²).
        double naturalProb = 1.0 / (ZetaOf2 * gcdF * gcdF);
        double stdev = Math.Sqrt(naturalProb * (1.0 - naturalProb) / totalTriplesF);
        if (stdev <= 0) return null;
        double zScore = (probPerTriple - naturalProb) / stdev;
        if (zScore < 3.0) return null;

        // 2. Lower confidence bound on observed triples. Multiply by ζ(2) to
        //    correct for the chance of having observed a multiple of GCD.
        double triplesLcb = triplesWithGcdF - LcbRatio * Math.Sqrt(triplesWithGcdF);
        if (triplesLcb <= 0) return null;
        double congruenceProbLcb = Math.Min(1.0, ZetaOf2 * triplesLcb / totalTriplesF);

        // 3. Worst-case categorical entropy: assume the residue distribution
        //    has one concentrated mass at probability p, the rest uniform over
        //    GCD-1 categories. p satisfies p³ + (1-p)³/(GCD-1)² = congruence_prob_lcb.
        if (gcd <= 1) return null;
        double gcdM1 = gcdF - 1.0;
        double gcdM1InvSq = 1.0 / (gcdM1 * gcdM1);
        Func<double, double> f = p =>
            p * p * p + (1.0 - p) * (1.0 - p) * (1.0 - p) * gcdM1InvSq - congruenceProbLcb;
        double lb = 1.0 / gcdF;
        double ub = Math.Pow(congruenceProbLcb, 1.0 / 3.0) + double.Epsilon;
        double? p_ = SolveRootByFalsePosition(f, lb, ub);
        if (!p_.HasValue) return null;
        double concentratedP = p_.Value;
        double worstCaseEntropy = WorstCaseCategoricalEntropy(concentratedP, gcdM1);
        double bitsSaved = Log2(gcdF) - worstCaseEntropy;
        return bitsSaved < MultRequiredBitsSavedPerNum ? null : bitsSaved;
    }

    private static double EstBitsSavedPerNum(ulong[] sample, ulong baseGcd, double bitsSavedPerAdj)
    {
        // Group by primary (= sample[i] / base), accumulate bits-saved per group.
        // Primaries that occur > sample_len/256 times are presumed "memorized"
        // (they get their own bin) and don't accumulate adj-bits savings.
        var counts = new Dictionary<ulong, int>(sample.Length);
        foreach (ulong x in sample)
        {
            ulong primary = x / baseGcd;
            counts.TryGetValue(primary, out int prev);
            counts[primary] = prev + 1;
        }
        int infrequentCutoff = Math.Max(1, sample.Length / ClassicMemorizableBins);
        double sampleBitsSaved = 0;
        foreach (KeyValuePair<ulong, int> kv in counts)
        {
            if (kv.Value <= infrequentCutoff) sampleBitsSaved += kv.Value * bitsSavedPerAdj;
        }
        return sampleBitsSaved / sample.Length;
    }

    /// <summary>False-position root finder for the worst-case-entropy equation.</summary>
    private static double? SolveRootByFalsePosition(Func<double, double> f, double lb, double ub)
    {
        const double xTolerance = 1e-4;
        double flb = f(lb);
        double fub = f(ub);
        if (flb > 0 || fub < 0) return null;

        int iter = 0;
        while (ub - lb > xTolerance && fub - flb > 0 && iter++ < 100)
        {
            double lbProp = 0.001 + 0.998 * fub / (fub - flb);
            double mid = lbProp * lb + (1.0 - lbProp) * ub;
            double fmid = f(mid);
            if (fmid < 0) { lb = mid; flb = fmid; }
            else { ub = mid; fub = fmid; }
        }
        return (lb + ub) / 2.0;
    }

    private static double WorstCaseCategoricalEntropy(double p, double nCategoriesM1)
    {
        return SingleCategoryEntropy(p)
            + nCategoriesM1 * SingleCategoryEntropy((1.0 - p) / nCategoriesM1);
    }

    private static double SingleCategoryEntropy(double p)
    {
        if (p <= 0 || p >= 1) return 0;
        return -p * Log2(p);
    }

    private static double Log2(double x) => Math.Log(x) * 1.4426950408889634;

    private static ulong Gcd(ulong a, ulong b)
    {
        while (b != 0)
        {
            ulong t = a % b;
            a = b;
            b = t;
        }
        return a;
    }
}
