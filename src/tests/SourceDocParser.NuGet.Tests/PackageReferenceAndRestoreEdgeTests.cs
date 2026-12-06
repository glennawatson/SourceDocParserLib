// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.Logging.Abstractions;
using NuGet.Frameworks;
using NuGet.LibraryModel;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.ProjectModel;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;
using SourceDocParser.NuGet.Infrastructure;
using SourceDocParser.NuGet.Models;
using SourceDocParser.TestHelpers;

namespace SourceDocParser.NuGet.Tests;

/// <summary>Tests edge branches across framework/platform reference packs, metadata completion, overrides, manifests, and restore sessions.</summary>
public sealed class PackageReferenceAndRestoreEdgeTests
{
    /// <summary>Modern target framework moniker.</summary>
    private const string Net10 = "net10.0";

    /// <summary>Desktop target framework moniker.</summary>
    private const string Net472 = "net472";

    /// <summary>Standard 2.0 target framework moniker.</summary>
    private const string NetStandard20 = "netstandard2.0";

    /// <summary>Standard 1.6 target framework moniker.</summary>
    private const string NetStandard16 = "netstandard1.6";

    /// <summary>Apple iOS 18 TFM.</summary>
    private const string Net10Ios18 = "net10.0-ios18.0";

    /// <summary>Apple tvOS 18 TFM.</summary>
    private const string Net10TvOs18 = "net10.0-tvos18.0";

    /// <summary>Linux x64 runtime identifier.</summary>
    private const string LinuxX64 = "linux-x64";

    /// <summary>Synthetic package version.</summary>
    private const string VersionOne = "1.0.0";

    /// <summary>Synthetic higher package version.</summary>
    private const string VersionTwo = "2.0.0";

    /// <summary>Version 10.0.0.</summary>
    private const string VersionTen = "10.0.0";

    /// <summary>Desktop reference pack version.</summary>
    private const string DesktopRefPackVersion = "1.0.3";

    /// <summary>Desktop reference pack ID.</summary>
    private const string Net472RefPack = "Microsoft.NETFramework.ReferenceAssemblies.net472";

    /// <summary>Windows Desktop reference pack ID.</summary>
    private const string WindowsDesktopRefPack = "Microsoft.WindowsDesktop.App.Ref";

    /// <summary>Windows SDK projection reference pack ID.</summary>
    private const string WindowsSdkRefPack = "Microsoft.Windows.SDK.NET.Ref";

    /// <summary>NETStandard.Library package ID.</summary>
    private const string NetStandardLibraryId = "NETStandard.Library";

    /// <summary>Prerelease fixture pack ID.</summary>
    private const string PrereleasePackId = "Prerelease.Pack";

    /// <summary>Stable fixture pack ID.</summary>
    private const string StablePackId = "Stable.Pack";

    /// <summary>Custom platform package ID.</summary>
    private const string PlatformCustomId = "Platform.Custom";

    /// <summary>Ordinary dependency package ID.</summary>
    private const string OrdinaryDepId = "Ordinary.Dep";

    /// <summary>Managed pack assembly name.</summary>
    private const string ManagedPackName = "ManagedPack";

    /// <summary>Managed pack lib relative path.</summary>
    private const string ManagedPackLibPath = "lib/net10.0/ManagedPack.dll";

    /// <summary>Windows ref relative path.</summary>
    private const string WinRefPath = "ref/net10.0/Win.dll";

    /// <summary>Workload manifest filename.</summary>
    private const string WorkloadManifestFile = "WorkloadManifest.json";

    /// <summary>NuGet package library kind.</summary>
    private const string PackageKind = "package";

    /// <summary>NuGet project library kind.</summary>
    private const string ProjectKind = "project";

    /// <summary>Packages subdirectory name.</summary>
    private const string PackagesDirName = "packages";

    /// <summary>Synthetic assets filename.</summary>
    private const string SyntheticAssetsFile = "a.json";

    /// <summary>Root flat DLL filename.</summary>
    private const string RootFlatDll = "RootFlat.dll";

    /// <summary>XML value attribute name.</summary>
    private const string ValueAttr = "value";

    /// <summary>XML clear element name.</summary>
    private const string ClearElem = "clear";

    /// <summary>Expected count of two items.</summary>
    private const int TwoItems = 2;

    /// <summary>Expected count of three items.</summary>
    private const int ThreeItems = 3;

    /// <summary>Major version ten.</summary>
    private const int MajorTen = 10;

    /// <summary>Size exceeding the 4096-byte comparison block in <see cref="RestoredPackageAssets"/>.</summary>
    private const int MultiBlockPayloadLength = 6000;

    /// <summary>Windows API build used for projection version screening.</summary>
    private const int WindowsBuild = 19_041;

    /// <summary>PE32 optional header offset to the CLR runtime header data directory.</summary>
    private const int Pe32CorHeaderDirectoryOffset = 208;

    /// <summary>PE32+ optional header offset to the CLR runtime header data directory.</summary>
    private const int Pe32PlusCorHeaderDirectoryOffset = 224;

    /// <summary>CLR header offset and width of the metadata directory.</summary>
    private const int MetadataDirectorySize = 8;

    /// <summary>FrameworkCompatibilityReferences.RequiresStandardFacade handles native images and non-netstandard references.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task RequiresStandardFacadeSkipsNativeImagesAndNonStandardAssemblies()
    {
        using var dir = new ScratchDirectory("compat-facade-edges");
        var nativePath = Path.Combine(dir.Path, "Native.dll");
        var nonStandardPath = Path.Combine(dir.Path, "Plain.dll");
        var nativeBytes = CreateMetadataFreePeImage();
        await File.WriteAllBytesAsync(nativePath, nativeBytes);
        await File.WriteAllBytesAsync(nonStandardPath, CompileAssembly("Plain", "public class PlainApi { }"));

        Dictionary<string, string> references = new(StringComparer.OrdinalIgnoreCase) { ["Native"] = nativePath, ["Plain"] = nonStandardPath };

        await Assert.That(FrameworkCompatibilityReferences.RequiresStandardFacade(references)).IsFalse();
        await using var nativeStream = new MemoryStream(nativeBytes);
        await Assert.That(ManagedAssemblyExtractor.IsManagedAssembly(nativeStream)).IsFalse();
    }

