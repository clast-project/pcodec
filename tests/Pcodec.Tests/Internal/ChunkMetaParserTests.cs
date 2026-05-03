// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System.IO;
using Clast.Pcodec.Internal;
using Xunit;

namespace Clast.Pcodec.Tests.Internal;

public sealed class ChunkMetaParserTests
{
    private static readonly FormatVersion V41 = new FormatVersion(4, 1);

    [Fact]
    public void Reads_Classic_NoOp_Single_Trivial_Bin_U32()
    {
        // Smallest possible chunk metadata: Classic mode, NoOp delta, one bin
        // (lower=0, offset_bits=0, weight=1) over u32 latents.
        var w = new TestBitWriter();
        w.WriteBits(0, Constants.BitsToEncodeModeVariant);          // mode = Classic
        w.WriteBits(0, Constants.BitsToEncodeDeltaEncodingVariant); // delta = NoOp
        // Primary latent var (u32):
        w.WriteBits(0, Constants.BitsToEncodeAnsSizeLog);           // ans_size_log = 0
        w.WriteBits(1, Constants.BitsToEncodeNBins);                // n_bins = 1
        // bin: 0 weight bits (ans_size_log = 0 -> weight = 1), 32 lower bits, 6 offset_bits
        w.WriteBits(0, 32);
        w.WriteBits(0, 6);
        w.Drain();

        byte[] buf = w.ToPaddedArray();
        var reader = new BitReader(buf, w.UnpaddedLength);
        var meta = ChunkMetaParser.Read(ref reader, V41, LatentType.U32);

        Assert.Equal(ModeVariant.Classic, meta.Mode.Variant);
        Assert.Equal(DeltaEncodingVariant.NoOp, meta.DeltaEncoding.Variant);
        Assert.Null(meta.DeltaLatentVar);
        Assert.Null(meta.SecondaryLatentVar);

        Assert.Equal(0, meta.PrimaryLatentVar.AnsSizeLog);
        Assert.Equal(LatentType.U32, meta.PrimaryLatentVar.LatentType);
        Assert.Single(meta.PrimaryLatentVar.Bins);
        Assert.Equal(1u, meta.PrimaryLatentVar.Bins[0].Weight);
        Assert.Equal(0UL, meta.PrimaryLatentVar.Bins[0].Lower);
        Assert.Equal(0, meta.PrimaryLatentVar.Bins[0].OffsetBits);
    }

    [Fact]
    public void Reads_Classic_Consecutive_Delta_Order3_With_Multibin()
    {
        // Classic mode, Consecutive delta with order=3 and secondary_uses_delta=false,
        // primary u64 latent var with 2 bins (ans_size_log=1).
        var w = new TestBitWriter();
        w.WriteBits(0, Constants.BitsToEncodeModeVariant);          // mode = Classic
        w.WriteBits(1, Constants.BitsToEncodeDeltaEncodingVariant); // delta = Consecutive
        w.WriteBits(3, Constants.BitsToEncodeDeltaEncodingOrder);   // order = 3
        w.WriteBool(false);                                          // secondary_uses_delta
        // Primary (u64): ans_size_log=1, n_bins=2
        w.WriteBits(1, Constants.BitsToEncodeAnsSizeLog);
        w.WriteBits(2, Constants.BitsToEncodeNBins);
        // bin 0: weight-1 = 0 (-> weight 1), lower = 100, offset_bits = 4
        w.WriteBits(0, 1);
        w.WriteBits(100, 64);
        w.WriteBits(4, 7);
        // bin 1: weight-1 = 1 (-> weight 2), lower = 200, offset_bits = 5
        w.WriteBits(1, 1);
        w.WriteBits(200, 64);
        w.WriteBits(5, 7);
        w.Drain();

        byte[] buf = w.ToPaddedArray();
        var reader = new BitReader(buf, w.UnpaddedLength);
        var meta = ChunkMetaParser.Read(ref reader, V41, LatentType.U64);

        Assert.Equal(ModeVariant.Classic, meta.Mode.Variant);
        Assert.Equal(DeltaEncodingVariant.Consecutive, meta.DeltaEncoding.Variant);
        Assert.Equal(3, meta.DeltaEncoding.Order);
        Assert.False(meta.DeltaEncoding.SecondaryUsesDelta);

        Assert.Equal(1, meta.PrimaryLatentVar.AnsSizeLog);
        Assert.Equal(LatentType.U64, meta.PrimaryLatentVar.LatentType);
        Assert.Equal(2, meta.PrimaryLatentVar.Bins.Length);
        Assert.Equal(1u, meta.PrimaryLatentVar.Bins[0].Weight);
        Assert.Equal(100UL, meta.PrimaryLatentVar.Bins[0].Lower);
        Assert.Equal(4, meta.PrimaryLatentVar.Bins[0].OffsetBits);
        Assert.Equal(2u, meta.PrimaryLatentVar.Bins[1].Weight);
        Assert.Equal(200UL, meta.PrimaryLatentVar.Bins[1].Lower);
        Assert.Equal(5, meta.PrimaryLatentVar.Bins[1].OffsetBits);
    }

