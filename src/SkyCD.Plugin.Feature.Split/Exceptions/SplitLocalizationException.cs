namespace SkyCD.Plugin.Feature.Split.Exceptions;

public sealed class SplitLocalizationException(string detail)
    : System.InvalidOperationException($"Split localization error: {detail}.");
