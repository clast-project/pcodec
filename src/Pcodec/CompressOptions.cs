// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

namespace Clast.Pcodec;

/// <summary>
/// Options passed to <see cref="Pco.Compress{T}"/> and <see cref="PcoWriter{T}"/>.
/// All defaults give the auto-picked behavior; set fields to pin specific
/// choices (typically only useful for benchmarking and migration tooling).
/// </summary>
/// <remarks>
/// <see cref="default(CompressOptions)"/> means: full auto mode/delta selection,
/// default chunk size for multi-chunk encoding.
/// </remarks>
public struct CompressOptions
{
    /// <summary>Default chunk size for streaming and multi-chunk encoding (64K elements).</summary>
    public const int DefaultChunkSize = 65536;

    /// <summary>
    /// If null (the default), auto-pick mode (Classic / IntMult / FloatMult /
    /// FloatQuant) and delta encoding (Consecutive / Lookback / Conv1) per
    /// chunk. If set to a value in [0, 7], force Classic mode with that
    /// Consecutive delta order — disables all detection and skips the
    /// brute-force candidate search.
    /// </summary>
    public int? FixedDeltaOrder;

    /// <summary>
    /// Chunk size used when the input exceeds the single-chunk format limit
    /// (16,777,216 elements) or when streaming via <see cref="PcoWriter{T}"/>.
    /// 0 (default) ⇒ use <see cref="DefaultChunkSize"/>. Smaller chunks reduce
    /// streaming-writer buffering at the cost of per-chunk metadata overhead;
    /// larger chunks improve compression ratio but slow flush latency.
    /// </summary>
    public int ChunkSize;

    /// <summary>The chunk size that will actually be used (resolves <c>0</c> → <see cref="DefaultChunkSize"/>).</summary>
    internal int EffectiveChunkSize => ChunkSize > 0 ? ChunkSize : DefaultChunkSize;
}
