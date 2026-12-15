// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Collections.Frozen;
using System.Text;
using SourceDocParser.Model;
using SourceDocParser.TestHelpers;
using SourceDocParser.Zensical.Navigation;
using SourceDocParser.Zensical.Options;
using SourceDocParser.Zensical.Pages;
using SourceDocParser.Zensical.Routing;

namespace SourceDocParser.Zensical.Tests;

/// <summary>Unit tests for Zensical multi-layout emission, inline rendering styles, navigation graphs, and budget planning.</summary>
public class ZensicalPageLayoutsTests
{
    /// <summary>Repeat count producing a string over the 200-character summary truncation limit.</summary>
    private const int LongSummaryWordCount = 45;

    /// <summary>Repeat count producing an unbroken token over the 200-character summary limit.</summary>
    private const int UnbrokenSummaryCharCount = 240;

    /// <summary>Length exceeding the 512-char stack buffer inside <see cref="ZensicalCrefResolver"/>.</summary>
    private const int LongBclTypeLength = 560;

    /// <summary>Out-of-range enum value used to exercise fallback switch arms.</summary>
    private const int UnknownEnumValue = 99;

    /// <summary>Threshold forcing inline members when a type has fewer than ten overload groups.</summary>
    private const int HighMemberThreshold = 10;

    /// <summary>Tight budget forcing automatic coarsening to <see cref="ZensicalPageLayout.PackagePages"/>.</summary>
    private const int SinglePageBudget = 1;

    /// <summary>Generic arity of two for Mermaid placeholder testing.</summary>
    private const int ArityTwo = 2;

    /// <summary>Heading level exceeding H6 to test ATX heading clamping.</summary>
    private const int DeepHeadingLevel = 8;

    /// <summary>Shared BCL int32 UID fixture.</summary>
    private const string IntUid = "T:System.Int32";

    /// <summary>Shared BCL string UID fixture.</summary>
    private const string StringUid = "T:System.String";

    /// <summary>Shared core assembly and namespace fixture.</summary>
    private const string DemoCore = "Demo.Core";

    /// <summary>Shared extra assembly and namespace fixture.</summary>
    private const string DemoExtra = "Demo.Extra";

    /// <summary>Shared sample UID fixture.</summary>
    private const string SampleUid = "T:Demo.Sample";

    /// <summary>Shared base widget UID fixture.</summary>
    private const string BaseWidgetUid = "T:Demo.Core.BaseWidget";

    /// <summary>Shared derived widget UID fixture.</summary>
    private const string DerivedWidgetUid = "T:Demo.Core.DerivedWidget";

    /// <summary>Shared routed package folder name.</summary>
    private const string DemoSuite = "DemoSuite";

    /// <summary>Shared execute member name.</summary>
    private const string ExecuteName = "Execute";

    /// <summary>Shared sample type name.</summary>
    private const string SampleName = "Sample";

    /// <summary>Shared plain type name.</summary>
    private const string PlainName = "Plain";

    /// <summary>Shared base widget type name.</summary>
    private const string BaseWidgetName = "BaseWidget";

    /// <summary>Shared global widget UID fixture.</summary>
    private const string GlobalWidgetUid = "T:GlobalWidget";

    /// <summary>Shared global widget type name.</summary>
    private const string GlobalWidgetName = "GlobalWidget";

    /// <summary>Shared net10.0 moniker.</summary>
    private const string Net10 = "net10.0";

    /// <summary>Shared net11.0 moniker.</summary>
    private const string Net11 = "net11.0";

    /// <summary>Shared package version fixture.</summary>
    private const string PackageVersion = "1.2.0";

