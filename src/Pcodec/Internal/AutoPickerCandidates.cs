// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;
using System.Collections.Generic;

namespace Clast.Pcodec.Internal;

/// <summary>
/// Builds the brute-force candidate list (mode × delta-encoding) the auto-picker
/// trials. Shared by <see cref="Pco.Compress{T}"/>'s one-shot path and
/// <see cref="PcoWriter{T}"/>'s per-chunk pick.
/// </summary>
/// <remarks>
/// Mode candidates come from per-mode detectors (IntMult / FloatMult /
/// FloatQuant) plus an unconditional Classic baseline.  Delta candidates always
/// include Consecutive(0..7); Lookback (one probe at window=256/state=4) and
/// Conv1 (orders 1, 2, 3) are added when the latent count and latent width
/// support them. Each (mode, delta) pair is yielded as a single
/// <see cref="Encoder.ChunkOptions"/>, so the caller only needs one nested loop
/// to trial-encode every combination.
/// </remarks>
internal static class AutoPickerCandidates
{
    /// <summary>Lookback window log to probe in auto mode (window_n = 256).</summary>
    private const int LookbackWindowNLog = 8;
    /// <summary>Lookback state log to probe (state_n = 4 — moments stored in page meta).</summary>
    private const int LookbackStateNLog = 2;

    public static List<Encoder.ChunkOptions> Enumerate(
        ulong[] latents,
        NumberType numberType,
        LatentType latentType)
    {
        int latentBits = LatentTypes.BitWidth(latentType);

        // 1. Mode candidates — Classic baseline plus per-mode detector hits.
        var modes = new List<Encoder.ChunkOptions>
        {
            new Encoder.ChunkOptions { Mode = ModeVariant.Classic },
        };
        if (IsIntegerType(numberType) && IntMultDetector.Detect(latents) is ulong intMultBase)
        {
            modes.Add(new Encoder.ChunkOptions { Mode = ModeVariant.IntMult, MultBase = intMultBase });
        }
        ulong? floatMultBase = numberType switch
        {
            NumberType.Float32 => FloatMultDetector.DetectF32(latents),
            NumberType.Float64 => FloatMultDetector.DetectF64(latents),
            _ => null,
        };
        if (floatMultBase.HasValue)
        {
            modes.Add(new Encoder.ChunkOptions { Mode = ModeVariant.FloatMult, MultBase = floatMultBase.Value });
        }
        int? floatQuantK = numberType switch
        {
            NumberType.Float32 => FloatQuantDetector.DetectF32(latents),
            NumberType.Float64 => FloatQuantDetector.DetectF64(latents),
            _ => null,
        };
        if (floatQuantK.HasValue)
        {
            modes.Add(new Encoder.ChunkOptions { Mode = ModeVariant.FloatQuant, FloatQuantK = floatQuantK.Value });
        }

        // 2. Conv1 weight/bias picks (latent-type-shared, mode-independent — the
        //    autoregression we're modeling lives in the user's number sequence,
        //    not in the post-mode-split distribution). Skip for u64 since the
        //    encoder needs a wider signed accumulator than the latent type.
        var conv1Configs = new List<Conv1Encode.Conv1Config>();
        if (latentBits < 64)
        {
            for (int order = 1; order <= 3; order++)
            {
                Conv1Encode.Conv1Config? cfg = Conv1Encode.ChooseConfig(order, latents, latentBits);
                if (cfg.HasValue) conv1Configs.Add(cfg.Value);
            }
        }

        bool tryLookback = latents.Length > (1 << LookbackWindowNLog);

        // 3. Cartesian product.
        var result = new List<Encoder.ChunkOptions>(modes.Count * (Constants.MaxConsecutiveDeltaOrder + 1 + 1 + conv1Configs.Count));
        foreach (var mode in modes)
        {
            // Consecutive(0..7).
            for (int order = 0; order <= Constants.MaxConsecutiveDeltaOrder; order++)
            {
                var opts = mode;
                opts.ConsecutiveDeltaOrder = order;
                result.Add(opts);
            }

            // Lookback (single probe).
            if (tryLookback)
            {
                var opts = mode;
                opts.LookbackWindowNLog = LookbackWindowNLog;
                opts.LookbackStateNLog = LookbackStateNLog;
                result.Add(opts);
            }

            // Conv1 (precomputed configs from least-squares picker).
            foreach (var cfg in conv1Configs)
            {
                var opts = mode;
                opts.Conv1Config = cfg;
                result.Add(opts);
            }
        }
        return result;
    }

    private static bool IsIntegerType(NumberType nt) => nt is
        NumberType.UInt8 or NumberType.Int8 or
        NumberType.UInt16 or NumberType.Int16 or
        NumberType.UInt32 or NumberType.Int32 or
        NumberType.UInt64 or NumberType.Int64;
}
