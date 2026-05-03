// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Clast.Pcodec.Internal;

namespace Clast.Pcodec;

/// <summary>
/// Entry point for the Clast.Pcodec implementation of the Pco numeric compression format.
/// The format specification is at https://github.com/pcodec/pcodec/blob/main/docs/format.md.
/// </summary>
/// <remarks>
/// First slice scope: decode-only, Classic mode + NoOp delta, <see cref="int"/> and
/// <see cref="uint"/>. Other modes / delta variants / numeric types throw
/// <see cref="NotSupportedException"/> until they are wired up.
/// </remarks>
public static class Pco
{
    /// <summary>
    /// Decode a complete standalone .pco file into an array of numbers of type
    /// <typeparamref name="T"/>.
    /// </summary>
    public static T[] Decompress<T>(ReadOnlySpan<byte> file) where T : unmanaged
    {
        NumberType expectedType = NumberLatent.ResolveNumberType<T>();
        LatentType numberLatentType = LatentTypes.ForNumberType(expectedType);

        // BitReader requires OvershootPadding bytes of safe-to-read trailing space.
        var buf = new byte[file.Length + Constants.OvershootPadding];
        file.CopyTo(buf);
        var reader = new BitReader(buf, file.Length);

        StandaloneHeaderInfo header = StandaloneHeader.Read(ref reader);
        if (header.UniformType.HasValue && header.UniformType.Value != expectedType)
        {
            throw new InvalidDataException(
                $"Pco: file has uniform number type {header.UniformType.Value} but caller requested {expectedType}");
        }

        // Allocate the result buffer using n_hint; grow if multi-chunk goes past it.
        int initialCapacity = header.NHint > 0 ? checked((int)Math.Min(header.NHint, int.MaxValue)) : 0;
        T[] result = initialCapacity > 0 ? new T[initialCapacity] : Array.Empty<T>();
        int count = 0;

        var primaryScratch = new ulong[Constants.FullBatchN];
        var secondaryScratch = new ulong[Constants.FullBatchN];

        ulong latentMask = numberLatentType == LatentType.U64
            ? ulong.MaxValue
            : (1UL << LatentTypes.BitWidth(numberLatentType)) - 1UL;

        while (true)
        {
            byte typeByte = reader.ReadAlignedBytes(1)[0];
            if (typeByte == Constants.MagicTerminationByte)
            {
                break;
            }

            NumberType chunkType = StandaloneHeader.ParseNumberType(typeByte);
            if (chunkType != expectedType)
            {
                throw new InvalidDataException(
                    $"Pco: chunk's number type {chunkType} does not match caller's {expectedType}");
            }

            int n = (int)reader.ReadBitsToUInt32(Constants.BitsToEncodeNEntries) + 1;

            ChunkMeta chunkMeta = ChunkMetaParser.Read(ref reader, header.FormatVersion, numberLatentType);
            // Primary latent type matches the number's natural latent type for every
            // mode except Dict, where primary is U32 (the dictionary index).
            if (chunkMeta.Mode.Variant != ModeVariant.Dict
                && chunkMeta.PrimaryLatentVar.LatentType != numberLatentType)
            {
                throw new InvalidDataException(
                    $"Pco: chunk's primary latent type {chunkMeta.PrimaryLatentVar.LatentType} does not match {numberLatentType} expected for {expectedType}");
            }

            PageMeta pageMeta = PageMetaParser.Read(ref reader, chunkMeta);
            var pageDecoder = new PageDecoder(chunkMeta, pageMeta, n);

            // Grow the destination if this chunk would overflow it.
            if (count + n > result.Length)
            {
                int newCapacity = Math.Max(result.Length * 2, count + n);
                Array.Resize(ref result, newCapacity);
            }

            ModeVariant modeVariant = chunkMeta.Mode.Variant;
            ulong multBase = chunkMeta.Mode.MultBase;
            int floatQuantK = chunkMeta.Mode.FloatQuantK;
            ulong[]? dictValues = chunkMeta.Mode.DictValues;

            int produced = 0;
            while (produced < n)
            {
                int written = pageDecoder.ReadBatch(ref reader, primaryScratch, secondaryScratch);
                bool hasSecondary = pageDecoder.HasSecondary;
                int writeOffset = count + produced;
                if (modeVariant == ModeVariant.Classic)
                {
                    // The generic NumberLatent.LatentToNumber<T> is AggressiveInlining + JIT
                    // specializes its typeof(T) chain for known T, so a tight inner
                    // loop emerges naturally. Hand-specializing per T (with method
                    // dispatch + MemoryMarshal.Cast) was measured 5-20% slower.
                    for (int i = 0; i < written; i++)
                    {
                        result[writeOffset + i] = NumberLatent.LatentToNumber<T>(primaryScratch[i]);
                    }
                }
                else
                {
                    for (int i = 0; i < written; i++)
                    {
                        ulong combined = NumberLatent.JoinLatents<T>(
                            modeVariant,
                            primaryScratch[i],
                            hasSecondary ? secondaryScratch[i] : 0,
                            multBase,
                            floatQuantK,
                            dictValues,
                            latentMask);
                        result[writeOffset + i] = NumberLatent.LatentToNumber<T>(combined);
                    }
                }
                produced += written;
            }

            count += n;
        }

        // Trim if we overestimated.
        if (count < result.Length)
        {
            Array.Resize(ref result, count);
        }
        return result;
    }

