using System.Collections;

namespace MpcOrderManager.Tests;

/// <summary>
/// Locates the real MPC order XMLs used as fixtures. They live outside the repo, so
/// tests that need them are skipped rather than failed when the folder is absent.
/// </summary>
public static class RealOrderFiles
{
    public const string Directory = @"D:\Drive\Documenti\MtG\26-08";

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
        RealOrderFiles.All().Select(f => new object[] { f }).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
