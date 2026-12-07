using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Plugin.Feature.Split.Exceptions;
using SkyCD.Plugin.Feature.Split.Models;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Capabilities.FileFormats;

namespace SkyCD.Plugin.Feature.Split.Parsing;

/// <summary>
/// Cuts the entries of the open catalog into part catalogs at entry boundaries and writes each part through
/// the host save surface, so every part reopens as a valid catalog in the chosen format. A cancelled or failed
/// run cleans up staged files and reports any parts already published.
/// </summary>
public sealed class SplitPlanner(ICatalogSaveHostApi saveHost)
{
    private const string ElevatedPublicationContract = "SkyCD.Plugin.Host.Catalog.IElevatedSplitPublication";

    internal delegate Task<(int PublishedCount, bool CleanupFailed)> PublishElevated(string stagingFolder,
        string destinationFolder, IReadOnlyList<string> fileNames, CancellationToken cancellationToken);

    internal static PublishElevated? FindElevatedPublication(ICatalogSaveHostApi host) =>
        host.GetType().GetInterface(ElevatedPublicationContract)?.GetMethod("PublishSplitElevatedAsync")
            ?.CreateDelegate<PublishElevated>(host);

    private const string PlannedPartLossContract = "SkyCD.Plugin.Host.Catalog.IPlannedCatalogPartLossAssessment";

    private delegate IReadOnlyList<FileFormatDataLossItem> AssessPlannedPartLosses(string formatId,
        IReadOnlyList<IReadOnlyList<CatalogEntry>> parts, CancellationToken cancellationToken);

    private delegate (bool HasExactSizes, IReadOnlyList<FileFormatDataLossItem> Losses)? AssessExactParts(string formatId,
        IReadOnlyList<IReadOnlyList<CatalogEntry>> parts, IReadOnlyList<FileFormatDataLossItem> catalogScopeItems,
        CancellationToken cancellationToken);

    private readonly Action<string> deleteFile = File.Delete;
    private readonly Action<string, string> moveFile = File.Move;
    private readonly Action<string> createStagingFolder = CreateStagingFolder;

    internal PublishElevated? RetryElevated { get; init; }
    internal Func<Task<bool>>? ConfirmElevation { get; init; }

    internal SplitPlanner(ICatalogSaveHostApi saveHost, Action<string> deleteFile,
        Action<string, string>? moveFile = null, Action<string>? createStagingFolder = null) : this(saveHost)
    {
        this.deleteFile = deleteFile;
        this.moveFile = moveFile ?? File.Move;
        this.createStagingFolder = createStagingFolder ?? CreateStagingFolder;
    }

