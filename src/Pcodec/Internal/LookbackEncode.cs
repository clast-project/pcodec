// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;

namespace Clast.Pcodec.Internal;

/// <summary>
/// Lookback delta encoding: for each body latent, picks a lookback distance
/// <c>k</c> (1..window_n) such that <c>latent[i] - latent[i-k]</c> is small,
/// then encodes the residual. Catches non-consecutive repeating patterns (e.g.,
/// time-series with periodicity > 1, dictionary-like data).
/// </summary>
/// <remarks>
/// Mirrors Rust's <c>delta::lookback::choose_lookbacks</c> + <c>encode_in_place</c>.
/// Three lookback-candidate sources combine per element:
///   * brute (slots 0..5): the first few lookback distances 1..6
///   * repeating (slots 6..9): recently-chosen lookbacks
///   * hash (slots 10..15): values matching by hash bucket at two coarsenesses
///                          so we can catch values that are close in magnitude
///                          even at a far lookback distance.
/// </remarks>
internal static class LookbackEncode
{
    private const int ProposedLookbacks = 16;
    private const int BruteLookbacks = 6;
    private const int RepeatingLookbacks = 4;
    private static readonly int[] Coarsenesses = { 0, 8 };
    private const ulong HashFnMul = 11400714819323197441UL; // ≈ 2^64 / φ

    /// <summary>
    /// Choose a lookback per body latent, returning an array of length
    /// <c>latents.Length - stateN</c>.
    /// </summary>
    public static uint[] ChooseLookbacks(int windowNLog, int stateNLog, ulong[] latents)
    {
        int stateN = 1 << stateNLog;
        int windowN = 1 << windowNLog;
        if (latents.Length <= stateN) return Array.Empty<uint>();

        int hashTableNLog = windowNLog + 1;
        int hashTableN = 1 << hashTableNLog;

        if (windowN < ProposedLookbacks)
        {
            throw new ArgumentException(
                $"Pco: lookback window_n ({windowN}) must be at least {ProposedLookbacks} during encoding",
                nameof(windowNLog));
        }

        int lookbackCountsLen = Math.Min(windowN, latents.Length);
        var lookbackCounts = new uint[lookbackCountsLen];
        for (int i = 0; i < lookbackCountsLen; i++) lookbackCounts[i] = 1;

        var idxHashTable = new int[Coarsenesses.Length * hashTableN];
        var proposedLookbacks = new int[ProposedLookbacks];
        for (int i = 0; i < ProposedLookbacks; i++) proposedLookbacks[i] = Math.Min(i + 1, stateN);

        var lookbacks = new uint[latents.Length - stateN];
        int bestLookback = 1;
        int repeatingLookbackIdx = 0;

        for (int i = stateN; i < latents.Length; i++)
        {
            ulong l = latents[i];

            // Brute slot: cap at PROPOSED_LOOKBACKS.
            int newBruteLookback = Math.Min(i, ProposedLookbacks);
            proposedLookbacks[newBruteLookback - 1] = newBruteLookback;

            // Hash candidates (slots 10..15).
            HashLookup(l, i, hashTableN, windowN, idxHashTable, proposedLookbacks);

            int newBest = FindBestLookback(l, i, latents, proposedLookbacks, lookbackCounts);
            if (newBest != bestLookback)
            {
                repeatingLookbackIdx++;
            }
            // Record the chosen lookback in the repeating-slot ring (slots 6..9).
            proposedLookbacks[BruteLookbacks + (repeatingLookbackIdx % RepeatingLookbacks)] = newBest;
            bestLookback = newBest;
            lookbacks[i - stateN] = (uint)bestLookback;
            lookbackCounts[bestLookback - 1]++;
        }
        return lookbacks;
    }

    private static void HashLookup(
        ulong l,
        int i,
        int hashTableN,
        int windowN,
        int[] idxHashTable,
        int[] proposedLookbacks)
    {
        int hashMask = hashTableN - 1;
        int proposalIdx = BruteLookbacks + RepeatingLookbacks;
        int offset = 0;
        foreach (int coarseness in Coarsenesses)
        {
            ulong bucket = l >> coarseness;
            ulong b0 = bucket - 1, b1 = bucket, b2 = bucket + 1;
            int h0 = HashFn(b0, hashMask), h1 = HashFn(b1, hashMask), h2 = HashFn(b2, hashMask);
            int last0 = idxHashTable[offset + h0];
            int last1 = idxHashTable[offset + h1];
            int last2 = idxHashTable[offset + h2];
            int lb0 = i - last0, lb1 = i - last1, lb2 = i - last2;
            proposedLookbacks[proposalIdx++] = lb0 <= windowN ? lb0 : Math.Min(proposalIdx - 1, i);
            proposedLookbacks[proposalIdx++] = lb1 <= windowN ? lb1 : Math.Min(proposalIdx - 1, i);
            proposedLookbacks[proposalIdx++] = lb2 <= windowN ? lb2 : Math.Min(proposalIdx - 1, i);
            idxHashTable[offset + h1] = i;
            offset += hashTableN;
        }
    }

