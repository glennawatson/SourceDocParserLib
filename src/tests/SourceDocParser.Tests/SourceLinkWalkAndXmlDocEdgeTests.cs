// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.Extensions.Logging.Abstractions;
using SourceDocParser.Model;
using SourceDocParser.SourceLink;
using SourceDocParser.Walk;
using SourceDocParser.XmlDoc;

namespace SourceDocParser.Tests;

/// <summary>Unit tests for SourceLink resolution/validation, symbol walking/attribute extraction, and XML doc parsing/inheritance.</summary>
public class SourceLinkWalkAndXmlDocEdgeTests
{
    /// <summary>Positive source line number used in URL rewrite assertions.</summary>
    private const int SampleLineNumber = 42;

    /// <summary>Expected parameter and exception count after parent/child inheritdoc merge.</summary>
    private const int MergedEntryCount = 2;

    /// <summary>Expected walked nested type count across global and named namespaces.</summary>
    private const int FourWalkedTypes = 4;

    /// <summary>Number of bytes zeroed out at the start of a corrupted embedded Portable PDB entry.</summary>
    private const int CorruptHeaderByteCount = 16;

    /// <summary>Number of loopback HEAD requests served by the test listener (1 dropped + 2 answered).</summary>
    private const int LoopbackRequestCount = 3;

    /// <summary>Invalid high method row metadata token used to exercise PDB bounds handling.</summary>
    private const int OutOfRangeMethodToken = 0x06FFFFFF;

    /// <summary>Buffer size used when reading loopback HTTP HEAD requests.</summary>
    private const int HttpReadBufferSize = 512;

    /// <summary>String returned by <see cref="TextToStringObject"/>.</summary>
    private const string CustomLiteralText = "custom";

    /// <summary>Mapped PDB document path used across SourceLink fixtures.</summary>
    private const string LinkHostPath = "/src/LinkHost.cs";

    /// <summary>C# source text used for attribute and walker helper tests.</summary>
    private const string WalkerHelperFixtureSource =
        """
        using System;
        namespace Demo;
        public enum SampleEnum { None = 0, One = 1 }
        public sealed class Attribute : System.Attribute { }
        public sealed class MetaAttribute : System.Attribute
        {
            public MetaAttribute(object? a, Type? t, SampleEnum e, int[]? nums, char c, bool b) { }
        }
        [Obsolete("")]
        [Attribute]
        [Meta("hi\"\\", typeof(int), SampleEnum.One, new[] { 1, 2 }, 'x', true)]
        [UnknownMissingAttr]
        public class Decorated : IDisposable
        {
            private const int HiddenConst = 7;
            public const int PublicConst = 8;
            public int this[int index] => index;
            public int PlainField;
            public void TakeRefReadOnly(in int first, ref readonly int value, int opt = 5) { }
            public object MakeAnon() => new { X = 1 };
            public void Dispose() { }
            [Obsolete]
            public void BareObsolete() { }
        }
        public static class StaticWithoutExtensions
        {
            public class RegularNested { }
        }
        public static class StaticReceiverTypeOnly
        {
            extension(int)
            {
                public static int Zero => 0;
            }
        }
        public static class MalformedExt
        {
            extension()
            {
                public static int Bad => 0;
            }
        }
        """;

    /// <summary>C# source text used for XML documentation inheritance tests.</summary>
    private const string DocInheritanceSource =
        """
        using System;
        namespace Demo;
        public interface IContract
        {
            /// <summary>Iface method.</summary>
            void Act();
            /// <summary>Iface prop.</summary>
            int Prop { get; }
            /// <summary>Iface event.</summary>
            event EventHandler? Fired;
        }
        public class BaseNotifier
        {
            /// <summary>Base summary.</summary>
            /// <remarks>Base remarks.</remarks>
            /// <returns>Base returns.</returns>
            /// <value>Base value.</value>
            /// <example>Base example.</example>
            /// <param name="a">Parent a.</param>
            /// <param name="b">Parent b.</param>
            /// <typeparam name="T">Parent T.</typeparam>
            /// <exception cref="Exception">Parent ex.</exception>
            /// <seealso cref="Object"/>
            public virtual int Compute<T>(int a, int b) => a + b;
            /// <summary>Base event.</summary>
            public virtual event EventHandler? Alert;
        }
        public class DerivedNotifier : BaseNotifier, IContract
        {
            /// <inheritdoc/>
            /// <summary>Child summary.</summary>
            /// <remarks>Child remarks.</remarks>
            /// <returns>Child returns.</returns>
            /// <value>Child value.</value>
            /// <example>Child example.</example>
            /// <param name="a">Child a.</param>
            /// <typeparam name="T">Child T.</typeparam>
            /// <exception cref="ArgumentException">Child ex.</exception>
            /// <seealso cref="String"/>
            public override int Compute<T>(int a, int b) => base.Compute<T>(a, b);
            /// <inheritdoc/>
            public override event EventHandler? Alert;
            void IContract.Act() { }
            int IContract.Prop => 1;
            event EventHandler? IContract.Fired { add { } remove { } }
        }
        public class ImplicitEventImpl : IContract
        {
            public void Act() { }
            public int Prop => 2;
            public event EventHandler? Fired;
        }
        /// <inheritdoc cref="T:Demo.CycleB"/>
        public class CycleA { }
        /// <inheritdoc cref="T:Demo.CycleA"/>
        public class CycleB { }
        public class BaseNoParams
        {
            /// <summary>Base no params.</summary>
            public virtual void Take(int x) { }
        }
        public class DerivedWithParams : BaseNoParams
        {
            /// <inheritdoc/>
            /// <param name="x">Child param.</param>
            public override void Take(int x) { }
        }
        """;