    /// <summary>FrameworkReferencePackages covers legacy netstandard/netcoreapp contracts, unsupported frameworks, duplicate downloads, and prerelease/missing packs.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task FrameworkReferencePackagesCoversLegacyContractsPrereleasesAndMissingPacks()
    {
        using var feed = new LocalFolderFeed();
        feed.AddEmptyPackage(Net472RefPack, DesktopRefPackVersion);
        feed.AddEmptyPackage(PrereleasePackId, "9.0.0");
        feed.AddEmptyPackage(PrereleasePackId, "10.1.0");
        feed.AddEmptyPackage(PrereleasePackId, "10.0.0-rc.2");
        feed.AddEmptyPackage(PrereleasePackId, "10.0.0-alpha.1");
        feed.AddEmptyPackage(StablePackId, "10.0.2");
        feed.AddEmptyPackage(StablePackId, "10.0.1");
        using var session = feed.CreateSession();

        var std16Deps = new List<LibraryDependency>();
        await FrameworkReferencePackages.AddDownloadsAsync(session, NuGetFramework.ParseFolder(NetStandard16), std16Deps, [], CancellationToken.None);
        await Assert.That(std16Deps[0].LibraryRange.VersionRange).IsEqualTo(VersionRange.Parse("1.6.1"));

        var std20Deps = new List<LibraryDependency>();
        await FrameworkReferencePackages.AddDownloadsAsync(session, NuGetFramework.ParseFolder(NetStandard20), std20Deps, [], CancellationToken.None);
        await FrameworkReferencePackages.AddDownloadsAsync(session, NuGetFramework.ParseFolder(NetStandard20), std20Deps, [], CancellationToken.None);
        await Assert.That(std20Deps.Count).IsEqualTo(1);

        var core21Deps = new List<LibraryDependency> { PackageGraphRestore.Dependency("Other.Pkg", VersionRange.Parse(VersionOne)) };
        await FrameworkReferencePackages.AddDownloadsAsync(session, NuGetFramework.ParseFolder("netcoreapp2.1"), core21Deps, [], CancellationToken.None);
        await Assert.That(core21Deps.Count).IsEqualTo(TwoItems);

        var unsupportedDownloads = new List<DownloadDependency>();
        await FrameworkReferencePackages.AddDownloadsAsync(session, NuGetFramework.ParseFolder("uap10.0"), [], unsupportedDownloads, CancellationToken.None);
        await Assert.That(unsupportedDownloads).IsEmpty();

        var existingDownloads = new List<DownloadDependency> { new("Unrelated.Ref", VersionRange.Parse("[1.0.0]")), new("Microsoft.NETCore.App.Ref", VersionRange.Parse("[10.0.0]")) };
        await FrameworkReferencePackages.AddDownloadsAsync(session, NuGetFramework.ParseFolder(Net10), [], existingDownloads, CancellationToken.None);
        await Assert.That(existingDownloads.Count).IsEqualTo(TwoItems);

        var net472Downloads = new List<DownloadDependency>();
        await FrameworkReferencePackages.AddDownloadsAsync(session, NuGetFramework.ParseFolder(Net472), [], net472Downloads, CancellationToken.None);
        await Assert.That(net472Downloads.Count).IsEqualTo(1);

        var prerelease = await FrameworkReferencePackages.ResolveVersionAsync(session, PrereleasePackId, new(MajorTen, 0), CancellationToken.None);
        var stable = await FrameworkReferencePackages.ResolveVersionAsync(session, StablePackId, new(MajorTen, 0), CancellationToken.None);
        await Assert.That(prerelease).IsEqualTo(NuGetVersion.Parse("10.0.0-rc.2"));
        await Assert.That(stable).IsEqualTo(NuGetVersion.Parse("10.0.2"));

        await Assert.That(() => FrameworkReferencePackages.ResolveVersionAsync(session, "Missing.Pack", new(MajorTen, 0), CancellationToken.None))
            .Throws<InvalidOperationException>();
    }

    /// <summary>PackageGraphRestore.ReadPackageGraph and CreateTarget handle null targets, incomplete libraries, and non-fallback frameworks.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task PackageGraphRestoreHandlesNullTargetIncompleteLibrariesAndDesktopTargets()
    {
        var root = new PackageIdentity("Root", NuGetVersion.Parse(VersionOne));
        var net472 = NuGetFramework.ParseFolder(Net472);
        var emptyAssets = new LockFile();
        var graphWithoutTarget = PackageGraphRestore.ReadPackageGraph(emptyAssets, root, net472, null, []);
        await Assert.That(graphWithoutTarget.Dependencies).IsEmpty();

        var missingNameAssets = new LockFile { Targets = [new() { TargetFramework = net472, Libraries = [new() { Name = null, Version = NuGetVersion.Parse(VersionOne) }] }] };
        await Assert.That(() => PackageGraphRestore.ReadPackageGraph(missingNameAssets, root, net472, null, []))
            .Throws<InvalidDataException>();

        var missingVersionAssets = new LockFile { Targets = [new() { TargetFramework = net472, Libraries = [new() { Name = "Dep", Version = null }] }] };
        await Assert.That(() => PackageGraphRestore.ReadPackageGraph(missingVersionAssets, root, net472, null, []))
            .Throws<InvalidDataException>();

        var desktopTarget = PackageGraphRestore.CreateTarget(net472, Net472, [], []);
        var std16Target = PackageGraphRestore.CreateTarget(NuGetFramework.ParseFolder(NetStandard16), NetStandard16, [], []);
        var std20Target = PackageGraphRestore.CreateTarget(NuGetFramework.ParseFolder(NetStandard20), NetStandard20, [], []);
        await Assert.That(desktopTarget.AssetTargetFallback).IsFalse();
        await Assert.That(std16Target.AssetTargetFallback).IsFalse();
        await Assert.That(std20Target.AssetTargetFallback).IsTrue();
    }

    /// <summary>PackageMetadataReferences covers GetSelectionFramework, FindPackageDirectory, AddCandidates, and ReadAssemblyName.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task PackageMetadataReferencesCoversSelectionFrameworksAndModuleCandidates()
    {
        var net10 = NuGetFramework.ParseFolder(Net10);
        var net472 = NuGetFramework.ParseFolder(Net472);
        await Assert.That(() => PackageMetadataReferences.Add(new(), "Root", net10, LinuxX64, []))
            .Throws<InvalidOperationException>();

        var emptySpecAssets = new LockFile { PackageSpec = new([]) };
        await Assert.That(PackageMetadataReferences.GetSelectionFramework(emptySpecAssets, net10)).IsEqualTo(net10);

        var directFallback = new FallbackFramework(net10, [net472]);
        var directFallbackAssets = new LockFile { PackageSpec = new([new() { FrameworkName = net472 }, new() { FrameworkName = directFallback }]) };
        await Assert.That(PackageMetadataReferences.GetSelectionFramework(directFallbackAssets, net10)).IsSameReferenceAs(directFallback);

        var noImportsAssets = new LockFile { PackageSpec = new([new() { FrameworkName = net10 }]) };
        await Assert.That(PackageMetadataReferences.GetSelectionFramework(noImportsAssets, net10)).IsEqualTo(net10);

        var assetFallbackSpec = new LockFile { PackageSpec = new([new() { FrameworkName = net10, Imports = [net472], AssetTargetFallback = true }]) };
        await Assert.That(PackageMetadataReferences.GetSelectionFramework(assetFallbackSpec, net10) is AssetTargetFallbackFramework).IsTrue();

        var plainFallbackSpec = new LockFile { PackageSpec = new([new() { FrameworkName = net10, Imports = [net472], AssetTargetFallback = false }]) };
        await Assert.That(PackageMetadataReferences.GetSelectionFramework(plainFallbackSpec, net10) is FallbackFramework).IsTrue();

        using var dir = new ScratchDirectory("pkg-meta-edges");
        var netmodulePath = Path.Combine(dir.Path, "ModuleOnly.dll");
        await File.WriteAllBytesAsync(netmodulePath, BuildNetModuleBytes("ModuleOnly.netmodule"));
        await Assert.That(PackageMetadataReferences.ReadAssemblyName(netmodulePath)).IsNull();

        var candidates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        PackageMetadataReferences.AddCandidates(dir.Path, new(net10, ["_._", "ModuleOnly.dll"]), candidates);
        await Assert.That(candidates).IsEmpty();
    }

