// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;

namespace Clast.Pcodec.Internal;

/// <summary>
/// Detects whether the float latents look like multiples of some common base
/// (e.g., 0.1, 0.01, 1.0, 0.25), suitable for FloatMult mode.
/// Returns the latent-ordered base, or null if no candidate fits well enough.
/// </summary>
/// <remarks>
/// <para>
/// First-cut: try a fixed list of candidate bases (decimals + simple
/// dyadic fractions) and pick the one most values "snap" to within a relative
/// tolerance. Catches the common decimal-step case
/// (<c>0.0, 0.1, 0.2, ...</c>) and integer-valued floats.
/// </para>
/// <para>
/// Doesn't yet do Rust's full Euclidean-pair-GCD search, which would catch
/// arbitrary bases like <c>1/7</c> or <c>π</c>. Add that detector if real
/// data shows up that needs it.
/// </para>
/// </remarks>
internal static class FloatMultDetector
{
    /// <summary>Candidate inverse-bases ordered preferentially (larger base first to keep mults small).</summary>
    private static readonly double[] CandidateInvBases =
    {
        1.0,                  // base = 1.0  (integer-valued floats)
        2.0, 4.0, 8.0,        // dyadic
        10.0,                 // base = 0.1
        100.0,
        1000.0,
        10_000.0,
        100_000.0,
        1_000_000.0,
        10_000_000.0,
        100_000_000.0,
        1_000_000_000.0,
    };

    private const int SampleSize = 96;
    private const double SnapRelativeTolerance = 1e-12; // ~1 ULP for f64
    private const double SnapAbsoluteFloor = 1e-300;
    private const double RequiredMatchFraction = 0.95;

    /// <summary>f64 detector. Returns latent-ordered base or null.</summary>
    public static ulong? DetectF64(ReadOnlySpan<ulong> latents)
    {
        int n = latents.Length;
        if (n < 8) return null;

        Span<double> samples = n <= SampleSize ? new double[n] : new double[SampleSize];
        if (n <= SampleSize)
        {
            for (int i = 0; i < n; i++) samples[i] = FloatLatent.FromLatentOrderedF64(latents[i]);
        }
        else
        {
            var rng = new Random(Seed: 17);
            for (int i = 0; i < SampleSize; i++)
            {
                samples[i] = FloatLatent.FromLatentOrderedF64(latents[rng.Next(n)]);
            }
        }

        int countableSamples = 0;
        foreach (double s in samples)
        {
            if (IsFiniteD(s)) countableSamples++;
        }
        if (countableSamples < 8) return null;

        int requiredMatches = (int)Math.Ceiling(countableSamples * RequiredMatchFraction);

        // Pass 1: simple candidate-base sweep (decimals + dyadic). Catches the
        // most common cases cheaply.
        foreach (double invBase in CandidateInvBases)
        {
            double baseD = 1.0 / invBase;
            int matches = 0;
            foreach (double num in samples)
            {
                if (!IsFiniteD(num)) continue;
                double scaled = num * invBase;
                if (!IsFiniteD(scaled)) continue;
                double mult = Math.Round(scaled);
                double reconstructed = mult * baseD;
                double err = Math.Abs(num - reconstructed);
                double tol = Math.Max(Math.Abs(num) * SnapRelativeTolerance, SnapAbsoluteFloor);
                if (err <= tol) matches++;
            }
            if (matches >= requiredMatches)
            {
                if (baseD == 1.0 && !LooksLikeIntegerValuedFloats(samples)) continue;
                return FloatLatent.ToLatentOrderedF64(baseD);
            }
        }

        // Pass 2: pair-wise approximate Euclidean GCD. Catches arbitrary bases
        // like 1/7 or π that the candidate sweep misses.
        double? euclideanBase = ChooseConfigByEuclideanF64(samples);
        if (euclideanBase.HasValue)
        {
            return FloatLatent.ToLatentOrderedF64(euclideanBase.Value);
        }
        return null;
    }

