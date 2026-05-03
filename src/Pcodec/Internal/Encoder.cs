// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;

namespace Clast.Pcodec.Internal;

/// <summary>
/// Encoder for standalone pco bytes. Supports Classic and IntMult modes with
/// optional Consecutive delta encoding on the primary latent variable.
/// </summary>
internal static class Encoder
{
    /// <summary>
    /// Per-encode options. <see cref="Mode"/> determines the latent-split rule
    /// (Classic ⇒ no split; IntMult ⇒ primary = quotient by <see cref="MultBase"/>,
    /// secondary = remainder; FloatMult ⇒ primary = int_float_to_latent(round(num/base)),
    /// secondary = ULP adjustment toggle-centered).
    /// </summary>
    internal struct ChunkOptions
    {
        public ModeVariant Mode;
        /// <summary>For IntMult: the integer base. For FloatMult: <c>to_latent_ordered(base)</c>.</summary>
        public ulong MultBase;
        /// <summary>For FloatQuant: number of low mantissa bits routed to the secondary latent.</summary>
        public int FloatQuantK;
        /// <summary>Consecutive delta order in [0, 7]; 0 means no Consecutive delta.</summary>
        public int ConsecutiveDeltaOrder;
        /// <summary>Lookback window log in [1, 24]; 0 means no Lookback delta. Mutually exclusive with Consecutive.</summary>
        public int LookbackWindowNLog;
        /// <summary>Lookback state log; required when <see cref="LookbackWindowNLog"/> &gt; 0.</summary>
        public int LookbackStateNLog;
        /// <summary>If non-null, use Conv1 delta encoding with these parameters. Mutually exclusive with Consecutive/Lookback.</summary>
        public Conv1Encode.Conv1Config? Conv1Config;
    }

    public static byte[] Encode(
        Span<ulong> latents,
        NumberType numberType,
        LatentType latentType,
        int consecutiveDeltaOrder = 0)
        => Encode(latents, numberType, latentType, new ChunkOptions
        {
            Mode = ModeVariant.Classic,
            ConsecutiveDeltaOrder = consecutiveDeltaOrder,
        });

