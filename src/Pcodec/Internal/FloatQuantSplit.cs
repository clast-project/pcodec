// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;

namespace Clast.Pcodec.Internal;

/// <summary>
/// FloatQuant mode latent split: <c>primary = latent_ordered(num) >> k</c>,
/// <c>secondary = lowest_k_bits</c> (sign-flipped for negatives so that
/// exactly-quantized values produce <c>secondary == 0</c>).
/// Mirrors Rust's <c>mode::float_quant::split_latents</c>.
/// </summary>
internal static class FloatQuantSplit
{
    public static (ulong[] primary, ulong[] secondary) Split(ReadOnlySpan<ulong> latents, int k, int latentBits)
    {
        if (k < 1 || k >= latentBits)
        {
            throw new ArgumentOutOfRangeException(nameof(k), k, $"Pco: FloatQuant k must be in [1, {latentBits - 1}]");
        }

        int n = latents.Length;
        var primary = new ulong[n];
        var secondary = new ulong[n];
        ulong lowestKBitsMax = (1UL << k) - 1UL;
        ulong mid = 1UL << (latentBits - 1);
        for (int i = 0; i < n; i++)
        {
            ulong num = latents[i];
            primary[i] = num >> k;
            ulong lowestKBits = num & lowestKBitsMax;
            // is_sign_positive_() ⟺ original IEEE sign bit unset ⟺ latent >= MID.
            // For negatives, latent_ordered inverts all bits, which flips low k
            // bits from 0 to all-1s when the float is exactly quantized; we
            // un-flip here so secondary == 0 for the exact case in either sign.
            bool isPositive = num >= mid;
            secondary[i] = isPositive ? lowestKBits : (lowestKBitsMax - lowestKBits);
        }
        return (primary, secondary);
    }
}
