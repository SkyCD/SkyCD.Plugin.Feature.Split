using System;
using SkyCD.SDK.Database.Catalog;
using SkyCD.SDK.Database.Catalog.Items;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Plugin.Feature.Split.Exceptions;
using SkyCD.Plugin.Feature.Split.Models;

using SkyCD.SDK.FileFormats.DataLoss;
using SkyCD.SDK.FileFormats.Writing;
using SkyCD.SDK.FileFormats;

namespace SkyCD.Plugin.Feature.Split.Parsing;

/// <summary>
/// Cuts the entries of the open catalog into parts at entry boundaries and writes each part in
/// the chosen format through the host. A cancelled or failed run cleans up staged files and
/// reports any parts already published.
/// </summary>
public sealed class SplitPlanner(IFileFormatService fileFormats, ICatalogCollection catalogService)
{
    private readonly Action<string> deleteFile = File.Delete;
    private readonly Action<string, string> moveFile = File.Move;
    private readonly Action<string> createStagingFolder = CreateStagingFolder;

    internal SplitPlanner(IFileFormatService fileFormats, ICatalogCollection catalogService, Action<string> deleteFile,
        Action<string, string>? moveFile = null, Action<string>? createStagingFolder = null) : this(fileFormats, catalogService)
    {
        this.deleteFile = deleteFile;
        this.moveFile = moveFile ?? File.Move;
        this.createStagingFolder = createStagingFolder ?? CreateStagingFolder;
    }

    /// <summary>
    /// Assigns entries and filenames in order. When there is a size cap, candidate parts are written to
    /// temporary files and shortened until they fit or contain only one entry.
    /// </summary>
    public Task<IReadOnlyList<SplitPartPlan>> PlanAsync(
        IReadOnlyList<CatalogItem> entries,
        SplitRequest request,
        CancellationToken cancellationToken = default) =>
        PlanAsync(entries, request, () => fileFormats.GetWriter(request.FormatId), cancellationToken);