    public static byte[] Encode(
        Span<ulong> latents,
        NumberType numberType,
        LatentType latentType,
        ChunkOptions options)
    {
        if (options.ConsecutiveDeltaOrder < 0 || options.ConsecutiveDeltaOrder > Constants.MaxConsecutiveDeltaOrder)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"Pco: consecutive delta order must be in [0, {Constants.MaxConsecutiveDeltaOrder}]; got {options.ConsecutiveDeltaOrder}");
        }
        if (options.LookbackWindowNLog > 0)
        {
            if (options.ConsecutiveDeltaOrder > 0)
            {
                throw new ArgumentException(
                    "Pco: Consecutive and Lookback delta encodings are mutually exclusive",
                    nameof(options));
            }
            if (options.LookbackStateNLog < 0 || options.LookbackStateNLog > options.LookbackWindowNLog)
            {
                throw new ArgumentException(
                    $"Pco: lookback state_n_log ({options.LookbackStateNLog}) must be in [0, window_n_log={options.LookbackWindowNLog}]",
                    nameof(options));
            }
        }
        if (options.Conv1Config.HasValue)
        {
            if (options.ConsecutiveDeltaOrder > 0 || options.LookbackWindowNLog > 0)
            {
                throw new ArgumentException(
                    "Pco: Conv1 delta encoding is mutually exclusive with Consecutive/Lookback",
                    nameof(options));
            }
            if (latentType == LatentType.U64)
            {
                throw new ArgumentException(
                    "Pco: Conv1 delta encoding cannot be used with 64-bit latents",
                    nameof(options));
            }
        }
        if (options.Mode == ModeVariant.IntMult && options.MultBase <= 1)
        {
            throw new ArgumentException(
                $"Pco: IntMult mode requires base > 1; got {options.MultBase}",
                nameof(options));
        }
        if (options.Mode == ModeVariant.FloatMult
            && latentType != LatentType.U32
            && latentType != LatentType.U64)
        {
            throw new ArgumentException(
                $"Pco: FloatMult mode only supports f32/f64 (got latent type {latentType})",
                nameof(options));
        }
        if (options.Mode == ModeVariant.FloatQuant)
        {
            int latentBitsCheck = LatentTypes.BitWidth(latentType);
            if (options.FloatQuantK < 1 || options.FloatQuantK >= latentBitsCheck)
            {
                throw new ArgumentException(
                    $"Pco: FloatQuant k must be in [1, {latentBitsCheck - 1}]; got {options.FloatQuantK}",
                    nameof(options));
            }
        }

        int n = latents.Length;
        var w = new BitWriter(initialCapacity: Math.Max(64, 16 + n * 8));

        WriteStandaloneHeader(w, numberType, n);

        if (n > 0)
        {
            WriteChunk(w, latents, numberType, latentType, options);
        }

        // Termination byte.
        w.WriteAlignedBytes(new byte[] { Constants.MagicTerminationByte });

        return w.ToArray();
    }

    // ---------- Header ----------

    /// <summary>
    /// Write the .pco standalone header. Call once at the start of a streaming
    /// session before any chunk bytes; <paramref name="nHint"/> is a best-effort
    /// total-element preallocation hint (0 = unknown).
    /// </summary>
    internal static void WriteStandaloneHeaderPublic(BitWriter w, NumberType numberType, int nHint)
        => WriteStandaloneHeader(w, numberType, nHint);

    /// <summary>
    /// Encode a single chunk's bytes — preamble + chunk meta + page meta + page body —
    /// without header or terminator. The streaming writer calls this once per
    /// buffered chunk, prefixed by the header (once) and followed by a terminator
    /// byte at end-of-stream.
    /// </summary>
    internal static void WriteChunkPublic(
        BitWriter w,
        Span<ulong> latents,
        NumberType numberType,
        LatentType latentType,
        ChunkOptions options)
        => WriteChunk(w, latents, numberType, latentType, options);

    private static void WriteStandaloneHeader(BitWriter w, NumberType numberType, int nHint)
    {
        w.WriteAlignedBytes(new byte[]
        {
            Constants.MagicByte0, Constants.MagicByte1, Constants.MagicByte2, Constants.MagicByte3,
        });
        w.WriteBitsFromUInt64Up57((ulong)Constants.CurrentStandaloneVersion, Constants.BitsToEncodeStandaloneVersion);
        w.WriteAlignedBytes(new byte[] { (byte)numberType });
        WriteNHintVarint(w, (ulong)nHint);
        w.WriteAlignedBytes(new byte[] { (byte)Constants.CurrentFormatMajor, (byte)Constants.CurrentFormatMinor });
    }

    private static void WriteNHintVarint(BitWriter w, ulong n)
    {
        int power;
        if (n == 0)
        {
            power = 1;
        }
        else if (n <= uint.MaxValue)
        {
            power = BitMath.FloorLog2((uint)n) + 1;
        }
        else
        {
            power = 32 + BitMath.FloorLog2((uint)(n >> 32)) + 1;
        }
        w.WriteBitsFromUInt64Up57((ulong)(power - 1), Constants.BitsToEncodeVarintPower);
        w.WriteBitsFromUInt64(n, power);
        w.FinishByte();
    }

    // ---------- Chunk ----------

    private static void WriteChunk(BitWriter w, Span<ulong> latents, NumberType numberType, LatentType latentType, ChunkOptions options)
    {
        int n = latents.Length;
        if (n > (1 << Constants.BitsToEncodeNEntries))
        {
            throw new ArgumentException(
                $"Pco: chunk size {n} exceeds the per-chunk maximum of {1 << Constants.BitsToEncodeNEntries}; " +
                "multi-chunk encoding is not yet supported");
        }

        int latentBits = LatentTypes.BitWidth(latentType);
        ulong mask = latentBits == 64 ? ulong.MaxValue : (1UL << latentBits) - 1UL;
        ulong mid = 1UL << (latentBits - 1);

        // 1. Mode-specific split. Produces primary (always) and optional secondary
        //    arrays. Both are full-length n; primary will get delta applied.
        ulong[] primaryLatents;
        ulong[]? secondaryLatents;
        switch (options.Mode)
        {
            case ModeVariant.Classic:
                primaryLatents = latents.ToArray();
                secondaryLatents = null;
                break;
            case ModeVariant.IntMult:
                (primaryLatents, secondaryLatents) = IntMultSplit.Split(latents, options.MultBase);
                break;
            case ModeVariant.FloatMult:
                (primaryLatents, secondaryLatents) = latentType == LatentType.U32
                    ? FloatMultSplit.SplitF32(latents, options.MultBase)
                    : FloatMultSplit.SplitF64(latents, options.MultBase);
                break;
            case ModeVariant.FloatQuant:
                (primaryLatents, secondaryLatents) = FloatQuantSplit.Split(latents, options.FloatQuantK, latentBits);
                break;
            default:
                throw new NotSupportedException($"Pco: encoder mode {options.Mode} is not yet implemented");
        }

        // 2. Apply delta to PRIMARY (Consecutive or Lookback). Secondary uses
        //    NoOp (pco convention: secondary_uses_delta=false). For Lookback we
        //    also build a delta_latent_var holding the per-element lookback
        //    distances, which is encoded just like primary/secondary.
        int primaryNPerState;
        ulong[] primaryDeltaMoments;
        ulong[] primaryPostDelta;
        LatentVarEncoder? deltaLatentEnc = null;
        if (options.Conv1Config.HasValue)
        {
            var conv1 = options.Conv1Config.Value;
            primaryDeltaMoments = Conv1Encode.EncodeInPlace(conv1, primaryLatents, mask, mid);
            int primarySkip = Math.Min(conv1.Weights.Length, primaryLatents.Length);
            primaryPostDelta = SliceCopy(primaryLatents, primarySkip);
            primaryNPerState = conv1.Weights.Length;
        }
        else if (options.LookbackWindowNLog > 0)
        {
            int stateN = 1 << options.LookbackStateNLog;
            uint[] lookbacks = LookbackEncode.ChooseLookbacks(
                options.LookbackWindowNLog, options.LookbackStateNLog, primaryLatents);
            primaryDeltaMoments = LookbackEncode.EncodeInPlace(stateN, lookbacks, primaryLatents, mask, mid);
            int primarySkip = Math.Min(stateN, primaryLatents.Length);
            primaryPostDelta = SliceCopy(primaryLatents, primarySkip);
            primaryNPerState = stateN;

            var lookbackLatents = new ulong[lookbacks.Length];
            for (int i = 0; i < lookbacks.Length; i++) lookbackLatents[i] = lookbacks[i];
            deltaLatentEnc = new LatentVarEncoder(lookbackLatents, Array.Empty<ulong>(), LatentType.U32);
        }
        else
        {
            primaryDeltaMoments = ApplyConsecutiveEncodeFull(
                primaryLatents, options.ConsecutiveDeltaOrder, mask, mid);
            int primarySkip = Math.Min(options.ConsecutiveDeltaOrder, primaryLatents.Length);
            primaryPostDelta = SliceCopy(primaryLatents, primarySkip);
            primaryNPerState = options.ConsecutiveDeltaOrder;
        }

        // 3. Build per-var encoders.
        var primaryEnc = new LatentVarEncoder(primaryPostDelta, primaryDeltaMoments, latentType);
        // IntMult secondary (remainders) is unsigned in [0, base) — not toggle-centered.
        // FloatMult / FloatQuant secondaries WILL need toggle-center when added.
        LatentVarEncoder? secondaryEnc = secondaryLatents is null
            ? null
            : new LatentVarEncoder(secondaryLatents, Array.Empty<ulong>(), latentType);

        // 4. Chunk preamble.
        w.WriteAlignedBytes(new byte[] { (byte)numberType });
        w.WriteBitsFromUInt64Up57((ulong)(n - 1), Constants.BitsToEncodeNEntries);

        // 5. Chunk metadata: mode, delta encoding, then per-var bin tables (delta_latent first if Lookback).
        WriteModeBits(w, options, latentBits);
        WriteDeltaEncodingBits(w, options);
        deltaLatentEnc?.WriteChunkMeta(w);
        primaryEnc.WriteChunkMeta(w);
        secondaryEnc?.WriteChunkMeta(w);
        w.FinishByte();

        // 6. Page metadata: per-var (delta state + ANS final states), in order.
        deltaLatentEnc?.WritePageMeta(w);
        primaryEnc.WritePageMeta(w);
        secondaryEnc?.WritePageMeta(w);
        w.FinishByte();

        // 7. Page body: per FullBatchN-sized batch (in original-element index
        //    space), each var writes its own batch slice. The decoder uses
        //    primary's n_per_state to compute the delta_latent and primary
        //    batch sizes (both come out the same length per batch).
        int primaryCursor = 0;
        int deltaCursor = 0;
        int secondaryCursor = 0;
        for (int batchStart = 0; batchStart < n; batchStart += Constants.FullBatchN)
        {
            int batchN = Math.Min(Constants.FullBatchN, n - batchStart);
            int nRemaining = n - batchStart;
            int primaryPre = Math.Min(batchN, Math.Max(0, nRemaining - primaryNPerState));

            if (deltaLatentEnc is not null)
            {
                deltaLatentEnc.WriteBatchBody(w, deltaCursor, deltaCursor + primaryPre);
                deltaCursor += primaryPre;
            }
            primaryEnc.WriteBatchBody(w, primaryCursor, primaryCursor + primaryPre);
            primaryCursor += primaryPre;

            if (secondaryEnc is not null)
            {
                int secondaryPre = batchN; // secondary uses NoOp delta
                secondaryEnc.WriteBatchBody(w, secondaryCursor, secondaryCursor + secondaryPre);
                secondaryCursor += secondaryPre;
            }
        }
        w.FinishByte();
    }

    private static void WriteModeBits(BitWriter w, ChunkOptions options, int latentBits)
    {
        switch (options.Mode)
        {
            case ModeVariant.Classic:
                w.WriteBitsFromUInt64Up57(0, Constants.BitsToEncodeModeVariant);
                break;
            case ModeVariant.IntMult:
                w.WriteBitsFromUInt64Up57(1, Constants.BitsToEncodeModeVariant);
                w.WriteBitsFromUInt64(options.MultBase, latentBits);
                break;
            case ModeVariant.FloatMult:
                w.WriteBitsFromUInt64Up57(2, Constants.BitsToEncodeModeVariant);
                w.WriteBitsFromUInt64(options.MultBase, latentBits);
                break;
            case ModeVariant.FloatQuant:
                w.WriteBitsFromUInt64Up57(3, Constants.BitsToEncodeModeVariant);
                w.WriteBitsFromUInt64Up57((ulong)options.FloatQuantK, Constants.BitsToEncodeQuantizeK);
                break;
            default:
                throw new NotSupportedException($"Pco: encoder mode {options.Mode} is not yet implemented");
        }
    }

    private static void WriteDeltaEncodingBits(BitWriter w, ChunkOptions options)
    {
        if (options.Conv1Config.HasValue)
        {
            var conv1 = options.Conv1Config.Value;
            w.WriteBitsFromUInt64Up57(3, Constants.BitsToEncodeDeltaEncodingVariant); // Conv1
            w.WriteBitsFromUInt64Up57((ulong)conv1.Quantization, Constants.BitsToEncodeDeltaConvQuantization);
            // Bias is i64; write as latent (bits + MID).
            ulong biasLatent = unchecked((ulong)conv1.Bias - 0x8000_0000_0000_0000UL);
            w.WriteBitsFromUInt64(biasLatent, 64);
            // n_weights - 1 in 5 bits.
            w.WriteBitsFromUInt64Up57((ulong)(conv1.Weights.Length - 1), Constants.BitsToEncodeDeltaConvNWeights);
            // Each weight is i32 (per the wire format); store as latent (bits + MID).
            foreach (long wt in conv1.Weights)
            {
                if (wt < int.MinValue || wt > int.MaxValue)
                {
                    throw new ArgumentException($"Pco: Conv1 weight {wt} exceeds 32-bit range");
                }
                uint weightLatent = unchecked((uint)((int)wt - int.MinValue));
                w.WriteBitsFromUInt64(weightLatent, 32);
            }
        }
        else if (options.LookbackWindowNLog > 0)
        {
            w.WriteBitsFromUInt64Up57(2, Constants.BitsToEncodeDeltaEncodingVariant); // Lookback
            w.WriteBitsFromUInt64Up57((ulong)(options.LookbackWindowNLog - 1), Constants.BitsToEncodeDeltaLookbackWindowNLog);
            w.WriteBitsFromUInt64Up57((ulong)options.LookbackStateNLog, Constants.BitsToEncodeDeltaLookbackStateNLog);
            w.WriteBool(false); // secondary_uses_delta=false
        }
        else if (options.ConsecutiveDeltaOrder == 0)
        {
            w.WriteBitsFromUInt64Up57(0, Constants.BitsToEncodeDeltaEncodingVariant); // NoOp
        }
        else
        {
            w.WriteBitsFromUInt64Up57(1, Constants.BitsToEncodeDeltaEncodingVariant); // Consecutive
            w.WriteBitsFromUInt64Up57((ulong)options.ConsecutiveDeltaOrder, Constants.BitsToEncodeDeltaEncodingOrder);
            w.WriteBool(false); // secondary_uses_delta=false (always for our encoder)
        }
    }

    /// <summary>
    /// Apply Consecutive(order) delta encoding in place over the full array,
    /// then toggle-center the post-delta tail. Returns the order moments.
    /// </summary>
    private static ulong[] ApplyConsecutiveEncodeFull(ulong[] latents, int order, ulong mask, ulong mid)
    {
        if (order == 0)
        {
            return Array.Empty<ulong>();
        }

        var moments = new ulong[order];
        int len = latents.Length;
        int start = 0;
        for (int pass = 0; pass < order; pass++)
        {
            if (start >= len)
            {
                moments[pass] = 0;
                continue;
            }
            moments[pass] = latents[start];
            for (int i = len - 1; i > start; i--)
            {
                latents[i] = (latents[i] - latents[i - 1]) & mask;
            }
            start++;
        }
        for (int i = start; i < len; i++)
        {
            latents[i] = (latents[i] ^ mid) & mask;
        }
        return moments;
    }

    private static ulong[] SliceCopy(ulong[] src, int skip)
    {
        if (skip >= src.Length) return Array.Empty<ulong>();
        var dst = new ulong[src.Length - skip];
        Array.Copy(src, skip, dst, 0, dst.Length);
        return dst;
    }

}
