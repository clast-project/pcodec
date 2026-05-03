// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.IO;

namespace Clast.Pcodec.Internal;

/// <summary>
/// Decoded contents of a single chunk's metadata block. Includes the mode,
/// delta encoding, and one entry per latent variable (delta-latent if delta
/// encoding has its own state, primary, and secondary if the mode produces two
/// latents).
/// </summary>
internal struct ChunkMeta
{
    public Mode Mode;
    public DeltaEncoding DeltaEncoding;

    /// <summary>Present iff <see cref="Internal.DeltaEncoding.HasDeltaLatentVar"/>.</summary>
    public ChunkLatentVarMeta? DeltaLatentVar;

    public ChunkLatentVarMeta PrimaryLatentVar;

    /// <summary>Present iff <see cref="Mode.SecondaryLatentType(LatentType)"/> is non-null.</summary>
    public ChunkLatentVarMeta? SecondaryLatentVar;
}

/// <summary>Parses a chunk-metadata bit-stream block.</summary>
internal static class ChunkMetaParser
{
    public static ChunkMeta Read(ref BitReader reader, FormatVersion version, LatentType numberLatentType)
    {
        Mode mode = ReadMode(ref reader, version, numberLatentType);
        DeltaEncoding delta = ReadDeltaEncoding(ref reader, version);

        ChunkLatentVarMeta? deltaLatentVar = null;
        if (delta.HasDeltaLatentVar)
        {
            deltaLatentVar = ReadLatentVarMeta(ref reader, delta.DeltaLatentType);
        }

        ChunkLatentVarMeta primaryLatentVar = ReadLatentVarMeta(ref reader, mode.PrimaryLatentType(numberLatentType));

        ChunkLatentVarMeta? secondaryLatentVar = null;
        if (mode.SecondaryLatentType(numberLatentType) is LatentType secondary)
        {
            secondaryLatentVar = ReadLatentVarMeta(ref reader, secondary);
        }

        reader.DrainEmptyByte("end of chunk metadata");

        return new ChunkMeta
        {
            Mode = mode,
            DeltaEncoding = delta,
            DeltaLatentVar = deltaLatentVar,
            PrimaryLatentVar = primaryLatentVar,
            SecondaryLatentVar = secondaryLatentVar,
        };
    }

    private static Mode ReadMode(ref BitReader reader, FormatVersion version, LatentType numberLatentType)
    {
        uint variant = reader.ReadBitsToUInt32(Constants.BitsToEncodeModeVariant);

        switch (variant)
        {
            case 0:
                return new Mode { Variant = ModeVariant.Classic };

            case 1:
                if (version.Major == 0)
                {
                    throw new InvalidDataException(
                        "Pco: cannot decompress data from yanked v0.0.0 of pco (different GCD encoding)");
                }
                return new Mode
                {
                    Variant = ModeVariant.IntMult,
                    MultBase = reader.ReadBitsToUInt64(LatentTypes.BitWidth(numberLatentType)),
                };

            case 2:
                return new Mode
                {
                    Variant = ModeVariant.FloatMult,
                    MultBase = reader.ReadBitsToUInt64(LatentTypes.BitWidth(numberLatentType)),
                };

            case 3:
                return new Mode
                {
                    Variant = ModeVariant.FloatQuant,
                    FloatQuantK = (int)reader.ReadBitsToUInt32(Constants.BitsToEncodeQuantizeK),
                };

            case 4:
                return ReadDictMode(ref reader, numberLatentType);

            default:
                throw new InvalidDataException($"Pco: unknown mode variant {variant}");
        }
    }

    private static Mode ReadDictMode(ref BitReader reader, LatentType numberLatentType)
    {
        int nUnique = (int)reader.ReadBitsToUInt32(Constants.BitsToEncodeDictLen);
        // Future implementations may want byte-aligned access to the dict for fast
        // raw reads, so the format requires a drain here.
        reader.DrainEmptyByte("between dict-mode length and values");

        int latentBits = LatentTypes.BitWidth(numberLatentType);
        var values = new ulong[nUnique];
        for (int i = 0; i < nUnique; i++)
        {
            values[i] = reader.ReadBitsToUInt64(latentBits);
        }

        return new Mode
        {
            Variant = ModeVariant.Dict,
            DictValues = values,
        };
    }

