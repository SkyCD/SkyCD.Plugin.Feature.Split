using System.IO;

namespace SkyCD.Plugin.Feature.Split.Exceptions;

internal sealed class SplitPartSizeException(string fileName, long bytes, long maximum)
    : IOException($"The staged Split part '{fileName}' grew to {bytes} bytes, above the {maximum}-byte limit.")
{
    public string FileName { get; } = fileName;

    public long Bytes { get; } = bytes;

    public long Maximum { get; } = maximum;
}
