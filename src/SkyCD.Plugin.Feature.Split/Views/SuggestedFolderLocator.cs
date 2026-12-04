using System;
using System.IO;
using System.Threading.Tasks;

namespace SkyCD.Plugin.Feature.Split.Views;

internal static class SuggestedFolderLocator
{
    internal static async Task<T?> FindAsync<T>(string? path, Func<string, Task<T?>> resolve) where T : class
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        string? candidate;
        try
        {
            candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }

        while (!string.IsNullOrEmpty(candidate))
        {
            try
            {
                // Providers can wrap paths without checking access. Probe off the UI thread,
                // including the existence check, so a slow network share does not freeze Browse.
                var accessible = await Task.Run(() =>
                {
                    if (!Directory.Exists(candidate)) return false;
                    using var entries = Directory.EnumerateFileSystemEntries(candidate).GetEnumerator();
                    entries.MoveNext();
                    return true;
                });
                if (accessible && await resolve(candidate) is { } folder) return folder;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A provider can reject an existing folder; try its parent.
            }

            candidate = Path.GetDirectoryName(candidate);
        }

        return null;
    }
}
