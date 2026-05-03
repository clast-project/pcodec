// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.IO;
using System.Linq;
using Xunit;

namespace Clast.Pcodec.Tests.Fixtures;

/// <summary>
/// Round-trip the bench fixtures (large, on-disk) just to confirm we can decode
/// them outside the benchmark harness.
/// </summary>
public sealed class BenchFixtureTests
{
    private const string FixturesDir =
        @"D:\src\pcodec\bench\Pcodec.Bench\Fixtures";

    private static byte[] LoadOrSkip(string name)
    {
        var path = Path.Combine(FixturesDir, name);
        if (!File.Exists(path))
        {
            return null!;
        }
        return File.ReadAllBytes(path);
    }

    [Fact]
    public void I32_Ascending_100k_Auto()
    {
        byte[] bytes = LoadOrSkip("i32_ascending_100k_auto.pco");
        if (bytes is null) return;
        int[] result = Pco.Decompress<int>(bytes);
        Assert.Equal(100_000, result.Length);
        for (int i = 0; i < result.Length; i++)
        {
            Assert.Equal(i, result[i]);
        }
    }

    [Fact]
    public void I64_Ascending_1M_Auto()
    {
        byte[] bytes = LoadOrSkip("i64_ascending_1m_auto.pco");
        if (bytes is null) return;
        long[] result = Pco.Decompress<long>(bytes);
        Assert.Equal(1_000_000, result.Length);
        for (int i = 0; i < result.Length; i++)
        {
            Assert.Equal((long)i, result[i]);
        }
    }
}