    /// <summary>PackageMetadataReferences covers FindPackageDirectory and preselected missing reference entries.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task PackageMetadataReferencesCoversFindPackageDirectoryAndPreselectedReferences()
    {
        using var dir = new ScratchDirectory("pkg-meta-preselected");
        var net10 = NuGetFramework.ParseFolder(Net10);
        var folderAssets = new LockFile
        {
            PackageFolders = [new(Path.Combine(dir.Path, "nonexistent-folder"))],
            Libraries = [new() { Name = "Pkg", Version = NuGetVersion.Parse(VersionOne), Type = PackageKind, Path = "pkg/1.0.0" }],
        };
        await Assert.That(PackageMetadataReferences.FindPackageDirectory(folderAssets, new() { Name = "Proj", Version = NuGetVersion.Parse(VersionOne), Type = ProjectKind })).IsNull();
        await Assert.That(PackageMetadataReferences.FindPackageDirectory(folderAssets, new() { Name = "Missing", Version = NuGetVersion.Parse(VersionOne), Type = PackageKind })).IsNull();
        await Assert.That(PackageMetadataReferences.FindPackageDirectory(folderAssets, new() { Name = "Pkg", Version = NuGetVersion.Parse(VersionOne), Type = PackageKind })).IsNull();

        var neededBytes = CompileAssembly("Needed", "public class NeededType { }");
        var secondMissingBytes = CompileAssembly("SecondMissing", "public class SecondType { }");
        var rootBytes = CompileAssembly("Root", "public class RootType { public NeededType Prop => null!; public SecondType Other => null!; }", neededBytes, secondMissingBytes);
        var decoyBytes = CompileAssembly("DecoyInternalName", "public class Decoy { }");
        var rootPkgDir = Directory.CreateDirectory(Path.Combine(dir.Path, PackagesDirName, "root", VersionOne, "lib", Net10)).FullName;
        await File.WriteAllBytesAsync(Path.Combine(rootPkgDir, "Root.dll"), rootBytes);
        var nuspecPath = Path.Combine(dir.Path, PackagesDirName, "root", VersionOne, "Root.nuspec");
        await File.WriteAllTextAsync(nuspecPath, "<package><metadata><id>Root</id><version>1.0.0</version><authors>T</authors><description>D</description></metadata></package>");
        var decoyFile = Path.Combine(dir.Path, "Needed.dll");
        await File.WriteAllBytesAsync(decoyFile, decoyBytes);

        var ridAssets = new LockFile
        {
            PackageFolders = [new(Path.Combine(dir.Path, PackagesDirName))],
            Libraries = [new() { Name = "Root", Version = NuGetVersion.Parse(VersionOne), Type = PackageKind, Path = "root/1.0.0" }],
            Targets =
            [
                new()
                {
                    TargetFramework = net10,
                    RuntimeIdentifier = LinuxX64,
                    Libraries =
                    [
                        new() { Name = "Root", Version = NuGetVersion.Parse(VersionOne), Type = PackageKind, CompileTimeAssemblies = [new("lib/net10.0/Root.dll"), new("lib/net10.0/_._")] },
                        new() { Name = "SubProj", Version = NuGetVersion.Parse(VersionOne), Type = ProjectKind },
                    ],
                },
            ],
        };
        Dictionary<string, string> preselected = new(StringComparer.OrdinalIgnoreCase) { ["System.Runtime"] = typeof(object).Assembly.Location, ["AliasForNeeded"] = decoyFile };
        PackageMetadataReferences.Add(ridAssets, "Root", net10, LinuxX64, preselected);
        await Assert.That(preselected.ContainsKey("AliasForNeeded")).IsTrue();
    }

    /// <summary>PackageReferenceAssets covers declared framework packs, downloaded desktop packs, DotnetPlatform package types, and missing files.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task PackageReferenceAssetsCoversDeclaredAndDownloadedFrameworkPacks()
    {
        using var feed = new LocalFolderFeed();
        var managedBytes = CompileAssembly(ManagedPackName, "public class ManagedPackType { }");
        feed.AddCustomPackage("Microsoft.NETCore.App.Ref", VersionTen, null, ("ref/net10.0/ManagedPack.dll", managedBytes));
        feed.AddCustomPackage("Microsoft.AspNetCore.App.Ref", VersionTen, null, ("ref/net10.0/ManagedPack.dll", managedBytes), ("ref/net10.0/notes.txt", [1]));
        feed.AddCustomPackage(WindowsDesktopRefPack, VersionTen, null, (ManagedPackLibPath, managedBytes));
        feed.AddCustomPackage(PlatformCustomId, VersionOne, "DotnetPlatform", (ManagedPackLibPath, managedBytes));
        feed.AddCustomPackage(OrdinaryDepId, VersionOne, "Dependency", (ManagedPackLibPath, managedBytes));
        feed.AddCustomPackage(Net472RefPack, DesktopRefPackVersion, null, ("build/.NETFramework/v4.7.2/ManagedPack.dll", managedBytes));
        using var session = feed.CreateSession();

        var net10 = NuGetFramework.ParseFolder(Net10);
        var refConfig = new PackageConfig(
            [],
            [],
            [],
            [],
            [],
            [
                new(WindowsDesktopRefPack, VersionTen, Net10, string.Empty),
                new(PlatformCustomId, VersionOne, string.Empty, string.Empty),
                new(OrdinaryDepId, VersionOne, string.Empty, string.Empty),
            ],
            []);
        var existingDeps = new List<LibraryDependency>
        {
            PackageGraphRestore.Dependency("Root", VersionRange.Parse(VersionOne)),
            PackageGraphRestore.Dependency(WindowsDesktopRefPack, VersionRange.Parse(VersionTen)),
        };
        var downloads = await PackageReferenceAssets.AddReferencesAsync(session, refConfig, net10, existingDeps, CancellationToken.None);
        await Assert.That(downloads.Count).IsEqualTo(1);

        using var libFallbackDownload = await session.DownloadAsync(WindowsDesktopRefPack, VersionTen, CancellationToken.None);
        var libRefs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        PackageReferenceAssets.AddCompatiblePackReferences(session.PackagesPath, libFallbackDownload.PackageReader!, net10, libRefs);
        await Assert.That(libRefs.ContainsKey(ManagedPackName)).IsTrue();
        await Assert.That(() => PackageReferenceAssets.AddPackageFiles(session.PackagesPath, libFallbackDownload.PackageReader!, ["missing.dll"], libRefs))
            .Throws<FileNotFoundException>();

        var net10Assets = BuildNet10FrameworkPackAssets(net10);
        var resolvedRefs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await PackageReferenceAssets.AddFrameworkAssetsAsync(session, refConfig, net10, "Root", resolvedRefs, net10Assets, CancellationToken.None);
        await Assert.That(resolvedRefs.ContainsKey(ManagedPackName)).IsTrue();
    }

    /// <summary>PackageReferenceAssets covers implicit netstandard2.0 and net472 framework assets and missing target cases.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task PackageReferenceAssetsCoversImplicitNetStandardAndDesktopAssets()
    {
        using var feed = new LocalFolderFeed();
        var managedBytes = CompileAssembly(ManagedPackName, "public class ManagedPackType { }");
        feed.AddCustomPackage(NetStandardLibraryId, "2.0.3", null, ("build/netstandard2.0/ref/ManagedPack.dll", managedBytes));
        feed.AddCustomPackage(Net472RefPack, DesktopRefPackVersion, null, ("build/.NETFramework/v4.7.2/ManagedPack.dll", managedBytes));
        using var session = feed.CreateSession();
        var emptyConfig = new PackageConfig([], [], [], [], [], [], []);

        var noTargetAssets = new LockFile { PackageSpec = new([]) };
        await PackageReferenceAssets.AddFrameworkAssetsAsync(session, emptyConfig, NuGetFramework.ParseFolder(Net472), "Root", [], noTargetAssets, CancellationToken.None);
        var unpinnedNet472Assets = new LockFile
        {
            PackageSpec = new([]),
            Targets = [new() { TargetFramework = NuGetFramework.ParseFolder(Net472), Libraries = [new() { Name = "Other", Version = NuGetVersion.Parse(VersionOne) }] }],
        };
        await PackageReferenceAssets.AddFrameworkAssetsAsync(session, emptyConfig, NuGetFramework.ParseFolder(Net472), "Root", [], unpinnedNet472Assets, CancellationToken.None);
        await Assert.That(() => PackageReferenceAssets.AddFrameworkAssetsAsync(
                session,
                emptyConfig,
                NuGetFramework.ParseFolder(NetStandard20),
                "Root",
                [],
                noTargetAssets,
                CancellationToken.None))
            .Throws<InvalidOperationException>();

        var std20Assets = new LockFile
        {
            PackageSpec = new([]),
            Targets =
            [
                new()
                {
                    TargetFramework = NuGetFramework.ParseFolder(NetStandard20),
                    Libraries =
                    [
                        new() { Name = "Other", Version = NuGetVersion.Parse(VersionOne) },
                        new() { Name = NetStandardLibraryId, Version = null },
                        new() { Name = NetStandardLibraryId, Version = NuGetVersion.Parse("2.0.3") },
                    ],
                },
            ],
        };
        var std20Refs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await PackageReferenceAssets.AddFrameworkAssetsAsync(session, emptyConfig, NuGetFramework.ParseFolder(NetStandard20), "Root", std20Refs, std20Assets, CancellationToken.None);
        await Assert.That(std20Refs.ContainsKey(ManagedPackName)).IsTrue();

        var net472Assets = new LockFile
        {
            PackageSpec = new([]),
            Targets = [new() { TargetFramework = NuGetFramework.ParseFolder(Net472), Libraries = [new() { Name = Net472RefPack, Version = NuGetVersion.Parse(DesktopRefPackVersion) }] }],
        };
        var net472Refs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await PackageReferenceAssets.AddFrameworkAssetsAsync(session, emptyConfig, NuGetFramework.ParseFolder(Net472), "Root", net472Refs, net472Assets, CancellationToken.None);
        await Assert.That(net472Refs.ContainsKey(ManagedPackName)).IsTrue();
    }