    [Fact]
    public void Reads_FloatMult_With_Primary_And_Secondary_LatentVars_F32()
    {
        // FloatMult mode (variant=2) for f32 (-> u32 latents). NoOp delta. Both
        // primary and secondary latent vars should be parsed.
        const ulong baseValue = 0x40490FDBUL; // pi as f32 bit pattern
        var w = new TestBitWriter();
        w.WriteBits(2, Constants.BitsToEncodeModeVariant);          // mode = FloatMult
        w.WriteBits(baseValue, 32);                                 // base latent (u32)
        w.WriteBits(0, Constants.BitsToEncodeDeltaEncodingVariant); // delta = NoOp
        // Primary (u32): trivial single bin
        w.WriteBits(0, Constants.BitsToEncodeAnsSizeLog);
        w.WriteBits(1, Constants.BitsToEncodeNBins);
        w.WriteBits(0, 32);
        w.WriteBits(0, 6);
        // Secondary (u32): trivial single bin
        w.WriteBits(0, Constants.BitsToEncodeAnsSizeLog);
        w.WriteBits(1, Constants.BitsToEncodeNBins);
        w.WriteBits(0, 32);
        w.WriteBits(0, 6);
        w.Drain();

        byte[] buf = w.ToPaddedArray();
        var reader = new BitReader(buf, w.UnpaddedLength);
        var meta = ChunkMetaParser.Read(ref reader, V41, LatentType.U32);

        Assert.Equal(ModeVariant.FloatMult, meta.Mode.Variant);
        Assert.Equal(baseValue, meta.Mode.MultBase);
        Assert.Equal(DeltaEncodingVariant.NoOp, meta.DeltaEncoding.Variant);
        Assert.Null(meta.DeltaLatentVar);
        Assert.NotNull(meta.SecondaryLatentVar);
        Assert.Equal(LatentType.U32, meta.SecondaryLatentVar!.Value.LatentType);
    }

    [Fact]
    public void Reads_FloatQuant_With_K()
    {
        var w = new TestBitWriter();
        w.WriteBits(3, Constants.BitsToEncodeModeVariant);      // FloatQuant
        w.WriteBits(13, Constants.BitsToEncodeQuantizeK);       // k = 13
        w.WriteBits(0, Constants.BitsToEncodeDeltaEncodingVariant);
        // Primary trivial
        w.WriteBits(0, Constants.BitsToEncodeAnsSizeLog);
        w.WriteBits(1, Constants.BitsToEncodeNBins);
        w.WriteBits(0, 32);
        w.WriteBits(0, 6);
        // Secondary trivial
        w.WriteBits(0, Constants.BitsToEncodeAnsSizeLog);
        w.WriteBits(1, Constants.BitsToEncodeNBins);
        w.WriteBits(0, 32);
        w.WriteBits(0, 6);
        w.Drain();

        byte[] buf = w.ToPaddedArray();
        var reader = new BitReader(buf, w.UnpaddedLength);
        var meta = ChunkMetaParser.Read(ref reader, V41, LatentType.U32);

        Assert.Equal(ModeVariant.FloatQuant, meta.Mode.Variant);
        Assert.Equal(13, meta.Mode.FloatQuantK);
        Assert.NotNull(meta.SecondaryLatentVar);
    }

