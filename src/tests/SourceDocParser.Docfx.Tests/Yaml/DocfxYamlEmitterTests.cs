// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using SourceDocParser.Docfx.Yaml;
using SourceDocParser.Model;
using SourceDocParser.TestHelpers;

namespace SourceDocParser.Docfx.Tests.Yaml;

/// <summary>
/// Pins the <see cref="DocfxYamlEmitter"/> contract (header, per-kind item shape, references list, and commentId mapping)
/// by parsing the generated YAML into a representation tree and asserting on the resulting nodes.
/// </summary>
public class DocfxYamlEmitterTests
{
    /// <summary>Member count representing a large control-like API surface.</summary>
    private const int LargeMemberCount = 500;

    /// <summary>Docfx label for class items.</summary>
    private const string ClassKindLabel = "Class";

    /// <summary>Docfx label for structure items.</summary>
    private const string StructKindLabel = "Struct";

    /// <summary>Docfx label for delegate items.</summary>
    private const string DelegateKindLabel = "Delegate";

    /// <summary>Name of the delegate fixture.</summary>
    private const string DelegateName = "Handler";

    /// <summary>YAML property containing emitted API items.</summary>
    private const string ItemsProperty = "items";

    /// <summary>Documentation identifier of the method fixture.</summary>
    private const string RunMethodUid = "M:Foo.Run";

    /// <summary>Type-qualified name of the method fixture.</summary>
    private const string RunMethodName = "Foo.Run";

    /// <summary>YAML property containing member identifiers.</summary>
    private const string ChildrenProperty = "children";

    /// <summary>YAML property containing declaration details.</summary>
    private const string SyntaxProperty = "syntax";

    /// <summary>YAML property containing method parameters.</summary>
    private const string ParametersProperty = "parameters";

    /// <summary>YAML property containing referenced types.</summary>
    private const string ReferencesProperty = "references";

    /// <summary>YAML property storing the item kind label.</summary>
    private const string TypeProperty = "type";

    /// <summary>YAML property storing the item summary.</summary>
    private const string SummaryProperty = "summary";

    /// <summary>YAML property storing the item display name.</summary>
    private const string NameProperty = "name";

    /// <summary>Metadata name of the generic list fixture.</summary>
    private const string GenericListName = "List`1";

    /// <summary>Builds the parameterised arguments for <see cref="TypeItemCarriesRequiredDocfxFields"/>.</summary>
    /// <returns>One <c>(label, type)</c> pair per derivation.</returns>
    public static IEnumerable<Func<(string KindLabel, ApiType Type)>> EveryKindOfType()
    {
        yield return static () => (ClassKindLabel, TestData.ObjectType("Foo"));
        yield return static () => (StructKindLabel, TestData.ObjectType("Bar", ApiObjectKind.Struct));
        yield return static () => ("Interface", TestData.ObjectType("IFoo", ApiObjectKind.Interface));
        yield return static () => ("Record", TestData.ObjectType("Rec", ApiObjectKind.Record));
        yield return static () => ("RecordStruct", TestData.ObjectType("RecStr", ApiObjectKind.RecordStruct));
        yield return static () => ("Enum", TestData.EnumType("Day"));
        yield return static () => (DelegateKindLabel, TestData.DelegateType(DelegateName));
    }

    /// <summary>Builds the parameterised arguments for <see cref="TypeFieldUsesDocfxKindLabel"/>.</summary>
    /// <returns>One <c>(type, expectedLabel)</c> pair per derivation.</returns>
    public static IEnumerable<Func<(ApiType Type, string Expected)>> KindToDocfxLabel()
    {
        yield return static () => (TestData.ObjectType("Foo"), ClassKindLabel);
        yield return static () => (TestData.ObjectType("Bar", ApiObjectKind.Struct), StructKindLabel);
        yield return static () => (TestData.ObjectType("IFoo", ApiObjectKind.Interface), "Interface");
        yield return static () => (TestData.ObjectType("Rec", ApiObjectKind.Record), ClassKindLabel);
        yield return static () => (TestData.ObjectType("RecStr", ApiObjectKind.RecordStruct), StructKindLabel);
        yield return static () => (TestData.EnumType("Day"), "Enum");
        yield return static () => (TestData.DelegateType(DelegateName), DelegateKindLabel);
    }