    /// <summary>PackageRestoreSession covers missing downloads, HTTP archive installs, missing autocomplete/registration resources, partial local cache entries, and unmatched ranges.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task PackageRestoreSessionCoversHttpDownloadsMissingResourcesAndUnmatchedRanges()
    {
        await using var httpFeed = new LoopbackV3Feed();
        using var session = new PackageRestoreSession(httpFeed.Directory, NullLogger.Instance);

        await Assert.That(() => session.DownloadAsync(httpFeed.MissingArchiveId, VersionOne, CancellationToken.None))
            .Throws<InvalidOperationException>();

        using (var downloaded = await session.DownloadAsync(httpFeed.ValidPackageId, VersionOne, CancellationToken.None))
        {
            await Assert.That(downloaded.PackageReader).IsNotNull();
        }

        using var streamless = new DownloadResourceResult(DownloadResourceResultStatus.NotFound);
        var context = new PackageDownloadContext(session.Cache);
        await Assert.That(() => session.InstallAsync(streamless, new("NoStream", NuGetVersion.Parse(VersionOne)), "src", context, CancellationToken.None))
            .Throws<InvalidOperationException>();

        await Assert.That(await session.GetDependencyGroupsAsync("MissingMetaPkg", NuGetVersion.Parse(VersionOne), CancellationToken.None)).IsEmpty();

        var evictedVersions = new HashSet<NuGetVersion>();
        PackageRestoreSession.CollectCachedVersions(
            session.PackagesPath,
            httpFeed.ValidPackageId,
            session.Logger,
            evictedVersions,
            static (_, _) => null,
            CancellationToken.None);
        await Assert.That(evictedVersions).IsEmpty();
        await Assert.That(() => session.DownloadAsync(httpFeed.ValidPackageId, "[9.0.0,10.0.0)", CancellationToken.None))
            .Throws<InvalidOperationException>();

        const string anyPackage = "AnyPkg";
        var emptySource = new global::NuGet.Configuration.PackageSource("https://empty.example.test/v3/index.json", "empty");
        INuGetResourceProvider[] noProviders = [];
        var emptyRepo = new SourceRepository(emptySource, noProviders);
        using var providerlessSession = new PackageRestoreSession(httpFeed.Directory, [emptyRepo], NullLogger.Instance);
        await Assert.That(await providerlessSession.FindPackageIdsAsync("AnyPrefix", CancellationToken.None)).IsEmpty();
        await Assert.That(await providerlessSession.GetDependencyGroupsAsync(anyPackage, NuGetVersion.Parse(VersionOne), CancellationToken.None)).IsEmpty();
        await Assert.That(await providerlessSession.GetVersionsAsync(anyPackage, CancellationToken.None)).IsEmpty();
        await Assert.That(() => providerlessSession.DownloadAsync(anyPackage, VersionOne, CancellationToken.None))
            .Throws<InvalidOperationException>();
        await Assert.That(() => providerlessSession.DownloadAsync(anyPackage, "[1.0.0,2.0.0)", CancellationToken.None))
            .Throws<InvalidOperationException>();

        using var mappedFeed = new LocalFolderFeed(configureSourceMapping: true, mappedPattern: "Allowed.*");
        mappedFeed.AddEmptyPackage("Allowed.One", VersionOne);
        mappedFeed.AddEmptyPackage("Blocked.Two", VersionOne);
        using var mappedSession = mappedFeed.CreateSession();
        var ids = await mappedSession.FindPackageIdsAsync(string.Empty, CancellationToken.None);
        await Assert.That(ids).Contains("Allowed.One");
        await Assert.That(ids.Contains("Blocked.Two")).IsFalse();
    }

    /// <summary>PlatformReferencePackages covers MacCatalyst/tvOS/Windows7/unknown platforms, Android minor versions, manifest family sorting, root manifests, and invalid packs.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task PlatformReferencePackagesCoversAdditionalPlatformsManifestFamiliesAndWindowsErrors()
    {
        using var feed = new LocalFolderFeed();
        SeedPlatformManifestFixtures(feed);
        using var session = feed.CreateSession();

        var downloads = new List<DownloadDependency>();
        await PlatformReferencePackages.AddDownloadsAsync(session, NuGetFramework.ParseFolder(Net472), downloads, CancellationToken.None);
        await PlatformReferencePackages.AddDownloadsAsync(session, NuGetFramework.ParseFolder("net10.0-windows7.0"), downloads, CancellationToken.None);
        await PlatformReferencePackages.AddDownloadsAsync(session, NuGetFramework.ParseFolder("net10.0-tizen8.0"), downloads, CancellationToken.None);
        await Assert.That(downloads).IsEmpty();

        var explicitDownloads = new List<DownloadDependency> { new("Unrelated.Pack", VersionRange.Parse("[1.0.0]")), new("Microsoft.iOS.Ref.net10.0_18.0", VersionRange.Parse("[18.0.0]")) };
        await PlatformReferencePackages.AddDownloadsAsync(session, NuGetFramework.ParseFolder(Net10Ios18), explicitDownloads, CancellationToken.None);
        await Assert.That(explicitDownloads.Count).IsEqualTo(TwoItems);

        await PlatformReferencePackages.AddDownloadsAsync(session, NuGetFramework.ParseFolder("net10.0-maccatalyst18.0"), downloads, CancellationToken.None);
        await PlatformReferencePackages.AddDownloadsAsync(session, NuGetFramework.ParseFolder("net10.0-android36.1"), downloads, CancellationToken.None);
        await PlatformReferencePackages.AddDownloadsAsync(session, NuGetFramework.ParseFolder("net10.0-windows10.0.19041.0"), downloads, CancellationToken.None);
        await Assert.That(downloads.Count).IsEqualTo(ThreeItems);

        await Assert.That(() => PlatformReferencePackages.AddDownloadsAsync(session, NuGetFramework.ParseFolder(Net10TvOs18), [], CancellationToken.None))
            .Throws<InvalidOperationException>().WithMessageContaining("no compile assemblies");
        await Assert.That(() => PlatformReferencePackages.AddDownloadsAsync(
                session,
                NuGetFramework.ParseFolder("net10.0-windows10.0.22621.0"),
                [],
                CancellationToken.None))
            .Throws<InvalidOperationException>().WithMessageContaining(WindowsSdkRefPack);
    }

