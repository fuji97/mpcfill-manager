// Copyright (c) 2026. All rights reserved.
// SPDX-License-Identifier: Proprietary
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public sealed class ScopedTempDirectoryTests
{
    [Fact]
    public void Constructor_CreatesDirectory()
    {
        using var dir = new ScopedTempDirectory("scoped-temp-tests-ctor");
        Assert.True(System.IO.Directory.Exists(dir.Path));
    }

    [Fact]
    public void Constructor_ProducesUniquePathsAcrossInstances()
    {
        using var a = new ScopedTempDirectory("scoped-temp-tests-unique");
        using var b = new ScopedTempDirectory("scoped-temp-tests-unique");
        Assert.NotEqual(a.Path, b.Path);
    }

    [Fact]
    public void Dispose_RemovesDirectory()
    {
        string? created = null;
        using (var dir = new ScopedTempDirectory("scoped-temp-tests-dispose"))
        {
            created = dir.Path;
            Assert.True(System.IO.Directory.Exists(created));
        }
        Assert.NotNull(created);
        Assert.False(System.IO.Directory.Exists(created!));
    }

    [Fact]
    public void Dispose_IsIdempotent()
    {
        var dir = new ScopedTempDirectory("scoped-temp-tests-idempotent");
        dir.Dispose();
        dir.Dispose(); // must not throw
        Assert.False(System.IO.Directory.Exists(dir.Path));
    }

    [Fact]
    public void Dispose_RecursivelyDeletesContents()
    {
        var dir = new ScopedTempDirectory("scoped-temp-tests-recursive");
        var nested = System.IO.Path.Combine(dir.Path, "sub");
        System.IO.Directory.CreateDirectory(nested);
        System.IO.File.WriteAllText(System.IO.Path.Combine(nested, "file.txt"), "x");
        dir.Dispose();
        Assert.False(System.IO.Directory.Exists(dir.Path));
    }

    [Fact]
    public void Constructor_RejectsNullOrEmptyPurpose()
    {
        Assert.ThrowsAny<ArgumentException>(() => new ScopedTempDirectory(""));
        Assert.ThrowsAny<ArgumentException>(() => new ScopedTempDirectory("   "));
    }
}
