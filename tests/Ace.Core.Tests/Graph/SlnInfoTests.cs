using Ace.Core.Graph;

namespace Ace.Core.Tests.Graph;

/// <summary>
/// Unit tests for the tolerant, MSBuild-free solution reader (ACE-DC-002 task item 4, ADR-013 D4).
/// </summary>
/// <remarks>
/// The contract under test is the same shape <see cref="CsprojInfo.TryParse"/> established
/// (design §2.2 rule 3): malformed input yields a partial result carrying diagnostics, an
/// unrecognisable file yields <c>null</c>, and nothing throws because of file <i>content</i>.
/// </remarks>
public sealed class SlnInfoTests
{
    private const string Header = "Microsoft Visual Studio Solution File, Format Version 12.00";

    private const string FullSolution = $$"""
        {{Header}}
        # Visual Studio Version 17
        Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Demo.Core", "src\Demo.Core\Demo.Core.csproj", "{11111111-1111-1111-1111-111111111111}"
        EndProject
        Project("{F184B08F-C81C-45F0-A57F-64D33134C290}") = "Demo.Tools", "tools\Demo.Tools.vbproj", "{22222222-2222-2222-2222-222222222222}"
        EndProject
        Project("{F2A71F9B-5D33-465A-A702-920D773F2E99}") = "Demo.Lib", "lib\Demo.Lib.fsproj", "{33333333-3333-3333-3333-333333333333}"
        EndProject
        Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "Solution Items", "Solution Items", "{44444444-4444-4444-4444-444444444444}"
        EndProject
        Project("{8BC9CEB8-8B4A-11D0-8D11-00A0C91BC942}") = "Demo.Native", "native\Demo.Native.vcxproj", "{55555555-5555-5555-5555-555555555555}"
        EndProject
        Global
        	GlobalSection(SolutionConfigurationPlatforms) = preSolution
        		Debug|Any CPU = Debug|Any CPU
        	EndGlobalSection
        EndGlobal
        """;

    [Fact]
    public void TryParse_ValidSolution_ReadsManagedProjectsInFileOrder()
    {
        var sln = SlnInfo.TryParse("demo.sln", FullSolution);

        Assert.NotNull(sln);
        // Only the three managed project kinds survive; the solution folder and the native project are
        // skipped (ADR-013 D4), and the order is file order, not alphabetical (ADR-003).
        Assert.Equal(
            ["Demo.Core", "Demo.Tools", "Demo.Lib"],
            sln.Projects.Select(p => p.Name).ToArray());
    }

    [Fact]
    public void TryParse_NormalisesEntryPathsToForwardSlashesAndLowerCasesGuids()
    {
        var sln = SlnInfo.TryParse("demo.sln", FullSolution)!;

        Assert.Equal("src/Demo.Core/Demo.Core.csproj", sln.Projects[0].RelativePath);
        Assert.Equal("{fae04ec0-301f-11d3-bf4b-00c04f79efbc}", sln.Projects[0].TypeGuid);
        Assert.Equal("{11111111-1111-1111-1111-111111111111}", sln.Projects[0].ProjectGuid);
    }

    [Fact]
    public void TryParse_SkipsSolutionFolderEntries()
    {
        var sln = SlnInfo.TryParse("demo.sln", FullSolution)!;

        Assert.DoesNotContain(sln.Projects, p => p.Name == "Solution Items");
        Assert.Equal(SlnInfo.SolutionFolderTypeGuid, "{2150e333-8fdc-42a3-9474-1a3956d46de8}");
    }

    [Fact]
    public void TryParse_SkipsUnrecognisedProjectKindsWithoutDiagnostics()
    {
        var sln = SlnInfo.TryParse("demo.sln", FullSolution)!;

        Assert.DoesNotContain(sln.Projects, p => p.Name == "Demo.Native");
        // A vcxproj is legal solution content ACE simply does not model: quiet skip, not a finding.
        Assert.Empty(sln.Diagnostics);
    }

    [Fact]
    public void TryParse_DerivesNameAndDirectoryFromPath()
    {
        var sln = SlnInfo.TryParse("solution/Demo.sln", FullSolution)!;

        Assert.Equal("Demo", sln.SolutionName);
        Assert.Equal("solution/Demo.sln", sln.RelativePath);
        Assert.Equal("solution", sln.RelativeDirectory);
        Assert.Equal("sln:Demo", sln.NodeId);
    }

    [Fact]
    public void TryParse_BackslashInputPathIsNormalised()
    {
        var sln = SlnInfo.TryParse(@"solution\Demo.sln", FullSolution)!;

        Assert.Equal("solution/Demo.sln", sln.RelativePath);
        Assert.Equal("solution", sln.RelativeDirectory);
    }

    [Fact]
    public void TryParse_ToleratesBomCrlfAndTabs()
    {
        var withNoise = ("\uFEFF" + FullSolution).Replace("\n", "\r\n", StringComparison.Ordinal)
            .Replace("Project(\"{FAE04EC0", "\tProject(\"{FAE04EC0", StringComparison.Ordinal);

        var sln = SlnInfo.TryParse("demo.sln", withNoise);

        Assert.NotNull(sln);
        Assert.Contains(sln.Projects, p => p.Name == "Demo.Core");
        Assert.Empty(sln.Diagnostics);
    }

    [Fact]
    public void TryParse_MalformedProjectLine_ReportsDiagnosticAndKeepsRemainingEntries()
    {
        // ADR-013 D4: a broken declaration is a finding, not an exception and not a truncated parse.
        var content = $$"""
            {{Header}}
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Broken"
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Good", "src\Good\Good.csproj", "{11111111-1111-1111-1111-111111111111}"
            EndProject
            Global
            EndGlobal
            """;

        var sln = SlnInfo.TryParse("demo.sln", content);

        Assert.NotNull(sln);
        Assert.Single(sln.Projects);
        Assert.Equal("Good", sln.Projects[0].Name);
        var diagnostic = Assert.Single(sln.Diagnostics);
        Assert.Contains("line 2", diagnostic, StringComparison.Ordinal);
    }

