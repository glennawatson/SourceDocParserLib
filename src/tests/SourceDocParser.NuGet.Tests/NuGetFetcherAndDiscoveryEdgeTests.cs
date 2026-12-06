// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NuGet.Frameworks;
using NuGet.Packaging;
using NuGet.Protocol.Core.Types;
using SourceDocParser.NuGet.Infrastructure;
using SourceDocParser.NuGet.Models;
using SourceDocParser.TestHelpers;

namespace SourceDocParser.NuGet.Tests;

/// <summary>Tests owner discovery, manifest stability, and legacy fallback paths in <see cref="NuGetFetcher"/> and <see cref="NuGetAssemblySource"/>.</summary>
public sealed class NuGetFetcherAndDiscoveryEdgeTests
{
    /// <summary>Package manifest filename.</summary>
    private const string ManifestFileName = "nuget-packages.json";

    /// <summary>Sample manifest path used for stability checks.</summary>
    private const string SampleManifestA = "/tmp/a.json";

    /// <summary>Primary fixture package name.</summary>
    private const string AlphaName = "Alpha";

    /// <summary>Default fixture version.</summary>
    private const string VersionOne = "1.0.0";

    /// <summary>Search endpoint URL used in fake service index payloads.</summary>
    private const string SearchEndpointUrl = "https://search.example.test/query";

    /// <summary>Target framework moniker used in fixtures.</summary>
    private const string Net10 = "net10.0";

    /// <summary>Expected item count when two items are returned.</summary>
    private const int TwoItems = 2;

    /// <summary>Expected item count when three items are returned.</summary>
    private const int ThreeItems = 3;

    /// <summary>Total hits across two search pages.</summary>
    private const int MultiPageTotalHits = 150;

    /// <summary>EnsureStableManifestPath succeeds when paths match and throws when modified.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task EnsureStableManifestPathValidatesEquality()
    {
        NuGetFetcher.EnsureStableManifestPath(SampleManifestA, SampleManifestA);

        await Assert.That(static () => NuGetFetcher.EnsureStableManifestPath(SampleManifestA, "/tmp/b.json"))
            .Throws<InvalidOperationException>();
        await Assert.That(static () => NuGetFetcher.EnsureStableManifestPath(SampleManifestA, null))
            .Throws<InvalidOperationException>();
    }

    /// <summary>FetchPackagesAsync convenience overloads forward to the main implementation.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task FetchPackagesAsyncConvenienceOverloadsWriteEmptyManifest()
    {
        using var root = new ScratchDirectory("fetcher-overloads-root");
        using var api = new ScratchDirectory("fetcher-overloads-api");
        await File.WriteAllTextAsync(Path.Combine(root.Path, ManifestFileName), "{}");

        using var fetcher = new NuGetFetcher();
        await fetcher.FetchPackagesAsync(root.Path, api.Path);
        await fetcher.FetchPackagesAsync(root.Path, api.Path, new EnabledRecordingLogger());

        var manifestPath = await RestoredAssemblyManifest.GetPathAsync(root.Path, api.Path, CancellationToken.None);
        var restored = await RestoredAssemblyManifest.ReadAsync(manifestPath, CancellationToken.None);
        await Assert.That(restored).IsNotNull();
        await Assert.That(restored!).IsEmpty();
    }

    /// <summary>Owner search JSON helpers handle null IDs and non-array vulnerability properties.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task OwnerSearchJsonHelpersHandleNullIdAndNonArrayVulnerabilities()
    {
        using var doc = JsonDocument.Parse("""
            {
              "data": [
                { "id": null },
                { "id": "Valid.Pkg", "vulnerabilities": null }
              ]
            }
            """);
        var ids = new List<string>();

        NuGetFetcher.AddEligibleOwnerPackageIds(doc.RootElement, ids);

        await Assert.That(ids.Count).IsEqualTo(1);
        await Assert.That(ids[0]).IsEqualTo("Valid.Pkg");
    }

