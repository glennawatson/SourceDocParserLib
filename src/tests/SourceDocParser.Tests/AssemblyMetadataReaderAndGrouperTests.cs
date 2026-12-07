// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SourceDocParser.LibCompilation;
using SourceDocParser.Merge;
using SourceDocParser.Model;
using SourceDocParser.SourceLink;
using SourceDocParser.TestHelpers;
using SourceDocParser.Walk;

namespace SourceDocParser.Tests;

/// <summary>Unit tests for <see cref="AssemblyMetadataReader"/>, <see cref="MetadataGrouper"/>, <see cref="MetadataExtractor"/>, and core sinks/indexes.</summary>
public class AssemblyMetadataReaderAndGrouperTests
{
    /// <summary>Target framework moniker used across test fixtures.</summary>
    private const string Net10 = "net10.0";

    /// <summary>Secondary target framework moniker used for broadcast and merge tests.</summary>
    private const string Net11 = "net11.0";

    /// <summary>Sample assembly name.</summary>
    private const string DemoAssembly = "Demo.Core";

    /// <summary>Mapped logical package name.</summary>
    private const string DemoPkg = "DemoPkg";

    /// <summary>Sample type UID.</summary>
    private const string SampleTypeUid = "T:Demo.Core.Widget";

    /// <summary>Sample SourceLink URL used across merge tests.</summary>
    private const string SampleSourceUrl = "https://example.com/src.cs#L10";

    /// <summary>Sample type-parameter doc description.</summary>
    private const string TypeParamDesc = "tdesc";

    /// <summary>Sample exception doc description.</summary>
    private const string ExceptionDesc = "edesc";

    /// <summary>Compiler-generated type name used in probe fixtures.</summary>
    private const string SyntheticCompilerGenName = "<Gen>";

    /// <summary>Generic arity of two used to test multi-parameter sort keys.</summary>
    private const int TwoCount = 2;

    /// <summary>Expected page count returned by plain emitter stub.</summary>
    private const int ThreePages = 3;

    /// <summary>Variant index four carrying an empty SourceUrl.</summary>
    private const int EmptyUrlVariantIndex = 4;

    /// <summary>Variant index three carrying a valid SourceUrl.</summary>
    private const int PopulatedUrlVariantIndex = 3;

    /// <summary>Base .NET major version 5 for variant loop.</summary>
    private const int BaseNetMajor = 5;

    /// <summary>Highest loop index in the six-variant merge test.</summary>
    private const int TopVariantIndex = 5;

    /// <summary>Expected walked plus broadcast catalog count.</summary>
    private const int ExpectedCatalogCount = 5;

    /// <summary>Number of TFM variants exceeding initial bucket capacity of four.</summary>
    private const int SixVariants = 6;

    /// <summary>Verifies <see cref="AssemblyMetadataReader"/> constructors, overloads, broadcast expansion, package graphs, and trace/error logging.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task AssemblyMetadataReaderExpandsBroadcastsAndLogsTraceAndError(CancellationToken cancellationToken)
    {
        var defaultReader = new AssemblyMetadataReader();
        var walkerReader = new AssemblyMetadataReader(new SymbolWalker());
        var loaderReader = new AssemblyMetadataReader(new SymbolWalker(), static log => new CompilationLoader(log));
        await Assert.That(static () => new AssemblyMetadataReader().ReadAsync(null!)).Throws<ArgumentNullException>();
        await Assert.That(defaultReader).IsNotNull();
        await Assert.That(walkerReader).IsNotNull();
        await Assert.That(loaderReader).IsNotNull();

        var selfDll = typeof(AssemblyMetadataReader).Assembly.Location;
        var graph = new ApiPackageGraph(DemoAssembly, "1.0.0", Net10, [DemoAssembly], []) { RuntimeIdentifier = "linux-x64" };
        await Assert.That(graph.RuntimeIdentifier).IsEqualTo("linux-x64");

        AssemblyGroup[] groups =
        [
            new(Net10, [selfDll, selfDll], [with(StringComparer.OrdinalIgnoreCase)]) { BroadcastTfms = [Net11, "net9.0"], PackageGraph = graph },
            new("net8.0", ["/nonexistent/missing1.dll", "/nonexistent/missing2.dll"], [with(StringComparer.OrdinalIgnoreCase)]) { BroadcastTfms = ["net7.0"] },
            new("netstandard2.0", [selfDll], [with(StringComparer.OrdinalIgnoreCase)]),
        ];

        var logger = new AllLevelsCapturingLogger();
        var defaultRes = await defaultReader.ReadAsync(new StaticGroupSource([groups[TwoCount]]), logger, cancellationToken);
        await Assert.That(defaultRes.Catalogs.Length).IsEqualTo(1);

        var customReader = new AssemblyMetadataReader(
            new StubSymbolWalker(),
            static log => new CompilationLoader(log, includeXmlDocumentation: false),
            static _ => new NoOpSourceLinkResolver());

        var r1 = await ReadWithoutTokenAsync(customReader, new StaticGroupSource(groups));
        var r2 = await ReadWithLoggerOnlyAsync(customReader, new StaticGroupSource(groups), logger);
        var r3 = await customReader.ReadAsync(new StaticGroupSource(groups), logger, cancellationToken);

        await Assert.That(r1.Catalogs.Length).IsEqualTo(ExpectedCatalogCount);
        await Assert.That(r2.LoadFailures).IsEqualTo(TwoCount);
        await Assert.That(r3.Packages.Length).IsEqualTo(1);
        await Assert.That(logger.Messages.Count).IsGreaterThan(0);

        using var walkLoader = new CompilationLoader(NullLogger.Instance, includeXmlDocumentation: false);
        var tfmGroup = new TfmGroup(new(Net10, [selfDll], [with(StringComparer.OrdinalIgnoreCase)]), walkLoader, totalWalks: 1);
        var walkCtx = new WalkContext(new StubSymbolWalker(), static _ => new NoOpSourceLinkResolver(), NullLogger.Instance, new(), new(0), new(0), new(StringComparer.Ordinal));
        await MetadataWalkerHelper.WalkAssembliesAsync([new(tfmGroup, selfDll, walkCtx)], maxParallel: 1, cancellationToken);
        await Assert.That(walkCtx.CatalogCount.Value).IsEqualTo(1);
    }

