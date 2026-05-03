// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.IO;
using System.Runtime.CompilerServices;

namespace Clast.Pcodec.Internal;

/// <summary>
/// Per-element conversions between user-facing number types and pco's internal
/// unsigned <c>latent_ordered</c> representation, plus mode-aware joins for the
/// decoder. Shared between the one-shot <see cref="Pco"/> entry points and the
/// streaming <see cref="PcoReader{T}"/>/<see cref="PcoWriter{T}"/>.
/// </summary>
internal static class NumberLatent
{
    /// <summary>Map a CLR number type to its pco <see cref="NumberType"/> tag.</summary>
    public static NumberType ResolveNumberType<T>() where T : unmanaged
    {
        if (typeof(T) == typeof(byte)) return NumberType.UInt8;
        if (typeof(T) == typeof(sbyte)) return NumberType.Int8;
        if (typeof(T) == typeof(ushort)) return NumberType.UInt16;
        if (typeof(T) == typeof(short)) return NumberType.Int16;
        if (typeof(T) == typeof(uint)) return NumberType.UInt32;
        if (typeof(T) == typeof(int)) return NumberType.Int32;
        if (typeof(T) == typeof(ulong)) return NumberType.UInt64;
        if (typeof(T) == typeof(long)) return NumberType.Int64;
        if (typeof(T) == typeof(float)) return NumberType.Float32;
        if (typeof(T) == typeof(double)) return NumberType.Float64;
#if NET5_0_OR_GREATER
        if (typeof(T) == typeof(Half)) return NumberType.Float16;
#endif
        throw new NotSupportedException(
            $"Pco: number type {typeof(T).Name} not supported in this build");
    }

    /// <summary>
    /// Forward map: number → unsigned latent in pco's monotonic ordering.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong NumberToLatent<T>(T value) where T : unmanaged
    {
        if (typeof(T) == typeof(byte))
        {
            return Unsafe.As<T, byte>(ref value);
        }
        if (typeof(T) == typeof(sbyte))
        {
            sbyte v = Unsafe.As<T, sbyte>(ref value);
            return unchecked((ulong)(byte)(v + 0x80));
        }
        if (typeof(T) == typeof(ushort))
        {
            return Unsafe.As<T, ushort>(ref value);
        }
        if (typeof(T) == typeof(short))
        {
            short v = Unsafe.As<T, short>(ref value);
            return unchecked((ulong)(ushort)(v + 0x8000));
        }
        if (typeof(T) == typeof(uint))
        {
            return Unsafe.As<T, uint>(ref value);
        }
        if (typeof(T) == typeof(int))
        {
            int v = Unsafe.As<T, int>(ref value);
            return unchecked((ulong)(uint)(v + int.MinValue));
        }
        if (typeof(T) == typeof(ulong))
        {
            return Unsafe.As<T, ulong>(ref value);
        }
        if (typeof(T) == typeof(long))
        {
            long v = Unsafe.As<T, long>(ref value);
            return unchecked((ulong)(v + long.MinValue));
        }
        if (typeof(T) == typeof(float))
        {
            return FloatLatent.ToLatentOrderedF32(Unsafe.As<T, float>(ref value));
        }
        if (typeof(T) == typeof(double))
        {
            return FloatLatent.ToLatentOrderedF64(Unsafe.As<T, double>(ref value));
        }
#if NET5_0_OR_GREATER
        if (typeof(T) == typeof(Half))
        {
            Half v = Unsafe.As<T, Half>(ref value);
            ushort bits = Unsafe.As<Half, ushort>(ref v);
            return (bits & 0x8000) != 0 ? (ulong)(ushort)~bits : (ulong)(ushort)(bits ^ 0x8000);
        }
#endif
        throw new NotSupportedException(
            $"Pco: number→latent conversion not implemented for {typeof(T).Name}");
    }

