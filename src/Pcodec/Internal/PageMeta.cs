// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

namespace Clast.Pcodec.Internal;

/// <summary>
/// Per-latent-var part of a page's metadata: pre-populated delta state values
/// plus the four "final" tANS state indices used to seed the per-batch decoder.
/// </summary>
internal struct PageLatentVarMeta
{
    /// <summary>Delta-state values, latent-typed (widened to ulong). Length = n_latents_per_state.</summary>
    public ulong[] DeltaState;

    /// <summary>Four interleaved tANS state indices (each in [0, table_size)).</summary>
    public uint[] AnsFinalStateIdxs;
}

/// <summary>
/// One page's metadata block. In the standalone format each chunk has exactly
/// one page, so this is also "per-chunk page metadata".
/// </summary>
internal struct PageMeta
{
    public PageLatentVarMeta? DeltaLatentVar;
    public PageLatentVarMeta PrimaryLatentVar;
    public PageLatentVarMeta? SecondaryLatentVar;
}

internal static class PageMetaParser
{
    public static PageMeta Read(ref BitReader reader, in ChunkMeta chunkMeta)
    {
        PageLatentVarMeta? deltaLv = null;
        if (chunkMeta.DeltaLatentVar.HasValue)
        {
            // The delta latent var is itself never delta-encoded recursively, so its
            // n_latents_per_state is 0.
            deltaLv = ReadLatentVarMeta(ref reader, chunkMeta.DeltaLatentVar.Value, nLatentsPerState: 0);
        }

        int primaryNLatents = chunkMeta.DeltaEncoding.NLatentsPerState;
        var primary = ReadLatentVarMeta(ref reader, chunkMeta.PrimaryLatentVar, primaryNLatents);

        PageLatentVarMeta? secondaryLv = null;
        if (chunkMeta.SecondaryLatentVar.HasValue)
        {
            int secondaryNLatents = chunkMeta.DeltaEncoding.SecondaryUsesDelta ? primaryNLatents : 0;
            secondaryLv = ReadLatentVarMeta(ref reader, chunkMeta.SecondaryLatentVar.Value, secondaryNLatents);
        }

        reader.DrainEmptyByte("end of page metadata");

        return new PageMeta
        {
            DeltaLatentVar = deltaLv,
            PrimaryLatentVar = primary,
            SecondaryLatentVar = secondaryLv,
        };
    }

    private static PageLatentVarMeta ReadLatentVarMeta(
        ref BitReader reader,
        ChunkLatentVarMeta chunkLatentVar,
        int nLatentsPerState)
    {
        int latentBits = LatentTypes.BitWidth(chunkLatentVar.LatentType);

        var deltaState = nLatentsPerState == 0 ? System.Array.Empty<ulong>() : new ulong[nLatentsPerState];
        for (int i = 0; i < nLatentsPerState; i++)
        {
            deltaState[i] = reader.ReadBitsToUInt64(latentBits);
        }

        var ansFinal = new uint[Constants.AnsInterleaving];
        for (int i = 0; i < Constants.AnsInterleaving; i++)
        {
            ansFinal[i] = chunkLatentVar.AnsSizeLog == 0
                ? 0u
                : reader.ReadBitsToUInt32(chunkLatentVar.AnsSizeLog);
        }

        return new PageLatentVarMeta
        {
            DeltaState = deltaState,
            AnsFinalStateIdxs = ansFinal,
        };
    }
}
