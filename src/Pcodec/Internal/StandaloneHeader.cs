// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.IO;

namespace Clast.Pcodec.Internal;

/// <summary>
/// Decoded contents of a standalone pco file header. The reader is positioned
/// byte-aligned just after the wrapped format version when this is returned —
/// the next byte is either the first chunk's number-type byte or the termination
/// byte (0x00).
/// </summary>
internal struct StandaloneHeaderInfo
{
    /// <summary>Standalone-format version, in [0, 3]. 0 and 1 are legacy "no standalone byte" files.</summary>
    public int StandaloneVersion;

    /// <summary>Per-file uniform number type, or null if chunks may have mixed types. Only present in v3+.</summary>
    public NumberType? UniformType;

    /// <summary>Total number-of-elements hint, or 0 if unknown / not present (v0–v1).</summary>
    public ulong NHint;

    /// <summary>Wrapped-format version (major.minor) of the file's chunk encoding.</summary>
    public FormatVersion FormatVersion;
}

/// <summary>Parses the standalone pco file header.</summary>
internal static class StandaloneHeader
{
    public static StandaloneHeaderInfo Read(ref BitReader reader)
    {
        ReadOnlySpan<byte> magic = reader.ReadAlignedBytes(4);
        if (magic[0] != Constants.MagicByte0 ||
            magic[1] != Constants.MagicByte1 ||
            magic[2] != Constants.MagicByte2 ||
            magic[3] != Constants.MagicByte3)
        {
            throw new InvalidDataException(
                $"Pco: magic header does not match 'pco!'; instead found 0x{magic[0]:X2} 0x{magic[1]:X2} 0x{magic[2]:X2} 0x{magic[3]:X2}");
        }

        int standaloneVersion = (int)reader.ReadBitsToUInt32(Constants.BitsToEncodeStandaloneVersion);

        NumberType? uniformType = null;
        ulong nHint = 0;

        if (standaloneVersion < 2)
        {
            // Legacy v0/v1: those 8 bits are actually the wrapped format major version.
            // Rewind so the format-version reader picks them up as an aligned byte.
            reader.BitsPastByte -= (uint)Constants.BitsToEncodeStandaloneVersion;
        }
        else
        {
            if (standaloneVersion > Constants.CurrentStandaloneVersion)
            {
                throw new InvalidDataException(
                    $"Pco: file's standalone version ({standaloneVersion}) exceeds max supported ({Constants.CurrentStandaloneVersion}); consider upgrading Clast.Pcodec");
            }

            if (standaloneVersion >= 3)
            {
                uniformType = ReadUniformType(ref reader);
            }

            nHint = ReadNHintVarint(ref reader);
        }

        FormatVersion formatVersion = ReadFormatVersion(ref reader);

        return new StandaloneHeaderInfo
        {
            StandaloneVersion = standaloneVersion,
            UniformType = uniformType,
            NHint = nHint,
            FormatVersion = formatVersion,
        };
    }

    private static NumberType? ReadUniformType(ref BitReader reader)
    {
        byte b = reader.ReadAlignedBytes(1)[0];
        if (b == Constants.MagicTerminationByte)
        {
            return null;
        }
        return ParseNumberType(b);
    }

    /// <summary>
    /// Reads the standalone n_hint varint: 6 bits of <c>power - 1</c> (giving power
    /// in [1, 64]), then <c>power</c> bits of value, then drain to the next byte boundary.
    /// </summary>
    private static ulong ReadNHintVarint(ref BitReader reader)
    {
        int power = 1 + (int)reader.ReadBitsToUInt32(Constants.BitsToEncodeVarintPower);
        ulong value = reader.ReadBitsToUInt64(power);
        reader.DrainEmptyByte("standalone size hint");
        return value;
    }

    private static FormatVersion ReadFormatVersion(ref BitReader reader)
    {
        byte major = reader.ReadAlignedBytes(1)[0];
        byte minor = major >= 4 ? reader.ReadAlignedBytes(1)[0] : (byte)0;

        if (major > Constants.CurrentFormatMajor)
        {
            throw new InvalidDataException(
                $"Pco: file's format version ({major}.{minor}) cannot be decompressed; library supports up to {Constants.CurrentFormatMajor}.{Constants.CurrentFormatMinor}");
        }

        return new FormatVersion(major, minor);
    }

    internal static NumberType ParseNumberType(byte b) => b switch
    {
        1 => NumberType.UInt32,
        2 => NumberType.UInt64,
        3 => NumberType.Int32,
        4 => NumberType.Int64,
        5 => NumberType.Float32,
        6 => NumberType.Float64,
        7 => NumberType.UInt16,
        8 => NumberType.Int16,
        9 => NumberType.Float16,
        10 => NumberType.UInt8,
        11 => NumberType.Int8,
        _ => throw new InvalidDataException($"Pco: unknown number type byte: {b}"),
    };
}