    /// <summary>
    /// Reverse map: unsigned latent → number. For floats, latents with high bit
    /// set encode positives (XOR off the bit); cleared encodes negatives (NOT).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T LatentToNumber<T>(ulong latent) where T : unmanaged
    {
        if (typeof(T) == typeof(byte))
        {
            byte v = (byte)latent;
            return Unsafe.As<byte, T>(ref v);
        }
        if (typeof(T) == typeof(sbyte))
        {
            sbyte v = unchecked((sbyte)(latent + 0x80UL));
            return Unsafe.As<sbyte, T>(ref v);
        }
        if (typeof(T) == typeof(ushort))
        {
            ushort v = (ushort)latent;
            return Unsafe.As<ushort, T>(ref v);
        }
        if (typeof(T) == typeof(short))
        {
            short v = unchecked((short)(latent + 0x8000UL));
            return Unsafe.As<short, T>(ref v);
        }
        if (typeof(T) == typeof(uint))
        {
            uint v = (uint)latent;
            return Unsafe.As<uint, T>(ref v);
        }
        if (typeof(T) == typeof(int))
        {
            int v = unchecked((int)(latent + 0x8000_0000UL));
            return Unsafe.As<int, T>(ref v);
        }
        if (typeof(T) == typeof(ulong))
        {
            return Unsafe.As<ulong, T>(ref latent);
        }
        if (typeof(T) == typeof(long))
        {
            long v = unchecked((long)(latent + 0x8000_0000_0000_0000UL));
            return Unsafe.As<long, T>(ref v);
        }
        if (typeof(T) == typeof(float))
        {
            float v = FloatLatent.FromLatentOrderedF32((uint)latent);
            return Unsafe.As<float, T>(ref v);
        }
        if (typeof(T) == typeof(double))
        {
            double v = FloatLatent.FromLatentOrderedF64(latent);
            return Unsafe.As<double, T>(ref v);
        }
#if NET5_0_OR_GREATER
        if (typeof(T) == typeof(Half))
        {
            ushort l = (ushort)latent;
            ushort bits = (l & 0x8000) != 0
                ? (ushort)(l ^ 0x8000)
                : (ushort)~l;
            Half v = Unsafe.As<ushort, Half>(ref bits);
            return Unsafe.As<Half, T>(ref v);
        }
#endif
        throw new NotSupportedException(
            $"Pco: latent→number conversion not implemented for {typeof(T).Name}");
    }

    /// <summary>
    /// Combine the per-element primary and secondary latents into a single
    /// <c>latent_ordered</c> value per the chunk's mode formula.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong JoinLatents<T>(
        ModeVariant mode,
        ulong primary,
        ulong secondary,
        ulong multBase,
        int floatQuantK,
        ulong[]? dictValues,
        ulong latentMask) where T : unmanaged
    {
        switch (mode)
        {
            case ModeVariant.Classic:
                return primary;

            case ModeVariant.IntMult:
                return ((primary * multBase) + secondary) & latentMask;

            case ModeVariant.FloatMult:
                return JoinFloatMult<T>(primary, secondary, multBase);

            case ModeVariant.FloatQuant:
                return JoinFloatQuant<T>(primary, secondary, floatQuantK);

            case ModeVariant.Dict:
                if (primary >= (ulong)dictValues!.Length)
                {
                    throw new InvalidDataException(
                        $"Pco: Dict primary index {primary} out of range [0, {dictValues.Length})");
                }
                return dictValues[primary];

            default:
                throw new NotSupportedException($"Pco: mode {mode} is not yet supported");
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong JoinFloatMult<T>(ulong primaryMult, ulong adj, ulong baseLatent) where T : unmanaged
    {
        if (typeof(T) == typeof(float))
        {
            float mult = FloatLatent.IntFloatFromLatentF32((uint)primaryMult);
            float baseF = FloatLatent.FromLatentOrderedF32((uint)baseLatent);
            float unadjusted = mult * baseF;
            uint unadjOrdered = FloatLatent.ToLatentOrderedF32(unadjusted);
            uint combined = unadjOrdered + (uint)adj;
            return combined ^ 0x8000_0000u;
        }
        if (typeof(T) == typeof(double))
        {
            double mult = FloatLatent.IntFloatFromLatentF64(primaryMult);
            double baseD = FloatLatent.FromLatentOrderedF64(baseLatent);
            double unadjusted = mult * baseD;
            ulong unadjOrdered = FloatLatent.ToLatentOrderedF64(unadjusted);
            ulong combined = unadjOrdered + adj;
            return combined ^ 0x8000_0000_0000_0000UL;
        }
        throw new NotSupportedException($"Pco: FloatMult requires a float type; got {typeof(T).Name}");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong JoinFloatQuant<T>(ulong primary, ulong secondary, int k) where T : unmanaged
    {
        if (typeof(T) == typeof(float))
        {
            uint shifted = (uint)primary << k;
            uint adj = shifted >= 0x8000_0000u
                ? (uint)secondary
                : ((1u << k) - 1u - (uint)secondary);
            return shifted + adj;
        }
        if (typeof(T) == typeof(double))
        {
            ulong shifted = primary << k;
            ulong adj = shifted >= 0x8000_0000_0000_0000UL
                ? secondary
                : ((1UL << k) - 1UL - secondary);
            return shifted + adj;
        }
        throw new NotSupportedException($"Pco: FloatQuant requires a float type; got {typeof(T).Name}");
    }
}
