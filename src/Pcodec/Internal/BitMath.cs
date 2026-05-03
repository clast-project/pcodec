// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

namespace Clast.Pcodec.Internal;

internal static class BitMath
{
    /// <summary>
    /// Returns floor(log2(x)). Caller must ensure x > 0; behavior with x == 0 is undefined.
    /// </summary>
    public static int FloorLog2(uint x)
    {
#if NET8_0_OR_GREATER
        return System.Numerics.BitOperations.Log2(x);
#else
        int n = 0;
        while ((x >>= 1) != 0)
        {
            n++;
        }
        return n;
#endif
    }
}
