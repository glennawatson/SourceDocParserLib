// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using SourceDocParser.NuGet.Infrastructure;
using SourceDocParser.NuGet.Readers;
using SourceDocParser.TestHelpers;

namespace SourceDocParser.NuGet.Tests;

/// <summary>Tests edge branches across NuGet XML/JSON readers, config discovery, locks, streams, and path helpers.</summary>
public sealed class NuGetReadersAndCacheEdgeTests
{
    /// <summary>Byte count exceeding the 512-byte stackalloc threshold in <see cref="PackageInstallLock"/>.</summary>
    private const int LongInstallPathSegmentLength = 220;

    /// <summary>Buffer size for stream read tests.</summary>
    private const int ReadBufferSize = 4;

    /// <summary>Expected item count of two.</summary>
    private const int TwoItems = 2;

    /// <summary>Expected retry return value.</summary>
    private const int RetrySuccessResult = 42;

    /// <summary>Sample bytes for stream delegation checks.</summary>
    private static readonly byte[] SampleStreamBytes = [10, 20, 30, 40];

    /// <summary>NuGetConfigPathsResolver.GetMachineRoot handles Windows with/without ProgramData and Unix.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task GetMachineRootCoversWindowsAndUnixBranches()
    {
        var unix = NuGetConfigPathsResolver.GetMachineRoot(isWindows: false, commonAppData: "/ignored");
        var windowsPresent = NuGetConfigPathsResolver.GetMachineRoot(isWindows: true, commonAppData: "/ProgramData");
        var windowsMissing = NuGetConfigPathsResolver.GetMachineRoot(isWindows: true, commonAppData: string.Empty);

        await Assert.That(unix).IsEqualTo("/etc/opt/NuGet/Config");
        await Assert.That(windowsPresent).IsEqualTo(Path.Combine("/ProgramData", "NuGet", "Config"));
        await Assert.That(windowsMissing).IsEqualTo(string.Empty);
        await Assert.That(NuGetGlobalCache.ResolveGlobalPackagesFolder()).IsNotEmpty();
    }

    /// <summary>GlobalCacheInstaller two-argument constructor and KnownFrameworkPackageMap empty entries work cleanly.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task GlobalCacheInstallerOverloadAndKnownFrameworkMapEmptyEntriesWork()
    {
        using var dir = new ScratchDirectory("installer-overload");
        using var installer = new GlobalCacheInstaller(dir.Path, NullLogger.Instance);
        await Assert.That(() => installer.GlobalPackagesFolder).Throws<InvalidOperationException>();

        var packages = KnownFrameworkPackageMap.AdditionalNuGetPackagesFor([null!, string.Empty, "Microsoft.WinUI", "WinRT.Runtime"]);
        await Assert.That(packages.Count).IsEqualTo(1);
        await Assert.That(packages[0]).IsEqualTo("Microsoft.WindowsAppSDK");
    }

    /// <summary>NuGetConfigDiscovery covers machine config enumeration, cleared globalPackagesFolder, default source fallback, credentials merge, and convenience overloads.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task NuGetConfigDiscoveryCoversClearedDefaultFallbackCredentialsAndOverloads()
    {
        using var root = new ScratchDirectory("config-discovery-edges");
        var parentDir = Directory.CreateDirectory(Path.Combine(root.Path, "workspace")).FullName;
        var childDir = Directory.CreateDirectory(Path.Combine(parentDir, "sub")).FullName;
        var machineConfig = Path.Combine(root.Path, "machine.config");
        await File.WriteAllTextAsync(machineConfig, "<configuration />");

        var enumerated = new List<string>();
        foreach (var path in NuGetConfigDiscovery.EnumerateConfigPaths(childDir, [], [machineConfig]))
        {
            enumerated.Add(path);
        }

        await Assert.That(enumerated).Contains(machineConfig);

        var defaultSources = await NuGetConfigDiscovery.ResolvePackageSourcesAsync([machineConfig], CancellationToken.None);
        await Assert.That(defaultSources.Length).IsEqualTo(1);
        await Assert.That(defaultSources[0]).IsEqualTo(NuGetConfigDiscovery.DefaultNuGetOrgSource);

        await WriteHierarchicalConfigPairAsync(parentDir, childDir);

        var clearedGlobal = await NuGetConfigDiscovery.ResolveGlobalPackagesFolderAsync(childDir);
        var disabled = await NuGetConfigDiscovery.ResolveDisabledSourcesAsync(childDir);
        var creds = await NuGetConfigDiscovery.ResolveCredentialsAsync(childDir);
        var fallbacks = await NuGetConfigDiscovery.ResolveFallbackFoldersAsync(childDir);

        await Assert.That(clearedGlobal).IsNull();
        await Assert.That(disabled.Contains("DisabledFeed")).IsTrue();
        await Assert.That(creds["SharedFeed"].Username).IsEqualTo("child-user");
        await Assert.That(fallbacks.Length).IsEqualTo(1);
    }

