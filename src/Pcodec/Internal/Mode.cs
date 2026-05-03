// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

namespace Clast.Pcodec.Internal;

/// <summary>Tag of <see cref="Mode"/>.</summary>
internal enum ModeVariant : byte
{
    Classic = 0,
    IntMult = 1,
    FloatMult = 2,
    FloatQuant = 3,
    Dict = 4,
}

/// <summary>
/// The chunk's <i>mode</i> — the formula used to split numbers into latent variables.
/// </summary>
internal struct Mode
{
    public ModeVariant Variant;

    /// <summary>Base value for IntMult/FloatMult (latent-typed; widened to ulong).</summary>
    public ulong MultBase;

    /// <summary>k for FloatQuant.</summary>
    public int FloatQuantK;

    /// <summary>Dict mode: array of <c>n_unique</c> latent-typed values (widened to ulong).</summary>
    public ulong[]? DictValues;

    /// <summary>The latent type of the primary latent variable for this mode.</summary>
    public LatentType PrimaryLatentType(LatentType numberLatentType) => Variant switch
    {
        ModeVariant.Dict => LatentType.U32,
        _ => numberLatentType,
    };

    /// <summary>The latent type of the secondary latent variable, or null if there is none.</summary>
    public LatentType? SecondaryLatentType(LatentType numberLatentType) => Variant switch
    {
        ModeVariant.Classic or ModeVariant.Dict => null,
        _ => numberLatentType,
    };
}
