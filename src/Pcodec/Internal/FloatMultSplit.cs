// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;

namespace Clast.Pcodec.Internal;

/// <summary>
/// FloatMult mode latent split: <c>primary = int_float_to_latent(round(num * inv_base))</c>,
/// <c>secondary = (to_latent_ordered(num) - to_latent_ordered(mult * base)).toggle_center()</c>.
/// Mirrors Rust's <c>mode::float_mult::split_latents</c>.
/// </summary>
internal static class FloatMultSplit
{
    /// <summary>
    /// f32 split. <paramref name="latents"/> is the input represented as
    /// <c>to_latent_ordered(num)</c> per element; <paramref name="baseLatent"/> is
    /// <c>to_latent_ordered(base)</c>.
    /// </summary>
    public static (ulong[] mults, ulong[] adjs) SplitF32(ReadOnlySpan<ulong> latents, ulong baseLatent)
    {
        int n = latents.Length;
        var mults = new ulong[n];
        var adjs = new ulong[n];
        float baseF = FloatLatent.FromLatentOrderedF32((uint)baseLatent);
        float invBase = 1.0f / baseF;
        const uint MID = 0x8000_0000u;
        for (int i = 0; i < n; i++)
        {
            uint numLatent = (uint)latents[i];
            float num = FloatLatent.FromLatentOrderedF32(numLatent);
            float mult = (float)Math.Round(num * invBase);
            mults[i] = FloatLatent.IntFloatToLatentF32(mult);
            float unadjusted = mult * baseF;
            uint unadjLatent = FloatLatent.ToLatentOrderedF32(unadjusted);
            uint diff = unchecked(numLatent - unadjLatent);
            adjs[i] = diff ^ MID;
        }
        return (mults, adjs);
    }

    /// <summary>
    /// f64 split. <paramref name="latents"/> is the input represented as
    /// <c>to_latent_ordered(num)</c> per element; <paramref name="baseLatent"/> is
    /// <c>to_latent_ordered(base)</c>.
    /// </summary>
    public static (ulong[] mults, ulong[] adjs) SplitF64(ReadOnlySpan<ulong> latents, ulong baseLatent)
    {
        int n = latents.Length;
        var mults = new ulong[n];
        var adjs = new ulong[n];
        double baseD = FloatLatent.FromLatentOrderedF64(baseLatent);
        double invBase = 1.0 / baseD;
        const ulong MID = 0x8000_0000_0000_0000UL;
        for (int i = 0; i < n; i++)
        {
            ulong numLatent = latents[i];
            double num = FloatLatent.FromLatentOrderedF64(numLatent);
            double mult = Math.Round(num * invBase);
            mults[i] = FloatLatent.IntFloatToLatentF64(mult);
            double unadjusted = mult * baseD;
            ulong unadjLatent = FloatLatent.ToLatentOrderedF64(unadjusted);
            ulong diff = unchecked(numLatent - unadjLatent);
            adjs[i] = diff ^ MID;
        }
        return (mults, adjs);
    }
}
