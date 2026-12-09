namespace Kitara.Fields.Tests;

/// <summary>Reads the tab-separated reference tables in Data/ (see Data/ORIGIN.txt).</summary>
internal static class ReferenceData
{
    /// <summary>The rows of a table, header skipped, each split into its columns.</summary>
    public static IReadOnlyList<string[]> Rows(string fileName) =>
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Data", fileName))
            .Skip(1)
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.Length > 0)
            .Select(line => line.Split('\t'))
            .ToList();
}