    /// <summary>ResolveSearchEndpointAsync handles missing resources, missing @id, null @id, and valid endpoints.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task ResolveSearchEndpointAsyncCoversAllResourceShapes()
    {
        using var emptyClient = TestHttpClientFactory.Create(new CannedJsonHandler(static _ => """{"resources":[]}"""));
        await Assert.That(() => NuGetFetcher.ResolveSearchEndpointAsync(emptyClient, CancellationToken.None))
            .Throws<InvalidOperationException>();

        using var missingIdClient = TestHttpClientFactory.Create(new CannedJsonHandler(static _ => """
            {"resources":[
              {"@type":"OtherService/1.0.0","@id":"https://example.test/other"},
              {"@type":"SearchQueryService/3.5.0"}
            ]}
            """));
        await Assert.That(() => NuGetFetcher.ResolveSearchEndpointAsync(missingIdClient, CancellationToken.None))
            .Throws<InvalidOperationException>();

        using var nullIdClient = TestHttpClientFactory.Create(new CannedJsonHandler(static _ => """
            {"resources":[{"@type":"SearchQueryService/3.5.0","@id":null}]}
            """));
        await Assert.That(() => NuGetFetcher.ResolveSearchEndpointAsync(nullIdClient, CancellationToken.None))
            .Throws<InvalidOperationException>();

        using var validClient = TestHttpClientFactory.Create(new CannedJsonHandler(static _ => $$"""
            {"resources":[{"@type":"SearchQueryService/3.5.0","@id":"{{SearchEndpointUrl}}"}]}
            """));
        var resolved = await NuGetFetcher.ResolveSearchEndpointAsync(validClient, CancellationToken.None);
        await Assert.That(resolved).IsEqualTo(new(SearchEndpointUrl));
    }

    /// <summary>DiscoverAllPackagesAsync paginates owner results, logs counts, and deduplicates across owners.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task DiscoverAllPackagesAsyncPaginatesAndDeduplicatesAcrossOwners()
    {
        var emptyConfig = new PackageConfig([], [], [], [], [], [], []);
        using var unusedClient = TestHttpClientFactory.Create(new CannedJsonHandler(static _ => "{}"));
        var emptyResult = await NuGetFetcher.DiscoverAllPackagesAsync(unusedClient, emptyConfig, NullLogger.Instance, CancellationToken.None);
        await Assert.That(emptyResult).IsEmpty();

        using var pagingClient = TestHttpClientFactory.Create(new CannedJsonHandler(static uri =>
        {
            if (uri.AbsolutePath.EndsWith("/index.json", StringComparison.Ordinal))
            {
                return $$"""{"resources":[{"@type":"SearchQueryService/3.5.0","@id":"{{SearchEndpointUrl}}"}]}""";
            }

            if (uri.Query.Contains("owner:alpha", StringComparison.Ordinal) && uri.Query.Contains("skip=0", StringComparison.Ordinal))
            {
                return $$"""{"totalHits":{{MultiPageTotalHits}},"data":[{"id":"Pkg.One"},{"id":"Pkg.Shared"}]}""";
            }

            return uri.Query.Contains("owner:alpha", StringComparison.Ordinal)
                ? $$"""{"totalHits":{{MultiPageTotalHits}},"data":[{"id":"Pkg.Two"}]}"""
                : """{"totalHits":1,"data":[{"id":"Pkg.Shared"}]}""";
        }));

        var config = new PackageConfig(["alpha", "beta"], [], [], [], [], [], []);
        var logger = new EnabledRecordingLogger();
        var discovered = await NuGetFetcher.DiscoverAllPackagesAsync(pagingClient, config, logger, CancellationToken.None);

        await Assert.That(discovered.Count).IsEqualTo(ThreeItems);
        await Assert.That(logger.Messages.Count).IsGreaterThanOrEqualTo(ThreeItems);
    }

