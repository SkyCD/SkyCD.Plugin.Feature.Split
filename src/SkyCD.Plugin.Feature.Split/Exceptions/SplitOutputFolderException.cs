using System;
using System.IO;

namespace SkyCD.Plugin.Feature.Split.Exceptions;

public sealed class SplitOutputFolderException(string path, Exception innerException)
    : IOException($"Could not write to the Split output folder '{path}'.", innerException);
