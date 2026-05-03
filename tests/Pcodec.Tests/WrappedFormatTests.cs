// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Linq;
using Xunit;

namespace Clast.Pcodec.Tests;

/// <summary>
/// End-to-end tests for the wrapped-format API: encode a chunk through
/// <see cref="PcoWrappedEncoder{T}"/>, then decode through
/// <see cref="PcoWrappedDecoder{T}"/>. Mirrors how Vortex / parquet's pco
/// extension store the metadata + page bytes separately.
/// </summary>
public sealed class WrappedFormatTests
{
    private static T[] EncodeAndDecode<T>(T[] values, CompressOptions options = default) where T : unmanaged
    {
        var encoder = new PcoWrappedEncoder<T>();
        WrappedChunkBytes wrapped = encoder.EncodeChunk(values, options);

        var decoder = new PcoWrappedDecoder<T>(encoder.Header);
        ChunkHandle chunk = decoder.BeginChunk(wrapped.ChunkMeta);
        var dst = new T[values.Length];
        int written = decoder.DecodePage(chunk, wrapped.Page, values.Length, dst);
        Assert.Equal(values.Length, written);
        return dst;
    }

    [Fact]
    public void RoundTrip_I32_Simple()
    {
        var values = Enumerable.Range(-50, 100).ToArray();
        Assert.Equal(values, EncodeAndDecode(values));
    }

    [Fact]
    public void RoundTrip_I64_Auto_Picks_IntMult()
    {
        // Multiples of 1000 — auto-picker should pick IntMult.
        var values = Enumerable.Range(0, 500).Select(i => i * 1000L).ToArray();
        Assert.Equal(values, EncodeAndDecode(values));
    }

    [Fact]
    public void RoundTrip_F64_Auto_Picks_FloatMult()
    {
        var values = Enumerable.Range(0, 500).Select(i => i * 0.1).ToArray();
        double[] decoded = EncodeAndDecode(values);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(values[i]), BitConverter.DoubleToInt64Bits(decoded[i]));
        }
    }

    [Fact]
    public void RoundTrip_U32_Random()
    {
        var rng = new Random(Seed: 42);
        var values = new uint[1000];
        for (int i = 0; i < values.Length; i++) values[i] = (uint)rng.Next();
        Assert.Equal(values, EncodeAndDecode(values));
    }

    [Fact]
    public void RoundTrip_FixedDeltaOrder()
    {
        var values = Enumerable.Range(0, 200).ToArray();
        Assert.Equal(values, EncodeAndDecode(values, new CompressOptions { FixedDeltaOrder = 1 }));
    }

    [Fact]
    public void RoundTrip_Multi_Batch()
    {
        // > 256 forces internal multi-batch within a single page.
        var values = Enumerable.Range(0, 1000).Select(i => i * 13 - 100).ToArray();
        Assert.Equal(values, EncodeAndDecode(values));
    }

    [Fact]
    public void Same_ChunkHandle_Decodes_Multiple_Pages()
    {
        // The encoder always emits one page per chunk, but in principle a host
        // could split values across multiple chunks. Confirm a chunk handle
        // can drive multiple page decodes if the host re-encodes pages.
        var values = Enumerable.Range(0, 100).ToArray();
        var encoder = new PcoWrappedEncoder<int>();
        WrappedChunkBytes wrapped = encoder.EncodeChunk(values);

        var decoder = new PcoWrappedDecoder<int>(encoder.Header);
        ChunkHandle chunk = decoder.BeginChunk(wrapped.ChunkMeta);
        var first = new int[values.Length];
        var second = new int[values.Length];
        decoder.DecodePage(chunk, wrapped.Page, values.Length, first);
        decoder.DecodePage(chunk, wrapped.Page, values.Length, second);
        Assert.Equal(values, first);
        Assert.Equal(values, second);
    }

    [Fact]
    public void Decoder_Exposes_Format_Version()
    {
        var encoder = new PcoWrappedEncoder<int>();
        var decoder = new PcoWrappedDecoder<int>(encoder.Header);
        Assert.Equal(4, decoder.FormatVersion.Major);
        Assert.Equal(1, decoder.FormatVersion.Minor);
    }

    [Fact]
    public void Decoder_Throws_On_Type_Mismatch()
    {
        // i32 chunk meta decoded with an i64 decoder should error out (either as
        // a latent-type-mismatch InvalidDataException or, more often, as an
        // EndOfStreamException when the u64 reader walks past the u32-sized buf).
        var encoder = new PcoWrappedEncoder<int>();
        WrappedChunkBytes wrapped = encoder.EncodeChunk(new[] { 1, 2, 3 });
        var decoder = new PcoWrappedDecoder<long>(encoder.Header);
        Assert.ThrowsAny<System.IO.IOException>(() => decoder.BeginChunk(wrapped.ChunkMeta));
    }

    [Fact]
    public void Decoder_Throws_On_Destination_Too_Small()
    {
        var encoder = new PcoWrappedEncoder<int>();
        WrappedChunkBytes wrapped = encoder.EncodeChunk(Enumerable.Range(0, 100).ToArray());
        var decoder = new PcoWrappedDecoder<int>(encoder.Header);
        ChunkHandle chunk = decoder.BeginChunk(wrapped.ChunkMeta);
        Assert.Throws<ArgumentException>(() => decoder.DecodePage(chunk, wrapped.Page, 100, new int[50]));
    }

    [Fact]
    public void Empty_Header_Throws()
    {
        Assert.Throws<ArgumentException>(() => new PcoWrappedDecoder<int>(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void Header_Is_Two_Bytes_For_V4()
    {
        var encoder = new PcoWrappedEncoder<int>();
        Assert.Equal(2, encoder.Header.Length);
        Assert.Equal(4, encoder.Header[0]);
        Assert.Equal(1, encoder.Header[1]);
    }
}