    private static DeltaEncoding ReadDeltaEncoding(ref BitReader reader, FormatVersion version)
    {
        // Pre-v3 of the wrapped format only encoded a 3-bit "consecutive order" field.
        if (version.Major < 3)
        {
            int order = (int)reader.ReadBitsToUInt32(Constants.BitsToEncodeDeltaEncodingOrder);
            return order == 0
                ? new DeltaEncoding { Variant = DeltaEncodingVariant.NoOp }
                : new DeltaEncoding
                {
                    Variant = DeltaEncodingVariant.Consecutive,
                    Order = order,
                    SecondaryUsesDelta = false,
                };
        }

        uint variant = reader.ReadBitsToUInt32(Constants.BitsToEncodeDeltaEncodingVariant);
        switch (variant)
        {
            case 0:
                return new DeltaEncoding { Variant = DeltaEncodingVariant.NoOp };

            case 1:
            {
                int order = (int)reader.ReadBitsToUInt32(Constants.BitsToEncodeDeltaEncodingOrder);
                if (order == 0)
                {
                    throw new InvalidDataException("Pco: Consecutive delta encoding order must not be 0");
                }
                return new DeltaEncoding
                {
                    Variant = DeltaEncodingVariant.Consecutive,
                    Order = order,
                    SecondaryUsesDelta = reader.ReadBool(),
                };
            }

            case 2:
            {
                int windowNLog = 1 + (int)reader.ReadBitsToUInt32(Constants.BitsToEncodeDeltaLookbackWindowNLog);
                int stateNLog = (int)reader.ReadBitsToUInt32(Constants.BitsToEncodeDeltaLookbackStateNLog);
                if (stateNLog > windowNLog)
                {
                    throw new InvalidDataException(
                        $"Pco: Lookback delta state size log ({stateNLog}) exceeded window size log ({windowNLog})");
                }
                return new DeltaEncoding
                {
                    Variant = DeltaEncodingVariant.Lookback,
                    LookbackWindowNLog = windowNLog,
                    LookbackStateNLog = stateNLog,
                    SecondaryUsesDelta = reader.ReadBool(),
                };
            }

            case 3:
            {
                int quantization = (int)reader.ReadBitsToUInt32(Constants.BitsToEncodeDeltaConvQuantization);
                // Bias and weights are stored in latent-ordered form (signed value +
                // signed-MIN-as-unsigned), so we recover the signed value by adding
                // back the same MIN offset.
                ulong biasLatent = reader.ReadBitsToUInt64(64);
                long bias = unchecked((long)(biasLatent + 0x8000_0000_0000_0000UL));
                int n = 1 + (int)reader.ReadBitsToUInt32(Constants.BitsToEncodeDeltaConvNWeights);
                var weights = new int[n];
                for (int i = 0; i < n; i++)
                {
                    // 32 bits exceeds ReadBitsToUInt32's 25-bit guarantee at non-zero
                    // BitsPastByte; use the 8-byte path.
                    uint weightLatent = (uint)reader.ReadBitsToUInt64Up57(32);
                    weights[i] = unchecked((int)(weightLatent + 0x8000_0000u));
                }
                return new DeltaEncoding
                {
                    Variant = DeltaEncodingVariant.Conv1,
                    Conv1Quantization = quantization,
                    Conv1Bias = bias,
                    Conv1Weights = weights,
                };
            }

            default:
                throw new InvalidDataException($"Pco: unknown delta encoding variant {variant}");
        }
    }

    private static ChunkLatentVarMeta ReadLatentVarMeta(ref BitReader reader, LatentType latentType)
    {
        int ansSizeLog = (int)reader.ReadBitsToUInt32(Constants.BitsToEncodeAnsSizeLog);
        int nBins = (int)reader.ReadBitsToUInt32(Constants.BitsToEncodeNBins);

        if (ansSizeLog > Constants.MaxAnsBits)
        {
            throw new InvalidDataException(
                $"Pco: ANS size log ({ansSizeLog}) should not be greater than {Constants.MaxAnsBits}");
        }
        if (nBins > 1 << ansSizeLog)
        {
            throw new InvalidDataException(
                $"Pco: ANS size log ({ansSizeLog}) is too small for number of bins ({nBins})");
        }
        if (nBins == 1 && ansSizeLog > 0)
        {
            throw new InvalidDataException(
                $"Pco: only 1 bin but ANS size log is {ansSizeLog} (should be 0)");
        }

        int latentBits = LatentTypes.BitWidth(latentType);
        int offsetBitsFieldWidth = LatentTypes.OffsetBitsFieldWidth(latentType);

        var bins = new Bin[nBins];
        for (int i = 0; i < nBins; i++)
        {
            uint weightMinus1 = ansSizeLog == 0 ? 0u : reader.ReadBitsToUInt32(ansSizeLog);
            ulong lower = reader.ReadBitsToUInt64(latentBits);
            int offsetBits = (int)reader.ReadBitsToUInt32(offsetBitsFieldWidth);

            if (offsetBits > latentBits)
            {
                throw new InvalidDataException(
                    $"Pco: bin offset_bits ({offsetBits}) exceeds latent bit width ({latentBits})");
            }

            bins[i] = new Bin
            {
                Weight = weightMinus1 + 1,
                Lower = lower,
                OffsetBits = offsetBits,
            };
        }

        return new ChunkLatentVarMeta
        {
            AnsSizeLog = ansSizeLog,
            LatentType = latentType,
            Bins = bins,
        };
    }
}