    /// <summary>ReferencePackageOverrides, RestoredAssemblyManifest, and RestoredPackageAssets cover malformed entries, modules, native/corrupt images, and multi-block comparisons.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task OverridesManifestAndRestoredAssetsCoverEdgeBranches()
    {
        using var dir = new ScratchDirectory("overrides-and-assets-edges");
        var packDir = Directory.CreateDirectory(Path.Combine(dir.Path, "pack")).FullName;
        _ = Directory.CreateDirectory(Path.Combine(packDir, "data"));
        await File.WriteAllTextAsync(
            Path.Combine(packDir, "pack.nuspec"),
            "<package><metadata><id>Pack</id><version>1.0.0</version><authors>T</authors><description>D</description></metadata></package>");
        await File.WriteAllTextAsync(Path.Combine(packDir, "data", "Other.txt"), "ignored");
        await File.WriteAllTextAsync(Path.Combine(packDir, "data", "PackageOverrides.txt"), "no-separator\n|1.0.0\nBadVer|not-a-ver\nDep|2.0.0\nDep|1.0.0\n");
        using (var folderReader = new PackageFolderReader(packDir))
        {
            var overrides = new Dictionary<string, NuGetVersion>(StringComparer.OrdinalIgnoreCase);
            ReferencePackageOverrides.Read(folderReader, overrides);
            await Assert.That(overrides["Dep"]).IsEqualTo(NuGetVersion.Parse(VersionTwo));
        }

        var nativeBytes = CreateMetadataFreePeImage();
        byte[] corruptBytes = [0x01, 0x02, 0x03];
        var moduleBytes = BuildNetModuleBytes("Mod.netmodule");
        var validBytes = CompileAssembly("Valid", "public class ValidApi { }");

        var nativePath = Path.Combine(dir.Path, "Native.dll");
        var corruptPath = Path.Combine(dir.Path, "Corrupt.dll");
        var modulePath = Path.Combine(dir.Path, "Mod.dll");
        var validPath = Path.Combine(dir.Path, "Valid.dll");
        await File.WriteAllBytesAsync(nativePath, nativeBytes);
        await File.WriteAllBytesAsync(corruptPath, corruptBytes);
        await File.WriteAllBytesAsync(modulePath, moduleBytes);
        await File.WriteAllBytesAsync(validPath, validBytes);

        CheckOverridesEdgeCases(nativePath, corruptPath, modulePath, validPath);
        await CheckManifestEdgeCasesAsync(dir.Path, validPath);
        await CheckRestoredAssetsEdgeCasesAsync(dir.Path, validPath, nativeBytes, corruptBytes, moduleBytes, validBytes);
    }

    /// <summary>Builds the LockFile used by <see cref="PackageReferenceAssetsCoversDeclaredAndDownloadedFrameworkPacks"/>.</summary>
    /// <param name="net10">Target framework.</param>
    /// <returns>Configured lock file.</returns>
    private static LockFile BuildNet10FrameworkPackAssets(NuGetFramework net10) => new()
    {
        PackageSpec = new(
        [
            new() { FrameworkName = NuGetFramework.ParseFolder(Net472) },
            new() { FrameworkName = net10, DownloadDependencies = [new(Net472RefPack, VersionRange.Parse("[1.0.3]"))] },
        ]),
        Libraries =
        [
            new() { Name = PlatformCustomId, Version = NuGetVersion.Parse(VersionOne), Type = PackageKind, Path = "platform.custom/1.0.0" },
            new() { Name = OrdinaryDepId, Version = NuGetVersion.Parse(VersionOne), Type = PackageKind, Path = "ordinary.dep/1.0.0" },
        ],
        Targets =
        [
            new()
            {
                TargetFramework = net10,
                Libraries =
                [
                    new()
                    {
                        Name = "Consumer",
                        Version = NuGetVersion.Parse(VersionOne),
                        FrameworkReferences = ["Microsoft.NETCore.App", "Microsoft.WindowsDesktop.App.WPF", "Microsoft.AspNetCore.App"],
                    },
                ],
            },
        ],
    };

    /// <summary>Seeds workload manifest and platform reference pack fixtures.</summary>
    /// <param name="feed">Local folder feed.</param>
    private static void SeedPlatformManifestFixtures(LocalFolderFeed feed)
    {
        feed.AddEmptyPackage("Microsoft.NET.Sdk.MacCatalyst.Manifest-10.0.100", VersionOne, (WorkloadManifestFile, "{}"));
        feed.AddEmptyPackage("Microsoft.NET.Sdk.MacCatalyst.Manifest-10.0.200.Msi.x64", VersionOne);
        feed.AddEmptyPackage("Microsoft.NET.Sdk.MacCatalyst.Manifest-10.0.notaband", VersionOne);
        feed.AddEmptyPackage("Microsoft.NET.Sdk.MacCatalyst.Manifest-10.0.200", VersionOne, (WorkloadManifestFile, """{"packs":{}}"""));
        feed.AddEmptyPackage(
            "Microsoft.NET.Sdk.MacCatalyst.Manifest-10.0.300",
            VersionOne,
            (WorkloadManifestFile, """{"packs":{"Microsoft.MacCatalyst.Ref.net10.0_18.0":{"kind":"framework","version":"18.0.1"}}}"""));
        var dll = CompileAssembly("MacCat", "public class MacCatApi { }");
        feed.AddCustomPackage(
            "Microsoft.MacCatalyst.Ref.net10.0_18.0",
            "18.0.1",
            null,
            ("ref/net9.0/Other.txt", [1]),
            ("ref/net10.0/MacCat.dll", dll));

        feed.AddEmptyPackage(
            "Microsoft.NET.Sdk.tvOS.Manifest-10.0.100",
            VersionOne,
            ("data/WorkloadManifest.json", """{"packs":{"Microsoft.tvOS.Ref.net10.0_18.0":{"kind":"framework","version":"18.0.1"}}}"""));
        feed.AddCustomPackage("Microsoft.tvOS.Ref.net10.0_18.0", "18.0.1", null, ("ref/net10.0/notes.txt", [1]));

        feed.AddEmptyPackage(
            "Microsoft.NET.Sdk.Android.Manifest-10.0.100",
            VersionOne,
            ("data/WorkloadManifest.json", """{"packs":{"Microsoft.Android.Ref.36.1":{"kind":"framework","version":"36.1.1"}}}"""));
        feed.AddCustomPackage("Microsoft.Android.Ref.36.1", "36.1.1", null, ("lib/net10.0/Mono.Android.dll", dll));

        feed.AddCustomPackage(WindowsSdkRefPack, $"9.0.{WindowsBuild}.1", null, (WinRefPath, dll));
        feed.AddCustomPackage(WindowsSdkRefPack, $"10.1.{WindowsBuild}.1", null, (WinRefPath, dll));
        feed.AddCustomPackage(WindowsSdkRefPack, "10.0.18362.1", null, (WinRefPath, dll));
        feed.AddCustomPackage(WindowsSdkRefPack, $"10.0.{WindowsBuild}.1-preview.1", null, (WinRefPath, dll));
    }

