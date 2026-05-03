// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.IO;
using Clast.Pcodec.Internal;
using Xunit;

namespace Clast.Pcodec.Tests.Internal;

public sealed class PageDecoderTests
{
    private static ChunkMeta ClassicNoOpU32(params Bin[] bins)
    {
        // Pick the smallest ans_size_log that fits the bin count.
        int log = 0;
        while ((1 << log) < bins.Length) log++;
        // The format spec requires single-bin chunks to use ans_size_log=0.
        if (bins.Length == 1) log = 0;
        return new ChunkMeta
        {
            Mode = new Mode { Variant = ModeVariant.Classic },
            DeltaEncoding = new DeltaEncoding { Variant = DeltaEncodingVariant.NoOp },
            PrimaryLatentVar = new ChunkLatentVarMeta
            {
                AnsSizeLog = log,
                LatentType = LatentType.U32,
                Bins = bins,
            },
        };
    }

    [Fact]
    public void PageDecoder_SingleBin_4_Elements_Round_Trip()
    {
        // Single-bin chunk: bin lower=42, offset_bits=3. ans_size_log=0 means no
        // ANS bits are consumed, so the bit stream is just the four 3-bit offsets
        // (1, 2, 3, 4 -> latents 43, 44, 45, 46) followed by a drain.
        var chunkMeta = ClassicNoOpU32(new Bin { Weight = 1, Lower = 42UL, OffsetBits = 3 });
        var pageMeta = new PageMeta
        {
            PrimaryLatentVar = new PageLatentVarMeta
            {
                DeltaState = Array.Empty<ulong>(),
                AnsFinalStateIdxs = new uint[] { 0, 0, 0, 0 },
            },
        };

        var w = new TestBitWriter();
        w.WriteBits(1, 3);
        w.WriteBits(2, 3);
        w.WriteBits(3, 3);
        w.WriteBits(4, 3);
        w.Drain();

        byte[] buf = w.ToPaddedArray();
        var reader = new BitReader(buf, w.UnpaddedLength);
        var decoder = new PageDecoder(chunkMeta, pageMeta, totalN: 4);

        var dst = new ulong[4];
        int n = decoder.ReadBatch(ref reader, dst, default);

        Assert.Equal(4, n);
        Assert.Equal(43UL, dst[0]);
        Assert.Equal(44UL, dst[1]);
        Assert.Equal(45UL, dst[2]);
        Assert.Equal(46UL, dst[3]);
        Assert.True(decoder.IsFinished);
    }

    [Fact]
    public void PageDecoder_SingleBin_OffsetBits_Zero_Always_Returns_Lower()
    {
        // Degenerate case: every value is exactly the bin's lower bound.
        var chunkMeta = ClassicNoOpU32(new Bin { Weight = 1, Lower = 999UL, OffsetBits = 0 });
        var pageMeta = new PageMeta
        {
            PrimaryLatentVar = new PageLatentVarMeta
            {
                DeltaState = Array.Empty<ulong>(),
                AnsFinalStateIdxs = new uint[] { 0, 0, 0, 0 },
            },
        };
        // No bits at all in the body except the drain.
        var w = new TestBitWriter();
        w.Drain();

        byte[] buf = w.ToPaddedArray();
        var reader = new BitReader(buf, Math.Max(1, w.UnpaddedLength));
        var decoder = new PageDecoder(chunkMeta, pageMeta, totalN: 10);

        var dst = new ulong[10];
        int n = decoder.ReadBatch(ref reader, dst, default);

        Assert.Equal(10, n);
        for (int i = 0; i < 10; i++)
        {
            Assert.Equal(999UL, dst[i]);
        }
    }