    private static int HashFn(ulong x, int mask)
    {
        x = (x ^ (x >> 32)) * HashFnMul;
        x = x ^ (x >> 32);
        return (int)(x & (uint)mask);
    }

    private static int FindBestLookback(
        ulong l,
        int i,
        ulong[] latents,
        int[] proposedLookbacks,
        uint[] lookbackCounts)
    {
        int bestGoodness = 0;
        int bestLookback = 0;
        for (int p = 0; p < ProposedLookbacks; p++)
        {
            int lookback = proposedLookbacks[p];
            if (lookback <= 0 || lookback > i || lookback > lookbackCounts.Length) continue;
            uint count = lookbackCounts[lookback - 1];
            ulong other = latents[i - lookback];
            // Goodness = "how often this lookback was used" + "how small the residual is"
            int lookbackGoodness = 32 - LeadingZeros32(count);
            ulong forward = unchecked(l - other);
            ulong backward = unchecked(other - l);
            ulong delta = forward < backward ? forward : backward;
            int deltaGoodness = LeadingZeros64(delta);
            int goodness = lookbackGoodness + deltaGoodness;
            if (goodness > bestGoodness)
            {
                bestGoodness = goodness;
                bestLookback = lookback;
            }
        }
        return bestLookback == 0 ? 1 : bestLookback;
    }

    /// <summary>
    /// Apply lookback delta in place, then toggle-center. Returns the initial
    /// state (the first <c>state_n</c> latent values, captured before toggling).
    /// Mirrors Rust's <c>encode_in_place</c>.
    /// </summary>
    public static ulong[] EncodeInPlace(int stateN, uint[] lookbacks, ulong[] latents, ulong mask, ulong mid)
    {
        int realStateN = Math.Min(latents.Length, stateN);
        for (int i = latents.Length - 1; i >= realStateN; i--)
        {
            int lookback = (int)lookbacks[i - stateN];
            latents[i] = unchecked(latents[i] - latents[i - lookback]) & mask;
        }

        var state = new ulong[stateN];
        // Pad state at the FRONT with zeros for the n < stateN case so the
        // decoder reconstructs cleanly.
        for (int i = 0; i < realStateN; i++)
        {
            state[stateN - realStateN + i] = latents[i];
        }
        // Toggle-center the entire array (the first stateN slots are junk
        // post-encode but still need to round-trip through bin selection).
        for (int i = 0; i < latents.Length; i++)
        {
            latents[i] = (latents[i] ^ mid) & mask;
        }
        return state;
    }

    private static int LeadingZeros32(uint x)
    {
        if (x == 0) return 32;
        int n = 0;
        if ((x & 0xFFFF0000u) == 0) { n += 16; x <<= 16; }
        if ((x & 0xFF000000u) == 0) { n += 8; x <<= 8; }
        if ((x & 0xF0000000u) == 0) { n += 4; x <<= 4; }
        if ((x & 0xC0000000u) == 0) { n += 2; x <<= 2; }
        if ((x & 0x80000000u) == 0) { n += 1; }
        return n;
    }

    private static int LeadingZeros64(ulong x)
    {
        if (x == 0) return 64;
        int n = 0;
        if ((x & 0xFFFFFFFF00000000UL) == 0) { n += 32; x <<= 32; }
        if ((x & 0xFFFF000000000000UL) == 0) { n += 16; x <<= 16; }
        if ((x & 0xFF00000000000000UL) == 0) { n += 8; x <<= 8; }
        if ((x & 0xF000000000000000UL) == 0) { n += 4; x <<= 4; }
        if ((x & 0xC000000000000000UL) == 0) { n += 2; x <<= 2; }
        if ((x & 0x8000000000000000UL) == 0) { n += 1; }
        return n;
    }
}
