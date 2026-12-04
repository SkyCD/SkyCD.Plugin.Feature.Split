using System;
using System.Collections.Generic;
using System.IO;

namespace SkyCD.Plugin.Feature.Split.Exceptions;

/// <summary>An unsuccessful Split run left published parts or staging paths behind.</summary>
public sealed class SplitCleanupException : IOException
{
    internal SplitCleanupException(Exception originalFailure, IReadOnlyList<(string Path, Exception Error)> failures,
        IReadOnlyList<string> publishedPaths)
        : base("Split did not finish and left files or directories behind.", originalFailure)
    {
        OriginalFailure = originalFailure;
        Failures = failures;
        PublishedPaths = publishedPaths;
    }

    public IReadOnlyList<string> PublishedPaths { get; }

    public Exception OriginalFailure { get; }

    public IReadOnlyList<(string Path, Exception Error)> Failures { get; }
}