    [Fact]
    public void PageDecoder_TwoBatches_Combine_To_Total_N()
    {
        // 300 elements -> two batches: 256 then 44.
        var chunkMeta = ClassicNoOpU32(new Bin { Weight = 1, Lower = 5UL, OffsetBits = 0 });
        var pageMeta = new PageMeta
        {
            PrimaryLatentVar = new PageLatentVarMeta
            {
                DeltaState = Array.Empty<ulong>(),
                AnsFinalStateIdxs = new uint[] { 0, 0, 0, 0 },
            },
        };
        var w = new TestBitWriter();
        w.Drain();

        byte[] buf = w.ToPaddedArray();
        var reader = new BitReader(buf, Math.Max(1, w.UnpaddedLength));
        var decoder = new PageDecoder(chunkMeta, pageMeta, totalN: 300);

        var first = new ulong[256];
        int n1 = decoder.ReadBatch(ref reader, first, default);
        Assert.Equal(256, n1);
        Assert.False(decoder.IsFinished);
        Assert.Equal(44, decoder.NRemaining);

        var second = new ulong[256];
        int n2 = decoder.ReadBatch(ref reader, second, default);
        Assert.Equal(44, n2);
        Assert.True(decoder.IsFinished);

        for (int i = 0; i < 256; i++) Assert.Equal(5UL, first[i]);
        for (int i = 0; i < 44; i++) Assert.Equal(5UL, second[i]);
    }

    [Fact]
    public void PageDecoder_TwoBins_OneElement_Decodes_Symbol_From_State_Idx()
    {
        // Two bins (weights 1, 1) -> ans_size_log=1, table_size=2, state_symbols=[0,1].
        // Slot-0 starting state = 0 -> bin 0. Read 1 don't-care ANS bit, then 2
        // offset bits. Expected latent = bin[0].lower + offset = 10 + 3 = 13.
        var chunkMeta = new ChunkMeta
        {
            Mode = new Mode { Variant = ModeVariant.Classic },
            DeltaEncoding = new DeltaEncoding { Variant = DeltaEncodingVariant.NoOp },
            PrimaryLatentVar = new ChunkLatentVarMeta
            {
                AnsSizeLog = 1,
                LatentType = LatentType.U32,
                Bins = new[]
                {
                    new Bin { Weight = 1, Lower = 10UL, OffsetBits = 2 },
                    new Bin { Weight = 1, Lower = 20UL, OffsetBits = 2 },
                },
            },
        };
        var pageMeta = new PageMeta
        {
            PrimaryLatentVar = new PageLatentVarMeta
            {
                DeltaState = Array.Empty<ulong>(),
                AnsFinalStateIdxs = new uint[] { 0, 0, 0, 0 }, // slot 0 starts at bin-0 state
            },
        };

        // Bit stream (page metadata is part of an outer reader; here we only
        // exercise the page body, so the test feeds the body bits directly):
        //   1 ANS bit (don't care, slot 0 state advances to idx but we never use it)
        //   2 offset bits = 3 (lsb-first: 1, 1)
        //   drain rest of byte
        var w = new TestBitWriter();
        w.WriteBits(0, 1);  // ANS bit (any value)
        w.WriteBits(3, 2);  // offset = 3
        w.Drain();

        byte[] buf = w.ToPaddedArray();
        var reader = new BitReader(buf, w.UnpaddedLength);
        var decoder = new PageDecoder(chunkMeta, pageMeta, totalN: 1);
        var dst = new ulong[1];
        int n = decoder.ReadBatch(ref reader, dst, default);

        Assert.Equal(1, n);
        Assert.Equal(13UL, dst[0]);
        Assert.True(decoder.IsFinished);
    }

    [Fact]
    public void PageMetaParser_Reads_Primary_Only_NoOp()
    {
        // Chunk meta: Classic mode, NoOp delta, primary u32 latent var with
        // ans_size_log=2, single bin (we only need ans_size_log to drive page meta size).
        var chunkMeta = new ChunkMeta
        {
            Mode = new Mode { Variant = ModeVariant.Classic },
            DeltaEncoding = new DeltaEncoding { Variant = DeltaEncodingVariant.NoOp },
            PrimaryLatentVar = new ChunkLatentVarMeta
            {
                AnsSizeLog = 2,
                LatentType = LatentType.U32,
                Bins = new[] { new Bin { Weight = 4, Lower = 0, OffsetBits = 0 } },
            },
        };

        // Page meta: 0 delta state values, 4 ANS state idxs of 2 bits each.
        // State idxs: 1, 2, 3, 0.
        var w = new TestBitWriter();
        w.WriteBits(1, 2);
        w.WriteBits(2, 2);
        w.WriteBits(3, 2);
        w.WriteBits(0, 2);
        // 8 bits total -> already byte-aligned, drain is a no-op.
        w.Drain();

        byte[] buf = w.ToPaddedArray();
        var reader = new BitReader(buf, w.UnpaddedLength);
        var pageMeta = PageMetaParser.Read(ref reader, chunkMeta);

        Assert.Empty(pageMeta.PrimaryLatentVar.DeltaState);
        Assert.Equal(new uint[] { 1, 2, 3, 0 }, pageMeta.PrimaryLatentVar.AnsFinalStateIdxs);
        Assert.Null(pageMeta.DeltaLatentVar);
        Assert.Null(pageMeta.SecondaryLatentVar);
    }