    /// <summary>Verifies all five <see cref="ZensicalPageLayout"/> modes emit exact planned counts and expected Markdown shapes.</summary>
    /// <param name="layout">Target layout mode.</param>
    /// <param name="inlineStyle">Inline member style.</param>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    [Arguments(ZensicalPageLayout.MemberPages, ZensicalInlineMemberStyle.Expanded)]
    [Arguments(ZensicalPageLayout.MemberKindPages, ZensicalInlineMemberStyle.Expanded)]
    [Arguments(ZensicalPageLayout.MemberKindPages, ZensicalInlineMemberStyle.Collapsible)]
    [Arguments(ZensicalPageLayout.TypePages, ZensicalInlineMemberStyle.Expanded)]
    [Arguments(ZensicalPageLayout.TypePages, ZensicalInlineMemberStyle.Collapsible)]
    [Arguments(ZensicalPageLayout.NamespacePages, ZensicalInlineMemberStyle.Expanded)]
    [Arguments(ZensicalPageLayout.PackagePages, ZensicalInlineMemberStyle.Collapsible)]
    public async Task AllLayoutsEmitRichCatalogMatchingPlannedCounts(
        ZensicalPageLayout layout,
        ZensicalInlineMemberStyle inlineStyle)
    {
        var (types, packageGraphs) = BuildRichCatalog();
        var options = new ZensicalEmitterOptions([new(DemoSuite, "Demo")], IncludeInSearch: false)
        {
            Layout = layout,
            InlineMemberStyle = inlineStyle,
            IncludeHierarchyDiagrams = layout != ZensicalPageLayout.TypePages,
        };

        var emitter = new ZensicalDocumentationEmitter(options);
        var grouped = new MetadataGrouper().Group(types, packageGraphs, emitter.GroupingOptions);
        var expectedCount = ZensicalPagePlanner.EstimatePageCount(grouped, options);

        var pages = new Dictionary<string, string>(StringComparer.Ordinal);
        var sink = new CallbackPageSink((path, bytes) =>
        {
            lock (pages)
            {
                pages[path] = Encoding.UTF8.GetString(bytes);
            }
        });

        var actualCount = await emitter.EmitAsync(types, packageGraphs, sink, CancellationToken.None);
        var navFromTypes = new NavigationGraphBuilder(options).Build(types);
        var navFromGrouped = new NavigationGraphBuilder(options).BuildGrouped(grouped);

        await Assert.That(actualCount).IsEqualTo(expectedCount);
        await Assert.That(pages.Count).IsEqualTo(expectedCount);
        await Assert.That(navFromGrouped.Packages.Length).IsEqualTo(navFromTypes.Packages.Length);
        await Assert.That(pages[$"{DemoSuite}/index.md"]).Contains("## Dependencies");
    }