    /// <summary>Verifies <see cref="MetadataGrouper"/> package resolution, empty inputs, null guards, and model helpers.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task MetadataGrouperValidatesGuardsAndResolvesPackageRules()
    {
        await Assert.That(static () => MetadataGrouper.ResolvePackageName(null!, [])).Throws<ArgumentNullException>();
        await Assert.That(static () => MetadataGrouper.ResolvePackageName(DemoAssembly, null!)).Throws<ArgumentNullException>();
        await Assert.That(static () => MetadataGrouper.MatchesAssemblyPrefix(null!, DemoPkg)).Throws<ArgumentNullException>();
        await Assert.That(static () => MetadataGrouper.MatchesAssemblyPrefix(DemoAssembly, null!)).Throws<ArgumentNullException>();
        await Assert.That(static () => MetadataGrouper.Instance.Group((MetadataReadResult)null!, MetadataGroupingOptions.Default)).Throws<ArgumentNullException>();
        await Assert.That(static () => MetadataGrouper.Instance.Group(new([], 0, []), null!)).Throws<ArgumentNullException>();
        await Assert.That(static () => MetadataGrouper.Instance.Group((ApiCatalog[])null!, [], MetadataGroupingOptions.Default)).Throws<ArgumentNullException>();
        await Assert.That(static () => MetadataGrouper.Instance.Group((ApiCatalog[])[], null!, MetadataGroupingOptions.Default)).Throws<ArgumentNullException>();
        await Assert.That(static () => MetadataGrouper.Instance.Group((ApiCatalog[])[], [], null!)).Throws<ArgumentNullException>();
        await Assert.That(static () => MetadataGrouper.Instance.Group((ApiType[])null!, [], MetadataGroupingOptions.Default)).Throws<ArgumentNullException>();
        await Assert.That(static () => MetadataGrouper.Instance.Group((ApiType[])[], null!, MetadataGroupingOptions.Default)).Throws<ArgumentNullException>();
        await Assert.That(static () => MetadataGrouper.Instance.Group((ApiType[])[], [], null!)).Throws<ArgumentNullException>();

        AssemblyPackageRule[] rules = [new("Ignored", string.Empty), new(DemoPkg, "Demo")];
        await Assert.That(MetadataGrouper.ResolvePackageName(DemoAssembly, [])).IsEqualTo(DemoAssembly);
        await Assert.That(MetadataGrouper.ResolvePackageName("Demo", rules)).IsEqualTo(DemoPkg);
        await Assert.That(MetadataGrouper.ResolvePackageName("Demo.Sub", rules)).IsEqualTo(DemoPkg);
        await Assert.That(MetadataGrouper.ResolvePackageName("Demolition", rules)).IsNull();

        var emptyGrouped = MetadataGrouper.Instance.Group((ApiType[])[], [], MetadataGroupingOptions.Default);
        await Assert.That(emptyGrouped.CanonicalTypes.Length).IsEqualTo(0);
        await Assert.That(emptyGrouped.ContainsUid(SampleTypeUid)).IsFalse();
        await Assert.That(((string)null!).Lf()).IsNull();
        await Assert.That(TestData.Type(SampleTypeUid, DemoAssembly).AssemblyName).IsEqualTo(DemoAssembly);
    }