    [Fact]
    public void PageMetaParser_Reads_Primary_With_Consecutive_Delta_State()
    {
        // Consecutive delta order=3 -> 3 delta-state values per latent var.
        var chunkMeta = new ChunkMeta
        {
            Mode = new Mode { Variant = ModeVariant.Classic },
            DeltaEncoding = new DeltaEncoding
            {
                Variant = DeltaEncodingVariant.Consecutive,
                Order = 3,
                SecondaryUsesDelta = false,
            },
            PrimaryLatentVar = new ChunkLatentVarMeta
            {
                AnsSizeLog = 1,
                LatentType = LatentType.U32,
                Bins = new[]
                {
                    new Bin { Weight = 1, Lower = 0, OffsetBits = 0 },
                    new Bin { Weight = 1, Lower = 0, OffsetBits = 0 },
                },
            },
        };

        var w = new TestBitWriter();
        w.WriteBits(100, 32);   // delta state[0]
        w.WriteBits(200, 32);   // delta state[1]
        w.WriteBits(300, 32);   // delta state[2]
        w.WriteBits(0, 1);      // ans state idx 0
        w.WriteBits(1, 1);      // ans state idx 1
        w.WriteBits(0, 1);      // ans state idx 2
        w.WriteBits(1, 1);      // ans state idx 3
        w.Drain();

        byte[] buf = w.ToPaddedArray();
        var reader = new BitReader(buf, w.UnpaddedLength);
        var pageMeta = PageMetaParser.Read(ref reader, chunkMeta);

        Assert.Equal(new ulong[] { 100, 200, 300 }, pageMeta.PrimaryLatentVar.DeltaState);
        Assert.Equal(new uint[] { 0, 1, 0, 1 }, pageMeta.PrimaryLatentVar.AnsFinalStateIdxs);
    }

    [Fact]
    public void PageMetaParser_Reads_FloatMult_With_Secondary()
    {
        // FloatMult mode -> secondary latent var (u32 for f32 base).
        var primaryClv = new ChunkLatentVarMeta
        {
            AnsSizeLog = 1,
            LatentType = LatentType.U32,
            Bins = new[]
            {
                new Bin { Weight = 1, Lower = 0, OffsetBits = 0 },
                new Bin { Weight = 1, Lower = 0, OffsetBits = 0 },
            },
        };
        var chunkMeta = new ChunkMeta
        {
            Mode = new Mode { Variant = ModeVariant.FloatMult, MultBase = 0 },
            DeltaEncoding = new DeltaEncoding { Variant = DeltaEncodingVariant.NoOp },
            PrimaryLatentVar = primaryClv,
            SecondaryLatentVar = primaryClv,
        };

        var w = new TestBitWriter();
        // Primary: 4 × 1 bit ans state idxs.
        w.WriteBits(0, 1);
        w.WriteBits(1, 1);
        w.WriteBits(0, 1);
        w.WriteBits(1, 1);
        // Secondary: 4 × 1 bit ans state idxs.
        w.WriteBits(1, 1);
        w.WriteBits(0, 1);
        w.WriteBits(1, 1);
        w.WriteBits(0, 1);
        w.Drain();

        byte[] buf = w.ToPaddedArray();
        var reader = new BitReader(buf, w.UnpaddedLength);
        var pageMeta = PageMetaParser.Read(ref reader, chunkMeta);

        Assert.NotNull(pageMeta.SecondaryLatentVar);
        Assert.Equal(new uint[] { 0, 1, 0, 1 }, pageMeta.PrimaryLatentVar.AnsFinalStateIdxs);
        Assert.Equal(new uint[] { 1, 0, 1, 0 }, pageMeta.SecondaryLatentVar!.Value.AnsFinalStateIdxs);
    }
}
