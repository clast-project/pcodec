// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

namespace Clast.Pcodec.Internal;

/// <summary>
/// One bin in the chunk's bin distribution. Bins partition the latent value
/// space into ranges; each latent is encoded as <c>(bin_index, offset)</c>
/// where <c>offset_bits</c> is shared by all latents in the bin.
/// </summary>
internal struct Bin
{
    /// <summary>tANS weight (the on-wire field is <c>weight - 1</c> stored in <c>ans_size_log</c> bits).</summary>
    public uint Weight;

    /// <summary>Lower bound of this bin's numerical range (latent-typed, widened to ulong).</summary>
    public ulong Lower;

    /// <summary>Bit width of the offset field for latents in this bin, in [0, latent_bits].</summary>
    public int OffsetBits;
}

/// <summary>
/// Metadata for a single latent variable's binning + tANS distribution within a chunk.
/// Read once per (delta?, primary, secondary?) latent variable in chunk metadata.
/// </summary>
internal struct ChunkLatentVarMeta
{
    /// <summary>log2 of the tANS table size, in [0, 14].</summary>
    public int AnsSizeLog;

    /// <summary>Width of the latent values these bins describe.</summary>
    public LatentType LatentType;

    /// <summary>The bins themselves, in stream order.</summary>
    public Bin[] Bins;
}
