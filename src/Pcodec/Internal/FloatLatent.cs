// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Runtime.CompilerServices;

namespace Clast.Pcodec.Internal;

/// <summary>
/// Bit-level helpers for pco's monotonic float latent ordering and the related
/// int-float latent map used by FloatMult mode.
/// </summary>
/// <remarks>
/// <para>
/// <b>to_latent_ordered</b> rearranges IEEE-754 bits so that integer comparison
/// of the latents agrees with float order: positive floats land in the upper
/// half of the latent range, negatives in the lower, with -0 just below +0 and
/// NaNs at the extremes.
/// </para>
/// <para>
/// <b>int_float_to_latent</b> maps an integer-valued float (e.g., the
/// multiplier in FloatMult mode) onto a contiguous unsigned latent range so
/// binner sees a small, dense distribution: <c>0.0 → MID</c>, positive integers
/// climb up from MID, negatives climb down. For magnitudes below
/// <c>2^MANTISSA_DIGITS</c> the latent is just the integer; above that, the
/// latent walks the IEEE bit pattern (which is dense in float-representable
/// integers for those exponents).
/// </para>
/// </remarks>
internal static class FloatLatent
{
    private const uint MidU32 = 0x8000_0000u;
    private const ulong MidU64 = 0x8000_0000_0000_0000UL;
    private const uint MantissaPlus1F32 = 1u << 24;   // 2^MANTISSA_DIGITS for f32
    private const ulong MantissaPlus1F64 = 1UL << 53; // 2^MANTISSA_DIGITS for f64

    // ---------- to_latent_ordered ----------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ToLatentOrderedF32(float x)
    {
        uint mem = SingleToUInt32Bits(x);
        return (mem & MidU32) != 0 ? ~mem : mem ^ MidU32;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ToLatentOrderedF64(double x)
    {
        ulong mem = DoubleToUInt64Bits(x);
        return (mem & MidU64) != 0 ? ~mem : mem ^ MidU64;
    }

    // ---------- from_latent_ordered ----------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float FromLatentOrderedF32(uint l)
    {
        uint bits = (l & MidU32) != 0 ? l ^ MidU32 : ~l;
        return UInt32BitsToSingle(bits);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double FromLatentOrderedF64(ulong l)
    {
        ulong bits = (l & MidU64) != 0 ? l ^ MidU64 : ~l;
        return UInt64BitsToDouble(bits);
    }

    // ---------- int_float_from_latent ----------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float IntFloatFromLatentF32(uint l)
    {
        bool negative;
        uint absInt;
        if (l >= MidU32)
        {
            negative = false;
            absInt = l - MidU32;
        }
        else
        {
            negative = true;
            absInt = MidU32 - 1 - l;
        }
        float absFloat;
        if (absInt < MantissaPlus1F32)
        {
            absFloat = absInt;
        }
        else
        {
            uint baseBits = SingleToUInt32Bits((float)MantissaPlus1F32);
            uint bits = baseBits + (absInt - MantissaPlus1F32);
            absFloat = UInt32BitsToSingle(bits);
        }
        return negative ? -absFloat : absFloat;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double IntFloatFromLatentF64(ulong l)
    {
        bool negative;
        ulong absInt;
        if (l >= MidU64)
        {
            negative = false;
            absInt = l - MidU64;
        }
        else
        {
            negative = true;
            absInt = MidU64 - 1 - l;
        }
        double absFloat;
        if (absInt < MantissaPlus1F64)
        {
            absFloat = absInt;
        }
        else
        {
            ulong baseBits = DoubleToUInt64Bits((double)MantissaPlus1F64);
            ulong bits = baseBits + (absInt - MantissaPlus1F64);
            absFloat = UInt64BitsToDouble(bits);
        }
        return negative ? -absFloat : absFloat;
    }

    // ---------- int_float_to_latent (inverse of int_float_from_latent) ----------

    /// <summary>
    /// Inverse of <see cref="IntFloatFromLatentF32"/>. The input must be a
    /// finite, integer-valued f32 (e.g., the result of <c>round(x)</c>).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint IntFloatToLatentF32(float x)
    {
        bool negative = SingleToUInt32Bits(x) >> 31 == 1; // captures -0.0
        float absFloat = negative ? -x : x;
        uint absInt;
        if (absFloat < MantissaPlus1F32)
        {
            absInt = (uint)absFloat;
        }
        else
        {
            uint bits = SingleToUInt32Bits(absFloat);
            uint baseBits = SingleToUInt32Bits((float)MantissaPlus1F32);
            absInt = bits - baseBits + MantissaPlus1F32;
        }
        return negative ? MidU32 - 1 - absInt : absInt + MidU32;
    }

    /// <summary>
    /// Inverse of <see cref="IntFloatFromLatentF64"/>. The input must be a
    /// finite, integer-valued f64 (e.g., the result of <c>round(x)</c>).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong IntFloatToLatentF64(double x)
    {
        bool negative = DoubleToUInt64Bits(x) >> 63 == 1; // captures -0.0
        double absFloat = negative ? -x : x;
        ulong absInt;
        if (absFloat < MantissaPlus1F64)
        {
            absInt = (ulong)absFloat;
        }
        else
        {
            ulong bits = DoubleToUInt64Bits(absFloat);
            ulong baseBits = DoubleToUInt64Bits((double)MantissaPlus1F64);
            absInt = bits - baseBits + MantissaPlus1F64;
        }
        return negative ? MidU64 - 1 - absInt : absInt + MidU64;
    }

    // ---------- bit-cast helpers (BitConverter.* equivalents that work on netstandard2.0) ----------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint SingleToUInt32Bits(float x) => Unsafe.As<float, uint>(ref x);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float UInt32BitsToSingle(uint x) => Unsafe.As<uint, float>(ref x);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong DoubleToUInt64Bits(double x) => Unsafe.As<double, ulong>(ref x);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double UInt64BitsToDouble(ulong x) => Unsafe.As<ulong, double>(ref x);
}
