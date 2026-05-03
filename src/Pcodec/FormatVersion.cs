// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using System;

namespace Clast.Pcodec;

/// <summary>
/// Pco wrapped-format version (major.minor) embedded in every pco file.
/// </summary>
public readonly struct FormatVersion : IEquatable<FormatVersion>, IComparable<FormatVersion>
{
    public FormatVersion(byte major, byte minor)
    {
        Major = major;
        Minor = minor;
    }

    public byte Major { get; }

    public byte Minor { get; }

    public override string ToString() => $"{Major}.{Minor}";

    public bool Equals(FormatVersion other) => Major == other.Major && Minor == other.Minor;

    public override bool Equals(object? obj) => obj is FormatVersion other && Equals(other);

    public override int GetHashCode() => (Major << 8) | Minor;

    public int CompareTo(FormatVersion other)
    {
        int cmp = Major.CompareTo(other.Major);
        return cmp != 0 ? cmp : Minor.CompareTo(other.Minor);
    }

    public static bool operator ==(FormatVersion left, FormatVersion right) => left.Equals(right);

    public static bool operator !=(FormatVersion left, FormatVersion right) => !left.Equals(right);

    public static bool operator <(FormatVersion left, FormatVersion right) => left.CompareTo(right) < 0;

    public static bool operator <=(FormatVersion left, FormatVersion right) => left.CompareTo(right) <= 0;

    public static bool operator >(FormatVersion left, FormatVersion right) => left.CompareTo(right) > 0;

    public static bool operator >=(FormatVersion left, FormatVersion right) => left.CompareTo(right) >= 0;
}