    /// <summary>NuGetHttpRetry default delay, OwningStream byte-array reads, PackageInstallLock pooled buffer, and PathSeparatorHelpers no-separator path succeed.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task RetryDefaultDelayOwningStreamReadsLongLockKeyAndPlainPathWork()
    {
        var attempts = 0;
        var value = await NuGetHttpRetry.ExecuteAsync(
            _ =>
            {
                attempts++;
                return attempts == 1 ? throw new HttpRequestException("transient") : Task.FromResult(RetrySuccessResult);
            },
            CancellationToken.None);
        await Assert.That(value).IsEqualTo(RetrySuccessResult);
        await Assert.That(attempts).IsEqualTo(TwoItems);

        using var owner = new TrackingDisposable();
        await using (var stream = new OwningStream(new MemoryStream(SampleStreamBytes), owner))
        {
            var buf = new byte[ReadBufferSize];
            var syncRead = ReadSynchronousSlice(stream, buf, TwoItems);
            Func<byte[], int, int, CancellationToken, Task<int>> byteArrayReadAsync = stream.ReadAsync;
            var asyncRead = await byteArrayReadAsync(buf, TwoItems, TwoItems, CancellationToken.None);
            await Assert.That(syncRead).IsEqualTo(TwoItems);
            await Assert.That(asyncRead).IsEqualTo(TwoItems);
        }

        await Assert.That(owner.Disposed).IsTrue();

        using var lockDir = new ScratchDirectory("lock-edges");
        var longInstallPath = Path.Combine(lockDir.Path, new('p', LongInstallPathSegmentLength));
        var lockFile = PackageInstallLock.GetLockFilePath(lockDir.Path, longInstallPath);
        var token = CancellationToken.None;
        await using (var handle = await PackageInstallLock.AcquireAsync(lockFile, in token))
        {
            await Assert.That(handle.CanWrite).IsTrue();
        }

        await Assert.That(PathSeparatorHelpers.ToPlatformPath("plainsegment")).IsEqualTo("plainsegment");
        await Assert.That(PathSeparatorHelpers.EnsureTrailingForwardSlash("ref")).IsEqualTo("ref/");
    }

    /// <summary>NuGet XML readers ignore unknown elements and missing attributes.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task XmlReadersHandleUnknownElementsAndMissingAttributes()
    {
        await using var disabledStream = Utf8Stream("""
            <configuration>
              <disabledPackageSources>
                <clear />
                <add value="true" />
                <add key="k" value="false" />
              </disabledPackageSources>
            </configuration>
            """);
        await Assert.That(await DisabledPackageSourcesReader.ReadAsync(disabledStream)).IsEmpty();

        await using var fallbackStream = Utf8Stream("""
            <configuration>
              <fallbackPackageFolders>
                <other />
                <add key=" " value="/valid" />
                <add key="k" value=" " />
              </fallbackPackageFolders>
            </configuration>
            """);
        await Assert.That((await FallbackPackageFoldersReader.ReadAsync(fallbackStream)).Folders).IsEmpty();

        await using var configStream = Utf8Stream("""
            <configuration>
              <config>
                <other key="globalPackagesFolder" value="/ignored" />
              </config>
            </configuration>
            """);
        await Assert.That((await NuGetConfigReader.ReadGlobalPackagesFolderAsync(configStream)).State).IsEqualTo(Models.SettingState.NotMentioned);

        await using var sourcesStream = Utf8Stream("""
            <configuration>
              <packageSources>
                <remove key="old" />
                <add value="https://example.test/v3/index.json" />
                <add key="feed" value="   " />
              </packageSources>
            </configuration>
            """);
        await Assert.That((await PackageSourcesReader.ReadPackageSourcesAsync(sourcesStream)).Sources).IsEmpty();
    }

