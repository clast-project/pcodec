// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;

namespace Clast.Pcodec.Internal;

/// <summary>Tag of <see cref="DeltaEncoding"/>.</summary>
internal enum DeltaEncodingVariant : byte
{
    NoOp = 0,
    Consecutive = 1,
    Lookback = 2,
    Conv1 = 3,
}

/// <summary>The chunk's delta encoding configuration.</summary>
internal struct DeltaEncoding
{
    public DeltaEncodingVariant Variant;

    /// <summary>Consecutive: delta order in [1, 7].</summary>
    public int Order;

    /// <summary>Consecutive / Lookback: whether the secondary latent var is delta-encoded too.</summary>
    public bool SecondaryUsesDelta;

    /// <summary>Lookback: log2 of the window size, in [1, 32].</summary>
    public int LookbackWindowNLog;

    /// <summary>Lookback: log2 of the explicit-state size, in [0, LookbackWindowNLog].</summary>
    public int LookbackStateNLog;

    /// <summary>Conv1: quantization in [0, MAX_CONV1_DELTA_QUANTIZATION].</summary>
    public int Conv1Quantization;

    /// <summary>Conv1: 64-bit signed bias.</summary>
    public long Conv1Bias;

    /// <summary>Conv1: 32-bit signed weights, length in [1, 32].</summary>
    public int[]? Conv1Weights;

    /// <summary>True if this delta encoding has its own latent variable (Lookback only).</summary>
    public bool HasDeltaLatentVar => Variant == DeltaEncodingVariant.Lookback;

    /// <summary>The latent type of the delta latent variable (only valid if <see cref="HasDeltaLatentVar"/>).</summary>
    public LatentType DeltaLatentType => Variant == DeltaEncodingVariant.Lookback
        ? LatentType.U32
        : throw new InvalidOperationException("DeltaLatentType is only defined for Lookback delta encoding");

    /// <summary>Number of latent values stored per state; used by page-meta sizing.</summary>
    public int NLatentsPerState => Variant switch
    {
        DeltaEncodingVariant.NoOp => 0,
        DeltaEncodingVariant.Consecutive => Order,
        DeltaEncodingVariant.Lookback => 1 << LookbackStateNLog,
        DeltaEncodingVariant.Conv1 => Conv1Weights!.Length,
        _ => throw new InvalidOperationException("unknown DeltaEncoding variant"),
    };
}