    /// <summary>C# source text compiled with embedded and standalone Portable PDBs.</summary>
    private const string LinkFixtureSource =
        """
        using System;
        namespace Demo;
        public class LinkHost
        {
            public int Field;
            public int GetOnly => 1;
            public int SetOnly { set { Field = value; } }
            public event EventHandler? Happened { add { } remove { } }
        #line hidden
            public void HiddenThenVisible()
            {
                var x = 1;
        #line 25 "/src/LinkHost.cs"
                Field = x;
            }
        #line 10 "/unmapped/Other.cs"
            public void UnmappedMethod()
            {
                Field = 2;
            }
        }
        public interface IEmptyInterface
        {
            int Value { get; }
        }
        """;

    /// <summary>Verifies <see cref="BlobUrlProviders"/> malformed URL guards and line=0 vs line&gt;0 anchor formatting.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task BlobUrlProvidersHandleMalformedUrlsAndZeroLines()
    {
        SourceLinkMapEntry[] emptyPatternEntries = [.. SourceLinkJsonParser.Parse("""{"documents":{"":"https://example.com/*"}}"""u8.ToArray())];
        await Assert.That(emptyPatternEntries.Length).IsEqualTo(0);
        await Assert.That(BlobUrlProviders.TryRewriteGitHub("https://raw.githubusercontent.com//repo/sha/file.cs", SampleLineNumber)).IsNull();
        await Assert.That(BlobUrlProviders.TryRewriteGitHub("https://raw.githubusercontent.com/org//file.cs", SampleLineNumber)).IsNull();
        await Assert.That(BlobUrlProviders.TryRewriteGitLab("https://gitlab.example.com/group/proj/-/raw/main/a.cs", 0))
            .IsEqualTo("https://gitlab.example.com/group/proj/-/blob/main/a.cs");
        await Assert.That(BlobUrlProviders.TryRewriteGitLab("https://gitlab.example.com/group/proj/-/raw/main/a.cs", SampleLineNumber))
            .IsEqualTo("https://gitlab.example.com/group/proj/-/blob/main/a.cs#L42");
        await Assert.That(BlobUrlProviders.TryRewriteBitbucket("https://api.bitbucket.org/2.0/repositories/org/repo/src/sha/a.cs", 0))
            .IsEqualTo("https://bitbucket.org/org/repo/src/sha/a.cs");
        await Assert.That(BlobUrlProviders.TryRewriteBitbucket("https://api.bitbucket.org/2.0/repositories/org/repo/src/sha/a.cs", SampleLineNumber))
            .IsEqualTo("https://bitbucket.org/org/repo/src/sha/a.cs#lines-42");

        await Assert.That(BlobUrlProviders.TryRewriteAzureDevOps("https://dev.azure.com/org/proj/_apis/git/repositories//items?path=/a.cs&version=sha", 0)).IsNull();
        await Assert.That(BlobUrlProviders.TryRewriteAzureDevOps("https://dev.azure.com/org/proj/_apis/git/repositories/repo/items", 0)).IsNull();
        await Assert.That(BlobUrlProviders.TryRewriteAzureDevOps("https://dev.azure.com/org/proj/_apis/git/repositories/repo/items?path=/a.cs&version=sha", 0))
            .IsEqualTo("https://dev.azure.com/org/proj/_git/repo?path=/a.cs&version=GCsha");
        await Assert.That(BlobUrlProviders.TryRewriteAzureDevOps("https://dev.azure.com/org/proj/_apis/git/repositories/repo/items?path=/a.cs&version=sha", SampleLineNumber))
            .IsEqualTo("https://dev.azure.com/org/proj/_git/repo?path=/a.cs&version=GCsha&line=42");
    }

