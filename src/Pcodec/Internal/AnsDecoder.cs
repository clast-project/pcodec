// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.IO;

namespace Clast.Pcodec.Internal;

/// <summary>
/// Per-state precomputed entry in the tANS decoder. Indexed by state_idx in [0, table_size).
/// </summary>
internal struct AnsNode
{
    /// <summary>Base of the next state's range; the actual next state_idx is this + the
    /// <see cref="BitsToRead"/>-bit value read from the stream.</summary>
    public ushort NextStateIdxBase;

    /// <summary>Number of offset bits for the bin associated with this state (copied from
    /// the bin to keep the decode-loop hot path local).</summary>
    public byte OffsetBits;

    /// <summary>Number of bits to consume from the stream after this state to compute the
    /// next state's index.</summary>
    public byte BitsToRead;
}

/// <summary>
/// Precomputed tANS decoder for one chunk-latent-var. Built once per chunk.
/// </summary>
internal sealed class AnsDecoder
{
    public AnsNode[] Nodes;
    public ulong[] StateLowers;
    public int SizeLog;

    private AnsDecoder(AnsNode[] nodes, ulong[] stateLowers, int sizeLog)
    {
        Nodes = nodes;
        StateLowers = stateLowers;
        SizeLog = sizeLog;
    }

    public int TableSize => 1 << SizeLog;

    /// <summary>
    /// Build the decoder from a chunk-latent-var's bin distribution. Mirrors
    /// pco/src/ans/{spec,decoding}.rs.
    /// </summary>
    public static AnsDecoder Build(ChunkLatentVarMeta meta)
    {
        int sizeLog = meta.AnsSizeLog;
        Bin[] bins = meta.Bins;
        int nBins = bins.Length;

        // The tANS table always has at least one node; if there are zero bins the
        // upstream Rust impl pads weights with a single dummy [1] entry.
        uint[] symbolWeights;
        if (nBins == 0)
        {
            symbolWeights = new uint[] { 1u };
        }
        else
        {
            symbolWeights = new uint[nBins];
            for (int i = 0; i < nBins; i++)
            {
                symbolWeights[i] = bins[i].Weight;
            }
        }

        int tableSize = 1 << sizeLog;
        ushort[] stateSymbols = SpreadStateSymbols(sizeLog, symbolWeights);

        var nodes = new AnsNode[tableSize];
        var stateLowers = new ulong[tableSize];
        // x_s tracker per Jarek Duda's tANS paper.
        uint[] symbolXs = (uint[])symbolWeights.Clone();
        for (int i = 0; i < tableSize; i++)
        {
            int symbol = stateSymbols[i];
            uint xS = symbolXs[symbol];
            int bitsToRead = sizeLog - BitMath.FloorLog2(xS);
            uint nextStateBase = xS << bitsToRead;

            byte offsetBits;
            ulong lower;
            if (nBins == 0)
            {
                // Phantom bin: never actually decoded (n_in_body == 0 in this case).
                offsetBits = 0;
                lower = 0UL;
            }
            else
            {
                offsetBits = (byte)bins[symbol].OffsetBits;
                lower = bins[symbol].Lower;
            }

            nodes[i] = new AnsNode
            {
                NextStateIdxBase = (ushort)(nextStateBase - (uint)tableSize),
                OffsetBits = offsetBits,
                BitsToRead = (byte)bitsToRead,
            };
            stateLowers[i] = lower;
            symbolXs[symbol]++;
        }

        return new AnsDecoder(nodes, stateLowers, sizeLog);
    }

    /// <summary>
    /// Spread <paramref name="symbolWeights"/> across a table of size <c>1 &lt;&lt; sizeLog</c>
    /// using the deterministic stride scheme defined by the format spec. The result is a
    /// table_size-array where each cell contains the symbol index at that state.
    /// </summary>
    internal static ushort[] SpreadStateSymbols(int sizeLog, ReadOnlySpan<uint> symbolWeights)
    {
        uint tableSize = 1u << sizeLog;
        ulong totalWeight = 0;
        for (int i = 0; i < symbolWeights.Length; i++)
        {
            totalWeight += symbolWeights[i];
        }
        if (totalWeight != tableSize)
        {
            throw new InvalidDataException(
                $"Pco: ANS table size log {sizeLog} disagrees with total bin weight {totalWeight}");
        }

        var result = new ushort[tableSize];
        // Stride ≈ 3/5 of table_size, made odd so it is coprime with the power-of-two table_size.
        uint stride = (3u * tableSize) / 5u;
        if ((stride & 1) == 0)
        {
            stride += 1;
        }
        uint mask = tableSize - 1;
        uint step = 0;
        for (int s = 0; s < symbolWeights.Length; s++)
        {
            uint w = symbolWeights[s];
            for (uint k = 0; k < w; k++)
            {
                result[(stride * step) & mask] = (ushort)s;
                step++;
            }
        }
        return result;
    }
}
