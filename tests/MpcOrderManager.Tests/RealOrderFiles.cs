using System.Collections;

namespace MpcOrderManager.Tests;

/// <summary>
/// Locates the real MPC order XMLs used as fixtures. They live outside the repo, so
/// tests that need them are skipped rather than failed when the folder is absent.
/// Set the MPCFILL_TEST_CORPUS environment variable to point at a local corpus.
/// </summary>
public static class RealOrderFiles
{
    public static readonly string Directory =
        Environment.GetEnvironmentVariable("MPCFILL_TEST_CORPUS") ?? "";

    public static bool Available => System.IO.Directory.Exists(Directory);

    public static IReadOnlyList<string> All() =>
        Available
            ? System.IO.Directory.GetFiles(Directory, "*.xml").OrderBy(f => f).ToList()
            : [];

    public static string Path(string fileName) => System.IO.Path.Combine(Directory, fileName);
}

/// <summary>Feeds every real order file into a theory.</summary>
public sealed class AllRealOrdersData : IEnumerable<object[]>
{
    public IEnumerator<object[]> GetEnumerator() =>
        (RealOrderFiles.Available ? RealOrderFiles.All() : [string.Empty])
        .Select(f => new object[] { f }).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