    /// <summary>
    /// Encode an array of numbers into a standalone pco byte stream.
    /// </summary>
    /// <param name="values">Input numbers.</param>
    /// <param name="options">Encoding options. <c>default</c> means full auto
    /// mode/delta selection; see <see cref="CompressOptions"/> for the knobs.</param>
    /// <remarks>
    /// Bytes are wire-format conformant — Rust's reference decoder accepts them.
    /// Inputs exceeding the single-chunk limit (16,777,216 elements) are split
    /// transparently across multiple chunks via the streaming writer.
    /// </remarks>
    public static byte[] Compress<T>(ReadOnlySpan<T> values, CompressOptions options = default) where T : unmanaged
    {
        ValidateOptions(options);

        const int MaxSingleChunk = 1 << Constants.BitsToEncodeNEntries;
        if (values.Length > MaxSingleChunk)
        {
            return CompressMultiChunk(values, options, MaxSingleChunk);
        }

        NumberType numberType = NumberLatent.ResolveNumberType<T>();
        LatentType latentType = LatentTypes.ForNumberType(numberType);

        var latents = new ulong[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            latents[i] = NumberLatent.NumberToLatent<T>(values[i]);
        }

        if (options.FixedDeltaOrder is int order)
        {
            return Encoder.Encode(latents, numberType, latentType, order);
        }
        return CompressAuto(latents, numberType, latentType);
    }

    internal static void ValidateOptions(CompressOptions options)
    {
        if (options.FixedDeltaOrder is int order
            && (order < 0 || order > Constants.MaxConsecutiveDeltaOrder))
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"FixedDeltaOrder must be null or in [0, {Constants.MaxConsecutiveDeltaOrder}]; got {order}");
        }
        if (options.ChunkSize < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "ChunkSize must be non-negative");
        }
    }

    private static byte[] CompressMultiChunk<T>(ReadOnlySpan<T> values, CompressOptions options, int maxSingleChunk) where T : unmanaged
    {
        var splitOptions = options;
        if (splitOptions.ChunkSize == 0 || splitOptions.ChunkSize > maxSingleChunk)
        {
            splitOptions.ChunkSize = Math.Min(CompressOptions.DefaultChunkSize, maxSingleChunk);
        }
        var buf = new GrowableBufferWriter(initialCapacity: Math.Min(values.Length * 8, 1 << 20));
        using (var writer = new PcoWriter<T>(buf, splitOptions, totalCountHint: values.Length))
        {
            writer.Write(values);
        }
        return buf.ToArray();
    }

    /// <summary>
    /// Brute-force auto-picker: encodes the data with each candidate delta
    /// order in [0, MaxConsecutiveDeltaOrder] and returns the smallest output.
    /// </summary>
    /// <remarks>
    /// A cheaper single-bin cost estimate was too loose for data with rare
    /// outliers (e.g. f64 sine, where zero-crossings produce huge latent
    /// deltas that dominate the single-bin range but get isolated in their
    /// own bin during multi-bin selection). Brute-forcing each order and
    /// measuring the actual encoded size catches that case correctly.
    /// Encoding cost is O(orders × n log n) due to per-order bin selection
    /// (sort) — ~tens of ms for 100K elements.
    /// </remarks>
    private static byte[] CompressAuto(ulong[] latents, NumberType numberType, LatentType latentType)
    {
        var candidates = AutoPickerCandidates.Enumerate(latents, numberType, latentType);
        byte[]? best = null;
        foreach (var opts in candidates)
        {
            ulong[] copy = (ulong[])latents.Clone();
            byte[] encoded = Encoder.Encode(copy, numberType, latentType, opts);
            if (best is null || encoded.Length < best.Length)
            {
                best = encoded;
            }
        }
        return best!;
    }
}
