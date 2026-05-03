// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
#if NET8_0_OR_GREATER
using System.Runtime.Intrinsics;
#endif

namespace Clast.Pcodec.Internal;

/// <summary>
/// Effective delta encoding for a single latent variable. Distinct from the
/// chunk-level <see cref="DeltaEncoding"/>: e.g. the chunk-level encoding might
/// be Consecutive but a non-delta-encoded latent var sees NoOp here.
/// </summary>
internal struct EffectiveDeltaEncoding
{
    public DeltaEncodingVariant Variant;
    public int ConsecutiveOrder;        // valid for Consecutive
    public int LookbackStateN;          // valid for Lookback
    public int LookbackWindowN;         // valid for Lookback
    public int Conv1Quantization;       // valid for Conv1
    public long Conv1Bias;              // valid for Conv1
    public long[]? Conv1Weights;        // valid for Conv1; pre-sign-extended from i32

    public int NLatentsPerState => Variant switch
    {
        DeltaEncodingVariant.NoOp => 0,
        DeltaEncodingVariant.Consecutive => ConsecutiveOrder,
        DeltaEncodingVariant.Lookback => LookbackStateN,
        DeltaEncodingVariant.Conv1 => Conv1Weights!.Length,
        _ => 0,
    };

    public static EffectiveDeltaEncoding NoOp() => new EffectiveDeltaEncoding { Variant = DeltaEncodingVariant.NoOp };

    public static EffectiveDeltaEncoding ForLatentVar(in DeltaEncoding chunkDelta, bool isPrimary, bool isSecondary)
    {
        switch (chunkDelta.Variant)
        {
            case DeltaEncodingVariant.NoOp:
                return NoOp();
            case DeltaEncodingVariant.Consecutive:
                if (isSecondary && !chunkDelta.SecondaryUsesDelta)
                {
                    return NoOp();
                }
                return new EffectiveDeltaEncoding
                {
                    Variant = DeltaEncodingVariant.Consecutive,
                    ConsecutiveOrder = chunkDelta.Order,
                };
            case DeltaEncodingVariant.Lookback:
                if (isSecondary && !chunkDelta.SecondaryUsesDelta)
                {
                    return NoOp();
                }
                if (!isPrimary && !isSecondary)
                {
                    // delta latent var itself is never recursively delta-encoded.
                    return NoOp();
                }
                return new EffectiveDeltaEncoding
                {
                    Variant = DeltaEncodingVariant.Lookback,
                    LookbackStateN = 1 << chunkDelta.LookbackStateNLog,
                    LookbackWindowN = 1 << chunkDelta.LookbackWindowNLog,
                };
            case DeltaEncodingVariant.Conv1:
                // Conv1 only applies to the primary latent var; secondary takes NoOp.
                if (!isPrimary)
                {
                    return NoOp();
                }
                int[] srcWeights = chunkDelta.Conv1Weights!;
                long[] weights = new long[srcWeights.Length];
                for (int i = 0; i < srcWeights.Length; i++)
                {
                    weights[i] = srcWeights[i]; // sign-extend i32 -> i64
                }
                return new EffectiveDeltaEncoding
                {
                    Variant = DeltaEncodingVariant.Conv1,
                    Conv1Quantization = chunkDelta.Conv1Quantization,
                    Conv1Bias = chunkDelta.Conv1Bias,
                    Conv1Weights = weights,
                };
            default:
                throw new NotSupportedException($"Pco: delta variant {chunkDelta.Variant} not yet supported");
        }
    }
}

/// <summary>
/// Per-latent-variable batch decoder. Owns the ANS table, ANS state indices,
/// effective delta encoding, and any per-latent-var delta state (Consecutive
/// moments or Lookback window buffer).
/// </summary>
internal sealed class LatentVarBatchDecoder
{
    private const int MaxLookbackWindowNLog = 24;

    public readonly AnsDecoder Ans;
    public readonly uint[] StateIdxs;
    public readonly ulong LatentMask;
    public readonly ulong LatentMid;
    public readonly EffectiveDeltaEncoding Delta;
    /// <summary>Max <c>offset_bits</c> across all bins; controls the offset-read
    /// vectorization path (simple u64 read for ≤ 57, wide for > 57).</summary>
    public readonly int MaxOffsetBits;

    // Consecutive state.
    public readonly ulong[]? ConsecutiveMoments;

    // Lookback state.
    public readonly ulong[]? LookbackBuffer;
    public int LookbackPos;

    // Conv1 state: rolling window of the most recent `order` decoded latents
    // (carries across batches). Reused as a scratch buffer during decode.
    public readonly ulong[]? Conv1State;