    [Fact]
    public void Reads_Lookback_Delta_With_Delta_LatentVar_U32()
    {
        // Classic mode + Lookback delta. Lookback always introduces a delta latent
        // var of type u32 with bin lowers in [1, window_n].
        var w = new TestBitWriter();
        w.WriteBits(0, Constants.BitsToEncodeModeVariant);          // Classic
        w.WriteBits(2, Constants.BitsToEncodeDeltaEncodingVariant); // Lookback
        w.WriteBits(7, Constants.BitsToEncodeDeltaLookbackWindowNLog); // (window_n_log - 1) = 7 -> window_n_log = 8
        w.WriteBits(2, Constants.BitsToEncodeDeltaLookbackStateNLog);  // state_n_log = 2
        w.WriteBool(true);                                            // secondary_uses_delta (no secondary actually in Classic, but field is in stream)
        // Delta latent var (u32, single trivial bin)
        w.WriteBits(0, Constants.BitsToEncodeAnsSizeLog);
        w.WriteBits(1, Constants.BitsToEncodeNBins);
        w.WriteBits(1UL, 32);   // lower = 1
        w.WriteBits(0, 6);
        // Primary latent var (u32, single trivial bin)
        w.WriteBits(0, Constants.BitsToEncodeAnsSizeLog);
        w.WriteBits(1, Constants.BitsToEncodeNBins);
        w.WriteBits(0, 32);
        w.WriteBits(0, 6);
        w.Drain();

        byte[] buf = w.ToPaddedArray();
        var reader = new BitReader(buf, w.UnpaddedLength);
        var meta = ChunkMetaParser.Read(ref reader, V41, LatentType.U32);

        Assert.Equal(ModeVariant.Classic, meta.Mode.Variant);
        Assert.Equal(DeltaEncodingVariant.Lookback, meta.DeltaEncoding.Variant);
        Assert.Equal(8, meta.DeltaEncoding.LookbackWindowNLog);
        Assert.Equal(2, meta.DeltaEncoding.LookbackStateNLog);
        Assert.True(meta.DeltaEncoding.SecondaryUsesDelta);

        Assert.NotNull(meta.DeltaLatentVar);
        Assert.Equal(LatentType.U32, meta.DeltaLatentVar!.Value.LatentType);
        Assert.Equal(1UL, meta.DeltaLatentVar.Value.Bins[0].Lower);

        Assert.Equal(LatentType.U32, meta.PrimaryLatentVar.LatentType);
        Assert.Null(meta.SecondaryLatentVar);
    }

    [Fact]
    public void Reads_Conv1_Delta_Encoding()
    {
        // Bias and weights are stored on the wire in latent-ordered form
        // (signed_value + signed_MIN_as_unsigned), so the parser adds the same
        // MIN offset on read to recover the signed value.
        const ulong I64MidUnsigned = 0x8000_0000_0000_0000UL;
        const uint I32MidUnsigned = 0x8000_0000u;
        var w = new TestBitWriter();
        w.WriteBits(0, Constants.BitsToEncodeModeVariant);          // Classic
        w.WriteBits(3, Constants.BitsToEncodeDeltaEncodingVariant); // Conv1
        w.WriteBits(11, Constants.BitsToEncodeDeltaConvQuantization);
        w.WriteBits(unchecked(I64MidUnsigned + 42UL), 64);          // bias = 42
        w.WriteBits(2, Constants.BitsToEncodeDeltaConvNWeights);    // n - 1 = 2 -> 3 weights
        w.WriteBits(I32MidUnsigned + 1u, 32);                       // weight = 1
        w.WriteBits(unchecked(I32MidUnsigned + (uint)(-2)), 32);    // weight = -2
        w.WriteBits(I32MidUnsigned + 3u, 32);                       // weight = 3
        // Primary latent var (u32 trivial)
        w.WriteBits(0, Constants.BitsToEncodeAnsSizeLog);
        w.WriteBits(1, Constants.BitsToEncodeNBins);
        w.WriteBits(0, 32);
        w.WriteBits(0, 6);
        w.Drain();

        byte[] buf = w.ToPaddedArray();
        var reader = new BitReader(buf, w.UnpaddedLength);
        var meta = ChunkMetaParser.Read(ref reader, V41, LatentType.U32);

        Assert.Equal(DeltaEncodingVariant.Conv1, meta.DeltaEncoding.Variant);
        Assert.Equal(11, meta.DeltaEncoding.Conv1Quantization);
        Assert.Equal(42L, meta.DeltaEncoding.Conv1Bias);
        Assert.Equal(new[] { 1, -2, 3 }, meta.DeltaEncoding.Conv1Weights);
    }