    /// <summary>f32 detector. Returns latent-ordered base or null.</summary>
    public static ulong? DetectF32(ReadOnlySpan<ulong> latents)
    {
        int n = latents.Length;
        if (n < 8) return null;

        Span<float> samples = n <= SampleSize ? new float[n] : new float[SampleSize];
        if (n <= SampleSize)
        {
            for (int i = 0; i < n; i++) samples[i] = FloatLatent.FromLatentOrderedF32((uint)latents[i]);
        }
        else
        {
            var rng = new Random(Seed: 17);
            for (int i = 0; i < SampleSize; i++)
            {
                samples[i] = FloatLatent.FromLatentOrderedF32((uint)latents[rng.Next(n)]);
            }
        }

        int countableSamples = 0;
        foreach (float s in samples)
        {
            if (IsFiniteF(s)) countableSamples++;
        }
        if (countableSamples < 8) return null;

        int requiredMatches = (int)Math.Ceiling(countableSamples * RequiredMatchFraction);

        foreach (double invBaseD in CandidateInvBases)
        {
            float invBase = (float)invBaseD;
            float baseF = 1.0f / invBase;
            int matches = 0;
            foreach (float num in samples)
            {
                if (!IsFiniteF(num)) continue;
                float scaled = num * invBase;
                if (!IsFiniteF(scaled)) continue;
                float mult = (float)Math.Round(scaled);
                float reconstructed = mult * baseF;
                float err = Math.Abs(num - reconstructed);
                // f32 has ~6× looser ULPs than f64; relative tolerance ~ 2^-23.
                float tol = Math.Max(Math.Abs(num) * 1e-6f, 1e-30f);
                if (err <= tol) matches++;
            }
            if (matches >= requiredMatches)
            {
                bool looksInt = true;
                foreach (float s in samples)
                {
                    if (IsFiniteF(s) && Math.Abs(s - (float)Math.Round(s)) > 1e-6f * Math.Max(Math.Abs(s), 1f))
                    {
                        looksInt = false;
                        break;
                    }
                }
                if (baseF == 1.0f && !looksInt) continue;
                return FloatLatent.ToLatentOrderedF32(baseF);
            }
        }

        // Pass 2: Euclidean GCD on f32 values (lifted to double precision so the
        // approximation has headroom).
        var samplesD = new double[samples.Length];
        for (int i = 0; i < samples.Length; i++) samplesD[i] = samples[i];
        double? euclideanBase = ChooseConfigByEuclideanF64(samplesD);
        if (euclideanBase.HasValue)
        {
            return FloatLatent.ToLatentOrderedF32((float)euclideanBase.Value);
        }
        return null;
    }

    // ---------- approximate Euclidean GCD ----------

    private const int F64PrecisionBits = 52;
    private const int RequiredPrecisionBits = 6;
    private const double SnapThresholdAbsolute = 0.02;
    private const double SnapThresholdDecimalRelative = 0.01;
    private const double RequiredGcdPairFrequency = 0.001;

    private static double? ChooseConfigByEuclideanF64(ReadOnlySpan<double> sample)
    {
        double? raw = ApproxSampleGcdEuclideanF64(sample);
        if (!raw.HasValue) return null;
        double centered = CenterSampleBaseF64(raw.Value, sample);
        return SnapToIntReciprocalF64(centered);
    }

    private static double? ApproxSampleGcdEuclideanF64(ReadOnlySpan<double> sample)
    {
        var gcds = new System.Collections.Generic.List<double>();
        for (int i = 0; i + 1 < sample.Length; i += 2)
        {
            double a = sample[i];
            double b = sample[i + 1];
            if (!IsFiniteD(a) || !IsFiniteD(b)) continue;
            double greater = Math.Max(a, b);
            double lesser = Math.Min(a, b);
            double? gcd = ApproxPairGcdF64(greater, lesser);
            if (gcd.HasValue) gcds.Add(gcd.Value);
        }

        int requiredPairs = 1 + (int)Math.Ceiling(sample.Length * RequiredGcdPairFrequency);
        if (gcds.Count < requiredPairs) return null;

        gcds.Sort();
        foreach (double percentile in new[] { 0.1, 0.3, 0.5 })
        {
            double candidate = gcds[(int)(percentile * gcds.Count)];
            if (candidate <= 0 || !IsFiniteD(candidate)) continue;
            int similar = 0;
            foreach (double gcd in gcds)
            {
                if (Math.Abs(gcd - candidate) < 0.01 * candidate) similar++;
            }
            if (similar >= requiredPairs) return candidate;
        }
        return null;
    }

