// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;
using SourceDocParser.NuGet.Models;
using SourceDocParser.NuGet.Readers;

namespace SourceDocParser.NuGet.Infrastructure;

/// <summary>
/// Walks the standard NuGet configuration discovery chain from a
/// caller-supplied working folder -- same precedence order the SDK
/// uses (walk-from-cwd-up first, then user-scoped). Each helper
/// composes <see cref="NuGetGlobalCache.GetUserNuGetConfigPaths"/>
/// + <see cref="NuGetConfigReader.ReadGlobalPackagesFolderAsync(string,CancellationToken)"/>
/// so callers don't have to re-implement the path-walk shape.
/// </summary>
internal static class NuGetConfigDiscovery
{
    /// <summary>The fallback feed used when no config along the chain declares any package sources.</summary>
    public static readonly PackageSource DefaultNuGetOrgSource = new("nuget.org", "https://api.nuget.org/v3/index.json");

    /// <summary>Both filename casings NuGet honours on case-sensitive filesystems.</summary>
    private static readonly string[] _configFileNames = ["nuget.config", "NuGet.Config"];

    /// <summary>
    /// Yields every <c>nuget.config</c> path NuGet would consult,
    /// in precedence order -- caller's <paramref name="workingFolder"/>,
    /// each ancestor up to the filesystem root, then the user-scoped
    /// locations. First-existing-file wins for any given setting.
    /// Doesn't probe disk beyond <see cref="File.Exists(string)"/>;
    /// callers can fold the existence check into the read step.
    /// </summary>
    /// <param name="workingFolder">Repository / project root to start the walk from.</param>
    /// <returns>Candidate config paths in NuGet precedence order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static IEnumerable<string> EnumerateConfigPaths(string workingFolder) =>
        EnumerateConfigPaths(
            workingFolder,
            NuGetGlobalCache.GetUserNuGetConfigPaths(),
            NuGetGlobalCache.GetMachineNuGetConfigPaths());

