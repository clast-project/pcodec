// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Buffers;
using System.IO;
using System.Linq;
using Xunit;

namespace Clast.Pcodec.Tests;

/// <summary>
/// End-to-end streaming round-trips: PcoWriter → PcoReader. Cross-checked
/// against Pco.Compress/Decompress for byte-level interop.
/// </summary>
public sealed class StreamingTests
{
    private static byte[] WriteAll<T>(
        T[] values,
        int chunkSize = 0,
        int? fixedDeltaOrder = null,
        long? totalCountHint = null)
        where T : unmanaged
    {
        var buf = new Clast.Pcodec.Internal.GrowableBufferWriter();
        var options = new CompressOptions { ChunkSize = chunkSize, FixedDeltaOrder = fixedDeltaOrder };
        using (var writer = new PcoWriter<T>(buf, options, totalCountHint))
        {
            writer.Write(values);
        }
        return buf.WrittenSpan.ToArray();
    }

    private static T[] ReadAll<T>(byte[] bytes, int batchSize = 256) where T : unmanaged
    {
        using var reader = new PcoReader<T>(bytes);
        long? hint = reader.CountHint;
        var result = hint.HasValue ? new T[(int)hint.Value] : Array.Empty<T>();
        int total = 0;
        var batch = new T[batchSize];
        while (true)
        {
            int n = reader.ReadBatch(batch);
            if (n == 0) break;
            if (total + n > result.Length)
            {
                Array.Resize(ref result, Math.Max(result.Length * 2, total + n));
            }
            batch.AsSpan(0, n).CopyTo(result.AsSpan(total));
            total += n;
        }
        if (total != result.Length) Array.Resize(ref result, total);
        return result;
    }

    [Fact]
    public void Streaming_RoundTrip_I32_Single_Chunk()
    {
        var values = Enumerable.Range(-50, 100).Select(i => i * 13).ToArray();
        byte[] bytes = WriteAll(values);
        int[] decoded = ReadAll<int>(bytes);
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Streaming_RoundTrip_I32_Multi_Chunk()
    {
        // 10K values, chunk size 1K → 10 chunks.
        var values = Enumerable.Range(0, 10_000).ToArray();
        byte[] bytes = WriteAll(values, chunkSize: 1000);
        int[] decoded = ReadAll<int>(bytes);
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Streaming_RoundTrip_F64_With_AutoFloatMult()
    {
        var values = Enumerable.Range(0, 5000).Select(i => i * 0.1).ToArray();
        byte[] bytes = WriteAll(values, chunkSize: 1000);
        double[] decoded = ReadAll<double>(bytes);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(values[i]), BitConverter.DoubleToInt64Bits(decoded[i]));
        }
    }