    /// <summary>Verifies <see cref="SourceLinkReader"/>, <see cref="StandalonePdbOpener"/>, and <see cref="SourceLinkResolver"/> across embedded/standalone PDBs and member kinds.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task SourceLinkReaderAndResolverResolveEmbeddedAndStandalonePdbs()
    {
        using var temp = new TempDirectory();
        var embeddedDll = Path.Combine(temp.Path, "Embedded.dll");
        EmitAssemblyWithSourceLink(LinkFixtureSource, LinkHostPath, embeddedDll, standalonePdbPath: null);

        using var loader = new SourceDocParser.LibCompilation.CompilationLoader();
        var (_, asmSymbol) = loader.Load(embeddedDll, [with(StringComparer.OrdinalIgnoreCase)]);
        var hostType = asmSymbol.GetTypeByMetadataName("Demo.LinkHost")!;
        var emptyIface = asmSymbol.GetTypeByMetadataName("Demo.IEmptyInterface")!;

        using (var resolver = new SourceLinkResolver(embeddedDll))
        {
            await Assert.That(resolver.Resolve(asmSymbol.GlobalNamespace)).IsNull();
            await Assert.That(resolver.Resolve(hostType)).IsNotNull();
            await Assert.That(resolver.Resolve(hostType.GetMembers("Field")[0])).IsNotNull();
            await Assert.That(resolver.Resolve(hostType.GetMembers("GetOnly")[0])).IsNotNull();
            await Assert.That(resolver.Resolve(hostType.GetMembers("SetOnly")[0])).IsNotNull();
            await Assert.That(resolver.Resolve(hostType.GetMembers("Happened")[0])).IsNotNull();
            await Assert.That(resolver.Resolve(hostType.GetMembers("HiddenThenVisible")[0])).IsEqualTo("https://github.com/org/repo/blob/abcdef/LinkHost.cs#L25");
            await Assert.That(resolver.Resolve(hostType.GetMembers("UnmappedMethod")[0])).IsNull();
            await Assert.That(resolver.Resolve(emptyIface)).IsNull();
            await Assert.That(resolver.Resolve(emptyIface.GetMembers("get_Value")[0])).IsNull();
            await Assert.That(resolver.FirstMethodOnContainingType(null)).IsNull();

            var sourceRemoveOnlyComp = WalkerTestFixtures.Compile("public class SourceRemoveEventHost { public event System.Action OnlyRemove { remove { } } }");
            var removeEventSymbol = sourceRemoveOnlyComp.GetTypeByMetadataName("SourceRemoveEventHost")!.GetMembers("OnlyRemove")[0];
            await Assert.That(resolver.PickMethodForLocation(removeEventSymbol)).IsNotNull();
        }

        await AssertStandaloneAndCorruptEmbeddedFallbackAsync(temp.Path, embeddedDll);
    }

    /// <summary>Verifies <see cref="SourceLinkValidator"/> public overloads, loopback HTTP checks, exception handling, and reporting.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task SourceLinkValidatorCoversPublicOverloadsLoopbackAndReporting(CancellationToken cancellationToken)
    {
        var validator = new SourceLinkValidator();
        await Assert.That(() => validator.ValidateAsync(null!)).Throws<ArgumentNullException>();
        await Assert.That(await ValidateNoArgsAsync(validator)).IsEqualTo(0);
        await Assert.That(await ValidateFailFlagOnlyAsync(validator)).IsEqualTo(0);

        var logger = new AssemblyMetadataReaderAndGrouperTests.AllLevelsCapturingLogger();
        await Assert.That(SourceLinkValidator.GetLoggerOrDefault(null)).IsEqualTo(NullLogger.Instance);
        await Assert.That(SourceLinkValidator.GetLoggerOrDefault(logger)).IsEqualTo(logger);

        using var http = SourceLinkValidator.CreateHttpClient();
        await using var rateLimiter = SourceLinkValidator.BuildRateLimiter();
        var grouped = SourceLinkValidator.GroupByFileUrl([new("T:A", "https://example.invalid/a.cs#L1"), new("T:B", "https://example.invalid/a.cs#L9")]);
        await Assert.That(grouped.Count).IsEqualTo(1);

        var brokenInvalidUri = new ConcurrentBag<SourceLinkValidator.BrokenLink>();
        await SourceLinkValidator.ValidateGroupedEntryAsync(new("not a valid uri", ["T:Bad"]), rateLimiter, http, brokenInvalidUri, cancellationToken);
        await Assert.That(brokenInvalidUri.Count).IsEqualTo(1);

        SourceLinkValidator.ReportResults(1, new(), failOnBroken: true, logger);
        SourceLinkValidator.ReportResults(1, brokenInvalidUri, failOnBroken: false, logger);
        await Assert.That(() => SourceLinkValidator.ReportResults(1, brokenInvalidUri, failOnBroken: true, logger))
            .Throws<InvalidOperationException>();

        var brokenCount = await RunLoopbackValidationAsync(validator, logger, cancellationToken);
        await Assert.That(brokenCount).IsGreaterThanOrEqualTo(1);
    }

