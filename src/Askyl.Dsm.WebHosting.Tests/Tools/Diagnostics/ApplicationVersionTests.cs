using System.Reflection;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Ui.Tools.Diagnostics;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Diagnostics;

public partial class ApplicationVersionTests
{
    #region Constants

    /// <summary>
    /// The assembly metadata the test project's build records the commit it found under.
    /// </summary>
    private const string SourceRevisionIdKey = "SourceRevisionId";

    #endregion

    [GeneratedRegex(@"^\d+\.\d+\.\d+\+[0-9a-f]{40}$")]
    private static partial Regex NumberPlusCommit();

    [GeneratedRegex(@"^\d+\.\d+\.\d+$")]
    private static partial Regex NumberAlone();

    /// <summary>
    /// The commit the build found, decided by the build itself: empty from a source archive, which has no .git.
    /// </summary>
    private static string BuildCommit()
        => typeof(ApplicationVersionTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == SourceRevisionIdKey).Value ?? String.Empty;

    [Fact]
    public void Current_NamesTheVersionNumberAndTheCommitTheBuildFound()
    {
        // Arrange — the number is <Version> in Directory.Build.props; the commit is what tells two builds of one number apart.
        var number = typeof(ApplicationVersion).Assembly.GetName().Version!.ToString(3);
        var commit = BuildCommit();

        // Act
        var current = ApplicationVersion.Current;

        // Assert
        Assert.Matches(commit.Length == 0 ? NumberAlone() : NumberPlusCommit(), current);
        Assert.Equal(commit.Length == 0 ? number : $"{number}+{commit}", current);
    }

    [Fact]
    public void NumberAndCommit_AreCurrentSplitAtThePlus()
    {
        var hasCommit = BuildCommit().Length > 0;

        // Assert
        Assert.Equal(hasCommit ? $"{ApplicationVersion.Number}+{ApplicationVersion.Commit}" : ApplicationVersion.Number, ApplicationVersion.Current);
        Assert.Equal(hasCommit ? 7 : 0, ApplicationVersion.ShortCommit.Length);
        Assert.StartsWith(ApplicationVersion.ShortCommit, ApplicationVersion.Commit, StringComparison.Ordinal);
    }

    [Fact]
    public void CommitUrl_PointsAtTheCommitOnGitHub()
    {
        // Assert — written out in full, so a wrong owner, repository or path segment cannot hide behind a shared constant.
        Assert.Equal($"https://github.com/brice-fromentin/ASkyl.Dsm.WebHosting/commit/{ApplicationVersion.Commit}", ApplicationVersion.CommitUrl);
    }

    [Theory]
    [InlineData("0.7.0+50e779b", "0.7.0", "50e779b")]
    [InlineData("0.7.0", "0.7.0", "")]
    public void Split_SeparatesTheNumberFromTheCommit_AndToleratesABuildWithoutOne(string informationalVersion, string number, string commit)
    {
        // Arrange — a build outside a git checkout, from a source archive for instance, carries no commit: the header
        // must lose its link, not the application its start.

        // Act
        var result = ApplicationVersion.Split(informationalVersion);

        // Assert
        Assert.Equal((number, commit), result);
    }
}
