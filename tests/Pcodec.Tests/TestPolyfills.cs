// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Clast.Pcodec.Tests;

/// <summary>
/// Polyfills for APIs that aren't available on net472 (the framework we use to
/// exercise the netstandard2.0 build of Clast.Pcodec). Each helper either calls
/// the native API (modern frameworks) or implements the same semantics with
/// <see cref="Unsafe.As{TFrom,TTo}"/> bit-casts on net472.
/// </summary>
internal static class TestPolyfills
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SingleToInt32Bits(float x) =>
#if NET5_0_OR_GREATER
        BitConverter.SingleToInt32Bits(x);
#else
        unchecked((int)Unsafe.As<float, uint>(ref x));
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Int32BitsToSingle(int x) =>
#if NET5_0_OR_GREATER
        BitConverter.Int32BitsToSingle(x);
#else
        Unsafe.As<int, float>(ref x);
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double UInt64BitsToDouble(ulong x) =>
#if NET6_0_OR_GREATER
        BitConverter.UInt64BitsToDouble(x);
#else
        Unsafe.As<ulong, double>(ref x);
#endif

#if NET5_0_OR_GREATER
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static short HalfToInt16Bits(Half x) => BitConverter.HalfToInt16Bits(x);
#endif

    /// <summary>
    /// Parse a hex pair to a byte. <see cref="byte.Parse(ReadOnlySpan{char}, NumberStyles, IFormatProvider)"/>
    /// isn't on net472, so we fall back to allocating a 2-char string.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte ParseHexByte(string hex, int offset)
    {
#if NETCOREAPP2_1_OR_GREATER || NET5_0_OR_GREATER
        return byte.Parse(hex.AsSpan(offset, 2), NumberStyles.HexNumber);
#else
        return byte.Parse(hex.Substring(offset, 2), NumberStyles.HexNumber);
#endif
    }

    /// <summary>
    /// Split on a single char with options. <see cref="string.Split(char, StringSplitOptions)"/>
    /// is .NET Core 2.0+; net472 only has the array overload.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string[] SplitChar(string s, char sep, StringSplitOptions options)
    {
#if NETCOREAPP2_0_OR_GREATER || NET5_0_OR_GREATER
        return s.Split(sep, options);
#else
        return s.Split(new[] { sep }, options);
#endif
    }
}
