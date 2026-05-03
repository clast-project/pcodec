// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;

namespace Clast.Pcodec.Internal;

/// <summary>
/// Detects whether the float sample looks like quantized values (e.g., upcast
/// f32→f64 with the low 29 mantissa bits zero). Returns the best k or null.
/// Mirrors Rust's <c>mode::float_quant::estimate_best_k_and_bits_saved</c>.
/// </summary>
internal static class FloatQuantDetector
{
    /// <summary>Threshold (bits saved per num) to commit to FloatQuant.</summary>
    private const double RequiredBitsSavedPerNum = 1.5;

    private const int SampleSize = 256;

    /// <summary>f32 detector. Returns the best k or null.</summary>
    public static int? DetectF32(ReadOnlySpan<ulong> latents)
    {
        const int precisionBits = 23;
        return Detect(latents, precisionBits, latentBits: 32);
    }

    /// <summary>f64 detector. Returns the best k or null.</summary>
    public static int? DetectF64(ReadOnlySpan<ulong> latents)
    {
        const int precisionBits = 52;
        return Detect(latents, precisionBits, latentBits: 64);
    }

    private static int? Detect(ReadOnlySpan<ulong> latents, int precisionBits, int latentBits)
    {
        int n = latents.Length;
        if (n < 8) return null;

        // Histogram: hist[i] = count of samples with exactly i trailing zeros in
        // the IEEE bit pattern, capped at PRECISION_BITS.
        var hist = new int[precisionBits + 1];

        int totalSamples;
        if (n <= SampleSize)
        {
            totalSamples = n;
            for (int i = 0; i < n; i++)
            {
                int tz = TrailingZerosOfFloatBits(latents[i], latentBits, precisionBits);
                hist[tz]++;
            }
        }
        else
        {
            totalSamples = SampleSize;
            var rng = new Random(Seed: 17);
            for (int i = 0; i < SampleSize; i++)
            {
                int idx = rng.Next(n);
                int tz = TrailingZerosOfFloatBits(latents[idx], latentBits, precisionBits);
                hist[tz]++;
            }
        }

        // Reverse cumulative sum: hist[k] = count with AT LEAST k trailing zeros.
        int csum = 0;
        for (int i = hist.Length - 1; i >= 0; i--)
        {
            csum += hist[i];
            hist[i] = csum;
        }

        // For each k from 1 up: bits_saved = k - worst_case_categorical_entropy(freq, 2^k - 1).
        // Pick the first local maximum (later maxima usually mean the primary distribution becomes degenerate).
        int bestK = 0;
        double bestBitsSaved = 0.0;
        for (int k = 1; k <= precisionBits; k++)
        {
            int occurrences = hist[k];
            if (occurrences == 0) continue;

            double freq = (double)occurrences / totalSamples;
            double nCategoriesM1 = (1L << k) - 1L;
            double worstCaseEntropy = WorstCaseCategoricalEntropy(freq, nCategoriesM1);
            double bitsSaved = k - worstCaseEntropy;
            if (bitsSaved > bestBitsSaved)
            {
                bestK = k;
                bestBitsSaved = bitsSaved;
            }
            else
            {
                break;
            }
        }

        if (bestBitsSaved >= RequiredBitsSavedPerNum && bestK > 0)
        {
            return bestK;
        }
        return null;
    }

    /// <summary>
    /// IEEE bit pattern of the original float (NOT the latent-ordered form), counted
    /// for trailing zeros, capped at <paramref name="precisionBits"/>. Latents are
    /// converted back via <c>from_latent_ordered</c>'s bit-cast inverse.
    /// </summary>
    private static int TrailingZerosOfFloatBits(ulong latent, int latentBits, int precisionBits)
    {
        ulong mid = 1UL << (latentBits - 1);
        // Recover IEEE bits from latent_ordered:
        //   positive (latent >= MID): bits = latent ^ MID
        //   negative (latent <  MID): bits = ~latent
        ulong bits = latent >= mid ? latent ^ mid : ~latent;
        if (latentBits < 64)
        {
            bits &= (1UL << latentBits) - 1UL;
        }
        if (bits == 0) return precisionBits; // +0.0 — treat as fully-zero mantissa
        int tz = TrailingZeros(bits);
        return tz < precisionBits ? tz : precisionBits;
    }

    private static int TrailingZeros(ulong x)
    {
        if (x == 0) return 64;
        int n = 0;
        while ((x & 1UL) == 0)
        {
            n++;
            x >>= 1;
        }
        return n;
    }

    private static double WorstCaseCategoricalEntropy(double concentratedP, double nCategoriesM1)
    {
        return SingleCategoryEntropy(concentratedP)
            + nCategoriesM1 * SingleCategoryEntropy((1.0 - concentratedP) / nCategoriesM1);
    }

    private static double SingleCategoryEntropy(double p)
    {
        if (p <= 0.0 || p >= 1.0) return 0.0;
        return -p * Math.Log(p) * 1.4426950408889634; // log2(p)
    }
}
