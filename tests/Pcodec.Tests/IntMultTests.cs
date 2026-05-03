// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Linq;
using Clast.Pcodec.Internal;
using Xunit;

namespace Clast.Pcodec.Tests;

/// <summary>
/// IntMult mode encoder tests. Calls the internal <see cref="Encoder"/> directly
/// since the public <c>Pco.Compress</c> doesn't yet expose mode selection.
/// </summary>
public sealed class IntMultTests
{
    private static byte[] EncodeIntMult<T>(T[] values, ulong multBase, int deltaOrder = 0) where T : unmanaged
    {
        NumberType numberType = ResolveNumberType<T>();
        LatentType latentType = LatentTypes.ForNumberType(numberType);

        var latents = new ulong[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            latents[i] = NumberToLatentBox(values[i], numberType);
        }

        return Encoder.Encode(latents, numberType, latentType, new Encoder.ChunkOptions
        {
            Mode = ModeVariant.IntMult,
            MultBase = multBase,
            ConsecutiveDeltaOrder = deltaOrder,
        });
    }

    private static NumberType ResolveNumberType<T>() where T : unmanaged
    {
        if (typeof(T) == typeof(int)) return NumberType.Int32;
        if (typeof(T) == typeof(long)) return NumberType.Int64;
        if (typeof(T) == typeof(uint)) return NumberType.UInt32;
        if (typeof(T) == typeof(ulong)) return NumberType.UInt64;
        if (typeof(T) == typeof(short)) return NumberType.Int16;
        if (typeof(T) == typeof(ushort)) return NumberType.UInt16;
        if (typeof(T) == typeof(sbyte)) return NumberType.Int8;
        if (typeof(T) == typeof(byte)) return NumberType.UInt8;
        throw new NotSupportedException($"unsupported type {typeof(T)}");
    }

    private static ulong NumberToLatentBox<T>(T value, NumberType numberType) where T : unmanaged
    {
        // Lazy: convert via the public API's path by constructing a 1-element
        // round-trip is overkill. For the integer types in these tests, the
        // signed→unsigned mapping is `(u)((s) ^ MIN_signed)`.
        return numberType switch
        {
            NumberType.Int32 => (ulong)(uint)(System.Runtime.CompilerServices.Unsafe.As<T, int>(ref value) ^ int.MinValue),
            NumberType.Int64 => (ulong)(System.Runtime.CompilerServices.Unsafe.As<T, long>(ref value) ^ long.MinValue),
            NumberType.UInt32 => System.Runtime.CompilerServices.Unsafe.As<T, uint>(ref value),
            NumberType.UInt64 => System.Runtime.CompilerServices.Unsafe.As<T, ulong>(ref value),
            NumberType.Int16 => (ulong)(uint)(ushort)(System.Runtime.CompilerServices.Unsafe.As<T, short>(ref value) ^ short.MinValue),
            NumberType.UInt16 => System.Runtime.CompilerServices.Unsafe.As<T, ushort>(ref value),
            NumberType.Int8 => (ulong)(byte)(System.Runtime.CompilerServices.Unsafe.As<T, sbyte>(ref value) ^ sbyte.MinValue),
            NumberType.UInt8 => System.Runtime.CompilerServices.Unsafe.As<T, byte>(ref value),
            _ => throw new NotSupportedException(),
        };
    }

    [Fact]
    public void U32_Multiples_Of_1000_RoundTrip()
    {
        var values = Enumerable.Range(0, 1000).Select(i => (uint)(i * 1000)).ToArray();
        byte[] encoded = EncodeIntMult(values, 1000UL);
        uint[] decoded = Pco.Decompress<uint>(encoded);
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void I64_Multiples_Of_7_RoundTrip()
    {
        // Mix of positive and negative multiples of 7.
        var values = Enumerable.Range(-500, 1000).Select(i => (long)i * 7).ToArray();
        byte[] encoded = EncodeIntMult(values, 7UL);
        long[] decoded = Pco.Decompress<long>(encoded);
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void U64_With_Noisy_Multiples_Of_100_RoundTrip()
    {
        var rng = new Random(Seed: 7);
        var values = new ulong[500];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = (ulong)(i * 100) + (ulong)rng.Next(0, 100);
        }
        byte[] encoded = EncodeIntMult(values, 100UL);
        ulong[] decoded = Pco.Decompress<ulong>(encoded);
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void IntMult_With_Delta_RoundTrip()
    {
        // Ascending multiples of 1000 — IntMult quotients are themselves
        // ascending so Consecutive(1) on the primary should compress further.
        var values = Enumerable.Range(0, 500).Select(i => (long)i * 1000).ToArray();
        byte[] encoded = EncodeIntMult(values, 1000UL, deltaOrder: 1);
        long[] decoded = Pco.Decompress<long>(encoded);
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void IntMult_Beats_Classic_On_Multiples_Of_Big_Base()
    {
        // 1000 random values each = small_int * 1_000_000 — Classic must encode
        // all 32 bits per number; IntMult sees 1000 small mults + zero adjs.
        var rng = new Random(Seed: 42);
        var values = new uint[1000];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = (uint)rng.Next(0, 1000) * 1_000_000U;
        }
        byte[] classicEncoded = Pco.Compress<uint>(values, new CompressOptions { FixedDeltaOrder = 0 });
        byte[] intMultEncoded = EncodeIntMult(values, 1_000_000UL);
        Assert.True(intMultEncoded.Length * 2 < classicEncoded.Length,
            $"Expected IntMult to beat Classic by 2x: classic={classicEncoded.Length}, intMult={intMultEncoded.Length}");
    }
}
