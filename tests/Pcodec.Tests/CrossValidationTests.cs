// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Xunit;

namespace Clast.Pcodec.Tests;

/// <summary>
/// Cross-validation: encode in C# via <see cref="Pco.Compress{T}"/>, then
/// decode via the upstream Rust <c>pco</c> crate to confirm wire-format
/// conformance. Skipped if the verifier binary isn't present (e.g., on CI
/// without Rust toolchain).
/// </summary>
public sealed class CrossValidationTests
{
    private const string VerifierPath =
        @"D:\src\pcodec-fixture-gen\target\release\pcodec-fixture-gen.exe";

    private static bool VerifierAvailable => File.Exists(VerifierPath);

    private static string[] InvokeVerifier(byte[] bytes)
    {
        // Write to a temp file because the verifier reads from a path.
        string tmpPath = Path.Combine(Path.GetTempPath(), $"pco-xval-{Guid.NewGuid():N}.pco");
        try
        {
            File.WriteAllBytes(tmpPath, bytes);
            var psi = new ProcessStartInfo
            {
                FileName = VerifierPath,
                Arguments = $"--verify={tmpPath}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi)!;
            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            if (proc.ExitCode != 0)
            {
                throw new Xunit.Sdk.XunitException(
                    $"Rust verifier exited {proc.ExitCode}. stderr: {stderr}");
            }
            return TestPolyfills.SplitChar(stdout, '\n', StringSplitOptions.RemoveEmptyEntries)
                         .Select(s => s.Trim('\r')).ToArray();
        }
        finally
        {
            try { File.Delete(tmpPath); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void Rust_Decodes_Our_I32_Output()
    {
        if (!VerifierAvailable) return;
        var values = new[] { -5, -3, 0, 1, 2, 7, 11, 13, 100, -100, int.MinValue, int.MaxValue };
        byte[] bytes = Pco.Compress<int>(values);
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(int.Parse).ToArray();
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Rust_Decodes_Our_U32_Output()
    {
        if (!VerifierAvailable) return;
        var values = Enumerable.Range(0, 100).Select(i => (uint)(i * 13)).ToArray();
        byte[] bytes = Pco.Compress<uint>(values);
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(uint.Parse).ToArray();
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Rust_Decodes_Our_I64_Output()
    {
        if (!VerifierAvailable) return;
        var values = new long[] { long.MinValue, -1_000_000, 0, 42, 1_000_000, long.MaxValue };
        byte[] bytes = Pco.Compress<long>(values);
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(long.Parse).ToArray();
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Rust_Decodes_Our_F64_Output_Including_Signed_Zero()
    {
        if (!VerifierAvailable) return;
        var values = new[] { -1e10, -1.0, -0.0, 0.0, 1.0, 1e10, 1e-10, 3.141592653589793 };
        byte[] bytes = Pco.Compress<double>(values);
        string[] lines = InvokeVerifier(bytes);
        // Verifier prints the raw u64 bit pattern (preserves +0 vs -0).
        var decoded = lines.Select(s => TestPolyfills.UInt64BitsToDouble(ulong.Parse(s))).ToArray();
        Assert.Equal(values.Length, decoded.Length);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(values[i]), BitConverter.DoubleToInt64Bits(decoded[i]));
        }
    }

    [Fact]
    public void Rust_Decodes_Multi_Batch_I32()
    {
        if (!VerifierAvailable) return;
        // 300 elements > 256 → spans two batches in our encoding.
        var values = Enumerable.Range(-150, 300).Select(i => i * 13).ToArray();
        byte[] bytes = Pco.Compress<int>(values);
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(int.Parse).ToArray();
        Assert.Equal(values, decoded);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    public void Rust_Decodes_Our_I32_Delta(int order)
    {
        if (!VerifierAvailable) return;
        var values = Enumerable.Range(0, 100).Select(i => i * 7 - 50).ToArray();
        byte[] bytes = Pco.Compress<int>(values, new CompressOptions { FixedDeltaOrder = order });
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(int.Parse).ToArray();
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Rust_Decodes_Our_I64_Delta_Multi_Batch()
    {
        if (!VerifierAvailable) return;
        var values = Enumerable.Range(0, 300).Select(i => (long)i * 1_000_000).ToArray();
        byte[] bytes = Pco.Compress<long>(values, new CompressOptions { FixedDeltaOrder = 1 });
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(long.Parse).ToArray();
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Rust_Decodes_Our_Noisy_IntMult_Auto_Output()
    {
        if (!VerifierAvailable) return;
        // Noisy multiples of 1000 — only the statistical detector catches this.
        var rng = new Random(Seed: 1);
        var values = new int[20_000];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = i * 1000 + rng.Next(0, 5);
        }
        byte[] bytes = Pco.Compress<int>(values);
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(int.Parse).ToArray();
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Rust_Decodes_Our_IntMult_Auto_Output()
    {
        if (!VerifierAvailable) return;
        // Multiples of 1000 — the auto-picker should pick IntMult mode.
        var values = Enumerable.Range(0, 500).Select(i => i * 1000).ToArray();
        byte[] bytes = Pco.Compress<int>(values);
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(int.Parse).ToArray();
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Rust_Decodes_Our_IntMult_With_Noise()
    {
        if (!VerifierAvailable) return;
        // Each value = small_int * 1_000_000 (no noise). Auto picks IntMult.
        var rng = new Random(Seed: 42);
        var values = new uint[500];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = (uint)rng.Next(0, 1000) * 1_000_000U;
        }
        byte[] bytes = Pco.Compress<uint>(values);
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(uint.Parse).ToArray();
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Rust_Decodes_Our_Auto_Lookback_Output()
    {
        if (!VerifierAvailable) return;
        // Periodic data — auto-picker should select Lookback.
        var values = Enumerable.Range(0, 1000).Select(i => (i % 7) * 1_000_000).ToArray();
        byte[] bytes = Pco.Compress<int>(values);
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(int.Parse).ToArray();
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Rust_Decodes_Our_Auto_Conv1_Output()
    {
        if (!VerifierAvailable) return;
        // AR(2) data — auto-picker should select Conv1.
        var rng = new Random(Seed: 7);
        var values = new int[1000];
        values[0] = 1000;
        values[1] = 1100;
        for (int i = 2; i < values.Length; i++)
        {
            double pred = 1.5 * values[i - 1] - 0.6 * values[i - 2];
            values[i] = (int)pred + rng.Next(-10, 10);
        }
        byte[] bytes = Pco.Compress<int>(values);
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(int.Parse).ToArray();
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Rust_Decodes_Our_Streaming_MultiChunk_Output()
    {
        if (!VerifierAvailable) return;
        // 5 chunks of 200 ints each — exercises Rust's multi-chunk path.
        var values = Enumerable.Range(0, 1000).Select(i => i * 7 - 50).ToArray();
        var buf = new Clast.Pcodec.Internal.GrowableBufferWriter();
        using (var writer = new PcoWriter<int>(buf, new CompressOptions { ChunkSize = 200 }))
        {
            writer.Write(values);
        }
        byte[] bytes = buf.WrittenSpan.ToArray();
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(int.Parse).ToArray();
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Rust_Decodes_Our_Conv1_AR2()
    {
        if (!VerifierAvailable) return;
        // AR(2)-like data with order=2 Conv1 picker.
        var rng = new Random(Seed: 7);
        var values = new int[300];
        values[0] = 1000;
        values[1] = 1100;
        for (int i = 2; i < values.Length; i++)
        {
            double pred = 1.5 * values[i - 1] - 0.6 * values[i - 2];
            values[i] = (int)pred + rng.Next(-10, 10);
        }
        var latents = new ulong[values.Length];
        for (int i = 0; i < values.Length; i++)
            latents[i] = unchecked((ulong)(uint)(values[i] ^ int.MinValue));
        var conv1 = Clast.Pcodec.Internal.Conv1Encode.ChooseConfig(2, latents, latentBits: 32);
        Assert.NotNull(conv1);
        byte[] bytes = Clast.Pcodec.Internal.Encoder.Encode(
            latents, Clast.Pcodec.NumberType.Int32, Clast.Pcodec.Internal.LatentType.U32,
            new Clast.Pcodec.Internal.Encoder.ChunkOptions
            {
                Mode = Clast.Pcodec.Internal.ModeVariant.Classic,
                Conv1Config = conv1,
            });
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(int.Parse).ToArray();
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Rust_Decodes_Our_Lookback_Periodic()
    {
        if (!VerifierAvailable) return;
        // Force Lookback delta via the internal API: 100 elements with period 4.
        var values = Enumerable.Range(0, 100).Select(i => i % 4 * 1000).ToArray();
        var latents = new ulong[values.Length];
        for (int i = 0; i < values.Length; i++)
            latents[i] = unchecked((ulong)(uint)(values[i] ^ int.MinValue));
        byte[] bytes = Clast.Pcodec.Internal.Encoder.Encode(
            latents, Clast.Pcodec.NumberType.Int32, Clast.Pcodec.Internal.LatentType.U32,
            new Clast.Pcodec.Internal.Encoder.ChunkOptions
            {
                Mode = Clast.Pcodec.Internal.ModeVariant.Classic,
                LookbackWindowNLog = 4,
                LookbackStateNLog = 2,
            });
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(int.Parse).ToArray();
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Rust_Decodes_Our_FloatQuant_F64_Upcast()
    {
        if (!VerifierAvailable) return;
        // Force FloatQuant mode: 100 f32 values upcast to f64, k=29.
        var f32Values = Enumerable.Range(0, 100).Select(i => i * 0.125f).ToArray();
        var values = f32Values.Select(v => (double)v).ToArray();
        var latents = new ulong[values.Length];
        for (int i = 0; i < values.Length; i++) latents[i] = Clast.Pcodec.Internal.FloatLatent.ToLatentOrderedF64(values[i]);
        byte[] bytes = Clast.Pcodec.Internal.Encoder.Encode(
            latents, Clast.Pcodec.NumberType.Float64, Clast.Pcodec.Internal.LatentType.U64,
            new Clast.Pcodec.Internal.Encoder.ChunkOptions
            {
                Mode = Clast.Pcodec.Internal.ModeVariant.FloatQuant,
                FloatQuantK = 29,
            });
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(s => TestPolyfills.UInt64BitsToDouble(ulong.Parse(s))).ToArray();
        Assert.Equal(values.Length, decoded.Length);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(values[i]), BitConverter.DoubleToInt64Bits(decoded[i]));
        }
    }

    [Fact]
    public void Rust_Decodes_Our_Auto_FloatMult_Sevenths()
    {
        if (!VerifierAvailable) return;
        // 1/7 base is found by the Euclidean GCD pass — verify wire format.
        var values = Enumerable.Range(0, 200).Select(i => i / 7.0).ToArray();
        byte[] bytes = Pco.Compress<double>(values);
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(s => TestPolyfills.UInt64BitsToDouble(ulong.Parse(s))).ToArray();
        Assert.Equal(values.Length, decoded.Length);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(values[i]), BitConverter.DoubleToInt64Bits(decoded[i]));
        }
    }

    [Fact]
    public void Rust_Decodes_Our_Auto_FloatMult_With_Delta()
    {
        if (!VerifierAvailable) return;
        // 1000 multiples of 0.1 — our auto-picker should pick FloatMult(0.1) +
        // Consecutive(1) delta. Result should be tiny but Rust must accept it.
        var values = Enumerable.Range(0, 1000).Select(i => i * 0.1).ToArray();
        byte[] bytes = Pco.Compress<double>(values);
        Assert.True(bytes.Length < 100, $"Expected tiny output for ascending tenths; got {bytes.Length}");
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(s => TestPolyfills.UInt64BitsToDouble(ulong.Parse(s))).ToArray();
        Assert.Equal(values.Length, decoded.Length);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(values[i]), BitConverter.DoubleToInt64Bits(decoded[i]));
        }
    }

    [Fact]
    public void Rust_Decodes_Our_FloatMult_F64_Tenths()
    {
        if (!VerifierAvailable) return;
        // Force FloatMult mode via the internal API: the public auto-picker
        // doesn't yet know to pick FloatMult.
        var values = Enumerable.Range(0, 100).Select(i => i * 0.1).ToArray();
        var latents = new ulong[values.Length];
        for (int i = 0; i < values.Length; i++) latents[i] = Clast.Pcodec.Internal.FloatLatent.ToLatentOrderedF64(values[i]);
        byte[] bytes = Clast.Pcodec.Internal.Encoder.Encode(
            latents, Clast.Pcodec.NumberType.Float64, Clast.Pcodec.Internal.LatentType.U64,
            new Clast.Pcodec.Internal.Encoder.ChunkOptions
            {
                Mode = Clast.Pcodec.Internal.ModeVariant.FloatMult,
                MultBase = Clast.Pcodec.Internal.FloatLatent.ToLatentOrderedF64(0.1),
                ConsecutiveDeltaOrder = 0,
            });
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(s => TestPolyfills.UInt64BitsToDouble(ulong.Parse(s))).ToArray();
        Assert.Equal(values.Length, decoded.Length);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(values[i]), BitConverter.DoubleToInt64Bits(decoded[i]));
        }
    }

    [Fact]
    public void Rust_Decodes_Our_F64_With_Delta()
    {
        if (!VerifierAvailable) return;
        var values = Enumerable.Range(0, 50).Select(i => i * 0.25).ToArray();
        byte[] bytes = Pco.Compress<double>(values, new CompressOptions { FixedDeltaOrder = 1 });
        string[] lines = InvokeVerifier(bytes);
        var decoded = lines.Select(s => TestPolyfills.UInt64BitsToDouble(ulong.Parse(s))).ToArray();
        Assert.Equal(values.Length, decoded.Length);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(values[i]), BitConverter.DoubleToInt64Bits(decoded[i]));
        }
    }
}
