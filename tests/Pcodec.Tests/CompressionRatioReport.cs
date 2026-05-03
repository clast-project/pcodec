// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace Clast.Pcodec.Tests;

/// <summary>
/// Snapshot of compression ratios for a few representative inputs, comparing
/// our encoder to the Rust reference's <c>simple_compress</c> output for the
/// same data (read from the bench fixtures directory). Not strictly an
/// assertion; the test always passes but prints a comparison table to xUnit
/// stdout for visibility.
/// </summary>
public sealed class CompressionRatioReport
{
    private readonly ITestOutputHelper _out;

    public CompressionRatioReport(ITestOutputHelper output)
    {
        _out = output;
    }

    private static long RustSize(string name)
    {
        var path = Path.Combine(@"D:\src\pcodec\bench\Pcodec.Bench\Fixtures", name + ".pco");
        return File.Exists(path) ? new FileInfo(path).Length : -1;
    }

    [Fact]
    public void Report()
    {
        _out.WriteLine($"{"case",-40} {"raw bytes",10} {"ours",10} {"ours%",8} {"rust",10} {"rust%",8} {"ratio",8}");
        _out.WriteLine(new string('-', 100));

        // All calls below use the auto-picker (default). Numbers should land at
        // or near where explicit-order calls landed before the picker existed.
        Report("i32 ascending 100k (auto)", 100_000 * 4,
            Pco.Compress<int>(Enumerable.Range(0, 100_000).ToArray()),
            RustSize("i32_ascending_100k_auto"));

        Report("i64 ascending 1M (auto)", 1_000_000 * 8,
            Pco.Compress<long>(Enumerable.Range(0, 1_000_000).Select(i => (long)i).ToArray()),
            RustSize("i64_ascending_1m_auto"));

        // Truly random — i * golden_ratio is deceptively compressible (deltas
        // are constant) so auto picks order=1 and gets near-zero body.
        var rng = new Random(42);
        var randomU32 = new uint[100_000];
        for (int i = 0; i < randomU32.Length; i++) randomU32[i] = (uint)rng.Next();
        Report("u32 random 100k (auto, uncompressible)", 100_000 * 4,
            Pco.Compress<uint>(randomU32),
            RustSize("u32_random_100k_classic"));

        Report("f64 sine 100k (auto)", 100_000 * 8,
            Pco.Compress<double>(Enumerable.Range(0, 100_000).Select(i => Math.Sin(i * 0.01)).ToArray()),
            RustSize("f64_sine_100k_auto"));

        Report("i64 quadratic 100k (auto)", 100_000 * 8,
            Pco.Compress<long>(Enumerable.Range(0, 100_000).Select(x => (long)x * x - 1000 * x + 42).ToArray()),
            RustSize("i64_quadratic_100k_delta2"));

        Report("i64 cubic 50k (auto)", 50_000 * 8,
            Pco.Compress<long>(Enumerable.Range(0, 50_000).Select(x => (long)x * x * x).ToArray()),
            -1);

        Report("constant 10000 i32", 10_000 * 4,
            Pco.Compress<int>(Enumerable.Repeat(42, 10_000).ToArray()),
            -1);

        Report("bimodal 1000 i64", 1_000 * 8,
            Pco.Compress<long>(BimodalLongs()),
            -1);

        // IntMult-friendly: 1000 random values × 1_000_000. Auto-picker should
        // detect base=1_000_000 and beat Classic significantly.
        var multRng = new Random(Seed: 42);
        var multU32 = new uint[1000];
        for (int i = 0; i < multU32.Length; i++)
        {
            multU32[i] = (uint)multRng.Next(0, 1000) * 1_000_000U;
        }
        Report("u32 mult-of-1M random 1k (auto)", 1_000 * 4,
            Pco.Compress<uint>(multU32),
            -1);

        // FloatMult-friendly: 100k multiples of 0.1. Auto-picker should detect
        // base=0.1 and beat Classic significantly.
        Report("f64 tenths 100k (auto)", 100_000 * 8,
            Pco.Compress<double>(Enumerable.Range(0, 100_000).Select(i => i * 0.1).ToArray()),
            RustSize("f64_tenths_100k_floatmult"));

        // FloatQuant-friendly: 10k random f32 values upcast to f64. Low 29
        // mantissa bits are zero, so auto should pick FloatQuant(29).
        var quantRng = new Random(Seed: 7);
        var quantF64 = new double[10_000];
        for (int i = 0; i < quantF64.Length; i++)
        {
            quantF64[i] = (double)(float)((quantRng.NextDouble() - 0.5) * 1000.0);
        }
        Report("f64 from f32 random 10k (auto)", 10_000 * 8,
            Pco.Compress<double>(quantF64),
            -1);

        // Euclidean-GCD-friendly: 1000 multiples of 1/7. Auto-picker should
        // detect base=1/7 via the Euclidean fallback.
        Report("f64 sevenths 1k (auto)", 1_000 * 8,
            Pco.Compress<double>(Enumerable.Range(0, 1000).Select(i => i / 7.0).ToArray()),
            -1);

        // Noisy IntMult: 20k values = i*1000 + uniform[0, 5). Statistical
        // detector should catch base=1000 even though most triples have GCD=1.
        var noisyRng = new Random(Seed: 1);
        var noisyU32 = new uint[20_000];
        for (int i = 0; i < noisyU32.Length; i++)
        {
            noisyU32[i] = (uint)(i * 1000 + noisyRng.Next(0, 5));
        }
        Report("u32 noisy mult-of-1k 20k (auto)", 20_000 * 4,
            Pco.Compress<uint>(noisyU32),
            -1);

        // Periodic data: auto should pick Lookback (period 7).
        Report("i32 period-7 1k (auto)", 1_000 * 4,
            Pco.Compress<int>(Enumerable.Range(0, 1000).Select(i => (i % 7) * 1_000_000).ToArray()),
            -1);

        // AR(2)-like data: auto should pick Conv1.
        var ar2Rng = new Random(Seed: 7);
        var ar2 = new int[1000];
        ar2[0] = 1000; ar2[1] = 1100;
        for (int i = 2; i < ar2.Length; i++)
        {
            double pred = 1.5 * ar2[i - 1] - 0.6 * ar2[i - 2];
            ar2[i] = (int)pred + ar2Rng.Next(-10, 10);
        }
        Report("i32 AR(2) 1k (auto)", 1_000 * 4,
            Pco.Compress<int>(ar2),
            -1);

        void Report(string name, int rawBytes, byte[] ours, long rustBytes)
        {
            double oursPct = ours.Length * 100.0 / rawBytes;
            string rustStr = rustBytes < 0 ? "-" : rustBytes.ToString();
            string rustPctStr = rustBytes < 0 ? "-" : $"{rustBytes * 100.0 / rawBytes:F2}%";
            string ratioStr = rustBytes < 0 ? "-" : $"{(double)ours.Length / rustBytes:F2}x";
            _out.WriteLine(
                $"{name,-40} {rawBytes,10:N0} {ours.Length,10:N0} {oursPct,7:F2}% {rustStr,10} {rustPctStr,8} {ratioStr,8}");
        }
    }

    private static long[] BimodalLongs()
    {
        var rng = new Random(1);
        var values = new long[1000];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = i < 800 ? 100 + rng.Next(0, 8) : 1_000_000 + rng.Next(0, 8);
        }
        return values;
    }

}
