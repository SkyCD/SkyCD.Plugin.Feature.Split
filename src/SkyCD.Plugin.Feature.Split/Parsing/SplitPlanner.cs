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
using SkyCD.SDK.Services;

namespace SkyCD.Plugin.Feature.Split.Parsing;

/// <summary>
/// Cuts the entries of the open catalog into parts at entry boundaries and writes each part in
/// the chosen format through the host. A cancelled or failed run cleans up staged files and
/// reports any parts already published.
/// </summary>
public sealed class SplitPlanner(IFileFormatService fileFormats)
{
    private readonly Action<string> deleteFile = File.Delete;
    private readonly Action<string, string> moveFile = File.Move;
    private readonly Action<string> createStagingFolder = CreateStagingFolder;

    internal SplitPlanner(IFileFormatService fileFormats, Action<string> deleteFile,
        Action<string, string>? moveFile = null, Action<string>? createStagingFolder = null) : this(fileFormats)
    {
        this.deleteFile = deleteFile;
        this.moveFile = moveFile ?? File.Move;
        this.createStagingFolder = createStagingFolder ?? CreateStagingFolder;
    }

    /// <summary>
    /// Assigns entries and filenames in order. When there is a size cap, candidate parts are measured
    /// with an exact writer projection or trial write, then shortened until they fit or contain one entry.
    /// </summary>
    public Task<IReadOnlyList<SplitPartPlan>> PlanAsync(
        IReadOnlyList<CatalogRecord> entries,
        SplitRequest request,
        CancellationToken cancellationToken = default) =>
        PlanAsync(entries, request, () => fileFormats.GetWriter(request.FormatId), cancellationToken);

    private static async Task<IReadOnlyList<SplitPartPlan>> PlanAsync(
        IReadOnlyList<CatalogRecord> entries,
        SplitRequest request,
        Func<IFileWriter> getWriter,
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
        DirectoryInfo? staging = null;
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
                    // When a change in {total} alters encoded sizes, existing boundaries may only move left.
                    var boundary = index < priorPlans.Count
                        ? priorPlans[index].FirstEntry + priorPlans[index].EntryCount
                        : entries.Count;
                    var count = Math.Min(request.MaxEntriesPerPart, boundary - first);
                    long bytes;
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var records = SelectPartForWrite(entries, sourceById, first, count, request.FormatId);
                        try
                        {
                            var projection = await writer.ProjectSizeAsync(name, records.ToAsyncEnumerable(),
                                cancellationToken: cancellationToken).ConfigureAwait(false);
                            if (projection is { IsExact: true, SizeBytes: >= 0 })
                            {
                                bytes = projection.SizeBytes;
                            }
                            else
                            {
                                staging ??= Directory.CreateTempSubdirectory("skycd-split-");
                                var trialPath = Path.Combine(staging.FullName, name);
                                await writer.WriteAsync(trialPath, records.ToAsyncEnumerable(),
                                    cancellationToken: cancellationToken).ConfigureAwait(false);
                                bytes = new FileInfo(trialPath).Length;
                                File.Delete(trialPath);
                            }
                        }
                        catch (PathTooLongException exception)
                        {
                            throw new SplitTargetPathTooLongException(exception);
                        }

                        cancellationToken.ThrowIfCancellationRequested();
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
            staging?.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Confirms data loss once for the whole run and stages every planned part before publication.
    /// If publication stops early, already-published parts remain at their final paths.
    /// </summary>
    public async Task<SplitResult> SplitAsync(
        IReadOnlyList<CatalogRecord> entries,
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
        IFileWriter? selectedWriter = null;
        IFileWriter GetWriter() => selectedWriter ??= fileFormats.GetWriter(request.FormatId);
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
        var parts = plans.Select(plan => (plan.FileName,
            Records: SelectPartForWrite(entries, sourceById, plan.FirstEntry, plan.EntryCount, request.FormatId).ToAsyncEnumerable())).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        var writer = GetWriter();
        var losses = new List<FileFormatDataLossItem>();
        foreach (var (fileName, records) in parts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.MaxPartSizeBytes <= 0)
            {
                // A writer can validate its output even when no byte limit was requested.
                await writer.ProjectSizeAsync(fileName, records, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }

            losses.AddRange(await writer.AssessDataLossAsync(fileName, records, cancellationToken: cancellationToken)
                .ConfigureAwait(false));
        }

        var formatLosses = CombineLosses(losses);
        if (formatLosses.Count > 0)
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

                var (fileName, records) = parts[index];
                stagedPaths.Add(stagedPath);
                long bytes;
                try
                {
                    await writer.WriteAsync(stagedPath, records, cancellationToken: cancellationToken)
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

    private static IReadOnlyList<FileFormatDataLossItem> CombineLosses(IEnumerable<FileFormatDataLossItem> losses) =>
        losses.GroupBy(item => (item.Category, item.Name)).Select(group =>
        {
            // Entries are disjoint between parts, while each part sees the same catalog-wide settings.
            var isEntryLoss = group.Key.Category == FileFormatDataLossCategories.Entries;
            var count = isEntryLoss
                ? (int)Math.Min(int.MaxValue, group.Sum(item => (long)item.AffectedCount))
                : group.Max(item => item.AffectedCount);
            var samples = group.Select(item => item.Sample)
                .Where(sample => !string.IsNullOrWhiteSpace(sample))
                .Distinct(StringComparer.Ordinal).Take(isEntryLoss ? 3 : 1);
            var sample = string.Join(", ", samples);
            return new FileFormatDataLossItem(group.Key.Category, group.Key.Name, count, sample.Length == 0 ? null : sample);
        }).ToArray();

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

    private static bool IsLegacyPathFormat(string formatId) =>
        formatId.ToLowerInvariant() is "legacy-scd" or "legacy-cscd" or "legacy-scd-binary";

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

    private static IEnumerable<CatalogRecord> SelectPart(IReadOnlyList<CatalogRecord> entries, int first, int count)
    {
        for (var index = first; index < first + count; index++)
        {
            yield return entries[index];
        }
    }

    private static IEnumerable<CatalogRecord> SelectPartForWrite(
        IReadOnlyList<CatalogRecord> entries, IReadOnlyDictionary<string, CatalogRecord> byId,
        int first, int count, string formatId)
    {
        var selected = SelectPart(entries, first, count).ToArray();
        if (IsLegacyPathFormat(formatId))
        {
            return selected;
        }

        // Ancestors are context, not additional entries assigned to this part.
        var included = selected.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
        var ancestors = new List<CatalogRecord>();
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