    /// <summary>Verifies <see cref="AttributeExtractor"/>, <see cref="ExtensionBlockBuilder"/>, <see cref="SymbolWalker"/>, and walker helpers.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task WalkerAndAttributeHelpersCoverRemainingEdgeBranches()
    {
        var comp = WalkerTestFixtures.Compile(WalkerHelperFixtureSource);
        var context = WalkerTestFixtures.NewContext(comp);
        var decorated = comp.GetTypeByMetadataName("Demo.Decorated")!;
        var (attrs, isObs, obsMsg) = AttributeExtractor.ExtractAll(decorated);
        await Assert.That(isObs).IsTrue();
        await Assert.That(obsMsg).IsNull();
        await Assert.That(attrs.Length).IsGreaterThan(0);

        var (obsFlag, obsResolved) = AttributeExtractor.ResolveObsolete(decorated);
        await Assert.That(obsFlag).IsTrue();
        await Assert.That(obsResolved).IsNull();
        var (bareObsFlag, _) = AttributeExtractor.ResolveObsolete(decorated.GetMembers("BareObsolete")[0]);
        await Assert.That(bareObsFlag).IsTrue();
        await Assert.That(AttributeExtractor.Convert(new NullClassAttributeData()).DisplayName).IsEqualTo("Attribute");
        await Assert.That(AttributeExtractor.Extract(decorated).Length).IsGreaterThan(0);
        await Assert.That(AttributeExtractor.ExtractCore(default).Length).IsEqualTo(0);
        await Assert.That(AttributeExtractor.FormatPrimitive(new TextToStringObject())).IsEqualTo(CustomLiteralText);
        await Assert.That(SymbolWalkerHelpers.FormatLiteral(new TextToStringObject())).IsEqualTo(CustomLiteralText);
        await Assert.That(SymbolWalkerHelpers.GetCommentId(null)).IsEqualTo(string.Empty);
        await Assert.That(SymbolWalkerHelpers.GetCommentId(comp.GlobalNamespace)).IsEqualTo(string.Empty);

        var staticNoExt = comp.GetTypeByMetadataName("Demo.StaticWithoutExtensions")!;
        var staticTypeOnlyExt = comp.GetTypeByMetadataName("Demo.StaticReceiverTypeOnly")!;
        var malformedExt = comp.GetTypeByMetadataName("Demo.MalformedExt")!;
        await Assert.That(ExtensionBlockBuilder.Build(staticNoExt, context).Length).IsEqualTo(0);
        await Assert.That(ExtensionBlockBuilder.Build(staticTypeOnlyExt, context).Length).IsEqualTo(1);
        await Assert.That(ExtensionBlockBuilder.Build(malformedExt, context).Length).IsEqualTo(1);
        await Assert.That(SymbolWalkerHelpers.BuildInterfaceReferences(decorated, context.TypeRefs).Length).IsEqualTo(1);
        await Assert.That(SymbolWalkerHelpers.BuildEnumValues(decorated, context).Length).IsEqualTo(1);
        await Assert.That(SymbolWalkerHelpers.BuildDelegateInvoke(decorated, context).ReturnType).IsNull();
        await Assert.That(SymbolWalkerHelpers.BuildReturnTypeReference(decorated.GetMembers("PlainField")[0], context.TypeRefs)).IsNull();
        await Assert.That(SymbolWalkerHelpers.BuildParameters(decorated.GetMembers("this[]")[0], context.TypeRefs).Length).IsEqualTo(1);
        await Assert.That(SymbolWalkerHelpers.BuildParameters(decorated.GetMembers("TakeRefReadOnly")[0], context.TypeRefs)[1].IsIn).IsTrue();
        await Assert.That(SymbolWalkerHelpers.BuildParameters(decorated.GetMembers("PlainField")[0], context.TypeRefs).Length).IsEqualTo(0);

        await AssertNestedAndErrorWalkerBranchesAsync(comp, decorated, context);
    }

