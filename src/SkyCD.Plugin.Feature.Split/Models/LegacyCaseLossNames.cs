namespace SkyCD.Plugin.Feature.Split.Models;

internal static class LegacyCaseLossNames
{
    // Stable assessment identifier that remains readable in hosts without SkyCD's translations.
    internal const string FileFolderConflict = "File paths also needed as folders on reopen";
    internal const string NormalizedPathCollision = "Entries merged on reopen because paths normalize to the same name";
    internal const string BlankAncestor = "Entries whose paths lose a whitespace-only parent folder on reopen";
    internal const string PathCaseCollision = "Paths merged on reopen because their capitalization differs";
    internal const string SizeShapedPath = "Paths changed because names resemble legacy size prefixes";
}
