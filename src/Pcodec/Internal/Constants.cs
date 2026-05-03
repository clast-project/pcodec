// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

namespace Clast.Pcodec.Internal;

internal static class Constants
{
    // ASCII for "pco!"
    internal const byte MagicByte0 = 0x70;
    internal const byte MagicByte1 = 0x63;
    internal const byte MagicByte2 = 0x6F;
    internal const byte MagicByte3 = 0x21;
    internal const byte MagicTerminationByte = 0x00;

    // Field widths (bits) defined by the wire format.
    internal const int BitsToEncodeStandaloneVersion = 8;
    internal const int BitsToEncodeNEntries = 24;
    internal const int BitsToEncodeVarintPower = 6;
    internal const int BitsToEncodeModeVariant = 4;
    internal const int BitsToEncodeDeltaEncodingVariant = 4;
    internal const int BitsToEncodeDeltaEncodingOrder = 3;
    internal const int BitsToEncodeDeltaConvQuantization = 5;
    internal const int BitsToEncodeDeltaConvNWeights = 5;
    internal const int BitsToEncodeDeltaLookbackWindowNLog = 5;
    internal const int BitsToEncodeDeltaLookbackStateNLog = 4;
    internal const int BitsToEncodeAnsSizeLog = 4;
    internal const int BitsToEncodeNBins = 15;
    internal const int BitsToEncodeQuantizeK = 8;
    internal const int BitsToEncodeDictLen = 25;

    // Limits.
    internal const int MaxAnsBits = 14;
    internal const int MaxConsecutiveDeltaOrder = 7;
    internal const int CurrentStandaloneVersion = 3;
    internal const int CurrentFormatMajor = 4;
    internal const int CurrentFormatMinor = 1;

    // Format-spec constants.
    internal const int AnsInterleaving = 4;
    internal const int FullBatchN = 256;

    // BitReader speculative-read padding.
    //
    // The Rust reference uses 9 (one extra u64 + a slack byte). We use 16 to keep
    // the wide-read path (two overlapping u64 reads, up to 15 bytes from byte_idx)
    // safe everywhere without per-call bookkeeping.
    internal const int OvershootPadding = 16;
}