    /// <summary>Verifies <see cref="ZensicalPagePlanner"/> argument validation, empty metadata, budget fallback, and unknown layout fallback.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task ZensicalPagePlannerValidatesArgumentsAndHandlesBudgetFallbacks()
    {
        var empty = new MetadataGrouper().Group((ApiType[])[], [], MetadataGroupingOptions.Default);
        await Assert.That(ZensicalPagePlanner.EstimatePageCount(empty, ZensicalEmitterOptions.Default)).IsEqualTo(0);

        var (types, graphs) = BuildRichCatalog();
        var grouped = new MetadataGrouper().Group(types, graphs, MetadataGroupingOptions.Default);

        var tightBudgetOptions = ZensicalEmitterOptions.Default with { Layout = (ZensicalPageLayout)UnknownEnumValue, MaxPages = SinglePageBudget };
        await Assert.That(ZensicalPagePlanner.ResolveLayout(grouped, tightBudgetOptions)).IsEqualTo(ZensicalPageLayout.PackagePages);

        var hybridOptions = ZensicalEmitterOptions.Default with { Layout = ZensicalPageLayout.MemberPages, MinimumMembersForSeparatePages = HighMemberThreshold };
        var hybridPages = new Dictionary<string, string>(StringComparer.Ordinal);
        var hybridCount = await new ZensicalDocumentationEmitter(hybridOptions).EmitGroupedAsync(
            grouped,
            new CallbackPageSink((p, b) => hybridPages[p] = Encoding.UTF8.GetString(b)),
            CancellationToken.None);
        await Assert.That(hybridCount).IsEqualTo(ZensicalPagePlanner.EstimatePageCount(grouped, hybridOptions));

        await Assert.That(static () => ZensicalPagePlanner.EstimatePageCount(null!, ZensicalEmitterOptions.Default)).Throws<ArgumentNullException>();
        await Assert.That(() => ZensicalPagePlanner.EstimatePageCount(grouped, null!)).Throws<ArgumentNullException>();
        await Assert.That(static () => ZensicalPagePlanner.EstimatePageCount(null!, ZensicalPageLayout.TypePages, 0)).Throws<ArgumentNullException>();
        await Assert.That(() => ZensicalPagePlanner.EstimatePageCount(grouped, ZensicalPageLayout.TypePages, -1)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(static () => ZensicalPagePlanner.ResolveLayout(null!, ZensicalEmitterOptions.Default)).Throws<ArgumentNullException>();
        await Assert.That(() => ZensicalPagePlanner.ResolveLayout(grouped, null!)).Throws<ArgumentNullException>();
        await Assert.That(() => ZensicalPagePlanner.ResolveLayout(grouped, ZensicalEmitterOptions.Default with { MaxPages = 0 })).Throws<ArgumentOutOfRangeException>();
    }

    /// <summary>Verifies <see cref="NavigationGraphBuilder"/> handles empty metadata, global namespaces, and every type kind.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task NavigationGraphBuilderClassifiesAllTypeKindsAndEmptyCatalogs()
    {
        var builder = new NavigationGraphBuilder(ZensicalEmitterOptions.Default);
        var emptyGrouped = new MetadataGrouper().Group((ApiType[])[], [], MetadataGroupingOptions.Default);
        await Assert.That(builder.BuildGrouped(emptyGrouped).Packages).IsEmpty();

        const string NavPkg = "NavPkg";
        const string NavNs = "Ns";
        ApiType[] allKinds =
        [
            TestData.ObjectType("T:GlobalClass", ApiObjectKind.Class, NavPkg) with { Name = "GlobalClass", Namespace = string.Empty },
            TestData.ObjectType("T:Ns.DemoStruct", ApiObjectKind.Struct, NavPkg) with { Name = "DemoStruct", Namespace = NavNs },
            TestData.ObjectType("T:Ns.IDemo", ApiObjectKind.Interface, NavPkg) with { Name = "IDemo", Namespace = NavNs },
            TestData.ObjectType("T:Ns.DemoRecord", ApiObjectKind.Record, NavPkg) with { Name = "DemoRecord", Namespace = NavNs },
            TestData.ObjectType("T:Ns.DemoRecordStruct", ApiObjectKind.RecordStruct, NavPkg) with { Name = "DemoRecordStruct", Namespace = NavNs },
            TestData.EnumType("T:Ns.DemoEnum", NavPkg) with { Name = "DemoEnum", Namespace = NavNs },
            TestData.DelegateType("T:Ns.DemoDelegate", NavPkg) with { Name = "DemoDelegate", Namespace = NavNs },
            ApiUnionType.Empty with { Name = "DemoUnion", FullName = "Ns.DemoUnion", Uid = "T:Ns.DemoUnion", Namespace = NavNs, AssemblyName = NavPkg },
        ];

        var graph = builder.Build(allKinds);
        await Assert.That(graph.Packages).HasSingleItem();
        await Assert.That(static () => new NavigationGraphBuilder(null!)).Throws<ArgumentNullException>();
        await Assert.That(() => builder.Build(null!)).Throws<ArgumentNullException>();
        await Assert.That(() => builder.BuildGrouped(null!)).Throws<ArgumentNullException>();
    }

    /// <summary>Verifies internal Zensical resolvers and path/text helpers cover edge cases cleanly.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task InternalResolversAndTextHelpersHandleAllEdgeBranches()
    {
        await Assert.That(ZensicalEmitterOptions.DefaultMicrosoftLearnBaseUrl).Contains("learn.microsoft.com");
        await Assert.That(ZensicalCatalogIndexes.Build([])).IsSameReferenceAs(ZensicalCatalogIndexes.Empty);
        await Assert.That(ZensicalCatalogIndexes.Wrap(CatalogIndexes.Empty)).IsSameReferenceAs(ZensicalCatalogIndexes.Empty);

        var demoType = TestData.ObjectType(SampleUid, "Demo") with { Name = SampleName, Namespace = "Demo", IsObsolete = true };
        var emittedSet = ZensicalDocumentationEmitter.BuildEmittedUidSet([demoType], ZensicalEmitterOptions.Default);
        await Assert.That(emittedSet.Contains(SampleUid)).IsTrue();

        var frozenResolver = new ZensicalCrefResolver(emittedSet, ZensicalEmitterOptions.Default);
        var hashResolver = new ZensicalCrefResolver(new HashSet<string>([SampleUid], StringComparer.Ordinal), ZensicalEmitterOptions.Default);
        const string FallbackLabel = "Fallback";
        await Assert.That(frozenResolver.Render(null!, FallbackLabel)).IsEqualTo("`Fallback`");
        await Assert.That(frozenResolver.Render(string.Empty, FallbackLabel)).IsEqualTo("`Fallback`");
        await Assert.That(frozenResolver.Render("!:TItem", "TItem")).IsEqualTo("`TItem`");
        await Assert.That(frozenResolver.Render(SampleUid, SampleName)).IsEqualTo($"[{SampleName}][{SampleUid}]");
        await Assert.That(hashResolver.Render(SampleUid, SampleName)).IsEqualTo($"[{SampleName}][{SampleUid}]");

        var longBclUid = $"System.{new string('A', LongBclTypeLength)}`1";
        await Assert.That(hashResolver.Render(longBclUid, "LongType")).Contains("https://learn.microsoft.com/dotnet/api/system.");
        await Assert.That(hashResolver.Render("CustomBareType", "CustomBareType")).IsEqualTo("`CustomBareType`");
        await Assert.That(CrossLinkRouter.Format(new("Anon", null!), ZensicalEmitterOptions.Default)).IsEqualTo("`Anon`");

        await Assert.That(PackageRouter.ResolveFolder("Demo", [new("Folder", string.Empty)])).IsNull();
        await Assert.That(UidNormaliser.Normalise(string.Empty)).IsEmpty();
        await Assert.That(UidNormaliser.Normalise("A")).IsEqualTo("A");
        await Assert.That(UidNormaliser.Normalise("T:Broken{Unclosed")).IsEqualTo("T:Broken{Unclosed");
        await Assert.That(UidNormaliser.Normalise("T:Array{`0}[]")).IsEqualTo("T:Array{`0}[]");
        await Assert.That(UidNormaliser.Normalise("T:Empty{}")).IsEqualTo("T:Empty{}");
        await Assert.That(UidNormaliser.Normalise("T:Nested{System.Func{`0,`1},`2}")).IsEqualTo("T:Nested`2");

        await Assert.That(ZensicalEmitterHelpers.FormatPathTypeName(PlainName, 0)).IsEqualTo(PlainName);
        await Assert.That(ZensicalEmitterHelpers.FormatPathTypeName("Box", 1)).IsEqualTo("Box{T}");
        await Assert.That(ZensicalEmitterHelpers.FormatMermaidTypeName(PlainName, 0)).IsEqualTo(PlainName);
        await Assert.That(ZensicalEmitterHelpers.FormatMermaidTypeName("Pair", ArityTwo)).IsEqualTo("Pair~T1,T2~");
        await Assert.That(ZensicalEmitterHelpers.EscapeMermaidText("NoAngles")).IsEqualTo("NoAngles");
        await Assert.That(ZensicalEmitterHelpers.EscapeMermaidText("Map<int, List<string>>")).IsEqualTo("Map~int, List~string~~");
        await Assert.That(ZensicalEmitterHelpers.EscapeTableCell("a\rb|c")).IsEqualTo("a b\\|c");
        await Assert.That(ZensicalEmitterHelpers.FirstParagraphAsSingleLine(string.Empty, escapePipes: true)).IsEmpty();
        await Assert.That(ZensicalEmitterHelpers.FirstParagraphAsSingleLine("line1\r\nline2|pipe\n\npara2", escapePipes: true)).IsEqualTo("line1  line2\\|pipe");

        var slugBuilder = new AnchorSlugBuilder();
        const string DupName = "dup";
        await Assert.That(slugBuilder.AllocateNamespace(DupName)).IsEqualTo("ns-dup");
        await Assert.That(slugBuilder.AllocateNamespace(DupName)).IsEqualTo("ns-dup-2");
        await Assert.That(slugBuilder.AllocateNamespace(DupName)).IsEqualTo("ns-dup-3");
    }

    /// <summary>Verifies <see cref="InlineMemberRenderer"/>, <see cref="PageFrontmatter"/>, and member/type emitters cover edge branches.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task EmittersAndFrontmatterCoverRemainingBranches()
    {
        await Assert.That(InlineMemberRenderer.CategoryTitle((ApiMemberKind)UnknownEnumValue)).IsEqualTo("Members");
        var wordSummary = BuildRepeatedWords("word", LongSummaryWordCount);
        var unbrokenSummary = new string('x', UnbrokenSummaryCharCount);
        await Assert.That(InlineMemberRenderer.FormatOneLineSummary(wordSummary)).EndsWith("...");
        await Assert.That(InlineMemberRenderer.FormatOneLineSummary(unbrokenSummary)).EndsWith("...");

        var hashSb = new StringBuilder();
        InlineMemberRenderer.AppendHeadingHashes(hashSb, DeepHeadingLevel);
        await Assert.That(hashSb.ToString()).IsEqualTo("###### ");

        var routedOptions = new ZensicalEmitterOptions([new("Suite", "Demo")], IncludeInSearch: false);
        var unroutedOptions = new ZensicalEmitterOptions([new("Other", "Unmatched")]);
        var globalClass = BuildGlobalExhaustiveClass();
        var emptyCategory = new ApiMemberKindGroup(ApiMemberKind.Method, []);
        var scope = new InlineRenderScope(new(), new(), ZensicalEmitterOptions.Default, ZensicalCatalogIndexes.Empty);
        InlineMemberRenderer.AppendInlineCategory(hashSb, globalClass, in emptyCategory, string.Empty, 1, in scope);

        var richMember = BuildExhaustiveMember(GlobalWidgetUid, GlobalWidgetName);
        var secondOverload = richMember with
        {
            Uid = "M:GlobalWidget.Execute(System.String)",
            Signature = "public string Execute(string name = \"quoted\")",
            Kind = ApiMemberKind.EnumValue,
            IsObsolete = true,
            ObsoleteMessage = "Custom member message.",
            ReturnType = new("string", StringUid),
            Documentation = richMember.Documentation with { Returns = string.Empty },
        };

        var memberMarkdown = MemberPageEmitter.Render(globalClass, ExecuteName, [secondOverload, richMember], routedOptions);
        await Assert.That(memberMarkdown).Contains("## Overloads");
        await Assert.That(memberMarkdown).Contains("!!! note \"Inherited documentation\"");

        var unknownKindMember = richMember with { Kind = (ApiMemberKind)UnknownEnumValue };
        await Assert.That(MemberPageEmitter.Render(globalClass, ExecuteName, [unknownKindMember], unroutedOptions)).Contains("# GlobalWidget.Execute member");

        var quotedProperty = richMember with { Name = "Quote\"Prop", Kind = ApiMemberKind.Property };
        var kindPageBuilder = new StringBuilder();
        var kindGroup = new ApiMemberKindGroup(ApiMemberKind.Property, [new("Quote\"Prop", ApiMemberKind.Property, [quotedProperty, secondOverload])]);
        MemberKindPageEmitter.BuildPage(kindPageBuilder, globalClass, in kindGroup, new(), unroutedOptions with { InlineMemberStyle = ZensicalInlineMemberStyle.Collapsible });
        await Assert.That(kindPageBuilder.ToString()).Contains("\\\"");
        await Assert.That(MemberKindPageEmitter.PathFor(globalClass, ApiMemberKind.Method, unroutedOptions)).IsEqualTo("_global/GlobalWidget/Methods.md");
        await Assert.That(MemberPageEmitter.PathFor(globalClass, ExecuteName, unroutedOptions)).IsEqualTo("_global/GlobalWidget/Execute.md");
        TypePageEmitter.AppendInheritedMembers(kindPageBuilder, ["X", "BareInherited", "M:System.Object.ToString"], unroutedOptions);
        await Assert.That(TypePageEmitter.Render(globalClass, unroutedOptions)).Contains("`public abstract sealed`");

        var anchorSb = new StringBuilder();
        PageFrontmatter.AppendUidAnchorLine(anchorSb, null);
        PageFrontmatter.AppendUidAnchorLine(anchorSb, string.Empty);
        await Assert.That(anchorSb.Length).IsEqualTo(0);
        await Assert.That(PageFrontmatter.ForMember(globalClass, secondOverload, [secondOverload], routedOptions)).Contains("kind/enum-value");
        await Assert.That(PageFrontmatter.ForMember(globalClass, unknownKindMember, [unknownKindMember], routedOptions)).Contains("kind/member");
        await Assert.That(static () => new ZensicalCrefResolver((FrozenSet<string>)null!, ZensicalEmitterOptions.Default)).Throws<ArgumentNullException>();
        await Assert.That(static () => new ZensicalCrefResolver((HashSet<string>)null!, ZensicalEmitterOptions.Default)).Throws<ArgumentNullException>();
        await Assert.That(static () => new ZensicalDocumentationEmitter(null!)).Throws<ArgumentNullException>();
    }

    /// <summary>Collapsible multi-overload groups label overloads in bold so no heading level is skipped inside the block.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task CollapsibleOverloadGroupLabelsOverloadsWithoutHeadings()
    {
        var globalClass = BuildGlobalExhaustiveClass();
        var first = BuildExhaustiveMember(GlobalWidgetUid, GlobalWidgetName);
        var second = first with { Uid = "M:GlobalWidget.Execute(System.String)" };
        var group = new ApiMemberKindGroup(ApiMemberKind.Method, [new(ExecuteName, ApiMemberKind.Method, [first, second])]);
        var options = new ZensicalEmitterOptions([new("Other", "Unmatched")]) { InlineMemberStyle = ZensicalInlineMemberStyle.Collapsible };

        var builder = new StringBuilder();
        MemberKindPageEmitter.BuildPage(builder, globalClass, in group, new(), options);
        var markdown = builder.ToString();

        await Assert.That(markdown).Contains("    **1. Overload**");
        await Assert.That(markdown).Contains("    **2. Overload**");
        await Assert.That(markdown).DoesNotContain("######");
    }

    /// <summary>Repeats <paramref name="word"/> separated by spaces without LINQ.</summary>
    /// <param name="word">Word to repeat.</param>
    /// <param name="count">Repeat count.</param>
    /// <returns>Space-joined string.</returns>
    private static string BuildRepeatedWords(string word, int count)
    {
        var parts = new string[count];
        Array.Fill(parts, word);
        return string.Join(' ', parts);
    }

    /// <summary>Builds a global-namespace abstract-sealed class exercising type/frontmatter edge metadata.</summary>
    /// <returns>Configured <see cref="ApiObjectType"/>.</returns>
    private static ApiObjectType BuildGlobalExhaustiveClass() =>
        TestData.ObjectType(GlobalWidgetUid, "Demo") with
        {
            Name = GlobalWidgetName,
            Namespace = string.Empty,
            IsAbstract = true,
            IsSealed = true,
            IsObsolete = true,
            ObsoleteMessage = null,
            SourceUrl = "https://example.test/GlobalWidget.cs",
            AppliesTo = [Net10, Net11],
            Documentation = ApiDocumentation.Empty with
            {
                InheritedFrom = "T:Demo.IBase",
                Remarks = "Type remarks.",
                Examples = ["```csharp\nnew GlobalWidget();\n```"],
                SeeAlso = ["T:Demo.Other", "BareTypeRef"],
            },
            Attributes =
            [
                new("NullableContext", "T:System.Runtime.CompilerServices.NullableContextAttribute", string.Empty, []),
                new("Obsolete", "T:System.ObsoleteAttribute", string.Empty, [new(null, "\"msg\""), new("DiagnosticId", "\"SYSLIB0001\"")]),
            ],
        };

    /// <summary>Builds a rich multi-kind API catalog and package dependency graph for layout testing.</summary>
    /// <returns>Types and package dependency graphs.</returns>
    private static (ApiType[] Types, ApiPackageGraph[] Graphs) BuildRichCatalog()
    {
        var baseRef = new ApiTypeReference(BaseWidgetName, BaseWidgetUid);
        var coreTypes = BuildCoreCatalogTypes(baseRef);
        var extraTypes = BuildExtraCatalogTypes(baseRef);
        ApiPackageGraph[] graphs =
        [
            new(DemoSuite, PackageVersion, Net10, [DemoCore, DemoExtra], []),
            new(DemoSuite, PackageVersion, Net11, [DemoCore, DemoExtra], [new("Newtonsoft.Json", "13.0.3")]) { RuntimeIdentifier = "linux-x64" },
            new(DemoSuite, PackageVersion, "net10.0-windows", [DemoCore], []),
        ];

        return ([.. coreTypes, .. extraTypes], graphs);
    }

    /// <summary>Builds object, derived, and extension container types in <c>Demo.Core</c>.</summary>
    /// <param name="baseRef">Reference to the base widget type.</param>
    /// <returns>Core types.</returns>
    private static ApiType[] BuildCoreCatalogTypes(ApiTypeReference baseRef)
    {
        var primaryMember = BuildExhaustiveMember(BaseWidgetUid, BaseWidgetName);
        var staticOverload = primaryMember with
        {
            Uid = "M:Demo.Core.BaseWidget.Execute(System.Int32)",
            Signature = "public static void Execute(int count)",
            IsStatic = true,
            Parameters = [new("count", new("int", IntUid), false, false, false, false, false, null)],
        };
        var baseClass = TestData.ObjectType(BaseWidgetUid, DemoCore) with
        {
            Name = BaseWidgetName,
            FullName = "Demo.Core.BaseWidget",
            Namespace = DemoCore,
            IsAbstract = true,
            AppliesTo = [Net10, Net11],
            SourceUrl = "https://example.test/BaseWidget.cs",
            Documentation = ApiDocumentation.Empty with
            {
                Summary = "Base widget summary.\r\nSecond line.\n\nSecond paragraph.",
                Remarks = "Important remarks.\r\n\r\nAnother paragraph.",
                Examples = ["```csharp\nvar x = 1;\n```"],
                SeeAlso = [DerivedWidgetUid, "UnprefixedSeeAlso"],
            },
            Members = [primaryMember, staticOverload],
        };

        var derivedClass = TestData.ObjectType(DerivedWidgetUid, DemoCore) with
        {
            Name = "DerivedWidget",
            FullName = "Demo.Core.DerivedWidget",
            Namespace = DemoCore,
            Arity = 1,
            TypeParameters = ["T"],
            IsSealed = true,
            BaseType = baseRef,
            Interfaces = [new("Ns.IWidget<T>", "T:Demo.Core.IWidget`1"), new(".<Anon>", "T:Anon")],
            Members =
            [
                primaryMember with { Name = ".ctor", Uid = "M:Demo.Core.DerivedWidget.#ctor", Kind = ApiMemberKind.Constructor },
                primaryMember with { Name = "TagField", Uid = "F:Demo.Core.DerivedWidget.TagField", Kind = ApiMemberKind.Field },
                primaryMember with { Name = "op_Equality", Uid = "M:Demo.Core.DerivedWidget.op_Equality", Kind = ApiMemberKind.Operator },
                primaryMember with { Name = "Changed", Uid = "E:Demo.Core.DerivedWidget.Changed", Kind = ApiMemberKind.Event },
            ],
            ExtensionBlocks = [new("widget", baseRef, [BuildExhaustiveMember(DerivedWidgetUid, "DerivedWidget") with { Name = "BlockProp", Kind = ApiMemberKind.Property }])],
        };

        return [baseClass, derivedClass, BuildExtensionHelperType(primaryMember, baseRef)];
    }

    /// <summary>Builds a static extension-method container targeting <paramref name="baseRef"/>.</summary>
    /// <param name="templateMember">Template member record.</param>
    /// <param name="baseRef">Target type reference.</param>
    /// <returns>Static extension helper type.</returns>
    private static ApiObjectType BuildExtensionHelperType(ApiMember templateMember, ApiTypeReference baseRef)
    {
        var extMember = templateMember with
        {
            Name = "ExtendBase",
            Uid = "M:Demo.Core.WidgetExtensions.ExtendBase(Demo.Core.BaseWidget)",
            IsStatic = true,
            IsExtension = true,
            Parameters = [new("target", baseRef, false, false, false, false, false, null)],
        };
        return TestData.ObjectType("T:Demo.Core.WidgetExtensions", DemoCore) with
        {
            Name = "WidgetExtensions",
            FullName = "Demo.Core.WidgetExtensions",
            Namespace = DemoCore,
            IsStatic = true,
            Members = [extMember],
        };
    }

    /// <summary>Builds enum, delegate, and union types in <c>Demo.Extra</c>.</summary>
    /// <param name="baseRef">Reference to the base widget type.</param>
    /// <returns>Extra types.</returns>
    private static ApiType[] BuildExtraCatalogTypes(ApiTypeReference baseRef)
    {
        var documentedEnum = TestData.EnumType("T:Demo.Extra.WidgetMode", DemoExtra) with
        {
            Name = "WidgetMode",
            FullName = "Demo.Extra.WidgetMode",
            Namespace = DemoExtra,
            Values =
            [
                new("Fast", "F:Demo.Extra.WidgetMode.Fast", "0", ApiDocumentation.Empty with { Summary = "Fast\nmode." }, null),
                new("Safe", "F:Demo.Extra.WidgetMode.Safe", "1", ApiDocumentation.Empty, null),
            ],
        };

        var emptyEnum = TestData.EnumType("T:Demo.Extra.EmptyEnum", DemoExtra) with { Name = "EmptyEnum", Namespace = DemoExtra };
        var richDelegate = TestData.DelegateType("T:Demo.Extra.WidgetCallback", DemoExtra) with
        {
            Name = "WidgetCallback",
            Namespace = DemoExtra,
            Invoke = new("void WidgetCallback(int code)", null, [new("code", new("int", IntUid), false, false, false, false, false, null)], []),
        };
        var bareDelegate = TestData.DelegateType("T:Demo.Extra.BareCallback", DemoExtra) with { Name = "BareCallback", Namespace = DemoExtra };

        var unionWithCases = ApiUnionType.Empty with
        {
            Name = "WidgetResult",
            FullName = "Demo.Extra.WidgetResult",
            Uid = "T:Demo.Extra.WidgetResult",
            Namespace = DemoExtra,
            Arity = 1,
            IsSealed = true,
            AssemblyName = DemoExtra,
            Documentation = ApiDocumentation.Empty with { Summary = "Union result." },
            Cases = [baseRef, new("System.String", StringUid)],
            TypeParameters = ["T"],
        };
        var unionWithoutCases = unionWithCases with { Name = "EmptyUnion", FullName = "Demo.Extra.EmptyUnion", Uid = "T:Demo.Extra.EmptyUnion", Arity = 0, Cases = [] };
        var demoStruct = TestData.ObjectType("T:Demo.Extra.ValStruct", ApiObjectKind.Struct, DemoExtra) with
        {
            Name = "ValStruct",
            Namespace = DemoExtra,
            Interfaces = [new(nameof(IDisposable), "T:System.IDisposable")],
        };
        var demoIface = TestData.ObjectType("T:Demo.Extra.IService", ApiObjectKind.Interface, DemoExtra) with { Name = "IService", Namespace = DemoExtra };
        var demoRecord = TestData.ObjectType("T:Demo.Extra.RecType", ApiObjectKind.Record, DemoExtra) with { Name = "RecType", Namespace = DemoExtra };
        var demoRecStruct = TestData.ObjectType("T:Demo.Extra.RecStruct", ApiObjectKind.RecordStruct, DemoExtra) with { Name = "RecStruct", Namespace = DemoExtra };
        return [documentedEnum, emptyEnum, richDelegate, bareDelegate, unionWithCases, unionWithoutCases, demoStruct, demoIface, demoRecord, demoRecStruct];
    }

    /// <summary>Builds a method member populated with every parameter modifier, type parameter, and documentation section.</summary>
    /// <param name="containingTypeUid">Declaring type UID.</param>
    /// <param name="containingTypeName">Declaring type simple name.</param>
    /// <returns>Populated <see cref="ApiMember"/>.</returns>
    private static ApiMember BuildExhaustiveMember(string containingTypeUid, string containingTypeName) =>
        new(
            Name: ExecuteName,
            Uid: $"{containingTypeUid.Replace("T:", "M:", StringComparison.Ordinal)}.{ExecuteName}",
            Kind: ApiMemberKind.Method,
            IsStatic: false,
            IsExtension: false,
            IsRequired: false,
            IsVirtual: true,
            IsOverride: false,
            IsAbstract: false,
            IsSealed: false,
            Signature: "public virtual int Execute<TReq, TUnused>(in int a, out int b, ref int c, int opt = 1, params string[] rest)",
            Parameters:
            [
                new("a", new("int", IntUid), false, false, true, false, false, null),
                new("b", new("int", IntUid), false, false, false, true, false, null),
                new("c", new("int", IntUid), false, false, false, false, true, null),
                new("opt", new("int", IntUid), true, false, false, false, false, "1"),
                new("optNoDefault", new("int", IntUid), true, false, false, false, false, null),
                new("rest", new("string[]", "T:System.String[]"), false, true, false, false, false, null),
            ],
            TypeParameters: ["TReq", "TUnused"],
            ReturnType: new("int", IntUid),
            ContainingTypeUid: containingTypeUid,
            ContainingTypeName: containingTypeName,
            SourceUrl: "https://example.test/Execute.cs",
            Documentation: new(
                Summary: "Executes the operation.\r\nWith details.",
                Remarks: "Detailed member remarks.\r\n\r\nSecond paragraph.",
                Returns: "Status code.",
                Value: "Computed value.",
                Examples: ["```csharp\nExecute();\n```"],
                Parameters: [new("a", "Input value.")],
                TypeParameters: [new("TReq", "Request type.")],
                Exceptions: [new("T:System.ArgumentException", "Invalid input."), new("BareException", "Other failure.")],
                SeeAlso: [IntUid, "BareSeeAlso"],
                InheritedFrom: "M:Demo.IBase.Execute"),
            IsObsolete: true,
            ObsoleteMessage: null,
            Attributes: [new("CLSCompliant", "T:System.CLSCompliantAttribute", string.Empty, [new(null, "false")])]);
}