    [Fact]
    public void PreV3_Reads_3Bit_Delta_Order_With_No_Variant_Bits()
    {
        // For v2 of the wrapped format the delta encoding is 3 bits = order. Order 0
        // means NoOp, otherwise Consecutive.
        var w = new TestBitWriter();
        w.WriteBits(0, Constants.BitsToEncodeModeVariant);          // Classic
        w.WriteBits(2, Constants.BitsToEncodeDeltaEncodingOrder);   // order = 2 (3 bits, not 4)
        // Primary latent var (u32 trivial)
        w.WriteBits(0, Constants.BitsToEncodeAnsSizeLog);
        w.WriteBits(1, Constants.BitsToEncodeNBins);
        w.WriteBits(0, 32);
        w.WriteBits(0, 6);
        w.Drain();

        byte[] buf = w.ToPaddedArray();
        var reader = new BitReader(buf, w.UnpaddedLength);
        var meta = ChunkMetaParser.Read(ref reader, new FormatVersion(2, 0), LatentType.U32);

        Assert.Equal(DeltaEncodingVariant.Consecutive, meta.DeltaEncoding.Variant);
        Assert.Equal(2, meta.DeltaEncoding.Order);
        Assert.False(meta.DeltaEncoding.SecondaryUsesDelta);
    }

    [Fact]
    public void Throws_On_Unknown_Mode_Variant()
    {
        var w = new TestBitWriter();
        w.WriteBits(15, Constants.BitsToEncodeModeVariant);  // reserved
        w.Drain();
        byte[] buf = w.ToPaddedArray();
        var reader = new BitReader(buf, w.UnpaddedLength);
        try
        {
            _ = ChunkMetaParser.Read(ref reader, V41, LatentType.U32);
            Assert.Fail("expected InvalidDataException");
        }
        catch (InvalidDataException ex)
        {
            Assert.Contains("mode variant", ex.Message);
        }
    }

    [Fact]
    public void Throws_On_Consecutive_Delta_With_Order_Zero()
    {
        var w = new TestBitWriter();
        w.WriteBits(0, Constants.BitsToEncodeModeVariant);          // Classic
        w.WriteBits(1, Constants.BitsToEncodeDeltaEncodingVariant); // Consecutive
        w.WriteBits(0, Constants.BitsToEncodeDeltaEncodingOrder);   // order = 0 (illegal here)
        w.WriteBool(false);
        w.Drain();
        byte[] buf = w.ToPaddedArray();
        var reader = new BitReader(buf, w.UnpaddedLength);
        try
        {
            _ = ChunkMetaParser.Read(ref reader, V41, LatentType.U32);
            Assert.Fail("expected InvalidDataException");
        }
        catch (InvalidDataException ex)
        {
            Assert.Contains("Consecutive delta encoding order", ex.Message);
        }
    }

    [Fact]
    public void Throws_On_Mode_Variant_1_With_Format_V0()
    {
        // Mode 1 (IntMult) on a v0 file refers to the yanked old GCD encoding,
        // which we explicitly refuse.
        var w = new TestBitWriter();
        w.WriteBits(1, Constants.BitsToEncodeModeVariant); // IntMult
        w.Drain();
        byte[] buf = w.ToPaddedArray();
        var reader = new BitReader(buf, w.UnpaddedLength);
        try
        {
            _ = ChunkMetaParser.Read(ref reader, new FormatVersion(0, 0), LatentType.U32);
            Assert.Fail("expected InvalidDataException");
        }
        catch (InvalidDataException ex)
        {
            Assert.Contains("yanked v0.0.0", ex.Message);
        }
    }

    [Fact]
    public void Throws_On_AnsSizeLog_Too_Large_For_Bin_Count()
    {
        var w = new TestBitWriter();
        w.WriteBits(0, Constants.BitsToEncodeModeVariant);
        w.WriteBits(0, Constants.BitsToEncodeDeltaEncodingVariant);
        w.WriteBits(2, Constants.BitsToEncodeAnsSizeLog);  // ans_size_log=2 -> table size 4
        w.WriteBits(5, Constants.BitsToEncodeNBins);       // 5 bins > 4 entries
        w.Drain();
        byte[] buf = w.ToPaddedArray();
        var reader = new BitReader(buf, w.UnpaddedLength);
        try
        {
            _ = ChunkMetaParser.Read(ref reader, V41, LatentType.U32);
            Assert.Fail("expected InvalidDataException");
        }
        catch (InvalidDataException ex)
        {
            Assert.Contains("ANS size log", ex.Message);
        }
    }
}