    /// <summary>RequirePackageReader, MergeExplicitRoots, and GetDocumentationFrameworks cover edge branches.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task RestoreHelpersHandleMissingReaderExplicitMergesAndSpecialFrameworks()
    {
        using var notFound = new DownloadResourceResult(DownloadResourceResultStatus.NotFound);
        await Assert.That(() => NuGetFetcher.RequirePackageReader(notFound, "Missing.Pkg"))
            .Throws<InvalidOperationException>();

        List<(string Id, string? Version)> roots = [(AlphaName, null), ("Beta", VersionOne)];
        var config = new PackageConfig(
            [],
            [],
            [new("alpha", "2.0.0"), new("BETA", null), new("Gamma", "3.0.0")],
            [],
            [],
            [],
            []);
        NuGetFetcher.MergeExplicitRoots(roots, config);

        await Assert.That(roots.Count).IsEqualTo(ThreeItems);
        await Assert.That(roots[0].Version).IsEqualTo("2.0.0");
        await Assert.That(roots[1].Version).IsEqualTo(VersionOne);
        await Assert.That(roots[2].Id).IsEqualTo("Gamma");

        await using var archiveStream = BuildMultiFrameworkPackageArchive();
        using var reader = new PackageArchiveReader(archiveStream);
        var frameworks = NuGetFetcher.GetDocumentationFrameworks(reader);

        await Assert.That(frameworks.Count).IsEqualTo(TwoItems);
        await Assert.That(frameworks[0]).IsEqualTo(Net10);
        await Assert.That(frameworks[1]).IsEqualTo("netstandard2.0");

        var unsupported = NuGetFetcher.GetDocumentationFrameworks(
        [
            new(NuGetFramework.UnsupportedFramework, ["a.dll"]),
            new(NuGetFramework.AnyFramework, ["b.dll"]),
        ]);
        await Assert.That(unsupported).IsEmpty();
    }

    /// <summary>RestoreGroupsAsync omits groups whose compile group contains only placeholder markers.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task RestoreGroupsAsyncSkipsEmptyAssemblyGroups()
    {
        using var dir = new ScratchDirectory("restore-empty-group");
        var feed = Directory.CreateDirectory(Path.Combine(dir.Path, "feed")).FullName;
        var api = Directory.CreateDirectory(Path.Combine(dir.Path, "api")).FullName;
        var pkgId = $"EmptyCompile.{Guid.NewGuid():N}";
        CreatePlaceholderNupkg(Path.Combine(feed, $"{pkgId}.{VersionOne}.nupkg"), pkgId, VersionOne);
        CreatePlaceholderNupkg(Path.Combine(feed, "Microsoft.NETCore.App.Ref.10.0.0.nupkg"), "Microsoft.NETCore.App.Ref", "10.0.0");
        new XDocument(
            new XElement(
                "configuration",
                new XElement("packageSources", new XElement("clear"), new XElement("add", new XAttribute("key", "local"), new XAttribute("value", feed)))))
            .Save(Path.Combine(dir.Path, "NuGet.Config"));
        await File.WriteAllTextAsync(
            Path.Combine(dir.Path, ManifestFileName),
            $$"""{"additionalPackages":[{"id":"{{pkgId}}","version":"{{VersionOne}}"}],"tfmPreference":["net10.0"]}""");

        using var fetcher = new NuGetFetcher();
        var groups = await fetcher.RestoreGroupsAsync(dir.Path, api, NullLogger.Instance, CancellationToken.None);

        await Assert.That(groups).IsEmpty();
    }

