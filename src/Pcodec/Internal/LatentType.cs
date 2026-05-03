// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;

namespace Clast.Pcodec.Internal;

/// <summary>
/// Width of a latent variable's stored value. Latents are unsigned integers of
/// 8/16/32/64 bits — the chunk's bin lower bounds, mode payloads, and offset
/// values all use one of these widths.
/// </summary>
internal enum LatentType : byte
{
    U8 = 0,
    U16 = 1,
    U32 = 2,
    U64 = 3,
}

internal static class LatentTypes
{
    /// <summary>The natural latent type used by a given <see cref="NumberType"/>.</summary>
    public static LatentType ForNumberType(NumberType numberType) => numberType switch
    {
        NumberType.UInt8 or NumberType.Int8 => LatentType.U8,
        NumberType.UInt16 or NumberType.Int16 or NumberType.Float16 => LatentType.U16,
        NumberType.UInt32 or NumberType.Int32 or NumberType.Float32 => LatentType.U32,
        NumberType.UInt64 or NumberType.Int64 or NumberType.Float64 => LatentType.U64,
        _ => throw new ArgumentOutOfRangeException(nameof(numberType), numberType, "unknown number type"),
    };

    public static int BitWidth(LatentType lt) => lt switch
    {
        LatentType.U8 => 8,
        LatentType.U16 => 16,
        LatentType.U32 => 32,
        LatentType.U64 => 64,
        _ => throw new ArgumentOutOfRangeException(nameof(lt), lt, "unknown latent type"),
    };

    /// <summary>Bit width of a bin's <c>offset_bits</c> field: <c>log2(BitWidth(lt)) + 1</c>.</summary>
    public static int OffsetBitsFieldWidth(LatentType lt) => lt switch
    {
        LatentType.U8 => 4,
        LatentType.U16 => 5,
        LatentType.U32 => 6,
        LatentType.U64 => 7,
        _ => throw new ArgumentOutOfRangeException(nameof(lt), lt, "unknown latent type"),
    };
}