    /// <summary>Exercises ReferencePackageOverrides.Apply against null identities, same paths, native/corrupt/module files, and missing package entries.</summary>
    /// <param name="nativePath">PE image without metadata.</param>
    /// <param name="corruptPath">Corrupt non-PE file.</param>
    /// <param name="modulePath">Managed module without assembly table.</param>
    /// <param name="validPath">Valid managed assembly.</param>
    private static void CheckOverridesEdgeCases(string nativePath, string corruptPath, string modulePath, string validPath)
    {
        var target = new LockFileTarget
        {
            Libraries =
            [
                new() { Name = null, Version = NuGetVersion.Parse(VersionOne) },
                new() { Name = "Dep", Version = null },
                new()
                {
                    Name = "Dep",
                    Version = NuGetVersion.Parse(VersionOne),
                    CompileTimeAssemblies =
                    [
                        new("lib/net10.0/Unselected.dll"),
                        new("lib/net10.0/Same.dll"),
                        new("lib/net10.0/NatA.dll"),
                        new("lib/net10.0/NatB.dll"),
                        new("lib/net10.0/Cor.dll"),
                        new("lib/net10.0/ModA.dll"),
                        new("lib/net10.0/ModB.dll"),
                    ],
                },
            ],
        };
        Dictionary<string, string> frameworkReferences = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Unselected"] = validPath,
            ["Same"] = validPath,
            ["NatA"] = nativePath,
            ["NatB"] = validPath,
            ["Cor"] = corruptPath,
            ["ModA"] = modulePath,
            ["ModB"] = validPath,
        };
        Dictionary<string, string> selectedRefs = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Same"] = validPath,
            ["NatA"] = validPath,
            ["NatB"] = nativePath,
            ["Cor"] = validPath,
            ["ModA"] = validPath,
            ["ModB"] = modulePath,
        };
        ReferencePackageOverrides.Apply(target, "Root", frameworkReferences, [], selectedRefs);
    }

    /// <summary>Exercises RestoredAssemblyManifest error branches.</summary>
    /// <param name="dir">Scratch directory.</param>
    /// <param name="validPath">Existing absolute assembly path.</param>
    /// <returns>A task representing the asynchronous checks.</returns>
    private static async Task CheckManifestEdgeCasesAsync(string dir, string validPath)
    {
        var badVersionPath = Path.Combine(dir, "bad-version.json");
        await File.WriteAllTextAsync(badVersionPath, """{"formatVersion":99,"groups":[]}""");
        await Assert.That(() => RestoredAssemblyManifest.ReadAsync(badVersionPath, CancellationToken.None)).Throws<JsonException>();

        var dupRefPath = Path.Combine(dir, "dup-ref.json");
        var escapedValid = validPath.Replace("\\", "\\\\", StringComparison.Ordinal);
        await File.WriteAllTextAsync(
            dupRefPath,
            $$$"""{"formatVersion":1,"groups":[{"tfm":"net10.0","assemblies":[],"broadcastTfms":[],"references":{"Shared":"{{{escapedValid}}}","shared":"{{{escapedValid}}}"}}]}""");
        await Assert.That(() => RestoredAssemblyManifest.ReadAsync(dupRefPath, CancellationToken.None)).Throws<JsonException>();

        var blankRefKeyPath = Path.Combine(dir, "blank-ref.json");
        await File.WriteAllTextAsync(
            blankRefKeyPath,
            $$$"""{"formatVersion":1,"groups":[{"tfm":"net10.0","assemblies":[],"broadcastTfms":[],"references":{"   ":"{{{escapedValid}}}"}}]}""");
        await Assert.That(() => RestoredAssemblyManifest.ReadAsync(blankRefKeyPath, CancellationToken.None)).Throws<JsonException>();

        var nullTfmPath = Path.Combine(dir, "null-tfm.json");
        await File.WriteAllTextAsync(nullTfmPath, """{"formatVersion":1,"groups":[{"tfm":null,"assemblies":[],"broadcastTfms":[],"references":{}}]}""");
        await Assert.That(() => RestoredAssemblyManifest.ReadAsync(nullTfmPath, CancellationToken.None)).Throws<JsonException>();

        var blankTfmPath = Path.Combine(dir, "blank-tfm.json");
        await File.WriteAllTextAsync(blankTfmPath, """{"formatVersion":1,"groups":[{"tfm":"   ","assemblies":[],"broadcastTfms":[],"references":{}}]}""");
        await Assert.That(() => RestoredAssemblyManifest.ReadAsync(blankTfmPath, CancellationToken.None)).Throws<JsonException>();

        var missingDllManifest = Path.Combine(dir, "missing-dll.json");
        var missingAbs = Path.Combine(dir, "does-not-exist.dll").Replace("\\", "\\\\", StringComparison.Ordinal);
        await File.WriteAllTextAsync(
            missingDllManifest,
            $$$"""{"formatVersion":1,"groups":[{"tfm":"net10.0","assemblies":["{{{missingAbs}}}"],"broadcastTfms":[],"references":{}}]}""");
        await Assert.That(() => RestoredAssemblyManifest.ReadAsync(missingDllManifest, CancellationToken.None)).Throws<FileNotFoundException>();
    }

    /// <summary>Exercises RestoredPackageAssets against missing targets/libraries/files, same-path duplicates, incompatible nearest frameworks, modules, and multi-block comparisons.</summary>
    /// <param name="dir">Scratch directory.</param>
    /// <param name="validPath">Valid managed assembly path.</param>
    /// <param name="nativeBytes">PE image bytes without metadata.</param>
    /// <param name="corruptBytes">Corrupt non-PE bytes.</param>
    /// <param name="moduleBytes">Managed module bytes without assembly table.</param>
    /// <param name="validBytes">Valid managed assembly bytes.</param>
    /// <returns>A task representing the asynchronous checks.</returns>
    private static async Task CheckRestoredAssetsEdgeCasesAsync(
        string dir,
        string validPath,
        byte[] nativeBytes,
        byte[] corruptBytes,
        byte[] moduleBytes,
        byte[] validBytes)
    {
        var net10 = NuGetFramework.ParseFolder(Net10);
        await Assert.That(() => RestoredPackageAssets.Read(new(), "Root", net10, LinuxX64, SyntheticAssetsFile))
            .Throws<InvalidOperationException>();

        var missingLibAssets = new LockFile { Targets = [new() { TargetFramework = net10, Libraries = [new() { Name = "Ghost", Version = NuGetVersion.Parse(VersionOne), Type = PackageKind }] }] };
        await Assert.That(() => RestoredPackageAssets.Read(missingLibAssets, "Root", net10, null, SyntheticAssetsFile))
            .Throws<InvalidOperationException>();

        var missingAssetLock = new LockFile
        {
            PackageFolders = [new(dir)],
            Libraries = [new() { Name = "Root", Version = NuGetVersion.Parse(VersionOne), Type = PackageKind, Path = "root" }],
            Targets =
            [
                new()
                {
                    TargetFramework = net10,
                    Libraries = [new() { Name = "Root", Version = NuGetVersion.Parse(VersionOne), Type = PackageKind, CompileTimeAssemblies = [new("lib/net10.0/Absent.dll")] }],
                },
            ],
        };
        await Assert.That(() => RestoredPackageAssets.Read(missingAssetLock, "Root", net10, null, SyntheticAssetsFile))
            .Throws<FileNotFoundException>();

        var pkgRoot = Directory.CreateDirectory(Path.Combine(dir, "assets-root")).FullName;
        await CreateRestoredAssetScenarioAsync(pkgRoot, validPath, nativeBytes, corruptBytes, moduleBytes, validBytes);
    }

    /// <summary>Runs conflict and coalescing scenarios for RestoredPackageAssets.</summary>
    /// <param name="pkgRoot">Package folder root.</param>
    /// <param name="validPath">Valid assembly file.</param>
    /// <param name="nativeBytes">Native PE bytes.</param>
    /// <param name="corruptBytes">Corrupt bytes.</param>
    /// <param name="moduleBytes">Module bytes.</param>
    /// <param name="validBytes">Valid assembly bytes.</param>
    /// <returns>A task representing the asynchronous checks.</returns>
    private static async Task CreateRestoredAssetScenarioAsync(
        string pkgRoot,
        string validPath,
        byte[] nativeBytes,
        byte[] corruptBytes,
        byte[] moduleBytes,
        byte[] validBytes)
    {
        var p1 = Directory.CreateDirectory(Path.Combine(pkgRoot, "p1")).FullName;
        var p2 = Directory.CreateDirectory(Path.Combine(pkgRoot, "p2")).FullName;
        _ = Directory.CreateDirectory(Path.Combine(p1, "custom", Net10));
        _ = Directory.CreateDirectory(Path.Combine(p1, "lib", Net10Ios18));
        _ = Directory.CreateDirectory(Path.Combine(p2, "lib", Net10TvOs18));
        _ = Directory.CreateDirectory(Path.Combine(p1, "lib"));
        _ = Directory.CreateDirectory(Path.Combine(p2, "ref", Net10));

        File.Copy(validPath, Path.Combine(p1, RootFlatDll), overwrite: true);
        File.Copy(validPath, Path.Combine(p1, "custom", Net10, "CustomFolder.dll"), overwrite: true);
        File.Copy(validPath, Path.Combine(p1, "lib", "LegacyAny.dll"), overwrite: true);
        File.Copy(validPath, Path.Combine(p2, "ref", Net10, "LegacyAny.dll"), overwrite: true);
        File.Copy(validPath, Path.Combine(p1, "lib", Net10Ios18, "Incompat.dll"), overwrite: true);
        File.Copy(validPath, Path.Combine(p2, "lib", Net10TvOs18, "Incompat.dll"), overwrite: true);

        var android34 = NuGetFramework.ParseFolder("net10.0-android34.0");
        var coalescedLock = BuildCoalescedLockFile(pkgRoot, android34);
        var group = RestoredPackageAssets.Read(coalescedLock, "P1", android34, "android-arm64", "ok.json");
        await Assert.That(group.FallbackIndex.ContainsKey("Incompat")).IsTrue();

        var largeA = new byte[MultiBlockPayloadLength];
        largeA.AsSpan().Fill(0x41);
        var largeB = new byte[MultiBlockPayloadLength];
        largeB.AsSpan().Fill(0x42);

        await AssertConflictPairAsync(pkgRoot, nativeBytes, validBytes);
        await AssertConflictPairAsync(pkgRoot, validBytes, nativeBytes);
        await AssertConflictPairAsync(pkgRoot, corruptBytes, validBytes);
        await AssertConflictPairAsync(pkgRoot, moduleBytes, validBytes);
        await AssertConflictPairAsync(pkgRoot, validBytes, moduleBytes);
        await AssertConflictPairAsync(pkgRoot, largeA, largeB);
    }

    /// <summary>Builds the coalesced lock file scenario for <see cref="CreateRestoredAssetScenarioAsync"/>.</summary>
    /// <param name="pkgRoot">Package root folder.</param>
    /// <param name="android34">Target framework.</param>
    /// <returns>Configured lock file.</returns>
    private static LockFile BuildCoalescedLockFile(string pkgRoot, NuGetFramework android34) => new()
    {
        PackageFolders = [new(pkgRoot)],
        Libraries =
        [
            new() { Name = "P1", Version = NuGetVersion.Parse(VersionOne), Type = PackageKind, Path = "p1" },
            new() { Name = "P2", Version = NuGetVersion.Parse(VersionOne), Type = PackageKind, Path = "p2" },
        ],
        Targets =
        [
            new()
            {
                TargetFramework = android34,
                RuntimeIdentifier = "android-arm64",
                Libraries =
                [
                    new() { Name = "Proj", Version = NuGetVersion.Parse(VersionOne), Type = ProjectKind },
                    new()
                    {
                        Name = "P1",
                        Version = NuGetVersion.Parse(VersionOne),
                        Type = PackageKind,
                        CompileTimeAssemblies =
                        [
                            new(RootFlatDll),
                            new("custom/net10.0/CustomFolder.dll"),
                            new("lib/LegacyAny.dll"),
                            new("lib/net10.0-ios18.0/Incompat.dll"),
                        ],
                    },
                    new() { Name = "P1", Version = NuGetVersion.Parse(VersionOne), Type = PackageKind, CompileTimeAssemblies = [new(RootFlatDll)] },
                    new()
                    {
                        Name = "P2",
                        Version = NuGetVersion.Parse(VersionOne),
                        Type = PackageKind,
                        CompileTimeAssemblies = [new("ref/net10.0/LegacyAny.dll"), new("lib/net10.0-tvos18.0/Incompat.dll")],
                    },
                ],
            },
        ],
    };

    /// <summary>Verifies that two distinct non-coalescing files with the same filename throw an ambiguity error.</summary>
    /// <param name="pkgRoot">Scratch root.</param>
    /// <param name="firstBytes">First file bytes.</param>
    /// <param name="secondBytes">Second file bytes.</param>
    /// <returns>A task representing the check.</returns>
    private static async Task AssertConflictPairAsync(string pkgRoot, byte[] firstBytes, byte[] secondBytes)
    {
        var sub = Directory.CreateDirectory(Path.Combine(pkgRoot, Guid.NewGuid().ToString("N"))).FullName;
        var firstDirectory = Directory.CreateDirectory(Path.Combine(sub, "a", "lib", Net10)).FullName;
        var secondDirectory = Directory.CreateDirectory(Path.Combine(sub, "b", "lib", "net9.0")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(firstDirectory, "Clash.dll"), firstBytes);
        await File.WriteAllBytesAsync(Path.Combine(secondDirectory, "Clash.dll"), secondBytes);
        var net10 = NuGetFramework.ParseFolder(Net10);
        var lockFile = new LockFile
        {
            PackageFolders = [new(sub)],
            Libraries =
            [
                new() { Name = "A", Version = NuGetVersion.Parse(VersionOne), Type = PackageKind, Path = "a" },
                new() { Name = "B", Version = NuGetVersion.Parse(VersionOne), Type = PackageKind, Path = "b" },
            ],
            Targets =
            [
                new()
                {
                    TargetFramework = net10,
                    Libraries =
                    [
                        new() { Name = "A", Version = NuGetVersion.Parse(VersionOne), Type = PackageKind, CompileTimeAssemblies = [new("lib/net10.0/Clash.dll")] },
                        new() { Name = "B", Version = NuGetVersion.Parse(VersionOne), Type = PackageKind, CompileTimeAssemblies = [new("lib/net9.0/Clash.dll")] },
                    ],
                },
            ],
        };
        await Assert.That(() => RestoredPackageAssets.Read(lockFile, "A", net10, null, "clash.json"))
            .Throws<InvalidOperationException>();
    }

    /// <summary>Compiles a small C# library in memory.</summary>
    /// <param name="name">Assembly name.</param>
    /// <param name="source">C# source text.</param>
    /// <param name="extraRefs">Additional PE image references.</param>
    /// <returns>Compiled PE bytes.</returns>
    /// <exception cref="InvalidOperationException">Thrown when compilation fails.</exception>
    private static byte[] CompileAssembly(string name, string source, params byte[][] extraRefs)
    {
        var refs = new List<MetadataReference>(extraRefs.Length + 1) { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) };
        for (var i = 0; i < extraRefs.Length; i++)
        {
            refs.Add(MetadataReference.CreateFromImage(extraRefs[i]));
        }

        var comp = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source)], refs, new(OutputKind.DynamicallyLinkedLibrary));
        using var ms = new MemoryStream();
        if (!comp.Emit(ms).Success)
        {
            throw new InvalidOperationException("Fixture compilation failed.");
        }

        return ms.ToArray();
    }

    /// <summary>Produces a valid PE file whose CLR runtime header data directory is zeroed out.</summary>
    /// <returns>PE bytes with <c>HasMetadata == false</c>.</returns>
    private static byte[] CreateMetadataFreePeImage()
    {
        var bytes = File.ReadAllBytes(typeof(PackageReferenceAndRestoreEdgeTests).Assembly.Location);
        using var stream = new MemoryStream(bytes);
        using var reader = new PEReader(stream);
        var dirOffset = reader.PEHeaders.PEHeader!.Magic == PEMagic.PE32Plus
            ? Pe32PlusCorHeaderDirectoryOffset
            : Pe32CorHeaderDirectoryOffset;
        bytes.AsSpan(reader.PEHeaders.PEHeaderStartOffset + dirOffset, MetadataDirectorySize).Clear();
        return bytes;
    }

    /// <summary>Builds a managed PE module without an Assembly metadata table (<c>IsAssembly == false</c>).</summary>
    /// <param name="moduleName">Module name.</param>
    /// <returns>Serialized module PE bytes.</returns>
    private static byte[] BuildNetModuleBytes(string moduleName)
    {
        var md = new MetadataBuilder();
        _ = md.AddModule(0, md.GetOrAddString(moduleName), md.GetOrAddGuid(Guid.NewGuid()), default, default);
        _ = md.AddTypeDefinition(default, default, md.GetOrAddString("<Module>"), default, MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        var pe = new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new(md), new());
        var blob = new BlobBuilder();
        _ = pe.Serialize(blob);
        return blob.ToArray();
    }

    /// <summary>Local folder NuGet feed with isolated globalPackagesFolder.</summary>
    private sealed class LocalFolderFeed : IDisposable
    {
        /// <summary>Scratch root directory.</summary>
        private readonly ScratchDirectory _dir = new("local-folder-feed");

        /// <summary>Feed directory path.</summary>
        private readonly string _feedPath;

        /// <summary>Initializes a new instance of the <see cref="LocalFolderFeed"/> class.</summary>
        /// <param name="configureSourceMapping">Whether to add packageSourceMapping.</param>
        /// <param name="mappedPattern">Optional pattern mapped to the local feed.</param>
        public LocalFolderFeed(bool configureSourceMapping = false, string? mappedPattern = null)
        {
            _feedPath = Directory.CreateDirectory(Path.Combine(_dir.Path, "feed")).FullName;
            var globalPackages = Directory.CreateDirectory(Path.Combine(_dir.Path, "global-packages")).FullName;
            var config = new XElement(
                "configuration",
                new XElement("config", new XElement("add", new XAttribute("key", "globalPackagesFolder"), new XAttribute(ValueAttr, globalPackages))),
                new XElement("packageSources", new XElement(ClearElem), new XElement("add", new XAttribute("key", "local"), new XAttribute(ValueAttr, _feedPath))));
            if (configureSourceMapping && mappedPattern is not null)
            {
                config.Add(new XElement(
                    "packageSourceMapping",
                    new XElement(ClearElem),
                    new XElement("packageSource", new XAttribute("key", "local"), new XElement(PackageKind, new XAttribute("pattern", mappedPattern)))));
            }

            new XDocument(config).Save(Path.Combine(_dir.Path, "NuGet.Config"));
        }

        /// <summary>Creates a restore session scoped to this local feed.</summary>
        /// <returns>Restore session.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public PackageRestoreSession CreateSession() => new(_dir.Path, NullLogger.Instance);

        /// <summary>Adds a minimal package archive with optional text entries.</summary>
        /// <param name="id">Package ID.</param>
        /// <param name="version">Package version.</param>
        /// <param name="textFiles">Optional relative path and UTF-8 content pairs.</param>
        public void AddEmptyPackage(string id, string version, params (string Path, string Content)[] textFiles)
        {
            var entries = new (string Path, byte[] Bytes)[textFiles.Length];
            for (var i = 0; i < textFiles.Length; i++)
            {
                entries[i] = (textFiles[i].Path, Encoding.UTF8.GetBytes(textFiles[i].Content));
            }

            AddCustomPackage(id, version, null, entries);
        }

        /// <summary>Adds a custom package archive with optional packageType and binary entries.</summary>
        /// <param name="id">Package ID.</param>
        /// <param name="version">Package version.</param>
        /// <param name="packageType">Optional nuspec packageType name.</param>
        /// <param name="files">Archive files.</param>
        public void AddCustomPackage(string id, string version, string? packageType, params (string Path, byte[] Bytes)[] files)
        {
            using var archive = ZipFile.Open(Path.Combine(_feedPath, $"{id}.{version}.nupkg"), ZipArchiveMode.Create);
            var metadata = new XElement(
                "metadata",
                new XElement(nameof(id), id),
                new XElement(nameof(version), version),
                new XElement("authors", "Test"),
                new XElement("description", "Fixture"));
            if (packageType is not null)
            {
                metadata.Add(new XElement("packageTypes", new XElement(nameof(packageType), new XAttribute("name", packageType))));
            }

            using (var nuspec = archive.CreateEntry($"{id}.nuspec").Open())
            {
                new XDocument(new XElement(PackageKind, metadata)).Save(nuspec);
            }

            for (var i = 0; i < files.Length; i++)
            {
                using var entry = archive.CreateEntry(files[i].Path).Open();
                entry.Write(files[i].Bytes);
            }
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Dispose() => _dir.Dispose();
    }

    /// <summary>Loopback HTTP NuGet V3 feed testing both 200 and 404 package archive responses.</summary>
    private sealed class LoopbackV3Feed : IAsyncDisposable
    {
        /// <summary>HTTP 200 status text.</summary>
        private const string HttpOk = "200 OK";

        /// <summary>JSON content type.</summary>
        private const string JsonContentType = "application/json";

        /// <summary>Scratch directory.</summary>
        private readonly ScratchDirectory _dir = new("loopback-v3-feed");

        /// <summary>TCP listener.</summary>
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        /// <summary>Stop signal.</summary>
        private readonly CancellationTokenSource _stop = new();

        /// <summary>Background accept loop.</summary>
        private readonly Task _serving;

        /// <summary>Base URL.</summary>
        private readonly string _baseUrl;

        /// <summary>Valid .nupkg payload.</summary>
        private readonly byte[] _nupkgBytes;

        /// <summary>Initializes a new instance of the <see cref="LoopbackV3Feed"/> class.</summary>
        public LoopbackV3Feed()
        {
            _listener.Start();
            _baseUrl = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
            _nupkgBytes = BuildNupkgBytes(ValidPackageId, VersionOne);
            var globalPackages = System.IO.Directory.CreateDirectory(Path.Combine(_dir.Path, "global-packages")).FullName;
            var config = new XElement(
                "configuration",
                new XElement("config", new XElement("add", new XAttribute("key", "globalPackagesFolder"), new XAttribute(ValueAttr, globalPackages))),
                new XElement(
                    "packageSources",
                    new XElement(ClearElem),
                    new XElement("add", new XAttribute("key", "http-v3"), new XAttribute(ValueAttr, $"{_baseUrl}/index.json"), new XAttribute("allowInsecureConnections", true))));
            new XDocument(config).Save(Path.Combine(_dir.Path, "NuGet.Config"));
            _serving = ServeAsync();
        }

        /// <summary>Gets the root directory.</summary>
        public string Directory => _dir.Path;

        /// <summary>Gets the package ID whose archive returns 404.</summary>
        public string MissingArchiveId { get; } = $"MissingArchive.{Guid.NewGuid():N}";

        /// <summary>Gets the package ID whose archive downloads cleanly over HTTP.</summary>
        public string ValidPackageId { get; } = $"HttpValid.{Guid.NewGuid():N}";

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            try
            {
                await _serving;
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
            }
            finally
            {
                _listener.Dispose();
                _stop.Dispose();
                _dir.Dispose();
            }
        }

        /// <summary>Builds a minimal valid .nupkg byte array.</summary>
        /// <param name="id">Package ID.</param>
        /// <param name="version">Package version.</param>
        /// <returns>Archive bytes.</returns>
        private static byte[] BuildNupkgBytes(string id, string version)
        {
            using var ms = new MemoryStream();
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var nuspec = new StreamWriter(archive.CreateEntry($"{id}.nuspec").Open(), Encoding.UTF8);
                nuspec.Write($"<package><metadata><id>{id}</id><version>{version}</version><authors>T</authors><description>D</description></metadata></package>");
            }

            return ms.ToArray();
        }

        /// <summary>Serves HTTP requests until canceled.</summary>
        /// <returns>Server task.</returns>
        private async Task ServeAsync()
        {
            while (true)
            {
                using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, leaveOpen: true);
                var line = await reader.ReadLineAsync(_stop.Token);
                if (line is null)
                {
                    continue;
                }

                while (await reader.ReadLineAsync(_stop.Token) is { Length: > 0 })
                {
                    _stop.Token.ThrowIfCancellationRequested();
                }

                var path = line.Split(' ')[1];
                var (status, contentType, body) = Route(path);
                var header = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(header, _stop.Token);
                await stream.WriteAsync(body, _stop.Token);
            }
        }

        /// <summary>Routes a request path to an HTTP status and payload.</summary>
        /// <param name="path">Request path.</param>
        /// <returns>Status, content type, and payload bytes.</returns>
        private (string Status, string ContentType, byte[] Body) Route(string path)
        {
            if (path == "/index.json")
            {
                var json = $$"""{"version":"3.0.0","resources":[{"@id":"{{_baseUrl}}/reg/","@type":"RegistrationsBaseUrl/3.6.0"},{"@id":"{{_baseUrl}}/flat/","@type":"PackageBaseAddress/3.0.0"}]}""";
                return (HttpOk, JsonContentType, Encoding.UTF8.GetBytes(json));
            }

            if (path.Equals($"/flat/{ValidPackageId.ToLowerInvariant()}/index.json", StringComparison.Ordinal)
                || path.Equals($"/flat/{MissingArchiveId.ToLowerInvariant()}/index.json", StringComparison.Ordinal))
            {
                return (HttpOk, JsonContentType, """{"versions":["1.0.0"]}"""u8.ToArray());
            }

            return path.Equals($"/flat/{ValidPackageId.ToLowerInvariant()}/1.0.0/{ValidPackageId.ToLowerInvariant()}.1.0.0.nupkg", StringComparison.Ordinal)
                ? (HttpOk, "application/octet-stream", _nupkgBytes)
                : ("404 Not Found", JsonContentType, []);
        }
    }
}
