// Copyright (c) 2026. All rights reserved.
// SPDX-License-Identifier: Proprietary
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public sealed class AtomicFileTests : IDisposable
{
    private readonly string _root;

    public AtomicFileTests()
    {
        _root = System.IO.Directory.CreateTempSubdirectory("mpc-atomic-file-tests").FullName;
    }

    public void Dispose()
    {
        try { System.IO.Directory.Delete(_root, recursive: true); } catch { /* best-effort */ }
    }

    [Fact]
    public void Replace_WritesFileWhenDestinationMissing()
    {
        var dest = System.IO.Path.Combine(_root, "out.txt");
        AtomicFile.Replace(dest, temp => System.IO.File.WriteAllText(temp, "hello"));
        Assert.Equal("hello", System.IO.File.ReadAllText(dest));
    }

    [Fact]
    public void Replace_OverwritesExistingDestination()
    {
        var dest = System.IO.Path.Combine(_root, "out.txt");
        System.IO.File.WriteAllText(dest, "old");
        AtomicFile.Replace(dest, temp => System.IO.File.WriteAllText(temp, "new"));
        Assert.Equal("new", System.IO.File.ReadAllText(dest));
    }

    [Fact]
    public void Replace_LeavesOriginalIntactWhenWriteThrows()
    {
        var dest = System.IO.Path.Combine(_root, "out.txt");
        System.IO.File.WriteAllText(dest, "original");
        Assert.Throws<InvalidOperationException>(() =>
            AtomicFile.Replace(dest, _ => throw new InvalidOperationException("boom")));
        Assert.Equal("original", System.IO.File.ReadAllText(dest));
        // No temp file leaked.
        var leaked = System.IO.Directory.GetFiles(_root, "out.txt.tmp-*");
        Assert.Empty(leaked);
    }

    [Fact]
    public async Task ReplaceAsync_HonorsCancellation()
    {
        var dest = System.IO.Path.Combine(_root, "out.txt");
        System.IO.File.WriteAllText(dest, "before");
        using var cts = new System.Threading.CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AtomicFile.ReplaceAsync(dest, (_, _) => System.Threading.Tasks.Task.CompletedTask, cts.Token));
        Assert.Equal("before", System.IO.File.ReadAllText(dest));
    }

    [Fact]
    public async Task ReplaceAsync_GeneratesUniqueTempPathsForConcurrentCalls()
    {
        // Use different destinations so the File.Move does not race; the point of this
        // test is to prove the temp paths handed to writeToTemp are unique.
        var d1 = System.IO.Path.Combine(_root, "a.txt");
        var d2 = System.IO.Path.Combine(_root, "b.txt");
        string? t1 = null, t2 = null;
        var w1 = AtomicFile.ReplaceAsync(d1, (t, _) =>
        {
            t1 = t;
            return System.IO.File.WriteAllTextAsync(t, "one");
        });
        var w2 = AtomicFile.ReplaceAsync(d2, (t, _) =>
        {
            t2 = t;
            return System.IO.File.WriteAllTextAsync(t, "two");
        });
        await Task.WhenAll(w1, w2);
        Assert.NotNull(t1);
        Assert.NotNull(t2);
        Assert.NotEqual(t1!, t2!);
        Assert.Equal("one", System.IO.File.ReadAllText(d1));
        Assert.Equal("two", System.IO.File.ReadAllText(d2));
    }
}