    public LatentVarBatchDecoder(
        ChunkLatentVarMeta clv,
        PageLatentVarMeta plv,
        in EffectiveDeltaEncoding delta)
    {
        Ans = AnsDecoder.Build(clv);
        StateIdxs = (uint[])plv.AnsFinalStateIdxs.Clone();
        int latentBits = LatentTypes.BitWidth(clv.LatentType);
        LatentMask = latentBits == 64 ? ulong.MaxValue : (1UL << latentBits) - 1UL;
        LatentMid = 1UL << (latentBits - 1);
        Delta = delta;

        int maxOffsetBits = 0;
        foreach (var bin in clv.Bins)
        {
            if (bin.OffsetBits > maxOffsetBits)
            {
                maxOffsetBits = bin.OffsetBits;
            }
        }
        MaxOffsetBits = maxOffsetBits;

        switch (delta.Variant)
        {
            case DeltaEncodingVariant.NoOp:
                break;

            case DeltaEncodingVariant.Consecutive:
                if (plv.DeltaState.Length != delta.ConsecutiveOrder)
                {
                    throw new InvalidDataException(
                        $"Pco: page delta state has {plv.DeltaState.Length} values; expected {delta.ConsecutiveOrder} for Consecutive");
                }
                ConsecutiveMoments = (ulong[])plv.DeltaState.Clone();
                break;

            case DeltaEncodingVariant.Lookback:
                int windowNLog = BitMath.FloorLog2((uint)delta.LookbackWindowN);
                if (windowNLog > MaxLookbackWindowNLog)
                {
                    throw new InvalidDataException(
                        $"Pco: lookback window_n_log ({windowNLog}) exceeds the implementation cap of {MaxLookbackWindowNLog}");
                }
                if (plv.DeltaState.Length != delta.LookbackStateN)
                {
                    throw new InvalidDataException(
                        $"Pco: page delta state has {plv.DeltaState.Length} values; expected {delta.LookbackStateN} for Lookback");
                }
                int bufferN = Math.Max(delta.LookbackWindowN, Constants.FullBatchN) * 2;
                LookbackBuffer = new ulong[bufferN];
                // Place the seed state at [window_n - state_n .. window_n).
                int dstStart = delta.LookbackWindowN - delta.LookbackStateN;
                Array.Copy(plv.DeltaState, 0, LookbackBuffer, dstStart, delta.LookbackStateN);
                LookbackPos = delta.LookbackWindowN;
                break;

            case DeltaEncodingVariant.Conv1:
                if (latentBits > 32)
                {
                    throw new InvalidDataException(
                        "Pco: Conv1 delta encoding cannot be used with 64-bit latents");
                }
                int conv1Order = delta.Conv1Weights!.Length;
                if (plv.DeltaState.Length != conv1Order)
                {
                    throw new InvalidDataException(
                        $"Pco: page delta state has {plv.DeltaState.Length} values; expected {conv1Order} for Conv1");
                }
                Conv1State = (ulong[])plv.DeltaState.Clone();
                break;

            default:
                throw new NotSupportedException(
                    $"Pco: delta encoding {delta.Variant} not yet supported");
        }

        int tableSize = Ans.TableSize;
        for (int i = 0; i < StateIdxs.Length; i++)
        {
            if (StateIdxs[i] >= tableSize)
            {
                throw new InvalidDataException(
                    $"Pco: ANS final state index {StateIdxs[i]} >= table size {tableSize}");
            }
        }
    }

    /// <summary>
    /// Compute the number of post-delta latents stored in this batch's body.
    /// Equals <paramref name="batchN"/> for NoOp; smaller on the final batch
    /// when delta-encoded (the missing slots are seeded by per-latent-var state).
    /// </summary>
    public int ComputePreDeltaLen(int batchN, int nRemainingTotal)
    {
        int nPerState = Delta.NLatentsPerState;
        return nPerState == 0
            ? batchN
            : Math.Min(Constants.FullBatchN, Math.Max(0, nRemainingTotal - nPerState));
    }

