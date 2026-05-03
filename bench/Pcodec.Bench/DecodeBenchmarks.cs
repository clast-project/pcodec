// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Diagnostics;
using System.IO;
using Clast.Pcodec.Internal;

namespace Clast.Pcodec.Bench;

/// <summary>
/// Simple stopwatch-based decode benchmarks. Less infrastructure than
/// BenchmarkDotNet but easier to read and debug, and good enough for tracking
/// regressions while we iterate on the decoder.
/// </summary>
internal static class DecodeBenchmarks
{
    private record Case(string Name, int N, int RawBytesPerElement, Func<byte[], object> Run);

    public static void Run()
    {
        Console.WriteLine("# Pcodec decode benchmarks");
        Console.WriteLine();

        var fixturesDir = ResolveFixturesDir();
        Console.WriteLine($"Fixtures: {fixturesDir}");
        Console.WriteLine();

        var cases = new[]
        {
            new Case("i32_ascending_100k_auto", 100_000, 4,
                bytes => Pco.Decompress<int>(bytes)),
            new Case("u32_random_100k_classic", 100_000, 4,
                bytes => Pco.Decompress<uint>(bytes)),
            new Case("f64_sine_100k_auto", 100_000, 8,
                bytes => Pco.Decompress<double>(bytes)),
            new Case("f64_tenths_100k_floatmult", 100_000, 8,
                bytes => Pco.Decompress<double>(bytes)),
            new Case("i64_ascending_1m_auto", 1_000_000, 8,
                bytes => Pco.Decompress<long>(bytes)),
            new Case("i64_quadratic_100k_delta2", 100_000, 8,
                bytes => Pco.Decompress<long>(bytes)),
            new Case("f64_quadratic_100k_delta2", 100_000, 8,
                bytes => Pco.Decompress<double>(bytes)),
        };

        Console.WriteLine($"{"Case",-32} {"mode",-12} {"delta",-14} {"bins",6} {"bytes",10} {"ms/iter",10} {"GB/s",8} {"M elem/s",10}");
        Console.WriteLine(new string('-', 110));

        foreach (var c in cases)
        {
            var path = Path.Combine(fixturesDir, c.Name + ".pco");
            if (!File.Exists(path))
            {
                Console.WriteLine($"{c.Name,-32}  (file not found, skipping)");
                continue;
            }
            var bytes = File.ReadAllBytes(path);
            var (mode, delta, bins) = InspectFirstChunk(bytes);

            for (int i = 0; i < 3; i++) _ = c.Run(bytes);

            const int Iterations = 20;
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < Iterations; i++) _ = c.Run(bytes);
            sw.Stop();

            double msPerIter = sw.Elapsed.TotalMilliseconds / Iterations;
            long rawBytes = (long)c.N * c.RawBytesPerElement;
            double gbPerSec = (rawBytes / 1e9) / (msPerIter / 1000.0);
            double mElemPerSec = c.N / 1e6 / (msPerIter / 1000.0);
            Console.WriteLine(
                $"{c.Name,-32} {mode,-12} {delta,-14} {bins,6} {bytes.Length,10:N0} {msPerIter,10:F2} {gbPerSec,8:F2} {mElemPerSec,10:F1}");
        }
    }

    private static (string mode, string delta, int bins) InspectFirstChunk(byte[] bytes)
    {
        var buf = new byte[bytes.Length + Constants.OvershootPadding];
        bytes.CopyTo(buf, 0);
        var reader = new BitReader(buf, bytes.Length);
        var header = StandaloneHeader.Read(ref reader);
        byte typeByte = reader.ReadAlignedBytes(1)[0];
        if (typeByte == Constants.MagicTerminationByte) return ("none", "none", 0);
        _ = reader.ReadBitsToUInt32(Constants.BitsToEncodeNEntries);
        var meta = ChunkMetaParser.Read(ref reader, header.FormatVersion,
            LatentTypes.ForNumberType(StandaloneHeader.ParseNumberType(typeByte)));
        string deltaStr = meta.DeltaEncoding.Variant.ToString();
        if (meta.DeltaEncoding.Variant == DeltaEncodingVariant.Consecutive)
        {
            deltaStr += $"({meta.DeltaEncoding.Order})";
        }
        return (meta.Mode.Variant.ToString(), deltaStr, meta.PrimaryLatentVar.Bins.Length);
    }

    private static string ResolveFixturesDir()
    {
        var asmDir = Path.GetDirectoryName(typeof(DecodeBenchmarks).Assembly.Location)!;
        var here = Path.Combine(asmDir, "Fixtures");
        if (Directory.Exists(here)) return here;
        var dir = asmDir;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "Fixtures");
            if (Directory.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new DirectoryNotFoundException("Fixtures directory not found");
    }
}
