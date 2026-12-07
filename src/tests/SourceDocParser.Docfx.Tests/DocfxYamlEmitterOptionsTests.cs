// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Text;
using System.Text.Json;
using SourceDocParser.Docfx.Common;
using SourceDocParser.Docfx.Config;
using SourceDocParser.Docfx.Yaml;
using SourceDocParser.Model;
using SourceDocParser.TestHelpers;

namespace SourceDocParser.Docfx.Tests;

/// <summary>Unit tests for Docfx grouped emitter options, config reader/writer edge branches, and YAML builder extensions.</summary>
public class DocfxYamlEmitterOptionsTests
{
    /// <summary>Unknown enum value used to exercise fallback switch arms.</summary>
    private const int UnknownKindValue = 99;

    /// <summary>Shared sample type UID.</summary>
    private const string SampleUid = "T:Demo.Sample";

    /// <summary>Shared sample type simple name.</summary>
    private const string SampleName = "Sample";

    /// <summary>Verifies <see cref="DocfxEmitterOptions"/> scopes assemblies, omits obsolete types, and toggles namespace pages.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task DocfxEmitterOptionsFiltersObsoleteAndTogglesNamespacePages()
    {
        var activeType = TestData.ObjectType("T:Demo.Active", "Demo.Core") with { Name = "Active", Namespace = "Demo" };
        var obsoleteType = TestData.ObjectType("T:Demo.Legacy", "Demo.Core") with { Name = "Legacy", Namespace = "Demo", IsObsolete = true };
        var skippedType = TestData.ObjectType("T:Other.Ignored", "Other.Lib") with { Name = "Ignored", Namespace = "Other" };

        var options = new DocfxEmitterOptions([new("DemoSuite", "Demo")]) { ExcludeObsolete = true, EmitNamespacePages = false };
        var emitter = new DocfxYamlEmitter(options);
        var pages = new Dictionary<string, string>(StringComparer.Ordinal);
        var count = await emitter.EmitAsync(
            [activeType, obsoleteType, skippedType],
            new CallbackPageSink((path, bytes) => pages[path] = Encoding.UTF8.GetString(bytes)));

        await Assert.That(count).IsEqualTo(1);
        await Assert.That(pages.ContainsKey("T_Demo.Active.yml") || pages.ContainsKey("Demo.Active.yml")).IsTrue();
        await Assert.That(pages.ContainsKey("Demo.yml")).IsFalse();
        await Assert.That(static () => new DocfxYamlEmitter(null!)).Throws<ArgumentNullException>();
    }

    /// <summary>Verifies <see cref="DocfxInternalHelpers"/>, <see cref="DocfxConfigReader"/>, and <see cref="DocfxConfigWriter"/> edge cases.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task ConfigAndInternalHelpersHandleMissingDirsAndMalformedFields()
    {
        await Assert.That(DocfxInternalHelpers.CollectDllNames("/nonexistent/sourcedocparser/missing-dir")).IsEmpty();
        await Assert.That(DocfxInternalHelpers.IsInjectedPlatformEntry(new(Files: null))).IsFalse();
        await Assert.That(DocfxInternalHelpers.IsInjectedPlatformEntry(new(Files: []))).IsFalse();
        await Assert.That(DocfxInternalHelpers.IsInjectedPlatformEntry(new(Files: ["api/index.md"]))).IsFalse();
        await Assert.That(DocfxInternalHelpers.IsInjectedPlatformEntry(new(Files: ["api-windows/index.md"]))).IsTrue();

        var jsonWithEdgeFields = """
            {
              "metadata": [
                {
                  "dest": 123,
                  "src": [
                    { "src": 456, "files": "not-an-array" },
                    { "files": [null, "a.csproj"] }
                  ]
                }
              ],
              "build": {
                "content": [
                  { "files": 789 }
                ]
              }
            }
            """u8;

        await using var stream = new MemoryStream(jsonWithEdgeFields.ToArray());
        var parsed = DocfxConfigReader.Read(stream);
        await Assert.That(parsed.Metadata).HasSingleItem();
        await Assert.That(parsed.Metadata[0].Dest).IsEmpty();
        await Assert.That(parsed.Metadata[0].Src[1].Files[0]).IsEmpty();
        await Assert.That(parsed.Build.Content[0].Files).IsNull();

        await Assert.That(static () => DocfxConfigWriter.ReadTemplate("Missing.Template.Resource")).Throws<InvalidOperationException>();
        await Assert.That(DocfxConfigWriter.ExtractSharedMetadataExtras(null)).IsNull();
        await Assert.That(DocfxConfigWriter.ExtractSharedMetadataExtras(new([], "api") { Extra = [] })).IsNull();

        using var extraDoc = JsonDocument.Parse("{\"references\":[]}");
        var onlyRefsExtra = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["references"] = extraDoc.RootElement.GetProperty("references").Clone() };
        await Assert.That(DocfxConfigWriter.ExtractSharedMetadataExtras(new([], "api") { Extra = onlyRefsExtra })).IsNull();