    /// <summary>Verifies <see cref="DocResolver"/> inheritance across overrides, explicit/implicit events, and keyed parameter/exception merging.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task DocResolverInheritsEventsAndMergesKeyedEntries()
    {
        var comp = WalkerTestFixtures.Compile(DocInheritanceSource);
        var resolver = new DocResolver(comp);
        var derived = comp.GetTypeByMetadataName("Demo.DerivedNotifier")!;
        var computeDoc = resolver.Resolve(derived.GetMembers("Compute")[0]);
        await Assert.That(computeDoc.Summary).IsEqualTo("Child summary.");
        await Assert.That(computeDoc.Parameters.Length).IsEqualTo(MergedEntryCount);
        await Assert.That(computeDoc.Exceptions.Length).IsEqualTo(MergedEntryCount);
        await Assert.That(resolver.Resolve(derived.GetMembers("Alert")[0]).Summary).IsEqualTo("Base event.");

        foreach (var member in derived.GetMembers())
        {
            if (!member.IsImplicitlyDeclared)
            {
                _ = resolver.Resolve(member);
            }
        }

        var implicitImpl = comp.GetTypeByMetadataName("Demo.ImplicitEventImpl")!;
        await Assert.That(resolver.Resolve(implicitImpl.GetMembers("Fired")[0]).Summary).IsEqualTo("Iface event.");
        await Assert.That(resolver.Resolve(comp.GetTypeByMetadataName("Demo.CycleA")!).InheritedFrom).IsEqualTo("CycleB");
        await Assert.That(resolver.Resolve(comp.GetTypeByMetadataName("Demo.DerivedWithParams")!.GetMembers("Take")[0]).Parameters.Length).IsEqualTo(1);
        await Assert.That(DocResolver.FindImplicitInterfaceImpl(comp.GlobalNamespace)).IsNull();
    }

    /// <summary>Verifies <see cref="DocXmlParser"/>, <see cref="FileXmlDocumentationProvider"/>, and Markdown XML scanner helpers.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task XmlDocParserProviderAndMarkdownCoverRemainingBranches(CancellationToken cancellationToken)
    {
        const string TableXml = "<i>ital</i> <code/> <list/> <list type=\"table\">stray<item>before<term>k</term><description>d</description></item></list>";
        var parsedMissingAttrs = DocXmlParser.Parse("<member><typeparam>no-name</typeparam><exception>no-cref</exception><seealso/><value>v</value></member>");
        await Assert.That(parsedMissingAttrs.Value).IsEqualTo("v");
        await Assert.That(parsedMissingAttrs.TypeParameters.Length).IsEqualTo(0);
        await Assert.That(parsedMissingAttrs.Exceptions.Length).IsEqualTo(0);
        await Assert.That(parsedMissingAttrs.SeeAlso.Length).IsEqualTo(0);

        using var temp = new TempDirectory();
        var xmlPath = Path.Combine(temp.Path, "docs.xml");
        await File.WriteAllTextAsync(xmlPath, "<doc><members><member name=\"T:Normal\"><summary>hi</summary></member></members></doc>", cancellationToken);
        var source = XmlDocSource.Load(xmlPath);
        var p1 = new FileXmlDocumentationProvider(source, "id1");
        var p2 = new FileXmlDocumentationProvider(source, "id1");
        var p3 = new FileXmlDocumentationProvider(source, "id2");
        await Assert.That(p1.Equals(p2)).IsTrue();
        await Assert.That(p1.Equals(p3)).IsFalse();
        await Assert.That(p1.Equals("other")).IsFalse();
        await Assert.That(p1.GetHashCode()).IsEqualTo(p2.GetHashCode());

        var providerDll = Path.Combine(temp.Path, "ProviderHost.dll");
        await Assert.That(WalkerTestFixtures.Compile("public class Normal { } public class Undoc { }").Emit(providerDll, cancellationToken: cancellationToken).Success).IsTrue();
        var refWithProvider = MetadataReference.CreateFromFile(providerDll, documentation: p1);
        var hostComp = CSharpCompilation.Create("Consumer", [], [.. WalkerTestFixtures.GetRuntimeReferences(), refWithProvider], new(OutputKind.DynamicallyLinkedLibrary));
        var providerAsm = (IAssemblySymbol)hostComp.GetAssemblyOrModuleSymbol(refWithProvider)!;
        await Assert.That(providerAsm.GetTypeByMetadataName("Normal")!.GetDocumentationCommentXml(cancellationToken: cancellationToken)).Contains("hi");
        await Assert.That(providerAsm.GetTypeByMetadataName("Undoc")!.GetDocumentationCommentXml(cancellationToken: cancellationToken)).IsEqualTo(string.Empty);

        var md = new XmlDocToMarkdown();
        await Assert.That(md.Convert(TableXml)).Contains("*ital*");
        await Assert.That(md.Convert("</stray><em>emph</em><c/></stray><see/>")).Contains("*emph*");
        _ = md.Convert("trailing <");
        _ = md.Convert("<!DOCTYPE foo>text");
        _ = md.Convert("<?pi unclosed");

        await Assert.That(XmlAttributeParser.GetAttribute(" bareattr ", "cref").IsEmpty).IsTrue();
        await Assert.That(XmlAttributeParser.GetAttribute(" bareattr= ", "cref").IsEmpty).IsTrue();
        await Assert.That(XmlMarkupParser.TryReadComment("<!-", 0, out _)).IsFalse();
        await Assert.That(XmlMarkupParser.TryReadComment("<ab>", 0, out _)).IsFalse();
        await Assert.That(XmlMarkupParser.TryReadProcessingInstruction("<", 0, out _)).IsFalse();
        await Assert.That(XmlMarkupParser.TryReadProcessingInstruction("<x>", 0, out _)).IsFalse();
        await Assert.That(XmlMarkupParser.TryReadEndElement("<", 0, out _)).IsFalse();
        await Assert.That(XmlMarkupParser.TryReadEndElement("<x>", 0, out _)).IsFalse();
    }

