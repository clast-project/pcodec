// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

namespace Clast.Pcodec;

/// <summary>
/// One-byte numeric type discriminant used in the pco file format. Values match
/// the codes assigned by the format specification.
/// </summary>
public enum NumberType : byte
{
    /// <summary>32-bit unsigned integer.</summary>
    UInt32 = 1,
    /// <summary>64-bit unsigned integer.</summary>
    UInt64 = 2,
    /// <summary>32-bit signed integer.</summary>
    Int32 = 3,
    /// <summary>64-bit signed integer.</summary>
    Int64 = 4,
    /// <summary>32-bit IEEE 754 float.</summary>
    Float32 = 5,
    /// <summary>64-bit IEEE 754 float.</summary>
    Float64 = 6,
    /// <summary>16-bit unsigned integer.</summary>
    UInt16 = 7,
    /// <summary>16-bit signed integer.</summary>
    Int16 = 8,
    /// <summary>16-bit IEEE 754 float (binary16).</summary>
    Float16 = 9,
    /// <summary>8-bit unsigned integer.</summary>
    UInt8 = 10,
    /// <summary>8-bit signed integer.</summary>
    Int8 = 11,
}
