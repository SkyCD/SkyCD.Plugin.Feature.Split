using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using SkyCD.Plugin.Feature.Split.Views;
using SkyCD.TestSupport;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

public sealed class SuggestedFolderLocatorTests
{
    [Fact]
    public async Task ExistingAndMissingPathsUseClosestResolvableDirectory()
    {
        using var workspace = new TestWorkspace();
        var existing = workspace.CreateDirectory("existing");
        var seen = new List<string>();
        Task<string?> Resolve(string path)
        {
            seen.Add(path);
            return Task.FromResult<string?>(path);
        }

        Assert.Equal(existing, await SuggestedFolderLocator.FindAsync(existing, Resolve));
        Assert.Equal(existing, await SuggestedFolderLocator.FindAsync(Path.Combine(existing, "new", "nested") + Path.DirectorySeparatorChar, Resolve));
        var file = workspace.CreateFile("existing/file.txt", "content");
        Assert.Equal(existing, await SuggestedFolderLocator.FindAsync(file, Resolve));
        Assert.Equal([existing, existing, existing], seen);
    }

    [Fact]
    public async Task ExistingAndMissingPathsPreserveTrailingSpaceInFolderNames()
    {
        if (OperatingSystem.IsWindows())
        {
            // The test requires two distinct paths under ordinary POSIX path handling.
            return;
        }

        using var workspace = new TestWorkspace();
        workspace.CreateDirectory("Parts");
        var selected = workspace.CreateDirectory("Parts ");
        var seen = new List<string>();
        Task<string?> Resolve(string path)
        {
            seen.Add(path);
            return Task.FromResult<string?>(path);
        }

        Assert.Equal(selected, await SuggestedFolderLocator.FindAsync(selected, Resolve));
        Assert.Equal(selected, await SuggestedFolderLocator.FindAsync(Path.Combine(selected, "missing"), Resolve));
        Assert.Equal([selected, selected], seen);
    }

    [Fact]
    public async Task ProviderDenialOrNullFallsBackAndCancellationPropagates()
    {
        using var workspace = new TestWorkspace();
        var parent = workspace.CreateDirectory("parent");
        var child = workspace.CreateDirectory(Path.Combine("parent", "child"));
        var seen = new List<string>();
        Task<string?> Resolve(string path)
        {
            seen.Add(path);
            if (path == child) throw new UnauthorizedAccessException();
            if (path == parent) return Task.FromResult<string?>(null);
            return Task.FromResult<string?>(path);
        }

        Assert.Equal(workspace.Root, await SuggestedFolderLocator.FindAsync(Path.Combine(child, "missing"), Resolve));
        Assert.Equal([child, parent, workspace.Root], seen);
        Assert.Null(await SuggestedFolderLocator.FindAsync<string>("  ", _ => throw new InvalidOperationException()));
        Assert.Null(await SuggestedFolderLocator.FindAsync<string>("bad\0path", _ => throw new InvalidOperationException()));
        Assert.Null(await SuggestedFolderLocator.FindAsync<string>(child, _ => Task.FromResult<string?>(null)));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            SuggestedFolderLocator.FindAsync<string>(child, _ => throw new OperationCanceledException()));
    }
}