    /// <summary>Exercises standalone and corrupted-embedded Portable PDB fallback paths.</summary>
    /// <param name="tempDir">Temporary folder path.</param>
    /// <param name="embeddedDll">Embedded PDB assembly path.</param>
    /// <returns>A task representing the assertions.</returns>
    private static async Task AssertStandaloneAndCorruptEmbeddedFallbackAsync(string tempDir, string embeddedDll)
    {
        using (var directReader = new SourceLinkReader(embeddedDll))
        {
            await Assert.That(directReader.GetMethodLocation(0)).IsNull();
            await Assert.That(directReader.GetMethodLocation(OutOfRangeMethodToken)).IsNull();
        }

        using (var missingReader = new SourceLinkReader(Path.Combine(tempDir, "DoesNotExist.dll")))
        {
            await Assert.That(missingReader.HasSourceLink).IsFalse();
            await Assert.That(missingReader.GetMethodLocation(1)).IsNull();
        }

        var noPdbDll = Path.Combine(tempDir, "NoPdb.dll");
        await Assert.That(WalkerTestFixtures.Compile("public class Plain { }").Emit(noPdbDll).Success).IsTrue();
        using (var noPdbReader = new SourceLinkReader(noPdbDll))
        {
            await Assert.That(noPdbReader.HasSourceLink).IsFalse();
            await Assert.That(noPdbReader.ResolveRawUrl(LinkHostPath)).IsNull();
        }

        var corruptPdb = Path.Combine(tempDir, "Corrupt.pdb");
        await File.WriteAllBytesAsync(corruptPdb, "not-a-pdb"u8.ToArray());
        await Assert.That(StandalonePdbOpener.TryOpen(corruptPdb, out _, out _)).IsFalse();

        var portableDll = Path.Combine(tempDir, "Portable.dll");
        var portablePdb = Path.Combine(tempDir, "Portable.pdb");
        EmitAssemblyWithSourceLink(LinkFixtureSource, LinkHostPath, portableDll, portablePdb);

        using (var standaloneReader = new SourceLinkReader(portableDll))
        {
            await Assert.That(standaloneReader.HasSourceLink).IsTrue();
        }

        var corruptEmbeddedDll = Path.Combine(tempDir, "CorruptEmbedded.dll");
        File.Copy(embeddedDll, corruptEmbeddedDll);
        File.Copy(portablePdb, Path.Combine(tempDir, "CorruptEmbedded.pdb"));
        CorruptEmbeddedPdbPayload(corruptEmbeddedDll, keepMpdbEnvelope: false);
        using (var fallbackReader1 = new SourceLinkReader(corruptEmbeddedDll))
        {
            await Assert.That(fallbackReader1.HasSourceLink).IsTrue();
        }

        var corruptBsjbDll = Path.Combine(tempDir, "CorruptBsjb.dll");
        File.Copy(embeddedDll, corruptBsjbDll);
        File.Copy(portablePdb, Path.Combine(tempDir, "CorruptBsjb.pdb"));
        CorruptEmbeddedPdbPayload(corruptBsjbDll, keepMpdbEnvelope: true);
        using var fallbackReader2 = new SourceLinkReader(corruptBsjbDll);
        await Assert.That(fallbackReader2.HasSourceLink).IsTrue();
    }

