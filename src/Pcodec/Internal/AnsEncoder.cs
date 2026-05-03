// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;

namespace Clast.Pcodec.Internal;

/// <summary>
/// tANS encoder. Mirror of <see cref="AnsDecoder"/>: given a Spec
/// (size_log + state_symbols + symbol_weights), encode bin indices in REVERSE
/// element order. Each <see cref="Encode"/> call returns the renorm bits to
/// emit for the current state plus the next state. The caller buffers these
/// (state, bits) tuples and writes them out in forward order at the end.
/// </summary>
internal sealed class AnsEncoder
{
    private struct SymbolInfo
    {
        public uint RenormBitCutoff;
        public byte MinRenormBits;
        public uint[] NextStates; // indexed by (x_s - weight)
    }

    private readonly SymbolInfo[] _infos;

    public int SizeLog { get; }
    public int TableSize => 1 << SizeLog;

    /// <summary>Initial state for each ANS slot: the smallest state in the
    /// valid range [table_size, 2 * table_size).</summary>
    public uint DefaultState => (uint)TableSize;

    private AnsEncoder(SymbolInfo[] infos, int sizeLog)
    {
        _infos = infos;
        SizeLog = sizeLog;
    }

    public static AnsEncoder Build(int sizeLog, ReadOnlySpan<uint> symbolWeights, ReadOnlySpan<ushort> stateSymbols)
    {
        int tableSize = 1 << sizeLog;
        var infos = new SymbolInfo[symbolWeights.Length];
        for (int s = 0; s < symbolWeights.Length; s++)
        {
            uint weight = symbolWeights[s];
            // x_s ∈ [weight, 2*weight) so the largest x_s is 2*weight - 1; its
            // floor-log2 plus min_renorm_bits should equal size_log.
            uint maxXs = (2 * weight) - 1;
            int minRenormBits = sizeLog - BitMath.FloorLog2(maxXs);
            uint renormBitCutoff = checked((uint)(2 * weight) << minRenormBits);
            infos[s] = new SymbolInfo
            {
                RenormBitCutoff = renormBitCutoff,
                MinRenormBits = (byte)minRenormBits,
                NextStates = new uint[weight],
            };
        }

        var fillCounts = new int[symbolWeights.Length];
        for (int stateIdx = 0; stateIdx < stateSymbols.Length; stateIdx++)
        {
            int sym = stateSymbols[stateIdx];
            infos[sym].NextStates[fillCounts[sym]++] = (uint)(tableSize + stateIdx);
        }

        return new AnsEncoder(infos, sizeLog);
    }

    /// <summary>
    /// Encode one symbol given the current state. Returns the new state and the
    /// number of "renorm bits" the caller should emit (the low <c>renormBits</c>
    /// of the *current* state are the bits to write to the stream).
    /// </summary>
    public (uint newState, int renormBits) Encode(uint state, int symbol)
    {
        SymbolInfo info = _infos[symbol];
        int renormBits = state >= info.RenormBitCutoff
            ? info.MinRenormBits + 1
            : info.MinRenormBits;
        uint xS = state >> renormBits;
        // x_s ∈ [weight, 2*weight) → index ∈ [0, weight)
        uint nextState = info.NextStates[xS - (uint)info.NextStates.Length];
        return (nextState, renormBits);
    }
}
