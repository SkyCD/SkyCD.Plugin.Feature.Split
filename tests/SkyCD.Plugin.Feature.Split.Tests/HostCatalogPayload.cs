using System;
using SkyCD.SDK.Models;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using SkyCD.Documents;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.Core.Catalog;
using SkyCD.SDK.Capabilities.Catalog;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

internal static class HostCatalogPayload
{
    internal static async Task<CatalogItem[]> ReadRecordsAsync(FileFormatManager formats, string path,
        string? formatId = null)
    {
        using var catalog = await formats.ReadCatalog(path, formatId);
        return await catalog.Items.GetAll().ToArrayAsync();
    }

    internal static Task<IReadOnlyList<CatalogDocument>> LoadAsync(FileFormatManager formats, string path)
    {
        var formatId = formats.GetReaderFor(path).SupportedFormat.FormatId;
        return new CatalogLoadService(formats).LoadAsync(path, (payload, _) => Extract(payload, formatId),
            new Progress<int>(_ => { }));
    }

    private static IReadOnlyList<CatalogDocument> Extract(object? payload, string formatId)
    {
        // Use the host's format-aware import so legacy path records rebuild the original hierarchy.
        var importer = typeof(CatalogLoadService).Assembly.GetType("SkyCD.Core.Catalog.CatalogImport", true)!;
        var extract = importer.GetMethod("ExtractCatalogEntriesForFormat", BindingFlags.NonPublic | BindingFlags.Static)!;
        return Assert.IsAssignableFrom<IReadOnlyList<CatalogDocument>>(
            extract.Invoke(null, [payload, formatId, (Action)(() => { }), null, null]));
    }
}