    /// <summary>Exercises nested global/namespace types and error/duplicate symbol skipping in <see cref="SymbolWalker"/>.</summary>
    /// <param name="comp">Fixture compilation.</param>
    /// <param name="decorated">Decorated symbol.</param>
    /// <param name="context">Walk context.</param>
    /// <returns>A task representing the assertions.</returns>
    private static async Task AssertNestedAndErrorWalkerBranchesAsync(CSharpCompilation comp, INamedTypeSymbol decorated, SymbolWalkContext context)
    {
        var globalNestedComp = WalkerTestFixtures.Compile("public class GlobalOuter { public class GlobalInner { } } namespace Ns { public class NsOuter { public class NsInner { } } }");
        var walker = new SymbolWalker();
        using var nullLinks = new NoOpLinks();
        var walked = walker.Walk("net10.0", globalNestedComp.Assembly, globalNestedComp, nullLinks);
        await Assert.That(walked.Types.Length).IsEqualTo(FourWalkedTypes);

        var pending = new Stack<INamedTypeSymbol>();
        var errorType = comp.CreateErrorTypeSymbol(null, "Broken", 0);
        pending.Push(errorType);
        pending.Push(decorated);
        var seenUids = new HashSet<string>(StringComparer.Ordinal) { decorated.GetDocumentationCommentId()! };
        var collected = new List<ApiType>();
        SymbolWalker.DrainPendingTypes(pending, collected, seenUids, context);
        await Assert.That(collected.Count).IsEqualTo(0);
        await Assert.That(TypeForwardingHelpers.IsAlreadyCollected(errorType, seenUids)).IsFalse();

        var anonTree = comp.SyntaxTrees[0];
        var semanticModel = comp.GetSemanticModel(anonTree);
        var root = await anonTree.GetRootAsync();
        INamedTypeSymbol? anonType = null;
        foreach (var node in root.DescendantNodes())
        {
            if (node is Microsoft.CodeAnalysis.CSharp.Syntax.AnonymousObjectCreationExpressionSyntax anonNode)
            {
                anonType = semanticModel.GetTypeInfo(anonNode).Type as INamedTypeSymbol;
            }
        }

        await Assert.That(TypeForwardingHelpers.IsAlreadyCollected(anonType!, seenUids)).IsFalse();
        await Assert.That(TypeForwardingHelpers.IsAlreadyCollected(decorated, seenUids)).IsTrue();

        var enumInput = new TypeBuildContext(decorated, "T:Demo.Decorated", "Demo", "Demo.Decorated", ApiDocumentation.Empty, null, [], null, [], false, null, context);
        await Assert.That(TypeBuilder.BuildEnum(enumInput).UnderlyingType.DisplayName).IsEqualTo("Decorated");
        var errorInput = enumInput with { Type = errorType };
        await Assert.That(TypeBuilder.BuildObject(errorInput)).IsNull();
    }

    /// <summary>Calls the 1-arg <see cref="SourceLinkValidator.ValidateAsync(SourceLinkEntry[])"/> overload.</summary>
    /// <param name="validator">Validator instance.</param>
    /// <returns>Broken link count task.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Task<int> ValidateNoArgsAsync(SourceLinkValidator validator) => validator.ValidateAsync([]);

    /// <summary>Calls the 2-arg <see cref="SourceLinkValidator.ValidateAsync(SourceLinkEntry[], bool)"/> overload.</summary>
    /// <param name="validator">Validator instance.</param>
    /// <returns>Broken link count task.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Task<int> ValidateFailFlagOnlyAsync(SourceLinkValidator validator) => validator.ValidateAsync([], failOnBroken: true);