    /// <summary>NuGetAssemblySource covers owned disposal and manifest mutation detection.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task NuGetAssemblySourceCoversDisposalAndManifestMutation()
    {
        using var root = new ScratchDirectory("source-edge-root");
        using var api = new ScratchDirectory("source-edge-api");

        using (var defaultOwned = new NuGetAssemblySource(root.Path, api.Path))
        using (var loggerOwned = new NuGetAssemblySource(root.Path, api.Path, NullLogger.Instance))
        {
            await Assert.That(defaultOwned).IsNotNull();
            await Assert.That(loggerOwned).IsNotNull();
        }

        await File.WriteAllTextAsync(Path.Combine(root.Path, ManifestFileName), "{}");
        using var mutatingSource = new NuGetAssemblySource(
            root.Path,
            api.Path,
            NullLogger.Instance,
            new CallbackFetcher(async () => await File.WriteAllTextAsync(Path.Combine(root.Path, ManifestFileName), """{"tfmPreference":["net10.0"]}""")));
        using var ctsOne = new CancellationTokenSource();
        using var ctsTwo = new CancellationTokenSource();
        await Assert.That(async () =>
        {
            await foreach (var unused in mutatingSource.DiscoverAsync(ctsOne.Token).WithCancellation(ctsTwo.Token))
            {
                _ = unused;
            }
        }).Throws<InvalidOperationException>();
    }

    /// <summary>NuGetAssemblySource covers legacy enumeration, sidecar comments, and linked cancellation disposal.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task NuGetAssemblySourceCoversLegacyEnumerationAndLinkedTokens()
    {
        using var root = new ScratchDirectory("source-legacy-root");
        using var api = new ScratchDirectory("source-legacy-api");
        var libNet10 = Directory.CreateDirectory(Path.Combine(api.Path, "lib", Net10)).FullName;
        var libNet9 = Directory.CreateDirectory(Path.Combine(api.Path, "lib", "net9.0")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(libNet10, "Alpha.dll"), BuildMinimalAssembly(AlphaName, "TypeA"));
        await File.WriteAllBytesAsync(Path.Combine(libNet9, "Beta.dll"), BuildMinimalAssembly("Beta", "TypeB"));
        var sidecar = Path.Combine(api.Path, NuGetAssemblySource.PrimaryPackagesFileName);
        await File.WriteAllTextAsync(sidecar, "# comment only\n   \n");
        await Assert.That(NuGetAssemblySource.ReadPrimaryIdsSidecar(sidecar)).IsEmpty();
        await Assert.That(NuGetAssemblySource.BuildPrimaryPrefixesFromIds([string.Empty, AlphaName]).Length).IsEqualTo(TwoItems);

        File.Delete(sidecar);
        using var legacySource = new NuGetAssemblySource(root.Path, api.Path, NullLogger.Instance, new CallbackFetcher(static () => Task.CompletedTask));
        using var ctsOne = new CancellationTokenSource();
        using var ctsTwo = new CancellationTokenSource();
        var fullCount = 0;
        await foreach (var unused in legacySource.DiscoverAsync(ctsOne.Token).WithCancellation(ctsTwo.Token))
        {
            _ = unused;
            fullCount++;
        }

        await Assert.That(fullCount).IsEqualTo(TwoItems);

        await using (var enumerator = legacySource.DiscoverAsync().GetAsyncEnumerator())
        {
            await Assert.That(await enumerator.MoveNextAsync()).IsTrue();
        }

        await using (var linkedEnumerator = legacySource.DiscoverAsync(ctsOne.Token).GetAsyncEnumerator(ctsTwo.Token))
        {
            await Assert.That(await linkedEnumerator.MoveNextAsync()).IsTrue();
        }

        await File.WriteAllTextAsync(sidecar, "NonMatchingPrefix\n");
        var filteredCount = 0;
        await foreach (var unused in legacySource.DiscoverAsync())
        {
            _ = unused;
            filteredCount++;
        }

        await Assert.That(filteredCount).IsEqualTo(0);
    }

