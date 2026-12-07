namespace Ace.Core.Tests;

/// <summary>
/// Locates the committed fixture corpora under <c>tests/TestAssets</c> and provides throw-away copies
/// for tests that need to index or modify files. Fixtures are content assets: they are not part of
/// <c>Ace.sln</c> and are never compiled (ADR-015 D7).
/// </summary>
/// <remarks>
/// <para>
/// <b>ADR-015 amendment (Phase B).</b> DC-002 adds two more committed roots, so the SampleRepo-only
/// helpers are generalised: <see cref="CreateTempCopyOfFixture"/> takes the corpus name and every
/// fixture-reading test goes through it. No test may write into <c>tests/TestAssets/**</c> — the
/// pipeline creates <c>.ace/</c> artefacts, which would otherwise dirty the tracked tree and leak into
/// the next run (ADR-015 D7, <see cref="TestPathsFixtureIsolationTests"/>).
/// </para>
/// </remarks>
public static class TestPaths
{
    public static string RepoRoot { get; } = FindRepoRoot();

    public static string SampleRepo => Fixture("SampleRepo");

    /// <summary>
    /// The zero-diagnostic corpus (ADR-015 D5/D7, AC-75b): every written name resolves, so a build of it
    /// must report a complete analysis and the bidirectional "no unexpected edge" assertion is meaningful.
    /// </summary>
    public static string CleanRepo => Fixture("CleanRepo");

    /// <summary>
    /// The pathological corpus (ADR-015 D2): type/project cycles, duplicate symbols, a dangling project
    /// reference, an unparseable project file and an unparseable solution line.
    /// </summary>
    public static string CycleRepo => Fixture("CycleRepo");

    /// <summary>Absolute path of a committed fixture root by name.</summary>
    /// <param name="fixtureName">Directory name under <c>tests/TestAssets</c>.</param>
    /// <returns>The fixture root.</returns>
    public static string Fixture(string fixtureName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fixtureName);
        var path = Path.Combine(RepoRoot, "tests", "TestAssets", fixtureName);
        return Directory.Exists(path)
            ? path
            : throw new DirectoryNotFoundException($"Fixture corpus '{fixtureName}' is missing at {path}.");
    }

    /// <summary>Copies SampleRepo into a fresh temp directory; caller must delete it.</summary>
    public static string CreateTempCopyOfSampleRepo() => CreateTempCopyOfFixture("SampleRepo");

    /// <summary>
    /// Copies a fixture corpus into a fresh temp directory; caller must delete it (ADR-015 D7). The
    /// copy is what makes an ACE build able to write <c>.ace/graph.json</c> into the repository root
    /// without touching tracked fixture content.
    /// </summary>
    /// <param name="fixtureName">Directory name under <c>tests/TestAssets</c>.</param>
    /// <returns>The temp copy's root path.</returns>
    public static string CreateTempCopyOfFixture(string fixtureName)
    {
        var temp = Path.Combine(Path.GetTempPath(), "ace-tests", Guid.NewGuid().ToString("N"));
        CopyDirectory(Fixture(fixtureName), temp);
        return temp;
    }

    public static void DeleteDirectoryQuietly(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort cleanup.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort cleanup.
        }
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Ace.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new DirectoryNotFoundException("Could not locate Ace.sln above the test binary.");
    }

    /// <summary>
    /// Directory names that must never be cloned with the fixture (DEF-001): ACE artifacts left
    /// behind by manual CLI/MCP smoke runs, VCS metadata and build output. Compared against the
    /// directory *name* at any depth, case-insensitively (Windows).
    /// </summary>
    private static readonly IReadOnlySet<string> SkippedDirectoryNames =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".ace", ".git", "bin", "obj" };

    /// <summary>
    /// Recursively copies <paramref name="source"/> into <paramref name="destination"/>, skipping
    /// stray artifact directories. Public so the DEF-001 regression test can prove the skip against
    /// a deliberately polluted source tree without mutating the shared, tracked fixture.
    /// </summary>
    public static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);

        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }

        foreach (var subDirectory in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(subDirectory);
            if (SkippedDirectoryNames.Contains(name))
            {
                continue; // DEF-001: a polluted fixture must not leak into a test copy.
            }

            CopyDirectory(subDirectory, Path.Combine(destination, name));
        }
    }
}