    /// <summary>
    /// Every page starts with the docfx YamlMime header and an items
    /// sequence with at least one entry -- the contract every consumer
    /// (docfx itself, downstream tooling) relies on for discovery.
    /// </summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task RenderEmitsManagedReferenceHeader()
    {
        var type = TestData.ObjectType("Foo");
        var yaml = DocfxYamlEmitter.Render(type).Lf();

        await Assert.That(yaml).StartsWith(DocfxYamlEmitter.YamlMimeHeader);
        var root = ParseFirstDocument(yaml);
        await Assert.That(root.Children).ContainsKey(ItemsProperty);
    }

    /// <summary>
    /// Object-type pages emit one type item plus one item per documented
    /// member; the type item carries a children list whose entries match
    /// the member UIDs. Smoke-tests the path that powers most of the
    /// generated tree.
    /// </summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task RenderEmitsTypeAndMemberItemsForClass()
    {
        var member = NewMember("Run", RunMethodUid);
        var type = TestData.ObjectType("Foo") with { Members = [member] };

        var yaml = DocfxYamlEmitter.Render(type).Lf();
        var items = (TestYamlParser.Sequence)ParseFirstDocument(yaml)[ItemsProperty];

        await Assert.That(items.Children).Count().IsEqualTo(type.Members.Length + 1);
        var typeItem = (TestYamlParser.Mapping)items.Children[0];
        var memberItem = (TestYamlParser.Mapping)items.Children[1];

        await Assert.That(typeItem["uid"].ToString()).IsEqualTo("Foo");
        await Assert.That(typeItem[TypeProperty].ToString()).IsEqualTo(ClassKindLabel);
        await Assert.That(memberItem["uid"].ToString()).IsEqualTo(RunMethodName);
        await Assert.That(memberItem["parent"].ToString()).IsEqualTo("Foo");
        await Assert.That(memberItem[TypeProperty].ToString()).IsEqualTo("Method");

        var children = (TestYamlParser.Sequence)typeItem[ChildrenProperty];
        await Assert.That(children.Children).Count().IsEqualTo(1);
        await Assert.That(children.Children[0].ToString()).IsEqualTo(RunMethodName);
    }

    /// <summary>
    /// Enum pages skip per-value member items but surface the values
    /// under a syntax -> parameters list -- the docfx convention that
    /// lets the default template render them as a value table.
    /// </summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task RenderEmitsEnumValuesUnderSyntaxParameters()
    {
        var values = new List<ApiEnumValue> { new("Friday", "F:Day.Friday", "5", ApiDocumentation.Empty, null), new("Saturday", "F:Day.Saturday", "6", ApiDocumentation.Empty, null), };
        var type = TestData.EnumType("Day") with { Values = [.. values] };

        var yaml = DocfxYamlEmitter.Render(type).Lf();
        var items = (TestYamlParser.Sequence)ParseFirstDocument(yaml)[ItemsProperty];

        // No per-value member items -- a single type item carries the values inline.
        await Assert.That(items.Children).Count().IsEqualTo(1);
        var typeItem = (TestYamlParser.Mapping)items.Children[0];
        await Assert.That(typeItem[TypeProperty].ToString()).IsEqualTo("Enum");

        var syntax = (TestYamlParser.Mapping)typeItem[SyntaxProperty];
        var parameters = (TestYamlParser.Sequence)syntax[ParametersProperty];
        await Assert.That(parameters.Children).Count().IsEqualTo(values.Count);
        var first = (TestYamlParser.Mapping)parameters.Children[0];
        await Assert.That(first["id"].ToString()).IsEqualTo("Friday");
        await Assert.That(first["defaultValue"].ToString()).IsEqualTo("5");
    }