    /// <summary>Builds an in-memory .nupkg archive containing unsupported, any, duplicate, and supported TFM folders.</summary>
    /// <returns>Open memory stream positioned at the start of the archive.</returns>
    private static MemoryStream BuildMultiFrameworkPackageArchive()
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var nuspec = new StreamWriter(archive.CreateEntry("Demo.nuspec").Open(), Encoding.UTF8))
            {
                nuspec.Write("<package><metadata><id>Demo</id><version>1.0.0</version><authors>Test</authors><description>Desc</description></metadata></package>");
            }

            _ = archive.CreateEntry("lib/RootLevel.dll");
            _ = archive.CreateEntry("lib/any/Demo.dll");
            _ = archive.CreateEntry("lib/unsupported/Demo.dll");
            _ = archive.CreateEntry("lib/net10.0/Demo.dll");
            _ = archive.CreateEntry("ref/net10.0/Demo.dll");
            _ = archive.CreateEntry("lib/netstandard2.0/Demo.dll");
        }

        stream.Position = 0;
        return stream;
    }

    /// <summary>Creates a package archive whose lib folder contains only a NuGet <c>_._</c> placeholder.</summary>
    /// <param name="nupkgPath">Destination archive path.</param>
    /// <param name="id">Package identifier.</param>
    /// <param name="version">Package version.</param>
    private static void CreatePlaceholderNupkg(string nupkgPath, string id, string version)
    {
        using var archive = ZipFile.Open(nupkgPath, ZipArchiveMode.Create);
        using (var nuspec = new StreamWriter(archive.CreateEntry($"{id}.nuspec").Open(), Encoding.UTF8))
        {
            nuspec.Write($"<package><metadata><id>{id}</id><version>{version}</version><authors>Test</authors><description>Placeholder</description></metadata></package>");
        }

        _ = archive.CreateEntry("lib/net10.0/_._");
    }

    /// <summary>Emits a tiny IL-only managed assembly with a single public type.</summary>
    /// <param name="assemblyName">Assembly name.</param>
    /// <param name="typeName">Public type name.</param>
    /// <returns>Serialized PE bytes.</returns>
    private static byte[] BuildMinimalAssembly(string assemblyName, string typeName)
    {
        var md = new MetadataBuilder();
        _ = md.AddModule(0, md.GetOrAddString($"{assemblyName}.dll"), md.GetOrAddGuid(Guid.NewGuid()), default, default);
        _ = md.AddAssembly(md.GetOrAddString(assemblyName), new(1, 0, 0, 0), default, default, 0, AssemblyHashAlgorithm.None);
        var mscorlibRef = md.AddAssemblyReference(md.GetOrAddString("System.Runtime"), new(10, 0, 0, 0), default, default, 0, default);
        var objectRef = md.AddTypeReference(mscorlibRef, md.GetOrAddString("System"), md.GetOrAddString("Object"));
        _ = md.AddTypeDefinition(default, default, md.GetOrAddString("<Module>"), default, MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        _ = md.AddTypeDefinition(
            TypeAttributes.Public | TypeAttributes.Class,
            md.GetOrAddString("DemoNs"),
            md.GetOrAddString(typeName),
            objectRef,
            MetadataTokens.FieldDefinitionHandle(1),
            MetadataTokens.MethodDefinitionHandle(1));
        var pe = new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new(md), new());
        var blob = new BlobBuilder();
        _ = pe.Serialize(blob);
        return blob.ToArray();
    }

    /// <summary>HTTP handler returning canned JSON payloads by request URI.</summary>
    /// <param name="responder">Maps each request URI to a JSON response body.</param>
    private sealed class CannedJsonHandler(Func<Uri, string> responder) : HttpMessageHandler
    {
        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = responder(request.RequestUri!);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            return Task.FromResult(response);
        }
    }

    /// <summary>Fake fetcher executing a callback instead of network operations.</summary>
    /// <param name="callback">Action invoked during fetch.</param>
    private sealed class CallbackFetcher(Func<Task> callback) : INuGetFetcher
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task FetchPackagesAsync(string rootDirectory, string apiPath) => callback();

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task FetchPackagesAsync(string rootDirectory, string apiPath, ILogger? logger) => callback();

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task FetchPackagesAsync(string rootDirectory, string apiPath, ILogger? logger, CancellationToken cancellationToken) => callback();
    }

    /// <summary>Logger with all levels enabled to exercise source-generated logging branches.</summary>
    private sealed class EnabledRecordingLogger : ILogger
    {
        /// <summary>Gets the formatted messages recorded by this logger.</summary>
        public List<string> Messages { get; } = [];

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