    /// <summary>
    /// Read <paramref name="preDeltaLen"/> post-delta latents from the bit stream
    /// into <paramref name="dst"/>[0..preDeltaLen]. Slots [preDeltaLen, batchN)
    /// are not written.
    /// </summary>
    public void ReadPostDelta(
        ref BitReader reader,
        Span<ulong> dst,
        int preDeltaLen,
        byte[] offsetBitsScratch,
        uint[] offsetBitsCsumScratch)
    {
        AnsNode[] nodes = Ans.Nodes;
        ulong[] lowers = Ans.StateLowers;
        uint[] stateIdxs = StateIdxs;
        byte[] offsetBits = offsetBitsScratch;
        uint[] offsetBitsCsum = offsetBitsCsumScratch;

        // Phase 1: ANS-decode bin indices, recording per-element bin lower,
        // offset_bits, and the cumulative sum of offset_bits up to (but not
        // including) the current element. The csum is used by Phase 2 to read
        // each offset from a precomputed bit position without per-element
        // bit-reader state updates.
        uint csum = 0;
        if (nodes.Length > 1)
        {
            // Read ONE u64 per 4-element block and extract 4 ANS values via
            // shifts — matches the Rust pco `read_full_ans_symbols` trick.
            // Constraint: ANS_INTERLEAVING (4) * MAX_ANS_BITS (14) = 56 ≤ 57,
            // so 4 sequential ANS values plus up to 7 bits of leading slack
            // always fit in a single u64.
            ReadOnlySpan<byte> src = reader.Source;
            long staleByteIdx = reader.StaleByteIdx;
            uint bitsPastByte = reader.BitsPastByte;

            uint s0 = stateIdxs[0];
            uint s1 = stateIdxs[1];
            uint s2 = stateIdxs[2];
            uint s3 = stateIdxs[3];

            int preDeltaLen4 = preDeltaLen & ~3;
            int i = 0;
            for (; i < preDeltaLen4; i += 4)
            {
                staleByteIdx += bitsPastByte >> 3;
                bitsPastByte &= 7;
                ulong packed = ReadU64Unaligned(ref MemoryMarshal.GetReference(src), (int)staleByteIdx);

                AnsNode n0 = nodes[s0];
                dst[i + 0] = lowers[s0];
                offsetBits[i + 0] = n0.OffsetBits;
                offsetBitsCsum[i + 0] = csum;
                csum += n0.OffsetBits;
                uint ansVal0 = (uint)((packed >> (int)bitsPastByte) & ((1UL << n0.BitsToRead) - 1UL));
                s0 = n0.NextStateIdxBase + ansVal0;
                bitsPastByte += n0.BitsToRead;

                AnsNode n1 = nodes[s1];
                dst[i + 1] = lowers[s1];
                offsetBits[i + 1] = n1.OffsetBits;
                offsetBitsCsum[i + 1] = csum;
                csum += n1.OffsetBits;
                uint ansVal1 = (uint)((packed >> (int)bitsPastByte) & ((1UL << n1.BitsToRead) - 1UL));
                s1 = n1.NextStateIdxBase + ansVal1;
                bitsPastByte += n1.BitsToRead;

                AnsNode n2 = nodes[s2];
                dst[i + 2] = lowers[s2];
                offsetBits[i + 2] = n2.OffsetBits;
                offsetBitsCsum[i + 2] = csum;
                csum += n2.OffsetBits;
                uint ansVal2 = (uint)((packed >> (int)bitsPastByte) & ((1UL << n2.BitsToRead) - 1UL));
                s2 = n2.NextStateIdxBase + ansVal2;
                bitsPastByte += n2.BitsToRead;

                AnsNode n3 = nodes[s3];
                dst[i + 3] = lowers[s3];
                offsetBits[i + 3] = n3.OffsetBits;
                offsetBitsCsum[i + 3] = csum;
                csum += n3.OffsetBits;
                uint ansVal3 = (uint)((packed >> (int)bitsPastByte) & ((1UL << n3.BitsToRead) - 1UL));
                s3 = n3.NextStateIdxBase + ansVal3;
                bitsPastByte += n3.BitsToRead;
            }

            reader.StaleByteIdx = staleByteIdx;
            reader.BitsPastByte = bitsPastByte;

            // Tail (last 0-3 elements) uses the regular per-call reader since the
            // u64-per-4 invariant no longer holds.
            uint[] s = { s0, s1, s2, s3 };
            for (; i < preDeltaLen; i++)
            {
                int j = i & 3;
                AnsNode node = nodes[s[j]];
                dst[i] = lowers[s[j]];
                offsetBits[i] = node.OffsetBits;
                offsetBitsCsum[i] = csum;
                csum += node.OffsetBits;
                s[j] = node.NextStateIdxBase + reader.ReadBitsToUInt32(node.BitsToRead);
            }
            stateIdxs[0] = s[0];
            stateIdxs[1] = s[1];
            stateIdxs[2] = s[2];
            stateIdxs[3] = s[3];
        }
        else
        {
            byte ob = nodes[0].OffsetBits;
            ulong lower = lowers[0];
            for (int i = 0; i < preDeltaLen; i++)
            {
                offsetBits[i] = ob;
                offsetBitsCsum[i] = csum;
                csum += ob;
                dst[i] = lower;
            }
        }

        // Phase 2: vectorized offset reads. Each iteration is independent (no
        // bit-reader-state dependency), giving the JIT room to unroll/vectorize.
        if (csum > 0)
        {
            if (MaxOffsetBits <= 57)
            {
                ReadOffsetsSimple(ref reader, dst, preDeltaLen, offsetBits, offsetBitsCsum, csum);
            }
            else
            {
                ReadOffsetsWide(ref reader, dst, preDeltaLen, offsetBits, offsetBitsCsum, csum);
            }
        }
    }