    private async Task<IReadOnlyList<SplitPartPlan>> PlanAsync(
        IReadOnlyList<CatalogItem> entries,
        SplitRequest request,
        Func<IFileWriterCapability> getWriter,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(request);
        if (request.MaxEntriesPerPart <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request),
                "Split planning needs a positive maximum entry count.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var pattern = SplitPattern.Normalize(request.FileNamePattern);
        var expectedCount = entries.Count == 0 ? 0 : (entries.Count - 1) / request.MaxEntriesPerPart + 1;
        if (request.MaxPartSizeBytes <= 0 || entries.Count == 0)
        {
            return Enumerable.Range(0, expectedCount).Select(index =>
            {
                var first = index * request.MaxEntriesPerPart;
                return new SplitPartPlan(index + 1,
                    SplitPattern.Build(pattern, index + 1, expectedCount, request.SourceName),
                    first, Math.Min(request.MaxEntriesPerPart, entries.Count - first), 0);
            }).ToArray();
        }

        var writer = getWriter();
        var sourceById = entries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        var staging = Directory.CreateTempSubdirectory("skycd-split-");
        try
        {
            var usesTotal = pattern.Contains("{total}", StringComparison.OrdinalIgnoreCase);
            IReadOnlyList<SplitPartPlan> priorPlans = [];
            while (true)
            {
                var plans = new List<SplitPartPlan>(expectedCount);
                var first = 0;
                while (first < entries.Count)
                {
                    var index = plans.Count;
                    var name = SplitPattern.Build(pattern, index + 1, expectedCount, request.SourceName);
                    ValidateFileNameLength(name);
                    var trialPath = Path.Combine(staging.FullName, name);
                    // When a change in {total} alters encoded sizes, existing boundaries may only move left.
                    var boundary = index < priorPlans.Count
                        ? priorPlans[index].FirstEntry + priorPlans[index].EntryCount
                        : entries.Count;
                    var count = Math.Min(request.MaxEntriesPerPart, boundary - first);
                    long bytes;
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        using var trial = catalogService.CreateTemporary();
                        await trial.Items.ReplaceAsync(SelectPartForWrite(entries, sourceById, first, count).ToAsyncEnumerable(), cancellationToken)
                            .ConfigureAwait(false);
                        try
                        {
                            await writer.WriteAsync(trialPath, trial, cancellationToken: cancellationToken)
                                .ConfigureAwait(false);
                        }
                        catch (PathTooLongException exception)
                        {
                            throw new SplitTargetPathTooLongException(exception);
                        }

                        cancellationToken.ThrowIfCancellationRequested();
                        bytes = new FileInfo(trialPath).Length;
                        File.Delete(trialPath);
                        if (bytes <= request.MaxPartSizeBytes || count == 1)
                        {
                            break;
                        }

                        count--;
                    }

                    plans.Add(new SplitPartPlan(index + 1, name, first, count, bytes));
                    first += count;
                }

                if (!usesTotal || plans.Count == expectedCount)
                {
                    return plans;
                }

                priorPlans = plans;
                expectedCount = plans.Count;
            }
        }
        finally
        {
            staging.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Confirms data loss once for the whole run and stages every planned part before publication.
    /// If publication stops early, already-published parts remain at their final paths.
    /// </summary>
    public async Task<SplitResult> SplitAsync(
        IReadOnlyList<CatalogItem> entries,
        SplitRequest request,
        Func<SplitDataLossPreview, Task<bool>> confirmLoss,
        IProgress<SplitProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(confirmLoss);
        cancellationToken.ThrowIfCancellationRequested();
        if (entries.Count == 0)
        {
            throw new ArgumentException("Splitting needs at least one catalog entry.", nameof(entries));
        }

        var outputFolder = Path.GetFullPath(request.OutputFolder);
        IFileWriterCapability? selectedWriter = null;
        IFileWriterCapability GetWriter() => selectedWriter ??= fileFormats.GetWriter(request.FormatId);
        var plans = await PlanAsync(entries, request, GetWriter, cancellationToken).ConfigureAwait(false);

        progress?.Report(new SplitProgress(0, plans.Count, 0, entries.Count) { IsPreparing = true });
        var targets = new List<string>(plans.Count);
        foreach (var plan in plans)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateFileNameLength(plan.FileName);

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

        var sourceById = entries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        var parts = new List<(string FileName, ICatalog Part)>(plans.Count);
        try
        {
            foreach (var plan in plans)
            {
                var part = catalogService.CreateTemporary();
                parts.Add((plan.FileName, part));
                await part.Items.ReplaceAsync(SelectPartForWrite(entries, sourceById, plan.FirstEntry, plan.EntryCount).ToAsyncEnumerable(),
                    cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var writer = GetWriter();
            var formatLosses = new FileFormatDataLossCollection();
            foreach (var (fileName, part) in parts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var partLoss = await writer.AssessDataLossAsync(fileName, part, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                foreach (var (category, count) in partLoss.CategoryCounts)
                {
                    if (category is FileFormatDataLossCategories.CatalogMetadata or FileFormatDataLossCategories.Statuses or FileFormatDataLossCategories.MalformedCatalogProperties)
                    {
                        formatLosses.TryGetValue(category, out var previous);
                        formatLosses.Add(category, Math.Max(0, count - previous));
                    }
                    else
                    {
                        formatLosses.Add(category, count);
                    }
                }
                foreach (var (reason, count) in partLoss.CustomReasonCounts)
                    formatLosses.Add(reason, count);
            }

            if (formatLosses.HasLoss)
            {
                var displayName = writer.SupportedFormat.DisplayName;
                if (!await confirmLoss(new SplitDataLossPreview(displayName, formatLosses, 0)).ConfigureAwait(false))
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
                await StageAsync().ConfigureAwait(false);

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

            async Task StageAsync()
            {
                for (var index = 0; index < plans.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var plan = plans[index];
                    var stagedPath = Path.Combine(stagingFolder, plan.FileName);
                    if (Path.Exists(stagedPath))
                    {
                        throw new IOException($"The staging path '{stagedPath}' already exists.");
                    }

                    var (fileName, part) = parts[index];
                    stagedPaths.Add(stagedPath);
                    long bytes;
                    try
                    {
                        await writer.WriteAsync(stagedPath, part, cancellationToken: cancellationToken)
                            .ConfigureAwait(false);
                        bytes = new FileInfo(stagedPath).Length;
                    }
                    catch (PathTooLongException exception)
                    {
                        if (!Path.Exists(stagedPath))
                        {
                            stagedPaths.RemoveAt(stagedPaths.Count - 1);
                        }

                        throw new SplitTargetPathTooLongException(exception);
                    }
                    catch (UnauthorizedAccessException exception)
                    {
                        throw new SplitOutputFolderException(outputFolder, exception);
                    }

                    if (request.MaxPartSizeBytes > 0 && bytes > request.MaxPartSizeBytes && plan.EntryCount > 1)
                    {
                        throw new SplitPartSizeException(fileName, bytes, request.MaxPartSizeBytes);
                    }

                    stagedParts.Add(new SplitPart(targets[index], plan.EntryCount, bytes));
                    entriesWritten += plan.EntryCount;
                    progress?.Report(new SplitProgress(stagedParts.Count, plans.Count, entriesWritten, entries.Count));
                }
            }
        }
        finally
        {
            foreach (var (_, part) in parts) part.Dispose();
        }
    }

    private static void ValidateFileNameLength(string fileName)
    {
        // Windows can return a generic I/O error beyond the filename component limit.
        const int windowsMaxFileNameLength = 255;
        if (OperatingSystem.IsWindows() && fileName.Length > windowsMaxFileNameLength)
        {
            throw new SplitTargetPathTooLongException();
        }
    }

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

    private static IEnumerable<CatalogItem> SelectPart(IReadOnlyList<CatalogItem> entries, int first, int count)
    {
        for (var index = first; index < first + count; index++)
        {
            yield return entries[index];
        }
    }

    private static IEnumerable<CatalogItem> SelectPartForWrite(
        IReadOnlyList<CatalogItem> entries, IReadOnlyDictionary<string, CatalogItem> byId,
        int first, int count)
    {
        var selected = SelectPart(entries, first, count).ToArray();
        // Include missing parents in the export without counting them toward the part's assigned entries.
        var included = selected.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
        var ancestors = new List<CatalogItem>();
        foreach (var entry in selected)
        {
            var parentId = entry.ParentId;
            while (parentId is not null && byId.TryGetValue(parentId, out var parent) && included.Add(parentId))
            {
                ancestors.Add(parent);
                parentId = parent.ParentId;
            }
        }

        ancestors.Reverse();
        return ancestors.Concat(selected);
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