    /// <summary>Verifies <see cref="MetadataGrouper"/> member bucketing, obsoletion stripping across object/union/enum types, and sort keys.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task MetadataGrouperFiltersObsoleteAndBucketsAllShapes()
    {
        var keepFirst = CreateMethod("M:Demo.Core.Widget.Run", "Run");
        var keepSecond = CreateMethod("M:Demo.Core.Widget.Run(System.Int32)", "Run");
        var emptyUidMethod = CreateMethod(string.Empty, "Run");
        var obsoleteMethod = keepFirst with { Name = "Old", Uid = "M:Demo.Core.Widget.Old", IsObsolete = true };
        var secondObsoleteMethod = keepFirst with { Name = "Older", Uid = "M:Demo.Core.Widget.Older", IsObsolete = true };
        var trailingKeep = CreateMethod("M:Demo.Core.Widget.After", "After");
        var compilerMethod = CreateMethod("M:Demo.Core.Widget.<Clone>$", "<Clone>$");

        ApiType[] inputTypes =
        [
            TestData.Type(SampleTypeUid, DemoAssembly) with { Members = [keepFirst, obsoleteMethod, keepSecond, secondObsoleteMethod, emptyUidMethod, trailingKeep, compilerMethod] },
            TestData.Type("T:Demo.Core.Clean", DemoAssembly) with { Name = "Clean", Arity = 1, Members = [keepFirst] },
            TestData.Type("T:Demo.Core.Pair`2", DemoAssembly) with { Name = "Pair", Arity = TwoCount, Namespace = string.Empty },
            TestData.Type("T:Demo.Core.DupB", DemoAssembly) with { Name = "Dup" },
            TestData.Type("T:Demo.Core.DupA", DemoAssembly) with { Name = "Dup" },
            TestData.Type(string.Empty, DemoAssembly) with { Name = "NoUid" },
            TestData.Type("T:Demo.Core.Legacy", DemoAssembly) with { IsObsolete = true },
            TestData.Type("T:Demo.Core.OnlyOld", DemoAssembly) with { Members = [obsoleteMethod] },
            TestData.Type("T:Demo.Core.<PrivateDetails>", DemoAssembly) with { Name = "<PrivateDetails>" },
            ApiUnionType.Empty with
            {
                Name = "Choice",
                FullName = "Demo.Core.Choice",
                Uid = "T:Demo.Core.Choice",
                Namespace = DemoAssembly,
                AssemblyName = DemoAssembly,
                Members = [obsoleteMethod, keepFirst],
            },
            BuildSampleEnum(),
            TestData.Type("T:Other.Ignored", "Other.Lib"),
        ];

        ApiPackageGraph[] graphs =
        [
            new(DemoPkg, "2.0.0", Net11, [DemoAssembly], []),
            new(DemoPkg, "2.0.0", Net10, [DemoAssembly], []),
            new("OtherPkg", "1.0.0", Net10, ["Other.Lib"], []),
        ];
        var options = new MetadataGroupingOptions([new(DemoPkg, "Demo")]) { ExcludeObsolete = true, ExcludeCompilerGenerated = true };
        var grouped = MetadataGrouper.Instance.Group(new([new(Net10, inputTypes)], 0, graphs), options);
        var groupedDirect = MetadataGrouper.Instance.Group(inputTypes, graphs, options);

        await Assert.That(grouped.Packages.Length).IsEqualTo(1);
        await Assert.That(groupedDirect.Packages.Length).IsEqualTo(1);
        await Assert.That(grouped.Packages[0].PackageGraphs.Length).IsEqualTo(TwoCount);
        await Assert.That(grouped.ContainsUid(SampleTypeUid)).IsTrue();
        await Assert.That(grouped.ContainsUid("F:Demo.Core.Mode.Fast")).IsTrue();
        await Assert.That(grouped.ContainsUid("T:Demo.Core.Legacy")).IsFalse();

        var compilerType = TestData.Type("T:Demo.Core.<PrivateDetails>", DemoAssembly) with { Name = "<PrivateDetails>", Members = [compilerMethod] };
        await Assert.That(MetadataGrouper.Instance.Group([compilerType], [], new([new("None", "NoMatch")]) { ExcludeCompilerGenerated = false }).Packages.Length).IsEqualTo(0);
        await Assert.That(MetadataGrouper.Instance.Group([compilerType], [], new([]) { ExcludeCompilerGenerated = false }).Packages.Length).IsEqualTo(1);
        await Assert.That(MetadataGrouper.BuildMembersByKind([]).Length).IsEqualTo(0);
        await Assert.That(MetadataGrouper.SelectPackageGraphs(DemoPkg, [], []).Length).IsEqualTo(0);
    }