    /// <summary>
    /// Assigns entries and part file names to parts, honouring both limits at entry boundaries. Parts wider
    /// than the size cap are subdivided until they fit or hold a single entry, so a single large entry alone
    /// may still exceed the cap. The measurer serializes one candidate part and reports its size.
    /// </summary>
    public async Task<IReadOnlyList<SplitPartPlan>> PlanAsync(
        IReadOnlyList<CatalogEntry> entries,
        SplitRequest request,
        Func<string, IReadOnlyList<CatalogEntry>, CancellationToken, Task<long>>? measureBytesAsync = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(request);
        if (request.MaxEntriesPerPart <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request),
                "Split planning needs a positive maximum entry count.");
        }

        var pattern = SplitPattern.Normalize(request.FileNamePattern);
        var measure = measureBytesAsync ?? ((name, slice, token) =>
            MeasureAsync(request.FormatId, name, slice, [], token));
        var chunks = ChunkByCount(entries.Count, request.MaxEntriesPerPart)
            .Select(chunk => (chunk.FirstEntry, chunk.EntryCount, Bytes: 0L)).ToList();
        if (request.MaxPartSizeBytes > 0)
        {
            chunks = await EnforceSizeCapAsync(entries, chunks, pattern, request, measure, cancellationToken)
                .ConfigureAwait(false);
        }

        var plans = new List<SplitPartPlan>(chunks.Count);
        for (var index = 0; index < chunks.Count; index++)
        {
            var (first, count, bytes) = chunks[index];
            plans.Add(new SplitPartPlan(index + 1,
                SplitPattern.Build(pattern, index + 1, chunks.Count, request.SourceName),
                first, count, bytes));
        }

        return plans;
    }

    /// <summary>
    /// Confirms data loss once for the whole run and stages every planned part before publication.
    /// If publication stops early, already-published parts remain at their final paths.
    /// </summary>
    public async Task<SplitResult> SplitAsync(
        IReadOnlyList<CatalogEntry> entries,
        SplitRequest request,
        Func<SplitDataLossPreview, Task<bool>> confirmLoss,
        IProgress<SplitProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(confirmLoss);
        cancellationToken.ThrowIfCancellationRequested();
        var sourceEntries = entries;
        entries = OmitLegacyLibraryRoot(entries, request.FormatId);
        if (entries.Count == 0)
        {
            throw new ArgumentException("Splitting needs at least one catalog entry.", nameof(entries));
        }

        var outputFolder = Path.GetFullPath(request.OutputFolder);
        var catalogScopeItems = saveHost.CollectCatalogScopeItems();
        var plans = await PlanAsync(entries, request,
                (name, slice, token) => MeasureAsync(request.FormatId, name, slice, catalogScopeItems, token),
                cancellationToken)
            .ConfigureAwait(false);

        progress?.Report(new SplitProgress(0, plans.Count, 0, entries.Count) { IsPreparing = true });
        var targets = new List<string>(plans.Count);
        foreach (var plan in plans)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Windows can return a generic I/O error for a name beyond the filename component limit.
            const int windowsMaxFileNameLength = 255;
            if (OperatingSystem.IsWindows() && plan.FileName.Length > windowsMaxFileNameLength)
            {
                throw new SplitTargetPathTooLongException();
            }

            string target;
            try
            {
                target = Path.GetFullPath(Path.Combine(outputFolder, plan.FileName));
            }
            catch (PathTooLongException exception)
            {
                throw new SplitTargetPathTooLongException(exception);
            }

            if (!IsInside(target, outputFolder))
            {
                throw new SplitPatternException(request.FileNamePattern,
                    "it addresses a location outside the output folder");
            }

            if (File.Exists(target) || Directory.Exists(target))
            {
                throw new SplitOutputConflictException(target);
            }

            targets.Add(target);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var firstPartName = plans[0].FileName;
        var formatLosses = saveHost.AssessDataLoss(request.FormatId, firstPartName, sourceEntries, catalogScopeItems)
            .ToList();
        if (entries.Count != sourceEntries.Count && formatLosses.Any(IsLegacyWrittenEntryLoss))
        {
            // Keep other metadata warnings from the source snapshot. These warnings describe written entries.
            var writtenEntryLosses = saveHost.AssessDataLoss(request.FormatId, firstPartName, entries, catalogScopeItems)
                .Where(IsLegacyWrittenEntryLoss).ToArray();
            var firstWrittenEntryLoss = formatLosses.FindIndex(IsLegacyWrittenEntryLoss);
            formatLosses.RemoveAll(IsLegacyWrittenEntryLoss);
            formatLosses.InsertRange(firstWrittenEntryLoss, writtenEntryLosses);
        }

        var promoted = 0;
        if (request.FormatId.ToLowerInvariant() is "legacy-scd" or "legacy-cscd" or "legacy-scd-binary")
        {
            var assessExactParts = FindPlannedPartAssessment<AssessExactParts>(saveHost, "AssessPlannedPartLossesWithExactSizes",
                [typeof(string), typeof(IReadOnlyList<IReadOnlyList<CatalogEntry>>),
                    typeof(IReadOnlyList<FileFormatDataLossItem>), typeof(CancellationToken)]);
            var assessParts = FindPlannedPartAssessment<AssessPlannedPartLosses>(saveHost, nameof(AssessPlannedPartLosses),
                [typeof(string), typeof(IReadOnlyList<IReadOnlyList<CatalogEntry>>), typeof(CancellationToken)]);
            if (assessExactParts is not null || assessParts is not null)
            {
                var parts = plans.Select(plan =>
                    (IReadOnlyList<CatalogEntry>)entries.Skip(plan.FirstEntry).Take(plan.EntryCount).ToArray()).ToArray();
                var exactLosses = assessExactParts?.Invoke(request.FormatId, parts, catalogScopeItems, cancellationToken);
                if (exactLosses is { } assessed)
                {
                    if (assessed.HasExactSizes)
                    {
                        formatLosses.RemoveAll(item => item.Category == FileFormatDataLossCategories.Entries &&
                            IsLegacyWrittenEntrySizeLoss(item.Name));
                    }

                    formatLosses.AddRange(assessed.Losses);
                }
                else if (assessParts?.Invoke(request.FormatId, parts, cancellationToken) is { } partLosses)
                {
                    formatLosses.AddRange(partLosses);
                }
            }
        }
        else
        {
            var sourceIds = entries.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var plan in plans)
            {
                var part = entries.Skip(plan.FirstEntry).Take(plan.EntryCount).ToArray();
                var partIds = part.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
                promoted += part.Count(entry => entry.ParentId is { } parent && sourceIds.Contains(parent)
                    && !partIds.Contains(parent));
            }
        }

        if (promoted > 0 || formatLosses.Count > 0)
        {
            var displayName = saveHost.GetRewritableFormats()
                .FirstOrDefault(format =>
                    format.FormatId.Equals(request.FormatId, StringComparison.OrdinalIgnoreCase))
                ?.DisplayName ?? request.FormatId;
            if (!await confirmLoss(new SplitDataLossPreview(displayName, formatLosses, promoted)).ConfigureAwait(false))
            {
                throw new OperationCanceledException("The split was declined at the data-loss confirmation.");
            }
        }

        var stagingFolder = Path.Combine(outputFolder, $".skycd-split-{Guid.NewGuid():N}");
        var stagingCreated = false;
        var stagedPaths = new List<string>(plans.Count);
        var publishedPaths = new List<string>(plans.Count);
        var stagedParts = new List<SplitPart>(plans.Count);
        var entriesWritten = 0;
        var cleanupFailures = new List<(string Path, Exception Error)>();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                Directory.CreateDirectory(outputFolder);
                createStagingFolder(stagingFolder);
                stagingCreated = true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new SplitOutputFolderException(outputFolder, exception);
            }

            progress?.Report(new SplitProgress(0, plans.Count, 0, entries.Count));
            await StageAsync(stagingFolder, 0).ConfigureAwait(false);

            for (var index = 0; index < stagedParts.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    PublishPart(stagedPaths[index], targets[index]);
                }
                catch (UnauthorizedAccessException exception)
                {
                    throw new SplitOutputFolderException(outputFolder, exception);
                }

                publishedPaths.Add(targets[index]);
            }
        }
        catch (Exception original)
        {
            // A published path can already refer to someone else's file.
            foreach (var path in stagedPaths.Skip(publishedPaths.Count))
            {
                TryRemove(path, deleteFile, cleanupFailures);
            }

            if (stagingCreated && cleanupFailures.Count == 0)
            {
                TryRemove(stagingFolder, path => Directory.Delete(path), cleanupFailures);
            }

            if (cleanupFailures.Count == 0 && IsOutputAccessDenied(original) &&
                RetryElevated is { } retry && ConfirmElevation is { } confirm)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (await confirm().ConfigureAwait(false))
                    {
                        return await RetryAsync(retry, original).ConfigureAwait(false);
                    }
                }
                catch (Exception retryFailure)
                {
                    if (cleanupFailures.Count > 0 || publishedPaths.Count > 0)
                    {
                        throw new SplitCleanupException(retryFailure, cleanupFailures.AsReadOnly(), publishedPaths.AsReadOnly());
                    }

                    throw;
                }
            }

            if (cleanupFailures.Count > 0 || publishedPaths.Count > 0)
            {
                throw new SplitCleanupException(original, cleanupFailures.AsReadOnly(), publishedPaths.AsReadOnly());
            }

            throw;
        }

        TryRemove(stagingFolder, path => Directory.Delete(path), cleanupFailures);
        if (cleanupFailures.Count > 0)
        {
            throw new SplitCleanupException(cleanupFailures[0].Error, cleanupFailures.AsReadOnly(),
                publishedPaths.AsReadOnly());
        }

        return new SplitResult(stagedParts, entriesWritten);

        async Task<SplitResult> RetryAsync(PublishElevated retry, Exception original)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var firstUnpublished = publishedPaths.Count;
            stagedPaths.Clear();
            stagedParts.RemoveRange(firstUnpublished, stagedParts.Count - firstUnpublished);
            entriesWritten = stagedParts.Sum(part => part.EntryCount);

            var stagingId = Guid.NewGuid().ToString("N");
            var localFolder = Path.Combine(Path.GetTempPath(), stagingId);
            CreateStagingFolder(localFolder);
            try
            {
                await StageAsync(localFolder, firstUnpublished).ConfigureAwait(false);
                var remainingNames = targets.Skip(firstUnpublished).Select(path => Path.GetFileName(path)).ToArray();
                var result = await retry(localFolder, outputFolder, remainingNames, cancellationToken)
                    .ConfigureAwait(false);
                publishedPaths.AddRange(targets.Skip(firstUnpublished).Take(result.PublishedCount));
                if (result.CleanupFailed)
                {
                    cleanupFailures.Add((Path.Combine(outputFolder, $".skycd-split-{stagingId}"), original));
                }

                if (publishedPaths.Count != targets.Count)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new SplitOutputFolderException(outputFolder, original);
                }
            }
            finally
            {
                TryRemove(localFolder, path => Directory.Delete(path, recursive: true), cleanupFailures);
            }

            if (cleanupFailures.Count > 0)
            {
                throw new SplitOutputFolderException(outputFolder, original);
            }

            return new SplitResult(stagedParts, entriesWritten);
        }

        async Task StageAsync(string folder, int firstPart)
        {
            for (var index = firstPart; index < plans.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var plan = plans[index];
                var slice = entries.Skip(plan.FirstEntry).Take(plan.EntryCount).ToArray();
                var stagedPath = Path.Combine(folder, $"{index - firstPart}.tmp");
                using (var stream = OpenStagingFile(stagedPath))
                {
                    stagedPaths.Add(stagedPath);
                    await saveHost.WriteAsync(request.FormatId, Path.GetFileName(targets[index]), stream, slice,
                        catalogScopeItems, cancellationToken).ConfigureAwait(false);
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                    stagedParts.Add(new SplitPart(targets[index], plan.EntryCount, stream.Length));
                }

                entriesWritten += plan.EntryCount;
                progress?.Report(new SplitProgress(stagedParts.Count, plans.Count, entriesWritten, entries.Count));
            }
        }

        FileStream OpenStagingFile(string path)
        {
            try
            {
                return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            catch (UnauthorizedAccessException exception)
            {
                throw new SplitOutputFolderException(outputFolder, exception);
            }
        }
    }

    private static bool IsOutputAccessDenied(Exception exception) =>
        exception is SplitOutputFolderException { InnerException: UnauthorizedAccessException };

    private static void CreateStagingFolder(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
        }
        else
        {
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static T? FindPlannedPartAssessment<T>(ICatalogSaveHostApi host, string methodName, Type[] parameters)
        where T : Delegate
    {
        // Older desktop releases do not contain this first-party extension. Discover it without
        // a binary reference to the host assembly so the base SDK save operations still work there.
        var method = host.GetType().GetInterface(PlannedPartLossContract)?.GetMethod(methodName,
            parameters);
        if (method is null || method.IsStatic || method.IsGenericMethod ||
            method.ReturnType != typeof(T).GetMethod(nameof(Action.Invoke))!.ReturnType ||
            !method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(parameters))
        {
            return null;
        }

        return method.CreateDelegate<T>(host);
    }

    private static bool IsLegacyWrittenEntryLoss(FileFormatDataLossItem item) =>
        item.Category == FileFormatDataLossCategories.Entries &&
        (item.Name is FileFormatDataLossFields.LegacyReservedPathSyntax
            or "Entry names changed by legacy path syntax" || IsLegacyWrittenEntrySizeLoss(item.Name));

    // Older hosts send the original display strings as identifiers.
    private static bool IsLegacyWrittenEntrySizeLoss(string name) =>
        name is FileFormatDataLossFields.LegacyDirectorySizes or FileFormatDataLossFields.SizePrecision
            or "Stored folder sizes" or "Size precision";

    // The desktop reserves this ID for the wrapper, and users can rename it.
    internal static bool IsLibraryRoot(CatalogEntry entry) =>
        entry is { Id: "library", ParentId: null, Kind: CatalogEntryKind.Folder };

    private static IReadOnlyList<CatalogEntry> OmitLegacyLibraryRoot(
        IReadOnlyList<CatalogEntry> entries, string formatId)
    {
        if (formatId.ToLowerInvariant() is not ("legacy-scd" or "legacy-cscd" or "legacy-scd-binary") ||
            entries.FirstOrDefault(IsLibraryRoot) is not { } root)
        {
            return entries;
        }

        var byId = entries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        var rootPrefix = root.Path + "/";
        // The legacy importer creates the Library wrapper. Store paths relative to it even when a part
        // lacks an ancestor, and leave an unrelated top-level folder named Library alone.
        return entries.Where(entry => entry.Id != root.Id).Select(entry =>
        {
            if (!entry.Path.StartsWith(rootPrefix, StringComparison.Ordinal))
            {
                return entry;
            }

            var ancestor = entry;
            var remainingSegments = entry.Path.Count(character => character == '/');
            while (remainingSegments-- > 0 && ancestor.ParentId is { } parent &&
                   byId.TryGetValue(parent, out ancestor))
            {
                if (ancestor.Id == root.Id)
                {
                    return entry with { Path = entry.Path[root.Path.Length..] };
                }
            }

            return entry;
        }).ToArray();
    }

    private void PublishPart(string stagedPath, string target)
    {
        try
        {
            moveFile(stagedPath, target);
        }
        catch (PathTooLongException exception)
        {
            throw new SplitTargetPathTooLongException(exception);
        }
        catch (IOException) when (Path.Exists(target))
        {
            throw new SplitOutputConflictException(target);
        }
    }

    private static List<(int FirstEntry, int EntryCount)> ChunkByCount(int totalEntries, int maxEntries)
    {
        var chunks = new List<(int, int)>();
        for (var first = 0; first < totalEntries; first += maxEntries)
        {
            chunks.Add((first, Math.Min(maxEntries, totalEntries - first)));
        }

        return chunks;
    }

    private async Task<List<(int FirstEntry, int EntryCount, long Bytes)>> EnforceSizeCapAsync(
        IReadOnlyList<CatalogEntry> entries,
        List<(int FirstEntry, int EntryCount, long Bytes)> chunks,
        string pattern,
        SplitRequest request,
        Func<string, IReadOnlyList<CatalogEntry>, CancellationToken, Task<long>> measure,
        CancellationToken cancellationToken)
    {
        var current = chunks.Select(chunk => (chunk.FirstEntry, chunk.EntryCount, 0L)).ToList();
        while (true)
        {
            var names = Rename(current, pattern, request.SourceName);
            var subdivided = false;
            var next = new List<(int, int, long)>(current.Count);
            for (var index = 0; index < current.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (first, count, _) = current[index];
                if (count > 1)
                {
                    var slice = entries.Skip(first).Take(count).ToArray();
                    var bytes = await measure(names[index], slice, cancellationToken).ConfigureAwait(false);
                    if (bytes > request.MaxPartSizeBytes)
                    {
                        var half = count / 2;
                        next.Add((first, half, 0L));
                        next.Add((first + half, count - half, 0L));
                        subdivided = true;
                        continue;
                    }

                    next.Add((first, count, bytes));
                    continue;
                }

                next.Add((first, count, 0L));
            }

            current = next;
            if (!subdivided)
            {
                return current;
            }
        }
    }

    private static List<string> Rename(
        IReadOnlyList<(int FirstEntry, int EntryCount, long Bytes)> chunks, string pattern, string sourceName)
    {
        var names = new List<string>(chunks.Count);
        for (var index = 0; index < chunks.Count; index++)
        {
            names.Add(SplitPattern.Build(pattern, index + 1, chunks.Count, sourceName));
        }

        return names;
    }

    private async Task<long> MeasureAsync(
        string formatId,
        string fileName,
        IReadOnlyList<CatalogEntry> slice,
        IReadOnlyList<FileFormatDataLossItem> catalogScopeItems,
        CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await saveHost.WriteAsync(formatId, fileName, buffer, slice, catalogScopeItems, cancellationToken)
            .ConfigureAwait(false);
        return buffer.Length;
    }

    private static bool IsInside(string path, string folder)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var root = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;
        return path.StartsWith(root, comparison);
    }

    private static void TryRemove(string path, Action<string> remove,
        List<(string Path, Exception Error)> cleanupFailures)
    {
        try
        {
            remove(path);
        }
        catch (DirectoryNotFoundException)
        {
            // The staging path is already gone.
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            cleanupFailures.Add((path, exception));
        }
    }
}