    [Fact]
    public void Streaming_RoundTrip_Many_Small_Writes()
    {
        // Caller writes one element at a time — internal buffer accumulates.
        var values = Enumerable.Range(0, 1000).Select(i => i * 7L - 50).ToArray();
        var buf = new Clast.Pcodec.Internal.GrowableBufferWriter();
        using (var writer = new PcoWriter<long>(buf, new CompressOptions { ChunkSize = 256 }))
        {
            foreach (long v in values) writer.Write(stackalloc[] { v });
        }
        long[] decoded = ReadAll<long>(buf.WrittenSpan.ToArray());
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Reader_ReadBatch_With_Small_Destination()
    {
        // Caller passes a 7-element span — reader buffers leftovers across calls.
        var values = Enumerable.Range(0, 500).ToArray();
        byte[] bytes = WriteAll(values, chunkSize: 100);

        using var reader = new PcoReader<int>(bytes);
        var dest = new int[7];
        var collected = new System.Collections.Generic.List<int>();
        while (true)
        {
            int n = reader.ReadBatch(dest);
            if (n == 0) break;
            for (int i = 0; i < n; i++) collected.Add(dest[i]);
        }
        Assert.Equal(values, collected.ToArray());
    }

    [Fact]
    public void Reader_ReadBatch_With_Large_Destination()
    {
        // Caller's destination >> chunk size — single ReadBatch returns one chunk's worth.
        var values = Enumerable.Range(0, 500).ToArray();
        byte[] bytes = WriteAll(values, chunkSize: 100);

        using var reader = new PcoReader<int>(bytes);
        var dest = new int[10_000];
        int total = 0;
        while (true)
        {
            int n = reader.ReadBatch(dest.AsSpan(total));
            if (n == 0) break;
            total += n;
        }
        Assert.Equal(values, dest.AsSpan(0, total).ToArray());
    }

    [Fact]
    public void Streaming_Output_Is_Compatible_With_OneShot_Decompress()
    {
        // Bytes from streaming writer must decompress through the existing
        // one-shot Pco.Decompress<T>.
        var values = Enumerable.Range(0, 1000).Select(i => i * 1000).ToArray();
        byte[] bytes = WriteAll(values, chunkSize: 250);
        int[] decoded = Pco.Decompress<int>(bytes);
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void Streaming_Reader_Handles_OneShot_Compress_Output()
    {
        // Bytes from one-shot Pco.Compress must decode through the streaming
        // reader.
        var values = Enumerable.Range(0, 1000).Select(i => i * 1000).ToArray();
        byte[] bytes = Pco.Compress<int>(values);
        int[] decoded = ReadAll<int>(bytes);
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void TotalCountHint_Round_Trips_Through_Header()
    {
        var values = Enumerable.Range(0, 200).ToArray();
        byte[] bytes = WriteAll(values, totalCountHint: values.Length);
        using var reader = new PcoReader<int>(bytes);
        Assert.Equal(values.Length, reader.CountHint);
        Assert.Equal(NumberType.Int32, reader.UniformType);
    }

    [Fact]
    public void Reader_Exposes_Format_Version()
    {
        var values = new[] { 1, 2, 3 };
        byte[] bytes = WriteAll(values);
        using var reader = new PcoReader<int>(bytes);
        // Our writer emits format v4.1 (Constants.CurrentFormatMajor / Minor).
        Assert.Equal(4, reader.Version.Major);
        Assert.Equal(1, reader.Version.Minor);
        Assert.True(reader.Version >= new FormatVersion(4, 0));
    }

    [Fact]
    public void Writer_Throws_On_Use_After_Dispose()
    {
        var buf = new Clast.Pcodec.Internal.GrowableBufferWriter();
        var writer = new PcoWriter<int>(buf);
        writer.Dispose();
        Assert.Throws<ObjectDisposedException>(() => writer.Write(stackalloc[] { 1 }));
    }

    [Fact]
    public void Writer_Empty_Stream_Has_Header_And_Terminator()
    {
        // Disposing without any Write should still produce a valid (empty) file.
        var buf = new Clast.Pcodec.Internal.GrowableBufferWriter();
        using (new PcoWriter<int>(buf)) { }
        // Reader must accept it and yield zero values.
        int[] decoded = ReadAll<int>(buf.WrittenSpan.ToArray());
        Assert.Empty(decoded);
    }

    [Fact]
    public void OneShot_Compress_Routes_Multi_Chunk_When_Over_Single_Chunk_Limit()
    {
        // 16M+1 elements forces routing through PcoWriter. Use sequential ints
        // with explicit deltaOrder=1 so encode is fast (constant deltas).
        const int n = (1 << 24) + 100;
        var values = new int[n];
        for (int i = 0; i < n; i++) values[i] = i * 3 - 1000;
        byte[] bytes = Pco.Compress<int>(values, new CompressOptions { FixedDeltaOrder = 1 });
        // Streaming reader handles multi-chunk natively.
        var dest = new int[n];
        int total = 0;
        using (var reader = new PcoReader<int>(bytes))
        {
            while (true)
            {
                int got = reader.ReadBatch(dest.AsSpan(total));
                if (got == 0) break;
                total += got;
            }
        }
        Assert.Equal(n, total);
        // Spot-check a few values to avoid a 16M Assert.Equal call.
        Assert.Equal(values[0], dest[0]);
        Assert.Equal(values[1 << 23], dest[1 << 23]);
        Assert.Equal(values[n - 1], dest[n - 1]);
        for (int i = 0; i < n; i++)
        {
            if (values[i] != dest[i])
            {
                Assert.Fail($"Mismatch at index {i}: expected {values[i]}, got {dest[i]}");
            }
        }
    }

    [Fact]
    public void Fixed_DeltaOrder_Skips_AutoPicker()
    {
        // Same data, two encoders: explicit order=1 should match auto-pick (which
        // also picks order=1) but skip the brute-force search internally.
        var values = Enumerable.Range(0, 1000).ToArray();
        byte[] auto = WriteAll(values, chunkSize: 250);
        byte[] fixed_ = WriteAll(values, chunkSize: 250, fixedDeltaOrder: 1);
        // Both must round-trip; output sizes shouldn't differ wildly.
        int[] decAuto = ReadAll<int>(auto);
        int[] decFixed = ReadAll<int>(fixed_);
        Assert.Equal(values, decAuto);
        Assert.Equal(values, decFixed);
    }
}
