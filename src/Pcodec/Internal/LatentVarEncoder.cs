// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;

namespace Clast.Pcodec.Internal;

/// <summary>
/// Encoder state for one latent variable: builds bins, runs ANS encoding, and
/// writes the per-var chunk-meta / page-meta / page-body sections.
/// </summary>
/// <remarks>
/// The latents passed in are <i>post-delta</i> (i.e., the values that go through
/// binning and ANS). Delta moments live on the caller, since they are written
/// alongside the page meta and are part of the per-var page metadata block but
/// not bin-encoded.
/// </remarks>
internal sealed class LatentVarEncoder
{
    /// <summary>The bins used by this var (with quantized weights).</summary>
    public Bin[] Bins { get; }

    /// <summary>Per-element bin index, parallel to the post-delta latents.</summary>
    public int[] BinIndices { get; }

    /// <summary>log2 of the ANS table size after quantization.</summary>
    public int SizeLog { get; }

    /// <summary>This var's latent type (determines lower/offset field widths).</summary>
    public LatentType LatentType { get; }

    public int LatentBits { get; }

    /// <summary>Number of post-delta latents (== bin/ANS-encoded body length).</summary>
    public int NPostDelta => _latents.Length;

    /// <summary>Delta moments to write to page meta (length == delta_state_size). Empty for NoOp.</summary>
    public ulong[] DeltaMoments { get; }

    private readonly ulong[] _latents;
    private readonly (uint val, byte bits)[] _bitsPerElement;
    private readonly uint[] _finalStateIdxs;

    public LatentVarEncoder(ulong[] postDeltaLatents, ulong[] deltaMoments, LatentType latentType)
    {
        _latents = postDeltaLatents;
        DeltaMoments = deltaMoments;
        LatentType = latentType;
        LatentBits = LatentTypes.BitWidth(latentType);

        if (_latents.Length == 0)
        {
            // Trivial single-bin / no-body case. Still need a valid ANS encoder
            // for the (zero-length) reverse loop and final-state computation.
            Bins = new[] { new Bin { Weight = 1, Lower = 0, OffsetBits = 0 } };
            BinIndices = Array.Empty<int>();
            SizeLog = 0;
            var trivialWeights = new uint[] { 1 };
            var trivialSymbols = new ushort[] { 0 };
            var trivialEncoder = AnsEncoder.Build(0, trivialWeights, trivialSymbols);
            _bitsPerElement = Array.Empty<(uint, byte)>();
            _finalStateIdxs = new uint[Constants.AnsInterleaving];
            for (int k = 0; k < Constants.AnsInterleaving; k++)
            {
                _finalStateIdxs[k] = trivialEncoder.DefaultState - (uint)trivialEncoder.TableSize;
            }
            return;
        }

        // Bin selection + weight quantization.
        int estimatedAnsSizeLog;
        (Bins, BinIndices, estimatedAnsSizeLog) = BinSelection.Select(_latents, LatentBits);
        int[] counts = new int[Bins.Length];
        for (int i = 0; i < Bins.Length; i++) counts[i] = (int)Bins[i].Weight;
        (SizeLog, var weights) = BinSelection.QuantizeWeights(counts, _latents.Length, estimatedAnsSizeLog);
        for (int i = 0; i < Bins.Length; i++) Bins[i].Weight = weights[i];

        var stateSymbols = AnsDecoder.SpreadStateSymbols(SizeLog, weights);
        var ansEncoder = AnsEncoder.Build(SizeLog, weights, stateSymbols);

        // ANS encode in REVERSE element order; buffer per-element renorm bits.
        _bitsPerElement = new (uint val, byte bits)[_latents.Length];
        Span<uint> ansStates = stackalloc uint[Constants.AnsInterleaving];
        for (int k = 0; k < Constants.AnsInterleaving; k++) ansStates[k] = ansEncoder.DefaultState;
        for (int i = _latents.Length - 1; i >= 0; i--)
        {
            int slot = i & 3;
            (uint newState, int rb) = ansEncoder.Encode(ansStates[slot], BinIndices[i]);
            _bitsPerElement[i] = (ansStates[slot], (byte)rb);
            ansStates[slot] = newState;
        }
        _finalStateIdxs = new uint[Constants.AnsInterleaving];
        for (int k = 0; k < Constants.AnsInterleaving; k++)
        {
            _finalStateIdxs[k] = ansStates[k] - (uint)ansEncoder.TableSize;
        }
    }

    /// <summary>Writes this var's chunk-metadata block (ans_size_log, n_bins, bins).</summary>
    public void WriteChunkMeta(BitWriter w)
    {
        w.WriteBitsFromUInt64Up57((ulong)SizeLog, Constants.BitsToEncodeAnsSizeLog);
        w.WriteBitsFromUInt64Up57((ulong)Bins.Length, Constants.BitsToEncodeNBins);
        int offsetBitsFieldWidth = LatentTypes.OffsetBitsFieldWidth(LatentType);
        for (int i = 0; i < Bins.Length; i++)
        {
            // weight is stored as `weight - 1` in ans_size_log bits; for sizeLog=0 no bits are emitted.
            if (SizeLog > 0)
            {
                w.WriteBitsFromUInt64Up57(Bins[i].Weight - 1, SizeLog);
            }
            w.WriteBitsFromUInt64(Bins[i].Lower, LatentBits);
            w.WriteBitsFromUInt64Up57((ulong)Bins[i].OffsetBits, offsetBitsFieldWidth);
        }
    }

    /// <summary>Writes this var's page-meta entry (delta state, then ANS final state idxs).</summary>
    public void WritePageMeta(BitWriter w)
    {
        for (int i = 0; i < DeltaMoments.Length; i++)
        {
            w.WriteBitsFromUInt64(DeltaMoments[i], LatentBits);
        }
        if (SizeLog > 0)
        {
            for (int k = 0; k < Constants.AnsInterleaving; k++)
            {
                w.WriteBitsFromUInt64Up57(_finalStateIdxs[k], SizeLog);
            }
        }
    }

    /// <summary>Writes one batch of body data (ANS renorm bits, then offsets).</summary>
    public void WriteBatchBody(BitWriter w, int batchStart, int batchEnd)
    {
        // ANS renorm bits.
        for (int i = batchStart; i < batchEnd; i++)
        {
            (uint val, byte rb) = _bitsPerElement[i];
            if (rb > 0)
            {
                w.WriteBitsFromUInt64Up57(val & ((1UL << rb) - 1UL), rb);
            }
        }
        // Offsets.
        for (int i = batchStart; i < batchEnd; i++)
        {
            int binIdx = BinIndices[i];
            ref Bin b = ref Bins[binIdx];
            if (b.OffsetBits > 0)
            {
                ulong offset = _latents[i] - b.Lower;
                w.WriteBitsFromUInt64(offset, b.OffsetBits);
            }
        }
    }
}