    /// <summary>Verifies <see cref="MetadataExtractor"/> constructors, <c>ExtractGroupedAsync</c>, and emitter dispatch across grouped, package, and plain emitters.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task MetadataExtractorConstructorsAndEmitterDispatch(CancellationToken cancellationToken)
    {
        await Assert.That(static () => new MetadataExtractor(null!, MetadataGrouper.Instance)).Throws<ArgumentNullException>();
        await Assert.That(static () => new MetadataExtractor(new AssemblyMetadataReader(), null!)).Throws<ArgumentNullException>();

        var e1 = new MetadataExtractor((ISymbolWalker?)null);
        var e2 = new MetadataExtractor((ISymbolWalker?)null, null);
        await Assert.That(e1).IsNotNull();
        await Assert.That(e2).IsNotNull();

        var reader = new StubMetadataReader(new([new(Net10, [TestData.Type(SampleTypeUid, DemoAssembly)])], 0, []));
        var extractor = new MetadataExtractor(reader, MetadataGrouper.Instance);
        var dummySource = new StaticGroupSource([]);

        await Assert.That(() => extractor.ExtractGroupedAsync(null!, MetadataGroupingOptions.Default)).Throws<ArgumentNullException>();
        await Assert.That(() => extractor.ExtractGroupedAsync(dummySource, null!)).Throws<ArgumentNullException>();

        var (grouped1, failures1) = await ExtractGroupedNoTokenAsync(extractor, dummySource);
        var (grouped2, _) = await extractor.ExtractGroupedAsync(dummySource, MetadataGroupingOptions.Default, new AllLevelsCapturingLogger(), cancellationToken);
        await Assert.That(grouped1.IncludedTypes.Length).IsEqualTo(1);
        await Assert.That(grouped2.IncludedTypes.Length).IsEqualTo(1);
        await Assert.That(failures1).IsEqualTo(0);

        var directLoggerRes = await ExtractWithLoggerOnlyAsync(extractor, dummySource, new AllLevelsCapturingLogger());
        await Assert.That(directLoggerRes.CanonicalTypes.Length).IsEqualTo(1);

        var sink = new CallbackPageSink(static (_, _) => { });
        var groupedRes = await RunWithoutTokenAsync(extractor, dummySource, sink, new StubGroupedEmitter());
        var packageRes = await RunWithLoggerOnlyAsync(extractor, dummySource, sink, new StubPackageEmitter(), new AllLevelsCapturingLogger());
        var plainRes = await extractor.RunAsync(dummySource, sink, new StubPlainEmitter(), null, cancellationToken);

        await Assert.That(groupedRes.PagesEmitted).IsEqualTo(1);
        await Assert.That(packageRes.PagesEmitted).IsEqualTo(TwoCount);
        await Assert.That(plainRes.PagesEmitted).IsEqualTo(ThreePages);
    }

    /// <summary>Verifies <see cref="FilePageSink"/> and bare-filename <see cref="PageWriter"/> paths.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task FilePageSinkAndBareFilenamePageWriterCreateFiles(CancellationToken cancellationToken)
    {
        await Assert.That(static () => new FilePageSink(string.Empty)).Throws<ArgumentException>();
        using var temp = new TempDirectory();
        var sink = new FilePageSink(temp.Path);
        await Assert.That(() => sink.WritePage(" ", new("x"))).Throws<ArgumentException>();
        await Assert.That(() => sink.WritePage("a.md", null!)).Throws<ArgumentNullException>();
        await Assert.That(() => sink.WritePageAsync(" ", new("x"), cancellationToken)).Throws<ArgumentException>();
        await Assert.That(() => sink.WritePageAsync("a.md", null!, cancellationToken)).Throws<ArgumentNullException>();

        sink.WritePage("sub/sync.md", new("hello"));
        await sink.WritePageAsync("sub/async.md", new("world"), cancellationToken);
        await Assert.That(File.Exists(Path.Combine(temp.Path, "sub", "sync.md"))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(temp.Path, "sub", "async.md"))).IsTrue();