    /// <summary>
    /// Approximate Euclidean GCD on a positive pair, tracking accumulated error.
    /// Returns null if the algorithm can't converge with the available precision.
    /// </summary>
    private static double? ApproxPairGcdF64(double greater, double lesser)
    {
        if (IsApproxZeroF64(lesser, greater) || lesser == greater) return null;

        double machineEps = Math.Pow(2, -F64PrecisionBits);
        double pGreaterValue = greater, pGreaterErr = 0;
        double pLesserValue = lesser, pLesserErr = 0;
        // Bound iterations so a misbehaving input can't loop forever.
        for (int iter = 0; iter < 200; iter++)
        {
            double prev = pGreaterValue;
            double ratio = Math.Round(pGreaterValue / pLesserValue);
            if (!IsFiniteD(ratio)) return null;
            pGreaterErr += ratio * pLesserErr + pGreaterValue * machineEps;
            pGreaterValue = Math.Abs(pGreaterValue - ratio * pLesserValue);

            if (IsSmallRemainderF64(pGreaterValue, prev) || pGreaterValue <= pGreaterErr)
            {
                return pLesserValue;
            }
            if (IsApproxZeroF64(pGreaterValue, greater) || IsImpreciseF64(pGreaterValue, pGreaterErr))
            {
                return null;
            }

            // Swap so |greater| > |lesser| invariant holds for the next iter.
            double tmpV = pGreaterValue, tmpE = pGreaterErr;
            pGreaterValue = pLesserValue;
            pGreaterErr = pLesserErr;
            pLesserValue = tmpV;
            pLesserErr = tmpE;
        }
        return null;
    }

    private static bool IsApproxZeroF64(double small, double big)
    {
        int sparePrecision = F64PrecisionBits - RequiredPrecisionBits;
        return small <= big * Math.Pow(2, -sparePrecision);
    }

    private static bool IsSmallRemainderF64(double remainder, double original) =>
        remainder <= original * Math.Pow(2, -16);

    private static bool IsImpreciseF64(double value, double err) =>
        value <= err * Math.Pow(2, RequiredPrecisionBits);

    /// <summary>
    /// Refine the Euclidean-derived base by minimizing the weighted average
    /// deviation of <c>mult * base - x</c> over the sample.
    /// </summary>
    private static double CenterSampleBaseF64(double base_, ReadOnlySpan<double> sample)
    {
        double invBase = 1.0 / base_;
        double tweakSum = 0, tweakWeight = 0;
        for (int i = 0; i < sample.Length; i++)
        {
            double x = sample[i];
            if (!IsFiniteD(x)) continue;
            double mult = Math.Round(x * invBase);
            if (mult == 0.0) continue;
            int multExponent = ExponentF64(Math.Abs(mult));
            if (multExponent < F64PrecisionBits)
            {
                double overshoot = mult * base_ - x;
                double weight = F64PrecisionBits - multExponent;
                tweakSum += weight * (overshoot / mult);
                tweakWeight += weight;
            }
        }
        if (tweakWeight == 0.0) return base_;
        return base_ - tweakSum / tweakWeight;
    }

    private static int ExponentF64(double x)
    {
        ulong bits = FloatLatent.DoubleToUInt64Bits(x);
        int rawExp = (int)((bits >> 52) & 0x7FFu);
        return rawExp - 1023;
    }

    /// <summary>
    /// If the inverse base is close to a small integer (e.g., 7 for 1/7) or a
    /// power of 10, snap to that exact value; else keep the raw base.
    /// </summary>
    private static double SnapToIntReciprocalF64(double base_)
    {
        if (!IsFiniteD(base_) || base_ <= 0.0) return base_;
        double invBase = 1.0 / base_;
        if (!IsFiniteD(invBase)) return base_;

        double roundInvBase = Math.Round(invBase);
        if (roundInvBase >= 1.0
            && Math.Abs(invBase - roundInvBase) < SnapThresholdAbsolute)
        {
            return 1.0 / roundInvBase;
        }
        if (invBase > 0.0)
        {
            double decimalInvBase = Math.Pow(10, Math.Round(Math.Log10(invBase)));
            if (decimalInvBase >= 1.0
                && Math.Abs(invBase - decimalInvBase) / invBase < SnapThresholdDecimalRelative)
            {
                return 1.0 / decimalInvBase;
            }
        }
        return base_;
    }

    private static bool LooksLikeIntegerValuedFloats(Span<double> samples)
    {
        foreach (double s in samples)
        {
            if (!IsFiniteD(s)) continue;
            if (Math.Abs(s - Math.Round(s)) > 1e-12 * Math.Max(Math.Abs(s), 1.0)) return false;
        }
        return true;
    }

    // double.IsFinite / float.IsFinite were added in .NET Core 2.1 — not in netstandard2.0.
    private static bool IsFiniteD(double x) => !double.IsNaN(x) && !double.IsInfinity(x);
    private static bool IsFiniteF(float x) => !float.IsNaN(x) && !float.IsInfinity(x);
}