    /// <summary>Credentials, service index, and package config readers handle CDATA, unknown keys, malformed resources, and null items.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task CredentialsServiceIndexAndPackageConfigReadersHandleEdgeInputs()
    {
        await using var credsStream = Utf8Stream("""
            <configuration>
              <packageSourceCredentials>
                <![CDATA[ignored-text]]>
                <MyFeed>
                  <other />
                  <add value="missingKey" />
                  <add key="Username" />
                  <add key="UnknownKey" value="ignored"></add>
                  <add key="Username" value="u" />
                  <add key="ClearTextPassword" value="p" />
                </MyFeed>
              </packageSourceCredentials>
            </configuration>
            """);
        var creds = await PackageSourceCredentialsReader.ReadAsync(credsStream);
        await Assert.That(creds.ContainsKey("MyFeed")).IsTrue();

        var indexJson = """
            {"resources":[
              {"@id":"https://example.test/no-type"},
              {"@type":123,"@id":"https://example.test/bad-type"},
              {"@type":"PackageBaseAddress/3.0.0","@id":"https://example.test/flat"}
            ]}
            """u8.ToArray();
        await Assert.That(NuGetServiceIndexReader.ReadFlatContainerUrl(indexJson)).IsEqualTo("https://example.test/flat/");

        using var pkgDir = new ScratchDirectory("pkg-config-nulls");
        var pkgConfigPath = Path.Combine(pkgDir.Path, "nuget-packages.json");
        await File.WriteAllTextAsync(pkgConfigPath, """{"nugetPackageOwners":[null],"tfmOverrides":{"Pkg":null}}""");
        var pkgConfig = PackageConfigReader.Read(pkgConfigPath);
        await Assert.That(pkgConfig.NugetPackageOwners[0]).IsEqualTo(string.Empty);
        await Assert.That(pkgConfig.TfmOverrides["Pkg"]).IsEqualTo(string.Empty);
    }

    /// <summary>Invokes the synchronous byte-array Read overload on a stream.</summary>
    /// <param name="stream">Stream under test.</param>
    /// <param name="buffer">Destination buffer.</param>
    /// <param name="count">Bytes to read.</param>
    /// <returns>Bytes read.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ReadSynchronousSlice(Stream stream, byte[] buffer, int count) =>
        stream.Read(buffer, 0, count);

    /// <summary>Writes parent and child nuget.config files for discovery precedence testing.</summary>
    /// <param name="parentDir">Parent folder.</param>
    /// <param name="childDir">Child folder.</param>
    /// <returns>A task representing file creation.</returns>
    private static async Task WriteHierarchicalConfigPairAsync(string parentDir, string childDir)
    {
        await File.WriteAllTextAsync(
            Path.Combine(parentDir, "nuget.config"),
            """
            <configuration>
              <config><add key="globalPackagesFolder" value="/parent/packages" /></config>
              <packageSourceCredentials>
                <SharedFeed>
                  <add key="Username" value="parent-user" />
                  <add key="ClearTextPassword" value="parent-pass" />
                </SharedFeed>
              </packageSourceCredentials>
            </configuration>
            """);
        await File.WriteAllTextAsync(
            Path.Combine(childDir, "nuget.config"),
            """
            <configuration>
              <config><clear /></config>
              <packageSources>
                <clear />
                <add key="SharedFeed" value="https://feed.example.test/v3/index.json" />
              </packageSources>
              <disabledPackageSources><add key="DisabledFeed" value="true" /></disabledPackageSources>
              <fallbackPackageFolders><clear /><add key="fb" value="/tmp/fb" /></fallbackPackageFolders>
              <packageSourceCredentials>
                <SharedFeed>
                  <add key="Username" value="child-user" />
                  <add key="ClearTextPassword" value="child-pass" />
                </SharedFeed>
              </packageSourceCredentials>
            </configuration>
            """);
    }

    /// <summary>Encodes a string into a readable UTF-8 memory stream.</summary>
    /// <param name="content">XML or JSON text.</param>
    /// <returns>Readable stream.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static MemoryStream Utf8Stream(string content) => new(Encoding.UTF8.GetBytes(content));

    /// <summary>Tracks synchronous disposal.</summary>
    private sealed class TrackingDisposable : IDisposable
    {
        /// <summary>Gets a value indicating whether <see cref="Dispose"/> was called.</summary>
        public bool Disposed { get; private set; }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Dispose() => Disposed = true;
    }
}