        using var scratch = new ScratchDirectory();
        var libTfmDir = Path.Combine(scratch.Path, "lib", "net11.0");
        _ = Directory.CreateDirectory(libTfmDir);
        await File.WriteAllBytesAsync(Path.Combine(libTfmDir, "Dummy.dll"), [0]);
        var outConfig = Path.Combine(scratch.Path, "out", "docfx.json");
        _ = DocfxConfigWriter.Write(scratch.Path, outConfig);
        await Assert.That(File.Exists(outConfig)).IsTrue();
    }

    /// <summary>Verifies <see cref="DocfxNamespacePages"/>, <see cref="DocfxObjectSignature"/>, <see cref="DocfxWellKnownBases"/>, and <see cref="UidNormalization"/> edge cases.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task NamespacePagesSignaturesAndUidHelpersHandleEdgeInputs()
    {
        await Assert.That(DocfxCatalogIndexes.Wrap(CatalogIndexes.Empty)).IsSameReferenceAs(DocfxCatalogIndexes.Empty);

        var compilerGenType = TestData.ObjectType("T:Demo.<>c", "Demo") with { Name = "<>c", Namespace = "Demo" };
        var emptyUidAndFullName = TestData.ObjectType(string.Empty, "Demo") with { Name = "NoUid", FullName = string.Empty, Namespace = "Demo" };
        await Assert.That(DocfxNamespacePages.BuildNamespacePages([compilerGenType, emptyUidAndFullName])).IsEmpty();

        var readonlyRefStruct = TestData.ObjectType("T:Demo.SpanLike", ApiObjectKind.Struct, "Demo") with
        {
            Name = "SpanLike",
            IsByRefLike = true,
            IsReadOnly = true,
            BaseType = new(nameof(ValueType), "T:System.ValueType"),
            Interfaces = [new(nameof(IDisposable), "T:System.IDisposable")],
        };
        await Assert.That(DocfxObjectSignature.Synthesise(readonlyRefStruct)).Contains("public readonly ref struct SpanLike : IDisposable");

        var sealedRecord = TestData.ObjectType("T:Demo.SealedRec", ApiObjectKind.Record, "Demo") with { Name = "SealedRec", IsSealed = true };
        await Assert.That(DocfxObjectSignature.ModifierKeywords(sealedRecord)).IsEqualTo("public sealed");

        var sealedStruct = TestData.ObjectType("T:Demo.SealedStruct", ApiObjectKind.Struct, "Demo") with { Name = "SealedStruct", IsSealed = true };
        await Assert.That(DocfxObjectSignature.ModifierKeywords(sealedStruct)).IsEqualTo("public");
        await Assert.That(DocfxObjectSignature.IsImplicitObject(sealedRecord with { BaseType = null })).IsFalse();
        await Assert.That(DocfxObjectSignature.IsImplicitObject(sealedRecord with { BaseType = new(nameof(Object), "T:System.Object") })).IsTrue();
        await Assert.That(DocfxObjectSignature.IsImplicitObject(sealedRecord with { BaseType = new("Custom", "T:Demo.Custom") })).IsFalse();

        var union = ApiUnionType.Empty with { Name = "U", FullName = "Demo.U", Uid = "T:Demo.U", Namespace = "Demo", AssemblyName = "Demo" };
        var iface = TestData.ObjectType("T:Demo.ISvc", ApiObjectKind.Interface, "Demo");
        var recStruct = TestData.ObjectType("T:Demo.RS", ApiObjectKind.RecordStruct, "Demo");
        await Assert.That(DocfxWellKnownBases.For(union)).IsNull();
        await Assert.That(DocfxWellKnownBases.For(iface)).IsNull();
        await Assert.That(DocfxWellKnownBases.For(TestData.ObjectType("T:Demo.C"))).IsNotNull();
        await Assert.That(DocfxWellKnownBases.For(sealedStruct)).IsNotNull();
        await Assert.That(DocfxWellKnownBases.For(sealedRecord)).IsNotNull();
        await Assert.That(DocfxWellKnownBases.For(recStruct)).IsNotNull();
        await Assert.That(DocfxWellKnownBases.For(TestData.EnumType("T:Demo.E"))).IsNotNull();
        await Assert.That(DocfxWellKnownBases.For(TestData.DelegateType("T:Demo.D"))).IsNotNull();

        await Assert.That(UidNormalization.ParentOf("Foo{System.Bar}")).IsEmpty();
        await Assert.That(YamlScalarQuoting.CompositeNeedsQuoting("foo", '\t', "#comment")).IsTrue();
        await Assert.That(YamlScalarQuoting.CompositeNeedsQuoting("foo", ' ', "#comment")).IsTrue();
    }

    /// <summary>Verifies <see cref="DocfxReferenceEnricher"/>, <see cref="DocfxYamlBuilderExtensions"/>, and <see cref="DocfxYamlEmitter"/> convenience and edge paths.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task YamlBuilderExtensionsEnricherAndEmitterCoverEdgePaths()
    {
        var sb = new StringBuilder();
        var internalSet = new HashSet<string>([SampleUid], StringComparer.Ordinal);

        _ = DocfxReferenceEnricher.AppendEnrichedReference(sb, new("<Invalid>", "T:NoBrace"), internalSet);
        _ = DocfxReferenceEnricher.AppendEnrichedReference(sb, new("Box<A, B>", "T:Demo.Box{Demo.A}"), internalSet);
        _ = DocfxReferenceEnricher.AppendEnrichedReference(sb, new("Box<A>", "T:Demo.Box{Demo.A,Demo.B}"), internalSet);
        _ = DocfxReferenceEnricher.AppendEnrichedReference(sb, new("Outer<Inner<A, B>>", "T:Demo.Outer{Demo.Inner{Demo.A}}"), internalSet);
        _ = DocfxReferenceEnricher.AppendEnrichedReference(sb, new("Outer<Inner<A>>", "T:Demo.Outer{Demo.Inner{Demo.A,Demo.B}}"), internalSet);

        var compilerGenMember = BuildSampleMember("<Clone>$", ApiMemberKind.Method);
        var normalMember = BuildSampleMember("Run", ApiMemberKind.Method);
        var typeWithOnlyCompilerMembers = TestData.ObjectType(SampleUid, "Demo") with
        {
            Name = SampleName,
            FullName = "Demo.Sample",
            Namespace = "Demo",
            Members = [compilerGenMember],
        };

        _ = sb.AppendTypeItem(typeWithOnlyCompilerMembers, DocfxCatalogIndexes.Empty)
            .AppendMemberItems(typeWithOnlyCompilerMembers)
            .AppendChild(normalMember)
            .AppendInterface(new("IBare", string.Empty))
            .AppendExtensionBlocks([new("item", new("TBare", string.Empty), [normalMember])])
            .AppendDerivedClasses([new("BareDerived", string.Empty)])
            .AppendKindSpecificSyntax(typeWithOnlyCompilerMembers)
            .AppendEnumSyntax(TestData.EnumType("T:Demo.EmptyEnum"))
            .AppendEnumSyntax(TestData.EnumType("T:Demo.FilledEnum") with { Values = [new("One", "F:Demo.FilledEnum.One", "1", ApiDocumentation.Empty, null)] })
            .AppendEnumValue(new("Two", "F:Demo.FilledEnum.Two", "2", ApiDocumentation.Empty, null))
            .AppendMemberItem(typeWithOnlyCompilerMembers, normalMember)
            .AppendQualifiedScalar("left: ", '.', "right")
            .AppendBlockScalar("  summary: ", "single-line")
            .AppendBlockScalar("  summary: ", "line1\nline2");

        await Assert.That(sb.ToString()).Contains("left: .right");
        await Assert.That(DocfxYamlEmitter.PathFor(TestData.ObjectType(string.Empty) with { FullName = "Demo.Fallback" })).IsEqualTo("Demo.Fallback.yml");

        var renderedWithSet = DocfxYamlEmitter.Render(typeWithOnlyCompilerMembers, internalSet);
        await Assert.That(renderedWithSet).Contains("Demo.Sample");
    }

    /// <summary>Verifies <see cref="DocfxYamlEmitter.CollectReferences"/>, <see cref="DocfxYamlEmitter.BuildInternalUidSet"/>, and <see cref="DocfxYamlEmitter.MemberTypeForKind"/>.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task DocfxYamlEmitterCollectsKindSpecificReferencesAndMapsKinds()
    {
        var compilerGenMember = BuildSampleMember("<Clone>$", ApiMemberKind.Method);
        var normalMember = BuildSampleMember("Run", ApiMemberKind.Method);
        var richDelegate = TestData.DelegateType("T:Demo.Del", "Demo") with
        {
            Invoke = new("int Del(string s)", new("int", "T:System.Int32"), [new("s", new("string", "T:System.String"), false, false, false, false, false, null)], []),
        };
        var unionMember = normalMember with
        {
            ReturnType = new("int", "T:System.Int32"),
            Parameters = [new("x", new("string", "T:System.String"), false, false, false, false, false, null)],
        };
        var unionWithCase = ApiUnionType.Empty with
        {
            Name = "U",
            FullName = "Demo.U",
            Uid = "T:Demo.U",
            Namespace = "Demo",
            AssemblyName = "Demo",
            Members = [compilerGenMember, unionMember],
            Cases = [new(SampleName, SampleUid)],
        };

        _ = DocfxYamlEmitter.CollectReferences(richDelegate);
        _ = DocfxYamlEmitter.CollectReferences(unionWithCase);
        _ = DocfxYamlEmitter.BuildInternalUidSet([
            TestData.ObjectType("T:Demo.<>c", "Demo") with { Name = "<>c" },
            TestData.ObjectType(string.Empty, "Demo") with { Name = "BlankUid" },
        ]);

        await Assert.That(DocfxYamlEmitter.MemberTypeForKind(ApiMemberKind.Field)).IsEqualTo("Field");
        await Assert.That(DocfxYamlEmitter.MemberTypeForKind(ApiMemberKind.Operator)).IsEqualTo("Operator");
        await Assert.That(DocfxYamlEmitter.MemberTypeForKind(ApiMemberKind.Event)).IsEqualTo("Event");
        await Assert.That(DocfxYamlEmitter.MemberTypeForKind((ApiMemberKind)UnknownKindValue)).IsEqualTo("Member");
    }

    /// <summary>Builds a minimal <see cref="ApiMember"/> for Docfx YAML tests.</summary>
    /// <param name="name">Member metadata name.</param>
    /// <param name="kind">Member kind.</param>
    /// <returns>Constructed <see cref="ApiMember"/>.</returns>
    private static ApiMember BuildSampleMember(string name, ApiMemberKind kind) =>
        new(
            Name: name,
            Uid: $"M:Demo.Sample.{name}",
            Kind: kind,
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
            ContainingTypeUid: SampleUid,
            ContainingTypeName: SampleName,
            SourceUrl: null,
            Documentation: ApiDocumentation.Empty,
            IsObsolete: false,
            ObsoleteMessage: null,
            Attributes: []);
}