    /// <summary>
    /// Delegate pages emit only the type item and surface the Invoke
    /// signature under syntax -> content. No per-overload member items
    /// -- the page itself is the signature.
    /// </summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task RenderEmitsDelegateSignatureUnderSyntax()
    {
        var type = TestData.DelegateType(DelegateName);

        var yaml = DocfxYamlEmitter.Render(type).Lf();
        var items = (TestYamlParser.Sequence)ParseFirstDocument(yaml)[ItemsProperty];

        await Assert.That(items.Children).Count().IsEqualTo(1);
        var typeItem = (TestYamlParser.Mapping)items.Children[0];
        await Assert.That(typeItem[TypeProperty].ToString()).IsEqualTo(DelegateKindLabel);
        var syntax = (TestYamlParser.Mapping)typeItem[SyntaxProperty];
        await Assert.That(syntax["content"].ToString()).Contains("Handler()");
    }

    /// <summary>
    /// Scalar values that look like YAML booleans, nulls, or leading-dash
    /// strings get quoted so the parser preserves the original string.
    /// </summary>
    /// <param name="raw">Raw scalar value to round-trip.</param>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    [Arguments("null")]
    [Arguments("true")]
    [Arguments("- leading dash")]
    [Arguments(": leading colon")]
    [Arguments("multi\nline")]
    public async Task ScalarsRoundTripThroughYamlParser(string raw)
    {
        var member = NewMember(raw, $"M:Foo.{raw}", ApiMemberKind.Property);
        var type = TestData.ObjectType("Foo") with { Members = [member] };

        var yaml = DocfxYamlEmitter.Render(type).Lf();
        var items = (TestYamlParser.Sequence)ParseFirstDocument(yaml)[ItemsProperty];
        var memberItem = (TestYamlParser.Mapping)items.Children[1];

        await Assert.That(memberItem[NameProperty].ToString()).IsEqualTo(raw);
    }

    /// <summary>
    /// Each ApiTypeReference the page mentions (base type, interfaces,
    /// member parameter / return types) lands under references[] with
    /// uid + commentId. Verifies dedup so duplicates don't slip in.
    /// </summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task RenderCollectsDistinctReferencesIntoPageReferences()
    {
        var stringRef = new ApiTypeReference(nameof(String), "T:System.String");
        var intRef = new ApiTypeReference(nameof(Int32), "T:System.Int32");
        var member = NewMember("Run", RunMethodUid) with
        {
            ReturnType = stringRef,
            Parameters =
            [
                new("arg", stringRef, false, false, false, false, false, null),
                new("count", intRef, false, false, false, false, false, null),
            ],
        };
        var type = TestData.ObjectType("Foo") with { Members = [member] };

        var yaml = DocfxYamlEmitter.Render(type).Lf();
        var refs = (TestYamlParser.Sequence)ParseFirstDocument(yaml)[ReferencesProperty];

        // String shows up twice (return + parameter) but should be
        // deduplicated; Int32 shows up once. System.Object is added by
        // the well-known-base synthesis for class types, bringing the
        // expected count to 3.
        var refUids = ReadReferenceUids(refs);
        string[] expected = ["System.String", "System.Int32", "System.Object"];
        await Assert.That(refUids).IsEquivalentTo(expected);
    }

    /// <summary>
    /// PathFor mirrors docfx's UID-stem-with-extension convention so
    /// the emitted file lands where docfx's metadata extractor would
    /// have put it. Generic angle brackets get sanitised to underscores
    /// to keep the stem filesystem-safe.
    /// </summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task PathForUsesUidStemWithExtension()
    {
        var simple = TestData.ObjectType("Foo.Bar");
        var generic = TestData.ObjectType("Foo.Bar<T>");
        var unsafeUid = TestData.ObjectType("Foo") with { Uid = "T:Foo/Bar<Baz>\"Qux\"" };

        await Assert.That(DocfxYamlEmitter.PathFor(simple)).IsEqualTo("Foo.Bar.yml");
        await Assert.That(DocfxYamlEmitter.PathFor(generic)).IsEqualTo("Foo.Bar_T_.yml");
        await Assert.That(DocfxYamlEmitter.PathFor(unsafeUid)).IsEqualTo("Foo_Bar_Baz__Qux_.yml");
    }

