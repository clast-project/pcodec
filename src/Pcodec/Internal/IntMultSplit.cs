// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;

namespace Clast.Pcodec.Internal;

/// <summary>
/// IntMult mode latent split: <c>primary = u / base</c>, <c>secondary = u % base</c>,
/// where <c>u</c> is the latent-ordered unsigned representation of the input.
/// Mirrors Rust's <c>mode::int_mult::split_latents</c>.
/// </summary>
internal static class IntMultSplit
{
    /// <summary>
    /// Split <paramref name="latents"/> into (mults, adjs) using the given base.
    /// <paramref name="multBase"/> must be &gt; 1 (callers enforce this).
    /// </summary>
    public static (ulong[] mults, ulong[] adjs) Split(ReadOnlySpan<ulong> latents, ulong multBase)
    {
        int n = latents.Length;
        var mults = new ulong[n];
        var adjs = new ulong[n];
        for (int i = 0; i < n; i++)
        {
            ulong u = latents[i];
            mults[i] = u / multBase;
            adjs[i] = u % multBase;
        }
        return (mults, adjs);
    }
}
