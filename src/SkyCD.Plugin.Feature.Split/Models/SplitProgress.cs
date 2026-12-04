namespace SkyCD.Plugin.Feature.Split.Models;

/// <summary>Progress of a split run, reported after planning and per staged part.</summary>
/// <param name="PartsWritten">The parts completed so far.</param>
/// <param name="TotalParts">The planned part count.</param>
/// <param name="EntriesWritten">The entries written so far.</param>
/// <param name="TotalEntries">The entry count of the source catalog.</param>
public sealed record SplitProgress(int PartsWritten, int TotalParts, int EntriesWritten, int TotalEntries)
{
    /// <summary>Whether the plan is ready and the output is still being prepared.</summary>
    public bool IsPreparing { get; init; }

    /// <summary>Gets the completion percent.</summary>
    public int Percent => TotalParts == 0 ? 0 : PartsWritten * 100 / TotalParts;
}