    /// <summary>
    /// AppendQualifiedScalar fast-paths quote-safe identifiers to two
    /// raw appends + a separator, skipping the per-call allocation of
    /// the joined string. Verifies the output round-trips.
    /// </summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task QualifiedNameWithSafeIdentifiersStaysUnquoted()
    {
        // Use property kind so the friendly-name pass doesn't append
        // parens -- this test pins the qualified-scalar quoting policy,
        // not the method-naming convention.
        var member = NewMember("Run", "P:Foo.Run", ApiMemberKind.Property);
        var type = TestData.ObjectType("Foo") with { Members = [member] };

        var yaml = DocfxYamlEmitter.Render(type).Lf();
        var memberItem = (TestYamlParser.Mapping)((TestYamlParser.Sequence)ParseFirstDocument(yaml)[ItemsProperty]).Children[1];

        await Assert.That(memberItem["nameWithType"].ToString()).IsEqualTo(RunMethodName);

        // The value should be written unquoted (the dotted form is a
        // valid YAML plain scalar; only the quoted-form path allocates).
        await Assert.That(yaml).Contains("\n  nameWithType: Foo.Run\n");
    }

    /// <summary>
    /// AppendQualifiedScalar falls back to a quoted scalar when either
    /// half contains characters that would be misparsed in plain form.
    /// </summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task QualifiedNameQuotesWhenEitherHalfNeedsEscaping()
    {
        var member = NewMember(": leading colon", "P:Foo.member", ApiMemberKind.Property);
        var type = TestData.ObjectType("Foo") with { Members = [member] };

        var yaml = DocfxYamlEmitter.Render(type).Lf();
        var memberItem = (TestYamlParser.Mapping)((TestYamlParser.Sequence)ParseFirstDocument(yaml)[ItemsProperty]).Children[1];

        // Round-trips back to the original composite -- the quoted form
        // preserves the leading colon docfx readers expect.
        await Assert.That(memberItem["nameWithType"].ToString()).IsEqualTo("Foo.: leading colon");
    }

