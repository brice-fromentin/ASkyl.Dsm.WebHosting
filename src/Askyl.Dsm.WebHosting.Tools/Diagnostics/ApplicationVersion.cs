using System.Reflection;
using Askyl.Dsm.WebHosting.Constants.Application;

namespace Askyl.Dsm.WebHosting.Tools.Diagnostics;

/// <summary>
/// The version this build carries, for the UI and the logs.
/// </summary>
public static class ApplicationVersion
{
    /// <summary>
    /// Informational version, such as <c>0.7.0+85dedaa…</c>: the number names every build between two bumps, the
    /// commit the SDK appends names one.
    /// </summary>
    public static string Current { get; } = typeof(ApplicationVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? String.Empty;

    /// <summary>
    /// The version number alone, such as <c>0.7.0</c>.
    /// </summary>
    public static string Number { get; }

    /// <summary>
    /// The full hash of the commit the build came from, or empty for a build made outside a git checkout.
    /// </summary>
    public static string Commit { get; }

    /// <summary>
    /// The commit abbreviated as git abbreviates it, for display; empty when there is no commit.
    /// </summary>
    public static string ShortCommit => Commit[..Math.Min(Commit.Length, ApplicationConstants.ShortCommitLength)];

    /// <summary>
    /// The commit's page on GitHub. Meaningless when <see cref="Commit"/> is empty, and a 404 until the commit is pushed.
    /// </summary>
    public static string CommitUrl => String.Format(ApplicationConstants.RepositoryCommitUrlFormat, Commit);

    static ApplicationVersion() => (Number, Commit) = Split(Current);

    /// <summary>
    /// Splits an informational version into its number and its commit, empty when none was appended.
    /// </summary>
    public static (string Number, string Commit) Split(string informationalVersion)
    {
        var separator = informationalVersion.IndexOf(ApplicationConstants.BuildMetadataSeparator);

        return separator < 0 ? (informationalVersion, String.Empty) : (informationalVersion[..separator], informationalVersion[(separator + 1)..]);
    }
}
