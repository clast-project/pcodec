// Copyright (c) clast-project. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using Xunit;

namespace Clast.Pcodec.Tests;

public sealed class SmokeTests
{
    [Fact]
    public void AssemblyLoads()
    {
        var asm = typeof(Pco).Assembly;
        Assert.Equal("Clast.Pcodec", asm.GetName().Name);
    }
}
