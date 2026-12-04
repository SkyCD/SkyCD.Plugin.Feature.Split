using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Plugin.FileFormat.Csv.Export;
using SkyCD.Plugin.FileFormat.Json.Export;
using SkyCD.Plugin.FileFormat.Toml.Export;
using SkyCD.Plugin.FileFormat.Yaml.Export;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.SDK.Capabilities.FileFormats;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

public sealed class SplitFormatCancellationTests
{
    [Theory]
    [InlineData("skycd-csv")]
    [InlineData("skycd-json")]
    [InlineData("skycd-toml")]
    [InlineData("skycd-yaml")]
    public async Task StructuredCatalogWriters_PropagateCancellationDuringAStreamWrite(string formatId)
    {
        var manager = new FileFormatManager([
            new CsvCatalogPlugin(), new JsonCatalogPlugin(), new TomlCatalogPlugin(),
            new YamlCatalogPlugin()
        ]);
        using var cancellation = new CancellationTokenSource();
        await using var target = new CancelOnWriteStream(cancellation);
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            manager.WriteAsync(new FileFormatWriteRequest
            {
                FormatId = formatId,
                Target = target,
                Payload = new List<Dictionary<string, object?>>
                {
                    new() { ["nodeId"] = "file", ["kind"] = "file", ["name"] = "readme.txt", ["sizeBytes"] = 10 }
                }
            }, cancellation.Token));

        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    private sealed class CancelOnWriteStream(CancellationTokenSource cancellation) : MemoryStream
    {
        public override Task WriteAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellation.Cancel();
            return cancellationToken.IsCancellationRequested
                ? ValueTask.FromCanceled(cancellationToken)
                : ValueTask.CompletedTask;
        }
    }
}