    [Fact]
    public void TryParse_EmptyProjectPath_ReportsDiagnostic()
    {
        var content = $$"""
            {{Header}}
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Pathless", "", "{11111111-1111-1111-1111-111111111111}"
            EndProject
            """;

        var sln = SlnInfo.TryParse("demo.sln", content)!;

        Assert.Empty(sln.Projects);
        Assert.Contains(sln.Diagnostics, d => d.Contains("Pathless", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n   ")]
    [InlineData("not a solution at all\njust prose about projects")]
    [InlineData("\0\thello\0")]
    [InlineData("Solution Items\r\nGlobalSection")]
    public void TryParse_NotRecognisableAsSolution_ReturnsNull(string content)
    {
        // null means "do not emit a solution node", never an exception (ADR-013 D4).
        Assert.Null(SlnInfo.TryParse("demo.sln", content));
    }

    [Theory]
    [InlineData("]]}}{{&^%$#@$#@$#@$#@$#@$#@$#@$#@$#@$#@$#@$#@$#@$#@$")]
    [InlineData("Project(\"{}\") = \"\", \"\", \"\"")]
    [InlineData("Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\")")]
    [InlineData("\uFEFFProject(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"a\", \"a.csproj\", \"b\"")]
    public void TryParse_GarbageContent_NeverThrows(string content)
    {
        var exception = Record.Exception(() => SlnInfo.TryParse("demo.sln", content));

        Assert.Null(exception);
    }

    [Fact]
    public void TryParse_SameContentTwice_ProducesEqualResults()
    {
        var first = SlnInfo.TryParse("demo.sln", FullSolution)!;
        var second = SlnInfo.TryParse("demo.sln", FullSolution)!;

        Assert.Equal(first.NodeId, second.NodeId);
        Assert.Equal(first.Projects, second.Projects);
        Assert.Equal(first.Diagnostics, second.Diagnostics);
    }

    [Theory]
    [InlineData("Demo.Core.csproj", true)]
    [InlineData("src/a/b.fsproj", true)]
    [InlineData("tools/x.vbproj", true)]
    [InlineData("DB/Project.sqlproj", false)]
    [InlineData("native/x.vcxproj", false)]
    [InlineData("readme.md", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public void IsProjectPath_RecognisesOnlyManagedProjectExtensions(string path, bool expected)
        => Assert.Equal(expected, SlnInfo.IsProjectPath(path));

    [Theory]
    [InlineData("Microsoft Visual Studio Solution File, Format Version 12.00", true)]
    [InlineData("Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\")", true)]
    [InlineData("Global", true)]
    [InlineData("\tGlobalSection(SolutionConfigurationPlatforms)", false)]
    [InlineData("random text", false)]
    public void LooksLikeSolution_DetectsHeaderProjectOrGlobalBlocks(string content, bool expected)
        => Assert.Equal(expected, SlnInfo.LooksLikeSolution(content));

    [Fact]
    public void ResolveEntryPath_CombinesSolutionDirectoryAndCollapsesDotDot()
    {
        var sln = SlnInfo.TryParse("solution/Demo.sln", FullSolution)!;

        Assert.Equal(
            "solution/src/Demo.Core/Demo.Core.csproj",
            sln.ResolveEntryPath(new SlnProjectEntry("Demo.Core", "src/Demo.Core/Demo.Core.csproj", "{a}", "{b}")));

        // A solution in a subdirectory referencing a sibling project must land back at the repository root.
        Assert.Equal(
            "Other/Other.csproj",
            sln.ResolveEntryPath(new SlnProjectEntry("Other", "../Other/Other.csproj", "{a}", "{b}")));

        // "./" is relative to the solution directory, so it stays nested under it once combined.
        Assert.Equal(
            "solution/Root.csproj",
            sln.ResolveEntryPath(new SlnProjectEntry("Root", "./Root.csproj", "{a}", "{b}")));
    }

    [Fact]
    public void ResolveEntryPath_RootSolutionMatchesDiscoveredRelativePath()
    {
        // ADR-013 D3: the resolved entry path is what reconciles against DiscoveredFile.RelativePath,
        // which is forward-slashed and repository-relative.
        var sln = SlnInfo.TryParse("SampleRepo.sln", FullSolution)!;
        var resolved = sln.ResolveEntryPath(sln.Projects[0]);

        Assert.Equal("src/Demo.Core/Demo.Core.csproj", resolved);
        Assert.Equal(resolved, resolved.Replace('\\', '/'));
    }

    [Fact]
    public void TryParse_RealSampleRepoFixture_YieldsAllFourProjectsWithoutDiagnostics()
    {
        var path = Path.Combine(TestPaths.SampleRepo, "SampleRepo.sln");
        var sln = SlnInfo.TryParse("SampleRepo.sln", File.ReadAllText(path));

        Assert.NotNull(sln);
        Assert.Equal(
            ["Customer.Domain", "Customer.Services", "Customer.Api", "Customer.Services.Tests"],
            sln.Projects.Select(p => p.Name).ToArray());
        Assert.Empty(sln.Diagnostics);
        Assert.All(sln.Projects, p => Assert.True(
            File.Exists(Path.Combine(TestPaths.SampleRepo, p.RelativePath.Replace('/', Path.DirectorySeparatorChar))),
            $"solution entry {p.RelativePath} must exist in the fixture"));
    }
}