    /// <summary>Yields every <c>nuget.config</c> path NuGet would consult using explicit user and machine candidate sets.</summary>
    /// <param name="workingFolder">Repository / project root to start the walk from.</param>
    /// <param name="userScoped">User-scoped config candidate paths.</param>
    /// <param name="machineScoped">Machine-scoped config paths.</param>
    /// <returns>Candidate config paths in NuGet precedence order.</returns>
    internal static IEnumerable<string> EnumerateConfigPaths(string workingFolder, string[] userScoped, string[] machineScoped)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workingFolder);
        ArgumentNullException.ThrowIfNull(userScoped);
        ArgumentNullException.ThrowIfNull(machineScoped);

        return Iterator();

        IEnumerable<string> Iterator()
        {
            var dir = Path.GetFullPath(workingFolder);
            while (true)
            {
                for (var i = 0; i < _configFileNames.Length; i++)
                {
                    var candidate = Path.Combine(dir, _configFileNames[i]);
                    if (!File.Exists(candidate))
                    {
                        continue;
                    }

                    yield return candidate;
                    break;
                }

                var parent = Path.GetDirectoryName(dir);
                if (parent is null || string.Equals(parent, dir, StringComparison.Ordinal))
                {
                    break;
                }

                dir = parent;
            }

            for (var i = 0; i < userScoped.Length; i++)
            {
                if (File.Exists(userScoped[i]))
                {
                    yield return userScoped[i];
                }
            }

            for (var i = 0; i < machineScoped.Length; i++)
            {
                yield return machineScoped[i];
            }
        }
    }

    /// <summary>Walks the discovery chain rooted at <paramref name="workingFolder"/> and returns the first <c>globalPackagesFolder</c> value found.</summary>
    /// <param name="workingFolder">Repository / project root to start the walk from.</param>
    /// <returns>The configured value, or <see langword="null"/> when absent.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Task<string?> ResolveGlobalPackagesFolderAsync(string workingFolder) =>
        ResolveGlobalPackagesFolderAsync(workingFolder, CancellationToken.None);

    /// <summary>
    /// Walks the discovery chain rooted at <paramref name="workingFolder"/>
    /// and returns the first <c>globalPackagesFolder</c> value found.
    /// Returns <see langword="null"/> when no config file along the
    /// chain carries that setting -- caller falls back to the
    /// platform default via
    /// <see cref="NuGetGlobalCache.ResolveGlobalPackagesFolder(string?)"/>.
    /// </summary>
    /// <param name="workingFolder">Repository / project root to start the walk from.</param>
    /// <param name="cancellationToken">Token observed across each parse.</param>
    /// <returns>The configured value, or <see langword="null"/> when absent.</returns>
    internal static async Task<string?> ResolveGlobalPackagesFolderAsync(string workingFolder, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workingFolder);

        // Walk most-specific first (working folder + ancestors, then
        // user-scoped). Matches NuGet's reverse-merge effective order:
        // - Found in a closer file -> that value wins
        // - <clear/> in a closer file -> wipe parents, fall through to
        //   the platform default (return null)
        // - NotMentioned in a closer file -> keep walking
        foreach (var configPath in EnumerateConfigPaths(workingFolder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await NuGetConfigReader.ReadGlobalPackagesFolderAsync(configPath, cancellationToken).ConfigureAwait(false);
            switch (result.State)
            {
                case SettingState.Found:
                    return result.Value;

                case SettingState.Cleared:
                    return null;

                default:
                    continue;
            }
        }

        return null;
    }

    /// <summary>Returns the fully-resolved global packages folder for <paramref name="workingFolder"/>.</summary>
    /// <param name="workingFolder">Repository / project root to start the walk from.</param>
    /// <returns>The absolute path to the global packages folder.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Task<string> ResolveAsync(string workingFolder) =>
        ResolveAsync(workingFolder, CancellationToken.None);

    /// <summary>
    /// Resolves the global packages folder path based on the specified <paramref name="workingFolder"/>
    /// and configuration settings. If no override is provided, the default global package location is used.
    /// </summary>
    /// <param name="workingFolder">The repository or project root for resolving the global packages folder.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>The resolved global packages folder path.</returns>
    internal static async Task<string> ResolveAsync(string workingFolder, CancellationToken cancellationToken)
    {
        var configValue = await ResolveGlobalPackagesFolderAsync(workingFolder, cancellationToken).ConfigureAwait(false);
        return NuGetGlobalCache.ResolveGlobalPackagesFolder(configValue);
    }

    /// <summary>Walks the discovery chain rooted at <paramref name="workingFolder"/> and returns the merged package-source list.</summary>
    /// <param name="workingFolder">Repository / project root to start the walk from.</param>
    /// <returns>Ordered, deduplicated package sources -- first entry has highest discovery precedence.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Task<PackageSource[]> ResolvePackageSourcesAsync(string workingFolder) =>
        ResolvePackageSourcesAsync(workingFolder, CancellationToken.None);

    /// <summary>
    /// Walks the discovery chain rooted at
    /// <paramref name="workingFolder"/> and returns the merged
    /// list of <c>packageSources</c> entries -- closer
    /// files' <c>clear/</c> wipes parents, closer files'
    /// <c>add</c> entries take precedence over the same
    /// key in less-specific files. When no config along the
    /// chain declares any sources, returns the well-known
    /// nuget.org default so the fetcher always has at least one
    /// place to look.
    /// </summary>
    /// <param name="workingFolder">Repository / project root to start the walk from.</param>
    /// <param name="cancellationToken">Token observed across each parse.</param>
    /// <returns>Ordered, deduplicated package sources -- first entry has highest discovery precedence.</returns>
    internal static Task<PackageSource[]> ResolvePackageSourcesAsync(string workingFolder, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workingFolder);
        return ResolvePackageSourcesAsync(EnumerateConfigPaths(workingFolder), cancellationToken);
    }

    /// <summary>Merges <c>packageSources</c> across an explicit ordered sequence of configuration files.</summary>
    /// <param name="configPaths">Ordered configuration file paths from most-specific to least-specific.</param>
    /// <param name="cancellationToken">Token observed across each parse.</param>
    /// <returns>Ordered, deduplicated package sources -- first entry has highest discovery precedence.</returns>
    internal static async Task<PackageSource[]> ResolvePackageSourcesAsync(IEnumerable<string> configPaths, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configPaths);

        // Walk most-specific first so closer files' adds upsert
        // first (their value wins via the seenKeys gate). Stop
        // walking when a closer file invoked <clear/> -- its clear
        // erases anything the less-specific configs would have
        // contributed.
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var merged = new List<PackageSource>();

        foreach (var configPath in configPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileResult = await PackageSourcesReader.ReadPackageSourcesAsync(configPath, cancellationToken).ConfigureAwait(false);

            for (var i = 0; i < fileResult.Sources.Length; i++)
            {
                var source = fileResult.Sources[i];
                if (seenKeys.Add(source.Key))
                {
                    merged.Add(source);
                }
            }

            if (fileResult.ClearedSeen)
            {
                return [.. merged];
            }
        }

        return merged.Count is 0 ? [DefaultNuGetOrgSource] : [.. merged];
    }

    /// <summary>Walks the chain rooted at <paramref name="workingFolder"/> and unions every disabled-source key.</summary>
    /// <param name="workingFolder">Repository / project root.</param>
    /// <returns>Set of disabled source keys.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Task<HashSet<string>> ResolveDisabledSourcesAsync(string workingFolder) =>
        ResolveDisabledSourcesAsync(workingFolder, CancellationToken.None);

    /// <summary>
    /// Walks the chain rooted at <paramref name="workingFolder"/>
    /// and unions every disabled-source key. There's no clear
    /// semantics for this section -- once a config disables a
    /// source, the union prevents the fetcher from ever using it.
    /// </summary>
    /// <param name="workingFolder">Repository / project root.</param>
    /// <param name="cancellationToken">Token observed across each parse.</param>
    /// <returns>Set of disabled source keys.</returns>
    internal static async Task<HashSet<string>> ResolveDisabledSourcesAsync(string workingFolder, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workingFolder);
        var disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var configPath in EnumerateConfigPaths(workingFolder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileSet = await DisabledPackageSourcesReader.ReadAsync(configPath, cancellationToken).ConfigureAwait(false);
            disabled.UnionWith(fileSet);
        }

        return disabled;
    }

    /// <summary>Walks the chain rooted at <paramref name="workingFolder"/> and merges credential blocks.</summary>
    /// <param name="workingFolder">Repository / project root.</param>
    /// <returns>Credentials by source key.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Task<Dictionary<string, PackageSourceCredential>> ResolveCredentialsAsync(string workingFolder) =>
        ResolveCredentialsAsync(workingFolder, CancellationToken.None);

    /// <summary>Walks the chain and merges credential blocks -- closer configs' values win on key collision.</summary>
    /// <param name="workingFolder">Repository / project root.</param>
    /// <param name="cancellationToken">Token observed across each parse.</param>
    /// <returns>Credentials by source key.</returns>
    internal static async Task<Dictionary<string, PackageSourceCredential>> ResolveCredentialsAsync(string workingFolder, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workingFolder);
        var merged = new Dictionary<string, PackageSourceCredential>(StringComparer.OrdinalIgnoreCase);
        foreach (var configPath in EnumerateConfigPaths(workingFolder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileEntries = await PackageSourceCredentialsReader.ReadAsync(configPath, cancellationToken).ConfigureAwait(false);
            foreach (var (key, cred) in fileEntries)
            {
                _ = merged.TryAdd(key, cred);
            }
        }

        return merged;
    }

    /// <summary>Walks the chain rooted at <paramref name="workingFolder"/> and merges fallback-folder paths.</summary>
    /// <param name="workingFolder">Repository / project root.</param>
    /// <returns>Ordered fallback folder paths (closest config first).</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Task<string[]> ResolveFallbackFoldersAsync(string workingFolder) =>
        ResolveFallbackFoldersAsync(workingFolder, CancellationToken.None);

    /// <summary>
    /// Walks the chain and merges fallback-folder paths, honouring
    /// <c>clear/</c> as the section-stop signal so a closer
    /// config can scope away parents.
    /// </summary>
    /// <param name="workingFolder">Repository / project root.</param>
    /// <param name="cancellationToken">Token observed across each parse.</param>
    /// <returns>Ordered fallback folder paths (closest config first).</returns>
    internal static async Task<string[]> ResolveFallbackFoldersAsync(string workingFolder, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workingFolder);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var merged = new List<string>();

        foreach (var configPath in EnumerateConfigPaths(workingFolder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileResult = await FallbackPackageFoldersReader.ReadAsync(configPath, cancellationToken).ConfigureAwait(false);
            for (var i = 0; i < fileResult.Folders.Length; i++)
            {
                if (seen.Add(fileResult.Folders[i]))
                {
                    merged.Add(fileResult.Folders[i]);
                }
            }

            if (fileResult.ClearedSeen)
            {
                break;
            }
        }

        return [.. merged];
    }
}