    /// <summary>Runs <see cref="SourceLinkValidator.ValidateAsync(SourceLinkEntry[], bool, Microsoft.Extensions.Logging.ILogger?)"/> against a disposable loopback TCP server.</summary>
    /// <param name="validator">Validator instance.</param>
    /// <param name="logger">Target logger.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Broken link count.</returns>
    private static async Task<int> RunLoopbackValidationAsync(SourceLinkValidator validator, Microsoft.Extensions.Logging.ILogger logger, CancellationToken cancellationToken)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var serveTask = ServeTwoHeadResponsesAsync(listener, cancellationToken);
            SourceLinkEntry[] liveEntries =
            [
                new("T:Good", $"http://127.0.0.1:{port}/ok.cs#L1"),
                new("T:Bad", $"http://127.0.0.1:{port}/missing.cs#L2"),
            ];
            var brokenCount = await validator.ValidateAsync(liveEntries, failOnBroken: false, logger);
            await serveTask;
            return brokenCount;
        }
        finally
        {
            listener.Dispose();
        }
    }

    /// <summary>Emits a C# assembly with SourceLink JSON embedded in its Portable PDB (or written to a standalone PDB).</summary>
    /// <param name="sourceCode">C# source text.</param>
    /// <param name="syntaxFilePath">Syntax tree path.</param>
    /// <param name="dllPath">Output DLL path.</param>
    /// <param name="standalonePdbPath">Optional standalone PDB path.</param>
    private static void EmitAssemblyWithSourceLink(string sourceCode, string syntaxFilePath, string dllPath, string? standalonePdbPath)
    {
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var sourceBytes = encoding.GetBytes(sourceCode);
        var text = Microsoft.CodeAnalysis.Text.SourceText.From(sourceBytes, sourceBytes.Length, encoding, canBeEmbedded: true);
        var tree = CSharpSyntaxTree.ParseText(text, new(LanguageVersion.Preview), path: syntaxFilePath);
        var comp = CSharpCompilation.Create(
            Path.GetFileNameWithoutExtension(dllPath),
            [tree],
            WalkerTestFixtures.GetRuntimeReferences(),
            new(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Debug));

        var emitOptions = standalonePdbPath is null
            ? new EmitOptions(debugInformationFormat: DebugInformationFormat.Embedded)
            : new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb, pdbFilePath: standalonePdbPath);

        using var outputDllStream = File.Create(dllPath);
        using var outputPdbStream = standalonePdbPath is null ? null : File.Create(standalonePdbPath);
        using var sourceLinkStream = new MemoryStream("""{"documents":{"/src/*":"https://raw.githubusercontent.com/org/repo/abcdef/*"}}"""u8.ToArray());
        _ = comp.Emit(outputDllStream, outputPdbStream, options: emitOptions, sourceLinkStream: sourceLinkStream);
    }

    /// <summary>Overwrites the embedded Portable PDB payload bytes inside <paramref name="dllPath"/> so reading the embedded entry throws and falls back to standalone PDB.</summary>
    /// <param name="dllPath">DLL file to mutate.</param>
    /// <param name="keepMpdbEnvelope">True to write a valid MPDB deflate stream containing non-BSJB bytes so <c>provider.GetMetadataReader()</c> throws after <c>provider</c> is created.</param>
    private static void CorruptEmbeddedPdbPayload(string dllPath, bool keepMpdbEnvelope)
    {
        var bytes = File.ReadAllBytes(dllPath);
        Span<byte> sizeBytes = stackalloc byte[FourWalkedTypes];
        BinaryPrimitives.WriteInt32LittleEndian(sizeBytes, CorruptHeaderByteCount);
        using (var pe = new PEReader(new MemoryStream(bytes)))
        {
            foreach (var entry in pe.ReadDebugDirectory())
            {
                if (entry.Type != DebugDirectoryEntryType.EmbeddedPortablePdb)
                {
                    continue;
                }

                if (!keepMpdbEnvelope)
                {
                    Array.Clear(bytes, entry.DataPointer, Math.Min(CorruptHeaderByteCount, entry.DataSize));
                    continue;
                }

                using var compressed = new MemoryStream();
                compressed.Write("MPDB"u8);
                compressed.Write(sizeBytes);
                using (var deflate = new DeflateStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
                {
                    deflate.Write(new byte[CorruptHeaderByteCount]);
                }

                var payload = compressed.ToArray();
                Array.Copy(payload, 0, bytes, entry.DataPointer, payload.Length);
            }
        }

        File.WriteAllBytes(dllPath, bytes);
    }

    /// <summary>Accepts HTTP HEAD connections on <paramref name="listener"/> until two requests complete.</summary>
    /// <param name="listener">Active TCP listener.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Server loop task.</returns>
    private static async Task ServeTwoHeadResponsesAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        for (var i = 0; i < LoopbackRequestCount; i++)
        {
            using var client = await listener.AcceptTcpClientAsync(cancellationToken);
            await using var stream = client.GetStream();
            var buffer = new byte[HttpReadBufferSize];
            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (i == 0)
            {
                continue;
            }

            var requestText = Encoding.ASCII.GetString(buffer, 0, read);
            var response = requestText.Contains("/ok.cs", StringComparison.Ordinal)
                ? "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray()
                : "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray();
            await stream.WriteAsync(response, cancellationToken);
        }
    }

    /// <summary>Object whose <c>ToString</c> returns a fixed non-formattable string.</summary>
    private sealed class TextToStringObject
    {
        /// <inheritdoc />
        public override string ToString() => CustomLiteralText;
    }

    /// <summary>No-op source-link resolver.</summary>
    private sealed class NoOpLinks : ISourceLinkResolver
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public string? Resolve(ISymbol symbol) => null;

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }

    /// <summary>Custom <see cref="AttributeData"/> whose <c>AttributeClass</c> is null.</summary>
    private sealed class NullClassAttributeData : AttributeData
    {
        /// <inheritdoc />
        protected override INamedTypeSymbol? CommonAttributeClass => null;

        /// <inheritdoc />
        protected override IMethodSymbol? CommonAttributeConstructor => null;

        /// <inheritdoc />
        protected override SyntaxReference? CommonApplicationSyntaxReference => null;

        /// <inheritdoc />
        protected override ImmutableArray<TypedConstant> CommonConstructorArguments => [];

        /// <inheritdoc />
        protected override ImmutableArray<KeyValuePair<string, TypedConstant>> CommonNamedArguments => [];
    }
}