        var bareFile = $"bare-{Guid.NewGuid():N}.md";
        try
        {
            PageWriter.WriteUtf8(bareFile, new("bare"));
            await Assert.That(File.Exists(bareFile)).IsTrue();
        }
        finally
        {
            if (File.Exists(bareFile))
            {
                File.Delete(bareFile);
            }
        }
    }

    /// <summary>Verifies <see cref="RenderedDoc"/> lazy conversion and memoization across empty and populated fields.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task RenderedDocLazilyConvertsAndCachesAllFields()
    {
        await Assert.That(static () => new RenderedDoc(null!, new())).Throws<ArgumentNullException>();
        await Assert.That(static () => new RenderedDoc(ApiDocumentation.Empty, null!)).Throws<ArgumentNullException>();

        var emptyDoc = new RenderedDoc(ApiDocumentation.Empty, new());
        await Assert.That(emptyDoc.Summary).IsEqualTo(string.Empty);
        await Assert.That(emptyDoc.Summary).IsEqualTo(string.Empty);
        await Assert.That(emptyDoc.Examples.Length).IsEqualTo(0);
        await Assert.That(emptyDoc.Examples.Length).IsEqualTo(0);
        await Assert.That(emptyDoc.Parameters.Length).IsEqualTo(0);
        await Assert.That(emptyDoc.Parameters.Length).IsEqualTo(0);

        var populatedRaw = new ApiDocumentation(
            Summary: "sum",
            Remarks: "rem",
            Returns: "ret",
            Value: "val",
            Examples: ["ex1"],
            Parameters: [new("p", "pdesc")],
            TypeParameters: [new("T", TypeParamDesc)],
            Exceptions: [new("T:System.Exception", ExceptionDesc)],
            SeeAlso: ["T:System.Object"],
            InheritedFrom: "Base");
        var rendered = new RenderedDoc(populatedRaw, new());
        await Assert.That(rendered.Remarks).IsEqualTo("rem");
        await Assert.That(rendered.Remarks).IsEqualTo("rem");
        await Assert.That(rendered.Returns).IsEqualTo("ret");
        await Assert.That(rendered.Returns).IsEqualTo("ret");
        await Assert.That(rendered.Value).IsEqualTo("val");
        await Assert.That(rendered.Value).IsEqualTo("val");
        await Assert.That(rendered.Examples[0]).IsEqualTo("ex1");
        await Assert.That(rendered.Parameters[0].Value).IsEqualTo("pdesc");
        await Assert.That(rendered.TypeParameters[0].Value).IsEqualTo(TypeParamDesc);
        await Assert.That(rendered.TypeParameters[0].Value).IsEqualTo(TypeParamDesc);
        await Assert.That(rendered.Exceptions[0].Value).IsEqualTo(ExceptionDesc);
        await Assert.That(rendered.Exceptions[0].Value).IsEqualTo(ExceptionDesc);
        await Assert.That(rendered.SeeAlso.Length).IsEqualTo(1);
        await Assert.That(rendered.InheritedFrom).IsEqualTo("Base");
    }

    /// <summary>Verifies <see cref="CatalogIndexes"/>, <see cref="TypeMerger"/>, <see cref="StreamingTypeMerger"/>, and <see cref="MetadataSourceLinkHelper"/> edge branches.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task IndexesMergersSourceLinksAndProbeHandleEdgeCases(CancellationToken cancellationToken)
    {
        var extNoParams = CreateMethod("M:Demo.Ext.NoParam", "NoParam") with { IsStatic = true, IsExtension = true, Parameters = [] };
        var extEmptyTargetUid = CreateMethod("M:Demo.Ext.Generic", "Generic") with
        {
            IsStatic = true,
            IsExtension = true,
            Parameters = [new("self", new("T", string.Empty), false, false, false, false, false, null)],
        };
        var extCompilerGen = CreateMethod("M:Demo.Ext.<Gen>", "<Gen>") with { IsStatic = true, IsExtension = true };
        ApiType[] indexTypes =
        [
            TestData.Type("T:Demo.Ext", DemoAssembly) with { IsStatic = true, Members = [extNoParams, extEmptyTargetUid, extCompilerGen] },
            TestData.Type("T:Demo.EmptyStatic", DemoAssembly) with { IsStatic = true, Members = [] },
            TestData.Type("T:Demo.Base", DemoAssembly) with { Members = [CreateMethod(string.Empty, "Anon"), CreateMethod("M:Demo.Base.<Gen>", "<Gen>")] },
            TestData.Type("T:Demo.Derived", DemoAssembly) with { BaseType = new("Base", "T:Demo.Base") },
            TestData.Type("T:Demo.DerivedGeneric", DemoAssembly) with { BaseType = new("Base<T>", string.Empty) },
            TestData.Type(string.Empty, DemoAssembly),
        ];
        var indexes = CatalogIndexes.Build(indexTypes, ["M:System.Object.ToString"]);
        await Assert.That(indexes.GetExtensions(SampleTypeUid).Length).IsEqualTo(0);
        await Assert.That(indexes.GetInherited("T:Demo.Derived").Length).IsEqualTo(1);
        await Assert.That(TypeMerger.MergeCatalogs([]).Length).IsEqualTo(0);

        var (mergedStream, mergedBatch) = RunSixVariantMerge();
        await Assert.That(mergedStream[0].AppliesTo.Length).IsEqualTo(SixVariants);
        await Assert.That(mergedStream[0].SourceUrl).IsEqualTo(SampleSourceUrl);
        await Assert.That(mergedBatch[0].SourceUrl).IsEqualTo(SampleSourceUrl);

        var unionForLinks = ApiUnionType.Empty with
        {
            Uid = "T:Demo.U",
            SourceUrl = "https://example.com/u.cs",
            Members = [CreateMethod("M:Demo.U.M", "M") with { SourceUrl = "https://example.com/u.cs#L5" }, CreateMethod("M:Demo.U.N", "N")],
        };
        var links = MetadataSourceLinkHelper.CollectSourceLinks([unionForLinks, ApiEnumType.Empty with { Uid = "T:Demo.E" }]);
        await Assert.That(links.Length).IsEqualTo(TwoCount);

        using var temp = new TempDirectory();
        var nativeDll = Path.Combine(temp.Path, "native.dll");
        await File.WriteAllBytesAsync(nativeDll, BuildMinimalPeWithoutMetadata(), cancellationToken);
        var syntheticMetadataDll = Path.Combine(temp.Path, "synthetic.dll");
        await File.WriteAllBytesAsync(syntheticMetadataDll, BuildSyntheticProbeAssembly(), cancellationToken);
        var compiledDll = Path.Combine(temp.Path, "managed.dll");
        const string ProbeSource = "public class GlobalOuter { public class GlobalInner { } } internal class Outer { public class Inner { } } namespace DemoNs { public class Normal { } }";
        var probeComp = WalkerTestFixtures.Compile(ProbeSource);
        await Assert.That(probeComp.Emit(compiledDll, cancellationToken: cancellationToken).Success).IsTrue();

        var probed = PublicSurfaceProbe.ProbePublicTypeUids([nativeDll, syntheticMetadataDll, compiledDll]);
        await Assert.That(probed.Contains("T:DemoNs.Normal")).IsTrue();
        await Assert.That(probed.Contains("T:GlobalOuter.GlobalInner")).IsTrue();
        await Assert.That(probed.Contains($"T:{SyntheticCompilerGenName}")).IsFalse();
        await Assert.That(probed.Contains("T:Outer.Inner")).IsFalse();
    }

    /// <summary>Exercises the 1-arg <see cref="AssemblyMetadataReader.ReadAsync(IAssemblySource)"/> overload.</summary>
    /// <param name="reader">Metadata reader.</param>
    /// <param name="source">Assembly source.</param>
    /// <returns>Read result task.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Task<MetadataReadResult> ReadWithoutTokenAsync(AssemblyMetadataReader reader, IAssemblySource source) =>
        reader.ReadAsync(source);

    /// <summary>Exercises the 2-arg <see cref="AssemblyMetadataReader.ReadAsync(IAssemblySource, ILogger?)"/> overload.</summary>
    /// <param name="reader">Metadata reader.</param>
    /// <param name="source">Assembly source.</param>
    /// <param name="logger">Target logger.</param>
    /// <returns>Read result task.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Task<MetadataReadResult> ReadWithLoggerOnlyAsync(AssemblyMetadataReader reader, IAssemblySource source, ILogger logger) =>
        reader.ReadAsync(source, logger);

    /// <summary>Exercises the 2-arg <see cref="MetadataExtractor.ExtractAsync(IAssemblySource, ILogger?)"/> overload.</summary>
    /// <param name="extractor">Metadata extractor.</param>
    /// <param name="source">Assembly source.</param>
    /// <param name="logger">Target logger.</param>
    /// <returns>Direct extraction task.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Task<DirectExtractionResult> ExtractWithLoggerOnlyAsync(MetadataExtractor extractor, IAssemblySource source, ILogger logger) =>
        extractor.ExtractAsync(source, logger);

    /// <summary>Exercises the 2-arg <see cref="MetadataExtractor.ExtractGroupedAsync(IAssemblySource, MetadataGroupingOptions)"/> overload.</summary>
    /// <param name="extractor">Metadata extractor.</param>
    /// <param name="source">Assembly source.</param>
    /// <returns>Grouped metadata task.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Task<(GroupedApiMetadata Metadata, int LoadFailures)> ExtractGroupedNoTokenAsync(MetadataExtractor extractor, IAssemblySource source) =>
        extractor.ExtractGroupedAsync(source, MetadataGroupingOptions.Default);

    /// <summary>Exercises the 3-arg <see cref="MetadataExtractor.RunAsync(IAssemblySource, IPageSink, IDocumentationEmitter)"/> overload.</summary>
    /// <param name="extractor">Metadata extractor.</param>
    /// <param name="source">Assembly source.</param>
    /// <param name="sink">Page sink.</param>
    /// <param name="emitter">Documentation emitter.</param>
    /// <returns>Extraction result task.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Task<ExtractionResult> RunWithoutTokenAsync(MetadataExtractor extractor, IAssemblySource source, IPageSink sink, IDocumentationEmitter emitter) =>
        extractor.RunAsync(source, sink, emitter);

    /// <summary>Exercises the 4-arg <see cref="MetadataExtractor.RunAsync(IAssemblySource, IPageSink, IDocumentationEmitter, ILogger?)"/> overload.</summary>
    /// <param name="extractor">Metadata extractor.</param>
    /// <param name="source">Assembly source.</param>
    /// <param name="sink">Page sink.</param>
    /// <param name="emitter">Documentation emitter.</param>
    /// <param name="logger">Target logger.</param>
    /// <returns>Extraction result task.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Task<ExtractionResult> RunWithLoggerOnlyAsync(MetadataExtractor extractor, IAssemblySource source, IPageSink sink, IDocumentationEmitter emitter, ILogger logger) =>
        extractor.RunAsync(source, sink, emitter, logger);

    /// <summary>Runs a 6-variant merge through both <see cref="StreamingTypeMerger"/> and <see cref="TypeMerger"/>.</summary>
    /// <returns>Streamed and batched merge results.</returns>
    private static (ApiType[] Streamed, ApiType[] Batched) RunSixVariantMerge()
    {
        var streaming = new StreamingTypeMerger();
        var catalogList = new List<ApiCatalog>(SixVariants);
        for (var i = 0; i < SixVariants; i++)
        {
            var tfm = $"net{BaseNetMajor + i}.0";
            var url = i switch
            {
                TopVariantIndex => null,
                EmptyUrlVariantIndex => string.Empty,
                PopulatedUrlVariantIndex => SampleSourceUrl,
                _ => null,
            };
            var catalog = new ApiCatalog(
                tfm,
                [
                    TestData.Type(SampleTypeUid, DemoAssembly, url),
                    TestData.Type("T:Demo.Core.DirectUrl", DemoAssembly, SampleSourceUrl),
                    TestData.Type(string.Empty, DemoAssembly),
                ]);
            streaming.Add(catalog);
            catalogList.Add(catalog);
        }

        return (streaming.Build(), TypeMerger.Merge(catalogList));
    }

    /// <summary>Builds a minimal <see cref="ApiEnumType"/> carrying both documented and empty-UID enum values.</summary>
    /// <returns>Constructed enum type.</returns>
    private static ApiEnumType BuildSampleEnum() =>
        ApiEnumType.Empty with
        {
            Name = "Mode",
            FullName = "Demo.Core.Mode",
            Uid = "T:Demo.Core.Mode",
            Namespace = DemoAssembly,
            AssemblyName = DemoAssembly,
            Values =
            [
                new("Fast", "F:Demo.Core.Mode.Fast", "0", ApiDocumentation.Empty, null),
                new("Anon", string.Empty, "1", ApiDocumentation.Empty, null),
            ],
        };

    /// <summary>Creates a minimal method-shaped <see cref="ApiMember"/>.</summary>
    /// <param name="uid">Member UID.</param>
    /// <param name="name">Member simple name.</param>
    /// <returns>Constructed member.</returns>
    private static ApiMember CreateMethod(string uid, string name) =>
        new(
            Name: name,
            Uid: uid,
            Kind: ApiMemberKind.Method,
            IsStatic: false,
            IsExtension: false,
            IsRequired: false,
            IsVirtual: false,
            IsOverride: false,
            IsAbstract: false,
            IsSealed: false,
            Signature: $"public void {name}()",
            Parameters: [],
            TypeParameters: [],
            ReturnType: null,
            ContainingTypeUid: SampleTypeUid,
            ContainingTypeName: "Widget",
            SourceUrl: null,
            Documentation: ApiDocumentation.Empty,
            IsObsolete: false,
            ObsoleteMessage: null,
            Attributes: []);

    /// <summary>Constructs a valid PE32+ image with zero CLR metadata directories so <c>PEReader.HasMetadata</c> returns false.</summary>
    /// <returns>Valid native PE image bytes.</returns>
    private static byte[] BuildMinimalPeWithoutMetadata()
    {
        var imageBuilder = new EmptyNativePeBuilder();
        var blob = new BlobBuilder();
        _ = imageBuilder.Serialize(blob);
        return blob.ToArray();
    }

    /// <summary>Builds a managed PE containing a public compiler-named type (<c>&lt;Gen&gt;</c>) and an orphaned <c>NestedPublic</c> row.</summary>
    /// <returns>Managed PE bytes.</returns>
    private static byte[] BuildSyntheticProbeAssembly()
    {
        var metadata = new MetadataBuilder();
        var firstField = MetadataTokens.FieldDefinitionHandle(1);
        var firstMethod = MetadataTokens.MethodDefinitionHandle(1);
        _ = metadata.AddModule(0, metadata.GetOrAddString("Synthetic.dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        _ = metadata.AddAssembly(metadata.GetOrAddString("Synthetic"), new(1, 0, 0, 0), default, default, 0, AssemblyHashAlgorithm.None);
        _ = metadata.AddTypeDefinition(default, default, metadata.GetOrAddString("<Module>"), default, firstField, firstMethod);
        _ = metadata.AddTypeDefinition(TypeAttributes.Public, default, metadata.GetOrAddString(SyntheticCompilerGenName), default, firstField, firstMethod);
        _ = metadata.AddTypeDefinition(TypeAttributes.NestedPublic, default, metadata.GetOrAddString("OrphanNested"), default, firstField, firstMethod);
        var imageBuilder = new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new(metadata), new());
        var blob = new BlobBuilder();
        _ = imageBuilder.Serialize(blob);
        return blob.ToArray();
    }

    /// <summary>Logger with every <see cref="LogLevel"/> enabled so Trace/Information/Warning/Error callbacks execute.</summary>
    internal sealed class AllLevelsCapturingLogger : ILogger
    {
        /// <summary>Synchronizes access to <see cref="Messages"/>.</summary>
        private readonly Lock _gate = new();

        /// <summary>Gets formatted log messages captured during the test.</summary>
        public List<string> Messages { get; } = [];

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <inheritdoc />
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_gate)
            {
                Messages.Add(formatter(state, exception));
            }
        }
    }

    /// <summary>Source yielding a fixed array of <see cref="AssemblyGroup"/> items.</summary>
    /// <param name="groups">Groups to yield.</param>
    private sealed class StaticGroupSource(AssemblyGroup[] groups) : IAssemblySource
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IAsyncEnumerable<AssemblyGroup> DiscoverAsync() => DiscoverAsync(CancellationToken.None);

        /// <inheritdoc />
        public async IAsyncEnumerable<AssemblyGroup> DiscoverAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            for (var i = 0; i < groups.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return groups[i];
            }
        }
    }

    /// <summary>Walker returning a single synthetic type per assembly.</summary>
    private sealed class StubSymbolWalker : ISymbolWalker
    {
        /// <inheritdoc />
        public ApiCatalog Walk(string tfm, IAssemblySymbol assembly, Compilation compilation, ISourceLinkResolver sourceLinks) =>
            new(tfm, [TestData.Type(SampleTypeUid, DemoAssembly)]);
    }

    /// <summary>No-op source-link resolver.</summary>
    private sealed class NoOpSourceLinkResolver : ISourceLinkResolver
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public string? Resolve(ISymbol symbol) => null;

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }

    /// <summary>Reader returning a pre-built <see cref="MetadataReadResult"/>.</summary>
    /// <param name="result">Result to return.</param>
    private sealed class StubMetadataReader(MetadataReadResult result) : IMetadataReader
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task<MetadataReadResult> ReadAsync(IAssemblySource source) => Task.FromResult(result);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task<MetadataReadResult> ReadAsync(IAssemblySource source, ILogger? logger) => Task.FromResult(result);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task<MetadataReadResult> ReadAsync(IAssemblySource source, ILogger? logger, CancellationToken cancellationToken) => Task.FromResult(result);
    }

    /// <summary>Grouped emitter stub returning 1 page.</summary>
    private sealed class StubGroupedEmitter : IGroupedDocumentationEmitter
    {
        /// <inheritdoc />
        public MetadataGroupingOptions GroupingOptions => MetadataGroupingOptions.Default;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task<int> EmitGroupedAsync(GroupedApiMetadata metadata, IPageSink sink, CancellationToken cancellationToken) => Task.FromResult(1);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task<int> EmitAsync(ApiType[] types, ApiPackageGraph[] packages, IPageSink sink, CancellationToken cancellationToken) => Task.FromResult(1);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task<int> EmitAsync(ApiType[] types, IPageSink sink) => Task.FromResult(1);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task<int> EmitAsync(ApiType[] types, IPageSink sink, CancellationToken cancellationToken) => Task.FromResult(1);
    }

    /// <summary>Package emitter stub returning 2 pages.</summary>
    private sealed class StubPackageEmitter : IPackageDocumentationEmitter
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task<int> EmitAsync(ApiType[] types, ApiPackageGraph[] packages, IPageSink sink, CancellationToken cancellationToken) => Task.FromResult(TwoCount);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task<int> EmitAsync(ApiType[] types, IPageSink sink) => Task.FromResult(TwoCount);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task<int> EmitAsync(ApiType[] types, IPageSink sink, CancellationToken cancellationToken) => Task.FromResult(TwoCount);
    }

    /// <summary>Plain emitter stub returning 3 pages.</summary>
    private sealed class StubPlainEmitter : IDocumentationEmitter
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task<int> EmitAsync(ApiType[] types, IPageSink sink) => Task.FromResult(ThreePages);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task<int> EmitAsync(ApiType[] types, IPageSink sink, CancellationToken cancellationToken) => Task.FromResult(ThreePages);
    }

    /// <summary>Minimal <see cref="PEBuilder"/> emitting a single empty <c>.text</c> section and no CLR metadata directory.</summary>
    private sealed class EmptyNativePeBuilder() : PEBuilder(PEHeaderBuilder.CreateLibraryHeader(), deterministicIdProvider: null)
    {
        /// <inheritdoc />
        protected override ImmutableArray<Section> CreateSections() => [new(".text", SectionCharacteristics.MemRead)];

        /// <inheritdoc />
        protected override BlobBuilder SerializeSection(string name, SectionLocation location)
        {
            var builder = new BlobBuilder();
            builder.WriteByte(0);
            return builder;
        }

        /// <inheritdoc />
        protected override PEDirectoriesBuilder GetDirectories() => new();
    }
}