    /// <summary>EmitAsync writes one .yml per type and returns the page count.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task EmitAsyncWritesOnePagePerType()
    {
        using var scratch = new ScratchDirectory("sdp-docfx-yaml");
        var types = new List<ApiType> { TestData.ObjectType("Foo"), TestData.EnumType("Day"), TestData.DelegateType(DelegateName), };

        var pages = await new DocfxYamlEmitter().EmitAsync([.. types], new FilePageSink(scratch.Path));

        await Assert.That(pages).IsEqualTo(types.Count);
        await Assert.That(File.Exists(Path.Combine(scratch.Path, "Foo.yml"))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(scratch.Path, "Day.yml"))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(scratch.Path, "Handler.yml"))).IsTrue();
    }

    /// <summary>
    /// Every type-item, regardless of derivation, carries the docfx-
    /// required field set: uid / id / langs (sequence) / name / type /
    /// assemblies (sequence). Verifies the contract on each derivation.
    /// </summary>
    /// <param name="kindLabel">Human-readable label for the failure message.</param>
    /// <param name="type">Type to render.</param>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    [MethodDataSource(nameof(EveryKindOfType))]
    public async Task TypeItemCarriesRequiredDocfxFields(string kindLabel, ApiType type)
    {
        _ = kindLabel;
        var typeItem = (TestYamlParser.Mapping)((TestYamlParser.Sequence)ParseFirstDocument(DocfxYamlEmitter.Render(type))[ItemsProperty]).Children[0];

        await Assert.That(typeItem.Children).ContainsKey("uid");
        await Assert.That(typeItem.Children).ContainsKey("id");
        await Assert.That(typeItem.Children).ContainsKey("langs");
        await Assert.That(typeItem.Children).ContainsKey(NameProperty);
        await Assert.That(typeItem.Children).ContainsKey(TypeProperty);
        await Assert.That(typeItem.Children).ContainsKey("assemblies");

        await Assert.That(typeItem["langs"]).IsTypeOf<TestYamlParser.Sequence>();
        await Assert.That(typeItem["assemblies"]).IsTypeOf<TestYamlParser.Sequence>();
    }

    /// <summary>
    /// Every kind label maps to the exact docfx <c>type:</c> token its
    /// metadata extractor would produce -- the rest of the docfx
    /// pipeline pattern-matches on these strings, so any drift breaks
    /// downstream rendering.
    /// </summary>
    /// <param name="type">Type to render.</param>
    /// <param name="expected">Expected docfx <c>type:</c> token.</param>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    [MethodDataSource(nameof(KindToDocfxLabel))]
    public async Task TypeFieldUsesDocfxKindLabel(ApiType type, string expected)
    {
        var typeItem = (TestYamlParser.Mapping)((TestYamlParser.Sequence)ParseFirstDocument(DocfxYamlEmitter.Render(type))[ItemsProperty]).Children[0];

        await Assert.That(typeItem[TypeProperty].ToString()).IsEqualTo(expected);
    }

    /// <summary>
    /// Multi-line summaries become YAML literal blocks (<c>|-</c>) so
    /// each source line lands on its own indented line in the output;
    /// round-tripping recovers the exact original text.
    /// </summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task MultiLineSummaryEmitsAsLiteralBlock()
    {
        const string summary = "First line.\nSecond line.\nThird line with `code`.";
        var docs = ApiDocumentation.Empty with { Summary = summary };
        var type = TestData.ObjectType("Foo") with { Documentation = docs };

        var yaml = DocfxYamlEmitter.Render(type).Lf();
        var typeItem = (TestYamlParser.Mapping)((TestYamlParser.Sequence)ParseFirstDocument(yaml)[ItemsProperty]).Children[0];

        await Assert.That(yaml).Contains("summary: |-\n");
        await Assert.That(typeItem[SummaryProperty].ToString()).IsEqualTo(summary);
    }

    /// <summary>
    /// Members with no parameters omit the parameters block entirely so
    /// the generated YAML stays as terse as docfx's own output.
    /// </summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task ParameterlessMemberOmitsParametersBlock()
    {
        var member = NewMember("Run", RunMethodUid) with { Parameters = [] };
        var type = TestData.ObjectType("Foo") with { Members = [member] };

        var yaml = DocfxYamlEmitter.Render(type).Lf();
        var memberItem = (TestYamlParser.Mapping)((TestYamlParser.Sequence)ParseFirstDocument(yaml)[ItemsProperty]).Children[1];
        var syntax = (TestYamlParser.Mapping)memberItem[SyntaxProperty];

        await Assert.That(syntax.Children).DoesNotContainKey(ParametersProperty);
    }

    /// <summary>
    /// Parameter default values surface under <c>defaultValue:</c> when
    /// present; YAML-reserved tokens (<c>null</c> in particular) survive
    /// round-trip because the scalar emitter quotes them.
    /// </summary>
    /// <param name="rawDefault">Raw default-value literal to round-trip.</param>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    [Arguments("null")]
    [Arguments("0")]
    [Arguments("\"abc\"")]
    [Arguments("true")]
    [Arguments("System.Reflection.BindingFlags.Default")]
    public async Task ParameterDefaultValuesRoundTrip(string rawDefault)
    {
        var parameter = new ApiParameter(
            "value",
            new(nameof(Object), "T:System.Object"),
            IsOptional: true,
            IsParams: false,
            IsIn: false,
            IsOut: false,
            IsRef: false,
            DefaultValue: rawDefault);
        var member = NewMember("Configure", "M:Foo.Configure") with { Parameters = [parameter] };
        var type = TestData.ObjectType("Foo") with { Members = [member] };

        var yaml = DocfxYamlEmitter.Render(type).Lf();
        var memberItem = (TestYamlParser.Mapping)((TestYamlParser.Sequence)ParseFirstDocument(yaml)[ItemsProperty]).Children[1];
        var syntax = (TestYamlParser.Mapping)memberItem[SyntaxProperty];
        var parameters = (TestYamlParser.Sequence)syntax[ParametersProperty];
        var paramEntry = (TestYamlParser.Mapping)parameters.Children[0];

        await Assert.That(paramEntry["defaultValue"].ToString()).IsEqualTo(rawDefault);
    }

    /// <summary>Generic types encode arity into their UID/name ('`1', '`2', etc.) per docfx convention -- verified through round-trip.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task GenericTypeRoundTripsArityAndName()
    {
        var type = TestData.ObjectType(GenericListName) with { Arity = 1 };

        var yaml = DocfxYamlEmitter.Render(type).Lf();
        var typeItem = (TestYamlParser.Mapping)((TestYamlParser.Sequence)ParseFirstDocument(yaml)[ItemsProperty]).Children[0];

        await Assert.That(typeItem["uid"].ToString()).IsEqualTo(GenericListName);
        await Assert.That(typeItem[NameProperty].ToString()).IsEqualTo(GenericListName);
    }

    /// <summary>
    /// Global-namespace types omit the <c>namespace:</c> field entirely
    /// -- emitting an empty value would parse as null and confuse docfx.
    /// </summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task GlobalNamespaceTypeOmitsNamespaceField()
    {
        var type = TestData.ObjectType("Foo");

        var yaml = DocfxYamlEmitter.Render(type).Lf();
        var typeItem = (TestYamlParser.Mapping)((TestYamlParser.Sequence)ParseFirstDocument(yaml)[ItemsProperty]).Children[0];

        await Assert.That(typeItem.Children).DoesNotContainKey("namespace");
    }

    /// <summary>
    /// Empty types (no members, no base, no interfaces) still render a
    /// well-formed page with no <c>children:</c> / <c>references:</c>
    /// section but a complete type-item header.
    /// </summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task EmptyTypeStillRendersValidPage()
    {
        var type = TestData.ObjectType("Foo");

        var yaml = DocfxYamlEmitter.Render(type).Lf();
        var root = ParseFirstDocument(yaml);
        var items = (TestYamlParser.Sequence)root[ItemsProperty];
        var typeItem = (TestYamlParser.Mapping)items.Children[0];

        // The well-known-base synthesis adds an `inheritance: System.Object`
        // line and a corresponding `references:` entry even for types
        // with no walked base, so those two keys now exist.
        await Assert.That(items.Children).Count().IsEqualTo(1);
        await Assert.That(typeItem.Children).DoesNotContainKey(ChildrenProperty);
        await Assert.That(typeItem.Children).DoesNotContainKey("implements");
        await Assert.That(typeItem.Children).ContainsKey("inheritance");
        await Assert.That(root.Children).ContainsKey(ReferencesProperty);
    }

    /// <summary>Union types emit each case under <c>references:</c> so docfx's cross-link rendering can surface the full closed hierarchy.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task UnionTypeEmitsCasesAsReferences()
    {
        var caseRefs = new List<ApiTypeReference> { new("Circle", "T:My.Shape.Circle"), new("Square", "T:My.Shape.Square"), };
        var union = new ApiUnionType(
            Name: "Shape",
            FullName: "My.Shape",
            Uid: "T:My.Shape",
            Namespace: "My",
            Arity: 0,
            IsStatic: false,
            IsSealed: false,
            IsAbstract: true,
            AssemblyName: "My",
            Documentation: ApiDocumentation.Empty,
            BaseType: null,
            Interfaces: [],
            SourceUrl: null,
            AppliesTo: [],
            IsObsolete: false,
            ObsoleteMessage: null,
            Attributes: [],
            Members: [],
            Cases: [.. caseRefs]);

        var yaml = DocfxYamlEmitter.Render(union).Lf();
        var refs = (TestYamlParser.Sequence)ParseFirstDocument(yaml)[ReferencesProperty];
        var refUids = ReadReferenceUids(refs);

        await Assert.That(refUids).Contains("My.Shape.Circle");
        await Assert.That(refUids).Contains("My.Shape.Square");
    }

    /// <summary>Inheritance + implements blocks land under their docfx-expected keys, with each entry as a sequence item.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task InheritanceAndInterfacesEmittedUnderExpectedKeys()
    {
        var type = TestData.ObjectType("Derived") with
        {
            BaseType = new("Base", "T:My.Base"),
            Interfaces =
            [
                new(nameof(IDisposable), "T:System.IDisposable"),
                new("IFoo", "T:My.IFoo"),
            ],
        };

        var yaml = DocfxYamlEmitter.Render(type).Lf();
        var typeItem = (TestYamlParser.Mapping)((TestYamlParser.Sequence)ParseFirstDocument(yaml)[ItemsProperty]).Children[0];

        var inheritance = (TestYamlParser.Sequence)typeItem["inheritance"];
        var implements = (TestYamlParser.Sequence)typeItem["implements"];

        await Assert.That(inheritance.Children).Count().IsEqualTo(1);
        await Assert.That(inheritance.Children[0].ToString()).IsEqualTo("My.Base");
        await Assert.That(implements.Children).Count().IsEqualTo(type.Interfaces.Length);
    }

    /// <summary>
    /// References that lack a UID still emit a synthesised
    /// <c>commentId</c> with a <c>T:</c> prefix so the docfx xrefmap
    /// build can still produce a stable key.
    /// </summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task ReferenceWithoutUidGetsSynthesisedTPrefix()
    {
        var type = TestData.ObjectType("Foo") with
        {
            BaseType = new("Bare", string.Empty),
        };

        var yaml = DocfxYamlEmitter.Render(type).Lf();
        var refs = (TestYamlParser.Sequence)ParseFirstDocument(yaml)[ReferencesProperty];
        var refEntry = (TestYamlParser.Mapping)refs.Children[0];

        await Assert.That(refEntry["uid"].ToString()).IsEqualTo("Bare");
        await Assert.That(refEntry["commentId"].ToString()).IsEqualTo("T:Bare");
    }

    /// <summary>
    /// Page is parseable as a single YAML document -- guards against
    /// stray document separators (<c>---</c>) or accidental multiple
    /// documents in the output stream.
    /// </summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task RenderProducesExactlyOneYamlDocument()
    {
        var type = TestData.ObjectType("Foo") with { Members = [NewMember("Run", RunMethodUid)] };

        var yaml = DocfxYamlEmitter.Render(type).Lf();
        var documents = TestYamlParser.ParseDocuments(yaml);

        await Assert.That(documents).Count().IsEqualTo(1);
    }

    /// <summary>Non-ASCII characters in member names round-trip through the scalar escape path in UTF-8 without corruption.</summary>
    /// <param name="name">Name containing non-ASCII codepoints.</param>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    [Arguments("Über")]
    [Arguments("名前")]
    [Arguments("café")]
    [Arguments("emoji_🎉")]
    public async Task NonAsciiMemberNamesRoundTrip(string name)
    {
        // Property kind so the friendly-name pass doesn't append parens
        // -- this test pins UTF-8 round-trip via the YAML scalar writer.
        var member = NewMember(name, $"P:Foo.{name}", ApiMemberKind.Property);
        var type = TestData.ObjectType("Foo") with { Members = [member] };

        var yaml = DocfxYamlEmitter.Render(type).Lf();
        var memberItem = (TestYamlParser.Mapping)((TestYamlParser.Sequence)ParseFirstDocument(yaml)[ItemsProperty]).Children[1];

        await Assert.That(memberItem[NameProperty].ToString()).IsEqualTo(name);
    }

    /// <summary>
    /// Pages with very large member counts (here 500) stay within the
    /// docfx schema and parse cleanly -- pins behaviour for control-
    /// heavy WPF / MAUI types whose dependency-property surface scales
    /// to the low hundreds.
    /// </summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task LargeMemberCountStillProducesValidPage()
    {
        List<ApiMember> members = [with(LargeMemberCount)];
        for (var i = 0; i < LargeMemberCount; i++)
        {
            members.Add(NewMember($"Method{i:D3}", $"M:Foo.Method{i:D3}"));
        }

        var type = TestData.ObjectType("Foo") with { Members = [.. members] };

        var yaml = DocfxYamlEmitter.Render(type).Lf();
        var items = (TestYamlParser.Sequence)ParseFirstDocument(yaml)[ItemsProperty];

        await Assert.That(items.Children).Count().IsEqualTo(LargeMemberCount + 1);
        var typeItem = (TestYamlParser.Mapping)items.Children[0];
        var children = (TestYamlParser.Sequence)typeItem[ChildrenProperty];
        await Assert.That(children.Children).Count().IsEqualTo(LargeMemberCount);
    }

    /// <summary>PathFor is deterministic -- repeated calls with the same input produce the same output.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task PathForIsStableAcrossRepeatedCalls()
    {
        var generic = TestData.ObjectType("Outer.List<T>");

        var first = DocfxYamlEmitter.PathFor(generic);
        var second = DocfxYamlEmitter.PathFor(generic);
        var third = DocfxYamlEmitter.PathFor(generic);

        await Assert.That(first).IsEqualTo(second);
        await Assert.That(second).IsEqualTo(third);
    }

    /// <summary>Reads the identifiers of the rendered reference sequence.</summary>
    /// <param name="references">Reference mapping nodes.</param>
    /// <returns>The identifiers in emission order.</returns>
    private static string[] ReadReferenceUids(TestYamlParser.Sequence references)
    {
        var uids = new string[references.Children.Count];
        for (var i = 0; i < uids.Length; i++)
        {
            var reference = (TestYamlParser.Mapping)references.Children[i];
            uids[i] = reference["uid"].ToString();
        }

        return uids;
    }

    /// <summary>Parses <paramref name="yaml"/> and returns the root mapping node of the first document.</summary>
    /// <param name="yaml">YAML text to parse.</param>
    /// <returns>The root mapping node.</returns>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static TestYamlParser.Mapping ParseFirstDocument(string yaml) =>
        TestYamlParser.ParseSingleDocument(yaml);

    /// <summary>Builds a minimal <see cref="ApiMember"/> with the given name and UID.</summary>
    /// <param name="name">Member name.</param>
    /// <param name="uid">Member UID (Roslyn-style).</param>
    /// <param name="kind">Member kind -- defaults to <see cref="ApiMemberKind.Method"/>.</param>
    /// <returns>The constructed member.</returns>
    private static ApiMember NewMember(string name, string uid, ApiMemberKind kind = ApiMemberKind.Method) => new(
        Name: name,
        Uid: uid,
        Kind: kind,
        IsStatic: false,
        IsExtension: false,
        IsRequired: false,
        IsVirtual: false,
        IsOverride: false,
        IsAbstract: false,
        IsSealed: false,
        Signature: $"void {name}()",
        Parameters: [],
        TypeParameters: [],
        ReturnType: null,
        ContainingTypeUid: "Foo",
        ContainingTypeName: "Foo",
        SourceUrl: null,
        Documentation: ApiDocumentation.Empty,
        IsObsolete: false,
        ObsoleteMessage: null,
        Attributes: []);
}