    /// <summary>
    /// Vectorized offset reads for chunks where every offset fits in 57 bits.
    /// One unaligned u64 read + shift + mask per element; the shift is at most 7
    /// bits so the high bits of each read are discarded by the mask. The reads
    /// are bounds-check-free because the BitReader contract requires
    /// <see cref="Constants.OvershootPadding"/> trailing bytes.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ReadOffsetsSimple(
        ref BitReader reader,
        Span<ulong> dst,
        int preDeltaLen,
        byte[] offsetBits,
        uint[] offsetBitsCsum,
        uint totalOffsetBits)
    {
        ReadOnlySpan<byte> src = reader.Source;
        ref byte srcRef = ref MemoryMarshal.GetReference(src);
        ulong baseBits = (ulong)reader.StaleByteIdx * 8 + reader.BitsPastByte;
        for (int i = 0; i < preDeltaLen; i++)
        {
            int ob = offsetBits[i];
            ulong bitIdx = baseBits + offsetBitsCsum[i];
            int byteIdx = (int)(bitIdx >> 3);
            int shift = (int)(bitIdx & 7);
            ulong word = ReadU64Unaligned(ref srcRef, byteIdx);
            ulong mask = (1UL << ob) - 1UL;
            dst[i] += (word >> shift) & mask;
        }
        ulong finalBits = baseBits + totalOffsetBits;
        reader.StaleByteIdx = (long)(finalBits >> 3);
        reader.BitsPastByte = (uint)(finalBits & 7);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong ReadU64Unaligned(ref byte src, int byteIdx)
    {
        ulong v = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref src, byteIdx));
        // Pco bit-stream is little-endian; ReadUnaligned reads native byte order.
        return BitConverter.IsLittleEndian ? v : BinaryPrimitives.ReverseEndianness(v);
    }

    /// <summary>
    /// Wide offset reads for chunks containing offsets &gt; 57 bits (only u64
    /// latents with extreme value spreads). Reads two overlapping u64s and OR-
    /// merges them; identical to the Rust <c>read_almost_u64x2_at</c> path.
    /// </summary>
    private static void ReadOffsetsWide(
        ref BitReader reader,
        Span<ulong> dst,
        int preDeltaLen,
        byte[] offsetBits,
        uint[] offsetBitsCsum,
        uint totalOffsetBits)
    {
        ReadOnlySpan<byte> src = reader.Source;
        ref byte srcRef = ref MemoryMarshal.GetReference(src);
        ulong baseBits = (ulong)reader.StaleByteIdx * 8 + reader.BitsPastByte;
        for (int i = 0; i < preDeltaLen; i++)
        {
            int ob = offsetBits[i];
            ulong bitIdx = baseBits + offsetBitsCsum[i];
            int byteIdx = (int)(bitIdx >> 3);
            int shift = (int)(bitIdx & 7);
            ulong first = ReadU64Unaligned(ref srcRef, byteIdx);
            ulong second = ReadU64Unaligned(ref srcRef, byteIdx + 7);
            ulong combined = (first >> shift) | (second << (56 - shift));
            ulong mask = ob >= 64 ? ulong.MaxValue : (1UL << ob) - 1UL;
            dst[i] += combined & mask;
        }
        ulong finalBits = baseBits + totalOffsetBits;
        reader.StaleByteIdx = (long)(finalBits >> 3);
        reader.BitsPastByte = (uint)(finalBits & 7);
    }

    /// <summary>
    /// Apply the latent var's delta encoding to <paramref name="dst"/>[0..batchN]
    /// in place. For NoOp, this is a no-op. For Consecutive, applies the cumsum
    /// using the persisted moments. For Lookback, expects <paramref name="lookbacks"/>
    /// (the lookback indices read from the delta latent var) and uses the persisted
    /// window buffer.
    /// </summary>
    public void ApplyDelta(Span<ulong> dst, int batchN, int preDeltaLen, ReadOnlySpan<ulong> lookbacks)
    {
        switch (Delta.Variant)
        {
            case DeltaEncodingVariant.NoOp:
                return;

            case DeltaEncodingVariant.Consecutive:
                ApplyConsecutive(dst, batchN, preDeltaLen);
                return;

            case DeltaEncodingVariant.Lookback:
                ApplyLookback(dst, batchN, lookbacks);
                return;

            case DeltaEncodingVariant.Conv1:
                ApplyConv1(dst, batchN, preDeltaLen);
                return;

            default:
                throw new NotSupportedException(
                    $"Pco: delta encoding {Delta.Variant} not yet supported");
        }
    }

    private void ApplyConsecutive(Span<ulong> dst, int batchN, int preDeltaLen)
    {
        ulong mid = LatentMid;
        ulong mask = LatentMask;
        for (int i = preDeltaLen; i < batchN; i++)
        {
            dst[i] = 0;
        }
        for (int i = 0; i < batchN; i++)
        {
            dst[i] = (dst[i] ^ mid) & mask;
        }

        // For order=1, SIMD Hillis–Steele prefix sum beats scalar by ~16% on
        // the i32-ascending workload. For order ≥ 2, the scalar single-pass
        // cascade keeps all N moments in registers and beats per-moment SIMD
        // prefix-sum passes (which incur N reads+writes of dst plus per-pass
        // SIMD setup costs); measured the SIMD multi-pass at ~18% slower than
        // scalar single-pass on order-6 sine. So: SIMD for N=1 only.
        ulong[] moments = ConsecutiveMoments!;
        switch (moments.Length)
        {
            case 1:
#if NET8_0_OR_GREATER
                if (Vector256.IsHardwareAccelerated && batchN >= Vector256<ulong>.Count)
                {
                    moments[0] = SimdPrefixSumOnePass(dst, batchN, moments[0], mask);
                    return;
                }
#endif
                SinglePassCumsum1(dst, batchN, moments, mask);
                return;
            case 2: SinglePassCumsum2(dst, batchN, moments, mask); return;
            case 3: SinglePassCumsum3(dst, batchN, moments, mask); return;
            case 4: SinglePassCumsum4(dst, batchN, moments, mask); return;
            case 5: SinglePassCumsum5(dst, batchN, moments, mask); return;
            case 6: SinglePassCumsum6(dst, batchN, moments, mask); return;
            case 7: SinglePassCumsum7(dst, batchN, moments, mask); return;
            default: SinglePassCumsumGeneric(dst, batchN, moments, mask); return;
        }
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// One pass of order-1 exclusive cumsum with a starting carry, using
    /// Vector256&lt;ulong&gt; Hillis–Steele scan for the in-vector portion.
    /// Returns the final carry so callers (multi-pass) can persist it.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong SimdPrefixSumOnePass(Span<ulong> dst, int batchN, ulong startCarry, ulong mask)
    {
        Vector256<ulong> maskVec = Vector256.Create(mask);
        Vector256<ulong> shuf1 = Vector256.Create(4UL, 0UL, 1UL, 2UL);
        Vector256<ulong> shuf2 = Vector256.Create(4UL, 4UL, 0UL, 1UL);
        ref ulong dstRef = ref MemoryMarshal.GetReference(dst);

        ulong carry = startCarry;
        int i = 0;
        int batchN4 = batchN & ~3;
        for (; i < batchN4; i += 4)
        {
            ref ulong slotRef = ref Unsafe.Add(ref dstRef, i);
            Vector256<ulong> input = Vector256.LoadUnsafe(ref slotRef);
            Vector256<ulong> partial1 = input + Vector256.Shuffle(input, shuf1);
            Vector256<ulong> inclusive = partial1 + Vector256.Shuffle(partial1, shuf2);
            Vector256<ulong> exclusiveBase = Vector256.Shuffle(inclusive, shuf1);
            Vector256<ulong> output = (exclusiveBase + Vector256.Create(carry)) & maskVec;
            output.StoreUnsafe(ref slotRef);
            carry = (carry + inclusive.GetElement(3)) & mask;
        }

        for (; i < batchN; i++)
        {
            ref ulong slot = ref Unsafe.Add(ref dstRef, i);
            ulong input = slot;
            slot = carry;
            carry = (carry + input) & mask;
        }

        return carry;
    }
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SinglePassCumsum1(Span<ulong> dst, int batchN, ulong[] m, ulong mask)
    {
        ulong m0 = m[0];
        ref ulong dstRef = ref MemoryMarshal.GetReference(dst);
        for (int i = 0; i < batchN; i++)
        {
            ref ulong slot = ref Unsafe.Add(ref dstRef, i);
            ulong input = slot;
            slot = m0;
            m0 = (m0 + input) & mask;
        }
        m[0] = m0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SinglePassCumsum2(Span<ulong> dst, int batchN, ulong[] m, ulong mask)
    {
        ulong m0 = m[0], m1 = m[1];
        ref ulong dstRef = ref MemoryMarshal.GetReference(dst);
        for (int i = 0; i < batchN; i++)
        {
            ref ulong slot = ref Unsafe.Add(ref dstRef, i);
            ulong input = slot;
            slot = m0;
            m0 = (m0 + m1) & mask;
            m1 = (m1 + input) & mask;
        }
        m[0] = m0; m[1] = m1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SinglePassCumsum3(Span<ulong> dst, int batchN, ulong[] m, ulong mask)
    {
        ulong m0 = m[0], m1 = m[1], m2 = m[2];
        ref ulong dstRef = ref MemoryMarshal.GetReference(dst);
        for (int i = 0; i < batchN; i++)
        {
            ref ulong slot = ref Unsafe.Add(ref dstRef, i);
            ulong input = slot;
            slot = m0;
            m0 = (m0 + m1) & mask;
            m1 = (m1 + m2) & mask;
            m2 = (m2 + input) & mask;
        }
        m[0] = m0; m[1] = m1; m[2] = m2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SinglePassCumsum4(Span<ulong> dst, int batchN, ulong[] m, ulong mask)
    {
        ulong m0 = m[0], m1 = m[1], m2 = m[2], m3 = m[3];
        ref ulong dstRef = ref MemoryMarshal.GetReference(dst);
        for (int i = 0; i < batchN; i++)
        {
            ref ulong slot = ref Unsafe.Add(ref dstRef, i);
            ulong input = slot;
            slot = m0;
            m0 = (m0 + m1) & mask;
            m1 = (m1 + m2) & mask;
            m2 = (m2 + m3) & mask;
            m3 = (m3 + input) & mask;
        }
        m[0] = m0; m[1] = m1; m[2] = m2; m[3] = m3;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SinglePassCumsum5(Span<ulong> dst, int batchN, ulong[] m, ulong mask)
    {
        ulong m0 = m[0], m1 = m[1], m2 = m[2], m3 = m[3], m4 = m[4];
        ref ulong dstRef = ref MemoryMarshal.GetReference(dst);
        for (int i = 0; i < batchN; i++)
        {
            ref ulong slot = ref Unsafe.Add(ref dstRef, i);
            ulong input = slot;
            slot = m0;
            m0 = (m0 + m1) & mask;
            m1 = (m1 + m2) & mask;
            m2 = (m2 + m3) & mask;
            m3 = (m3 + m4) & mask;
            m4 = (m4 + input) & mask;
        }
        m[0] = m0; m[1] = m1; m[2] = m2; m[3] = m3; m[4] = m4;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SinglePassCumsum6(Span<ulong> dst, int batchN, ulong[] m, ulong mask)
    {
        ulong m0 = m[0], m1 = m[1], m2 = m[2], m3 = m[3], m4 = m[4], m5 = m[5];
        ref ulong dstRef = ref MemoryMarshal.GetReference(dst);
        for (int i = 0; i < batchN; i++)
        {
            ref ulong slot = ref Unsafe.Add(ref dstRef, i);
            ulong input = slot;
            slot = m0;
            m0 = (m0 + m1) & mask;
            m1 = (m1 + m2) & mask;
            m2 = (m2 + m3) & mask;
            m3 = (m3 + m4) & mask;
            m4 = (m4 + m5) & mask;
            m5 = (m5 + input) & mask;
        }
        m[0] = m0; m[1] = m1; m[2] = m2; m[3] = m3; m[4] = m4; m[5] = m5;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SinglePassCumsum7(Span<ulong> dst, int batchN, ulong[] m, ulong mask)
    {
        ulong m0 = m[0], m1 = m[1], m2 = m[2], m3 = m[3], m4 = m[4], m5 = m[5], m6 = m[6];
        ref ulong dstRef = ref MemoryMarshal.GetReference(dst);
        for (int i = 0; i < batchN; i++)
        {
            ref ulong slot = ref Unsafe.Add(ref dstRef, i);
            ulong input = slot;
            slot = m0;
            m0 = (m0 + m1) & mask;
            m1 = (m1 + m2) & mask;
            m2 = (m2 + m3) & mask;
            m3 = (m3 + m4) & mask;
            m4 = (m4 + m5) & mask;
            m5 = (m5 + m6) & mask;
            m6 = (m6 + input) & mask;
        }
        m[0] = m0; m[1] = m1; m[2] = m2; m[3] = m3; m[4] = m4; m[5] = m5; m[6] = m6;
    }

    /// <summary>Generic single-pass for order &gt; 7 (not produced by the format
    /// today, but covered for forward compatibility).</summary>
    private static void SinglePassCumsumGeneric(Span<ulong> dst, int batchN, ulong[] m, ulong mask)
    {
        int N = m.Length;
        for (int i = 0; i < batchN; i++)
        {
            ulong input = dst[i];
            dst[i] = m[0];
            for (int k = 0; k < N - 1; k++)
            {
                m[k] = (m[k] + m[k + 1]) & mask;
            }
            m[N - 1] = (m[N - 1] + input) & mask;
        }
    }

    private void ApplyConv1(Span<ulong> dst, int batchN, int preDeltaLen)
    {
        // toggle_center on the full batch (post-delta + garbage tail).
        ulong mid = LatentMid;
        ulong mask = LatentMask;
        for (int i = preDeltaLen; i < batchN; i++)
        {
            dst[i] = 0;
        }
        for (int i = 0; i < batchN; i++)
        {
            dst[i] = (dst[i] ^ mid) & mask;
        }

        long[] weights = Delta.Conv1Weights!;
        long bias = Delta.Conv1Bias;
        int order = weights.Length;
        int q = Delta.Conv1Quantization;
        ulong[] state = Conv1State!;

        // residuals = state | dst (length: order + batchN)
        var residuals = new ulong[order + batchN];
        Array.Copy(state, 0, residuals, 0, order);
        for (int i = 0; i < batchN; i++)
        {
            residuals[order + i] = dst[i];
        }

        // Decode in place: for each residual past the order-prefix, add the
        // prediction from the previous `order` residuals.
        for (int i = order; i < residuals.Length; i++)
        {
            long s = bias;
            for (int j = 0; j < order; j++)
            {
                // L::Conv = signed wider than L (i64 covers all supported widths).
                // residuals[i-order+j] is an unsigned latent; zero-extend to long.
                s = unchecked(s + weights[j] * (long)residuals[i - order + j]);
            }
            long prediction = Math.Max(s, 0L) >> q;
            residuals[i] = unchecked(residuals[i] + (ulong)prediction) & mask;
        }

        // Copy decoded values back to dst, save trailing `order` as the new state.
        for (int i = 0; i < batchN; i++)
        {
            dst[i] = residuals[i];
        }
        Array.Copy(residuals, batchN, state, 0, order);
    }

    private void ApplyLookback(Span<ulong> dst, int batchN, ReadOnlySpan<ulong> lookbacks)
    {
        // 1. toggle_center on the post-delta latents.
        ulong mid = LatentMid;
        ulong mask = LatentMask;
        for (int i = 0; i < batchN; i++)
        {
            dst[i] = (dst[i] ^ mid) & mask;
        }

        ulong[] buf = LookbackBuffer!;
        int windowN = Delta.LookbackWindowN;
        int stateN = Delta.LookbackStateN;
        int startPos = LookbackPos;

        // 2. Cycle the buffer if we'd overflow.
        if (startPos + batchN > buf.Length)
        {
            Array.Copy(buf, startPos - windowN, buf, 0, windowN);
            startPos = windowN;
        }

        // 3. Apply lookbacks to fill window buffer with reconstructed values.
        // Iterate min(latents, lookbacks) — last batch may have fewer lookbacks
        // than latents (the tail slots are seeded from the prior buffer state).
        int loopN = Math.Min(batchN, lookbacks.Length);
        for (int i = 0; i < loopN; i++)
        {
            ulong lookback = lookbacks[i];
            if (lookback == 0 || lookback > (ulong)windowN)
            {
                throw new InvalidDataException(
                    $"Pco: delta lookback {lookback} exceeds window of {windowN}");
            }
            int pos = startPos + i;
            buf[pos] = (dst[i] + buf[pos - (int)lookback]) & mask;
        }

        // 4. Copy reconstructed values back into dst, including the state_n
        // tail from the previous batch / initial seed.
        int srcStart = startPos - stateN;
        for (int i = 0; i < batchN; i++)
        {
            dst[i] = buf[srcStart + i];
        }

        LookbackPos = startPos + batchN;
    }
}

/// <summary>
/// Stateful page-body decoder. Driven one batch (≤ 256 latents) at a time so
/// the bit stream is consumed in the same per-batch order the format requires.
/// </summary>
/// <remarks>
/// Supports Classic / IntMult / FloatMult / FloatQuant modes, and NoOp /
/// Consecutive / Lookback delta encoding (with primary, secondary, and delta-
/// latent variables). Conv1 delta and Dict mode throw
/// <see cref="NotSupportedException"/> until they are wired up.
/// </remarks>
internal sealed class PageDecoder
{
    private readonly LatentVarBatchDecoder _primary;
    private readonly LatentVarBatchDecoder? _secondary;
    private readonly LatentVarBatchDecoder? _deltaLatent;
    private readonly byte[] _scratchOffsetBits;
    private readonly uint[] _scratchOffsetBitsCsum;
    private readonly ulong[] _deltaLatentScratch;
    private int _nRemaining;

    public PageDecoder(in ChunkMeta chunkMeta, in PageMeta pageMeta, int totalN)
    {
        var deltaVariant = chunkMeta.DeltaEncoding.Variant;
        if (deltaVariant != DeltaEncodingVariant.NoOp
            && deltaVariant != DeltaEncodingVariant.Consecutive
            && deltaVariant != DeltaEncodingVariant.Lookback
            && deltaVariant != DeltaEncodingVariant.Conv1)
        {
            throw new NotSupportedException(
                $"Pco: delta encoding {deltaVariant} is not yet implemented");
        }

        var primaryDelta = EffectiveDeltaEncoding.ForLatentVar(chunkMeta.DeltaEncoding, isPrimary: true, isSecondary: false);
        _primary = new LatentVarBatchDecoder(chunkMeta.PrimaryLatentVar, pageMeta.PrimaryLatentVar, primaryDelta);

        if (chunkMeta.SecondaryLatentVar.HasValue)
        {
            var secondaryDelta = EffectiveDeltaEncoding.ForLatentVar(chunkMeta.DeltaEncoding, isPrimary: false, isSecondary: true);
            _secondary = new LatentVarBatchDecoder(
                chunkMeta.SecondaryLatentVar.Value,
                pageMeta.SecondaryLatentVar!.Value,
                secondaryDelta);
        }
        else if (chunkMeta.Mode.Variant != ModeVariant.Classic && chunkMeta.Mode.Variant != ModeVariant.Dict)
        {
            // Classic and Dict produce only a primary latent var; everything else
            // must produce a secondary.
            throw new InvalidDataException(
                $"Pco: mode {chunkMeta.Mode.Variant} requires a secondary latent var but none was found");
        }

        if (chunkMeta.DeltaLatentVar.HasValue)
        {
            if (deltaVariant != DeltaEncodingVariant.Lookback)
            {
                throw new InvalidDataException(
                    $"Pco: delta latent var only valid for Lookback delta encoding, got {deltaVariant}");
            }
            var deltaLatentDelta = EffectiveDeltaEncoding.NoOp();
            _deltaLatent = new LatentVarBatchDecoder(
                chunkMeta.DeltaLatentVar.Value,
                pageMeta.DeltaLatentVar!.Value,
                deltaLatentDelta);
        }
        else if (deltaVariant == DeltaEncodingVariant.Lookback)
        {
            throw new InvalidDataException(
                "Pco: Lookback delta encoding requires a delta latent var");
        }

        _scratchOffsetBits = new byte[Constants.FullBatchN];
        _scratchOffsetBitsCsum = new uint[Constants.FullBatchN];
        _deltaLatentScratch = _deltaLatent is not null ? new ulong[Constants.FullBatchN] : Array.Empty<ulong>();
        _nRemaining = totalN;
    }

    public bool HasSecondary => _secondary is not null;

    public int NRemaining => _nRemaining;

    public bool IsFinished => _nRemaining == 0;

    public int ReadBatch(ref BitReader reader, Span<ulong> primary, Span<ulong> secondary)
    {
        if (_nRemaining == 0)
        {
            return 0;
        }

        int batchN = Math.Min(_nRemaining, Constants.FullBatchN);
        if (primary.Length < batchN)
        {
            throw new ArgumentException(
                $"Pco: primary destination must have at least {batchN} entries; got {primary.Length}",
                nameof(primary));
        }
        if (_secondary is not null && secondary.Length < batchN)
        {
            throw new ArgumentException(
                $"Pco: secondary destination must have at least {batchN} entries; got {secondary.Length}",
                nameof(secondary));
        }

        int nRemainingThisBatch = _nRemaining;

        // 1. Delta latent var (Lookback only). Its pre_delta_len is the same as
        //    primary's: limit = min(batch_n, n_remaining - primary.n_per_state).
        int deltaLatentLen = 0;
        if (_deltaLatent is not null)
        {
            int primaryNPerState = _primary.Delta.NLatentsPerState;
            deltaLatentLen = Math.Min(batchN, Math.Max(0, nRemainingThisBatch - primaryNPerState));
            _deltaLatent.ReadPostDelta(ref reader, _deltaLatentScratch, deltaLatentLen, _scratchOffsetBits, _scratchOffsetBitsCsum);
            // delta latent var has NoOp delta — nothing to apply.
        }

        // 2. Primary.
        int primaryPreDeltaLen = _primary.ComputePreDeltaLen(batchN, nRemainingThisBatch);
        _primary.ReadPostDelta(ref reader, primary, primaryPreDeltaLen, _scratchOffsetBits, _scratchOffsetBitsCsum);
        ReadOnlySpan<ulong> lookbacks = _deltaLatent is not null
            ? new ReadOnlySpan<ulong>(_deltaLatentScratch, 0, deltaLatentLen)
            : default;
        _primary.ApplyDelta(primary, batchN, primaryPreDeltaLen, lookbacks);

        // 3. Secondary.
        if (_secondary is not null)
        {
            int secondaryPreDeltaLen = _secondary.ComputePreDeltaLen(batchN, nRemainingThisBatch);
            _secondary.ReadPostDelta(ref reader, secondary, secondaryPreDeltaLen, _scratchOffsetBits, _scratchOffsetBitsCsum);
            // Secondary doesn't use Lookback (only primary does).
            _secondary.ApplyDelta(secondary, batchN, secondaryPreDeltaLen, default);
        }

        _nRemaining -= batchN;
        if (_nRemaining == 0)
        {
            reader.DrainEmptyByte("end of page");
        }

        return batchN;
    }
}
