using System.Reflection;
using System.Text.RegularExpressions;

namespace IPhoneMirror.App.Updater;

/// <summary>
/// The GitHub repository this build receives updates from. It is baked into
/// the assembly at build time (MSBuild <c>UpdateRepository</c>, which CI sets
/// to the repository that built the release), so a fork updates from its own
/// releases. The upstream project remains a trusted download origin; every
/// download is still SHA-256 verified against the release's checksum list.
/// </summary>
internal static partial class UpdateSource
{
    internal const string UpstreamRepository = "RayrenSX/iPhoneMirror";

    internal static string Repository { get; } = Resolve(
        typeof(UpdateSource).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "UpdateRepository")?.Value);

    internal static IReadOnlyList<string> TrustedRepositories { get; } =
        string.Equals(Repository, UpstreamRepository, StringComparison.OrdinalIgnoreCase)
            ? [UpstreamRepository]
            : [Repository, UpstreamRepository];

    internal static Uri ReleasesApi =>
        new($"https://api.github.com/repos/{Repository}/releases?per_page=20");

    internal static Uri ReleaseManifest =>
        new($"https://raw.githubusercontent.com/{Repository}/main/updates/releases.json");

    internal static Uri ReleasesPage => new($"https://github.com/{Repository}/releases");

    internal static Uri ReleaseTagPage(string tag) =>
        new($"https://github.com/{Repository}/releases/tag/{tag}");

    internal static string Resolve(string? configured) =>
        configured is not null && RepositoryPattern().IsMatch(configured)
            ? configured
            : UpstreamRepository;

    /// <summary>True when <paramref name="path"/> starts with
    /// <c>/{owner}/{repo}/{suffix}</c> for any trusted repository.</summary>
    internal static bool IsTrustedPath(string path, string suffix) =>
        TrustedRepositories.Any(repository => path.StartsWith(
            $"/{repository}/{suffix}", StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex("^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9._-]{1,100}$")]
    private static partial Regex RepositoryPattern();
}
