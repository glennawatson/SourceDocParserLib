// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using ICSharpCode.Decompiler.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SourceDocParser.LibCompilation;
using SourceDocParser.Tfm;

namespace SourceDocParser.Tests;

/// <summary>Unit tests for compilation loading, missing-reference inspection, SDK/ref-pack discovery, XML doc caching, and TFM resolution edge cases.</summary>
public class LibCompilationAndTfmEdgeTests
{
    /// <summary>Primary modern TFM constant.</summary>
    private const string Net10 = "net10.0";

    /// <summary>.NET 9 TFM constant.</summary>
    private const string Net9 = "net9.0";

    /// <summary>.NET 8 TFM constant.</summary>
    private const string Net8 = "net8.0";

    /// <summary>Patch-level modern TFM constant.</summary>
    private const string Net10Patch = "net10.0.1";

    /// <summary>.NET Framework 4.7.2 TFM constant.</summary>
    private const string Net472 = "net472";

    /// <summary>Unsupported synthetic TFM constant.</summary>
    private const string UnsupportedTfm = "unsupported_tfm_xyz";

    /// <summary>Stub sentinel component 255.</summary>
    private const int StubMax = 255;

    /// <summary>Small byte budget used to trigger oversized-document bypass in <see cref="XmlDocumentationCache"/>.</summary>
    private const int TinyCacheBudgetBytes = 70_000;

    /// <summary>Medium byte budget holding one small XML file while evicting the older entry on the second insert.</summary>
    private const int SingleEntryCacheBudgetBytes = 90_000;

    /// <summary>Repeat count for oversized XML doc text.</summary>
    private const int OversizedXmlCharCount = 2_000;

    /// <summary>Major version 6 used to exercise the modern .NET guard in <see cref="TfmResolver.IsLegacyDotNetFramework"/>.</summary>
    private const int ModernMajorSix = 6;

    /// <summary>Legacy .NET Framework 4 major version.</summary>
    private const int NetFxMajorFour = 4;

    /// <summary>Legacy .NET Framework 4.5 minor version.</summary>
    private const int NetFxMinorFive = 5;

    /// <summary>Supported .NET Framework 4.7 minor version.</summary>
    private const int NetFxMinorSeven = 7;

    /// <summary>Supported .NET Framework 4.7.2 build version.</summary>
    private const int NetFxBuildTwo = 2;

    /// <summary>Rank expected for netstandard1.6.</summary>
    private const int ExpectedNetStandardDefaultRank = 480;

    /// <summary>Rank expected for net472.</summary>
    private const int ExpectedNetFrameworkRank = 300;

    /// <summary>Rank expected for unparseable modern net version.</summary>
    private const int ExpectedModernNetFallbackRank = 550;

    /// <summary>C# source for the missing dependency assembly in <see cref="ApiReferenceInspector"/> tests.</summary>
    private const string MissingDepSource =
        """
        namespace MissingDep;
        public class DepType { }
        public sealed class DepAttrAttribute : System.Attribute
        {
            public DepAttrAttribute(object? a, System.Type? t, int[]? arr) { }
            public object? Named { get; set; }
        }
        """;

    /// <summary>Verifies <see cref="ApiReferenceInspector"/> across nested types, events, unmanaged function pointers, custom modifiers, and attribute constants.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task ApiReferenceInspectorCoversNestedEventsUnmanagedPointersModifiersAndAttributes()
    {
        using var temp = new TempDirectory();
        var depDll = Path.Combine(temp.Path, "MissingDep.dll");
        var depComp = CSharpCompilation.Create(
            "MissingDep",
            [CSharpSyntaxTree.ParseText(MissingDepSource)],
            WalkerTestFixtures.GetRuntimeReferences(),
            new(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(depComp.Emit(depDll).Success).IsTrue();

        var consumerDll = Path.Combine(temp.Path, "Consumer.dll");
        var consumerComp = CSharpCompilation.Create(
            "Consumer",
            [CSharpSyntaxTree.ParseText(
                """
                using System;
                using System.Runtime.CompilerServices;
                using System.Runtime.InteropServices;
                using MissingDep;
                namespace ConsumerNs;
                internal class InternalRoot { }
                public sealed class LocalAttrAttribute : Attribute
                {
                    public LocalAttrAttribute(object? a, Type? t, int[]? arr) { }
                    public int[]? Named { get; set; }
                }
                [DepAttr(null, typeof(DepType), new[] { 1, 2 }, Named = typeof(int))]
                [LocalAttr(null, typeof(int), new[] { 1, 2 }, Named = new[] { 1 })]
                public unsafe class Host : IDisposable
                {
                    public volatile int VolatileField;
                    public dynamic? DynamicProp => null;
                    public event Action<DepType>? Changed;
                    public delegate* unmanaged[Cdecl, SuppressGCTransition]<int, void> Callback;
                    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl), typeof(CallConvSuppressGCTransition) })]
                    public static void NativeCallback(int value) { }
                    public void TakeIn(in DepType item) { }
                    public void Dispose() { }
                    public class NestedPublic { public DepType? Value { get; set; } }
                    private class NestedPrivate { public DepType? Secret; }
                }
                """)],
            [.. WalkerTestFixtures.GetRuntimeReferences(), MetadataReference.CreateFromFile(depDll)],
            new(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        await Assert.That(consumerComp.Emit(consumerDll).Success).IsTrue();
        await Assert.That(ApiReferenceInspector.GetMissingReferences(consumerComp.Assembly, includePrivateMembers: false).Length).IsEqualTo(0);

        var logger = new AssemblyMetadataReaderAndGrouperTests.AllLevelsCapturingLogger();
        using var loader = new CompilationLoader(logger, includeXmlDocumentation: false) { UseOnlySuppliedReferences = true };
        var (_, assemblyPublic) = loader.Load(consumerDll, [with(StringComparer.OrdinalIgnoreCase)], includePrivateMembers: false);
        var (_, assemblyPrivate) = loader.Load(consumerDll, [with(StringComparer.OrdinalIgnoreCase)], includePrivateMembers: true);

        await Assert.That(ApiReferenceInspector.GetMissingReferences(assemblyPublic, includePrivateMembers: false).Length).IsGreaterThan(0);
        await Assert.That(ApiReferenceInspector.GetMissingReferences(assemblyPrivate, includePrivateMembers: true).Length).IsGreaterThan(0);
        await Assert.That(ApiReferenceInspector.GetMissingReferences(assemblyPrivate, includePrivateMembers: false).Length).IsGreaterThan(0);
        await Assert.That(logger.Messages.Count).IsGreaterThan(0);
    }

    /// <summary>Verifies <see cref="MetadataReferenceCache"/> constructors and <see cref="XmlDocumentationCache"/> budget, reload, and disposal paths.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task MetadataReferenceCacheAndXmlDocumentationCacheHandleBudgetsAndDisposal(CancellationToken cancellationToken)
    {
        using var temp = new TempDirectory();
        var dllA = Path.Combine(temp.Path, "A.dll");
        var dllB = Path.Combine(temp.Path, "B.dll");
        var selfDll = typeof(CompilationLoader).Assembly.Location;
        File.Copy(selfDll, dllA);
        File.Copy(selfDll, dllB);
        await File.WriteAllTextAsync(Path.ChangeExtension(dllA, ".xml"), "<doc><members><member name=\"T:A\"><summary>a</summary></member></members></doc>", cancellationToken);
        await File.WriteAllTextAsync(Path.ChangeExtension(dllB, ".xml"), "<doc><members><member name=\"T:B\"><summary>b</summary></member></members></doc>", cancellationToken);

        var logger = new AssemblyMetadataReaderAndGrouperTests.AllLevelsCapturingLogger();
        using (var refCache1 = new MetadataReferenceCache(logger))
        using (var refCache2 = new MetadataReferenceCache(logger, includeXmlDocumentation: false))
        {
            await Assert.That(refCache1.Get(dllA)).IsNotNull();
            await Assert.That(refCache2.Get(dllA)).IsNotNull();
        }

        using (var defaultDocCache = new XmlDocumentationCache())
        {
            await Assert.That(defaultDocCache.GetCore(dllA, logger)).IsNotNull();
            await Assert.That(defaultDocCache.GetCore(dllA, logger)).IsNotNull();
            await Assert.That(defaultDocCache.GetCore(Path.Combine(temp.Path, "NoXml.dll"), logger)).IsNull();
        }

        using (var evictionCache = new XmlDocumentationCache(SingleEntryCacheBudgetBytes))
        {
            await Assert.That(evictionCache.GetCore(dllA, logger)).IsNotNull();
            await Assert.That(evictionCache.GetCore(dllB, logger)).IsNotNull();
        }

        var dllOversized = Path.Combine(temp.Path, "Big.dll");
        File.Copy(selfDll, dllOversized);
        await File.WriteAllTextAsync(
            Path.ChangeExtension(dllOversized, ".xml"),
            $"<doc><members><member name=\"T:Big\"><summary>{new string('x', OversizedXmlCharCount)}</summary></member></members></doc>",
            cancellationToken);

        var tinyCache = new XmlDocumentationCache(TinyCacheBudgetBytes);
        await Assert.That(tinyCache.GetCore(dllOversized, logger)).IsNotNull();

        var dllUnreadable = Path.Combine(temp.Path, "Unreadable.dll");
        File.Copy(selfDll, dllUnreadable);
        var unreadableXml = Path.ChangeExtension(dllUnreadable, ".xml");
        await File.WriteAllTextAsync(unreadableXml, "<doc/>", cancellationToken);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(unreadableXml, UnixFileMode.None);
            try
            {
                await Assert.That(tinyCache.GetCore(dllUnreadable, logger)).IsNull();
            }
            finally
            {
                File.SetUnixFileMode(unreadableXml, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }

        tinyCache.Dispose();
        await Assert.That(() => tinyCache.GetCore(dllA, logger)).Throws<ObjectDisposedException>();
    }

    /// <summary>Verifies <see cref="DotNetSdkLocator"/> and <see cref="DotNetSdkLocatorInputs"/> platform and PATH branches.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task SdkLocatorCoversPlatformSnapshotsAndPathProbing(CancellationToken cancellationToken)
    {
        await Assert.That(DotNetSdkLocator.EnumerateInstallRoots()).IsNotNull();
        await Assert.That(DotNetSdkLocator.EnumeratePackRoots()).IsNotNull();

        var winSnap = DotNetSdkLocatorInputs.CreateSnapshot(isWindows: true, isMacOs: false, isLinux: false);
        var macSnap = DotNetSdkLocatorInputs.CreateSnapshot(isWindows: false, isMacOs: true, isLinux: false);
        var otherSnap = DotNetSdkLocatorInputs.CreateSnapshot(isWindows: false, isMacOs: false, isLinux: false);
        await Assert.That(winSnap.IsWindows).IsTrue();
        await Assert.That(macSnap.IsMacOs).IsTrue();
        await Assert.That(DotNetSdkLocator.GetDefaultInstallRoots(otherSnap).Count).IsEqualTo(0);

        var emptyWinInputs = new DotNetSdkLocatorInputs(null, null, null, null, null, null, IsWindows: true, IsMacOs: false, IsLinux: false);
        await Assert.That(DotNetSdkLocator.GetDefaultInstallRoots(emptyWinInputs).Count).IsEqualTo(0);
        await Assert.That(DotNetSdkLocator.EnumeratePackRoots(emptyWinInputs).Count).IsEqualTo(0);

        using var temp = new TempDirectory();
        var winBinDir = Path.Combine(temp.Path, "winbin");
        _ = Directory.CreateDirectory(winBinDir);
        await File.WriteAllTextAsync(Path.Combine(winBinDir, "dotnet.exe"), string.Empty, cancellationToken);

        var badPath = $"bad\0entry{Path.PathSeparator}{winBinDir}";
        var winPathInputs = new DotNetSdkLocatorInputs(winBinDir, winBinDir, badPath, null, temp.Path, temp.Path, IsWindows: true, IsMacOs: false, IsLinux: false);
        await Assert.That(DotNetSdkLocator.GetDotnetDirFromPath(winPathInputs)).IsEqualTo(winBinDir);
        await Assert.That(DotNetSdkLocator.EnumerateInstallRoots(winPathInputs).Count).IsEqualTo(1);

        var missPathInputs = new DotNetSdkLocatorInputs(null, null, temp.Path, null, null, null, IsWindows: false, IsMacOs: false, IsLinux: true);
        await Assert.That(DotNetSdkLocator.GetDotnetDirFromPath(missPathInputs)).IsNull();
    }

    /// <summary>Verifies <see cref="RefPackProbe"/> and <see cref="UnresolvableReferenceFilter"/> branches.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task RefPackProbeAndUnresolvableFilterHandlePrereleasesAndSentinels(CancellationToken cancellationToken)
    {
        using var temp = new TempDirectory();
        await Assert.That(RefPackProbe.ProbeRefPackRefDirs([], [Net10]).Count).IsEqualTo(0);
        await Assert.That(RefPackProbe.ProbeRefPackRefDirs([temp.Path], []).Count).IsEqualTo(0);

        var packsRoot = Path.Combine(temp.Path, "packs");
        _ = Directory.CreateDirectory(Path.Combine(packsRoot, "Empty.App.Ref"));
        _ = Directory.CreateDirectory(Path.Combine(packsRoot, "NoRef.App.Ref", "8.0.1"));
        _ = Directory.CreateDirectory(Path.Combine(packsRoot, "Pre.App.Ref", "9.0.0-preview.2", "ref", Net10));
        _ = Directory.CreateDirectory(Path.Combine(packsRoot, "Pre.App.Ref", "9.0.0-preview.10", "ref", Net10));
        await File.WriteAllTextAsync(Path.Combine(packsRoot, "FileNotDir.Ref"), "not a directory", cancellationToken);

        var refDirs = RefPackProbe.ProbeRefPackRefDirs([packsRoot, packsRoot], [Net10]);
        await Assert.That(refDirs.Count).IsEqualTo(1);
        await Assert.That(refDirs[0].Contains("preview.10", StringComparison.Ordinal)).IsTrue();

        await Assert.That(static () => UnresolvableReferenceFilter.IsKnownUnresolvable(null!)).Throws<ArgumentNullException>();
        await Assert.That(UnresolvableReferenceFilter.IsStubVersion(null)).IsFalse();
        await Assert.That(UnresolvableReferenceFilter.IsStubVersion(new(0, 0, 0, 0))).IsTrue();
        await Assert.That(UnresolvableReferenceFilter.IsStubVersion(new(0, 0, 0, 1))).IsFalse();
        await Assert.That(UnresolvableReferenceFilter.IsStubVersion(new(0, 0, 1, 0))).IsFalse();
        await Assert.That(UnresolvableReferenceFilter.IsStubVersion(new(0, 1, 0, 0))).IsFalse();
        await Assert.That(UnresolvableReferenceFilter.IsStubVersion(new(StubMax, StubMax, StubMax, StubMax))).IsTrue();
        await Assert.That(UnresolvableReferenceFilter.IsStubVersion(new(StubMax, StubMax, StubMax, 1))).IsFalse();
        await Assert.That(UnresolvableReferenceFilter.IsStubVersion(new(StubMax, StubMax, 1, StubMax))).IsFalse();
        await Assert.That(UnresolvableReferenceFilter.IsStubVersion(new(StubMax, 1, StubMax, StubMax))).IsFalse();
        await Assert.That(UnresolvableReferenceFilter.IsStubVersion(new(1, 0, 0, 0))).IsFalse();

        var presentationStubDll = Path.Combine(temp.Path, "PresentationCore.dll");
        var presentationStub = CSharpCompilation.Create(
            "PresentationCore",
            [CSharpSyntaxTree.ParseText("namespace System.Windows { public class UIElement { } }", cancellationToken: cancellationToken)],
            WalkerTestFixtures.GetRuntimeReferences(),
            new(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(presentationStub.Emit(presentationStubDll, cancellationToken: cancellationToken).Success).IsTrue();

        var wpfConsumerDll = Path.Combine(temp.Path, "WpfConsumer.dll");
        var wpfConsumer = CSharpCompilation.Create(
            "WpfConsumer",
            [CSharpSyntaxTree.ParseText("public class Host : System.Windows.UIElement { }", cancellationToken: cancellationToken)],
            [.. WalkerTestFixtures.GetRuntimeReferences(), MetadataReference.CreateFromFile(presentationStubDll)],
            new(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(wpfConsumer.Emit(wpfConsumerDll, cancellationToken: cancellationToken).Success).IsTrue();

        using var wpfPe = new PEFile(wpfConsumerDll);
        foreach (var asmRef in wpfPe.AssemblyReferences)
        {
            _ = UnresolvableReferenceFilter.IsKnownUnresolvable(asmRef);
        }
    }

    /// <summary>Verifies <see cref="Tfm.Tfm"/> ranking and <see cref="TfmResolver"/> fallback/unsupported/major-version branches.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task TfmAndTfmResolverCoverAllRankingsAndFallbackBranches()
    {
        var netFx = SourceDocParser.Tfm.Tfm.Parse(Net472);
        var netStd16 = SourceDocParser.Tfm.Tfm.Parse("netstandard1.6");
        var netInvalid = SourceDocParser.Tfm.Tfm.Parse("netinvalid");
        var net5 = SourceDocParser.Tfm.Tfm.Parse("net5");
        var net3 = SourceDocParser.Tfm.Tfm.Parse("net3");

        await Assert.That(netFx.IsNetFramework).IsTrue();
        await Assert.That(netFx.Rank).IsEqualTo(ExpectedNetFrameworkRank);
        await Assert.That(netStd16.Rank).IsEqualTo(ExpectedNetStandardDefaultRank);
        await Assert.That(netInvalid.Rank).IsEqualTo(ExpectedModernNetFallbackRank);
        await Assert.That(net5.IsModernNet).IsTrue();
        await Assert.That(net3.IsModernNet).IsFalse();

        await Assert.That(TfmResolver.SelectAllSupportedTfms([Net10], Net8, []).Count).IsEqualTo(0);
        await Assert.That(TfmResolver.SelectCompatibleTfms(UnsupportedTfm, [Net10]).Count).IsEqualTo(0);
        await Assert.That(TfmResolver.SelectCompatibleTfms(Net10, [UnsupportedTfm, "netstandard2.0"]).Count).IsEqualTo(1);

        await Assert.That(TfmResolver.FindBestRefsTfm("net10.0-android", [Net9, Net8])).IsEqualTo(Net9);
        await Assert.That(TfmResolver.FindBestRefsTfmSlow(UnsupportedTfm, [Net10])).IsNull();
        await Assert.That(TfmResolver.FindBestRefsTfmSlow("netstandard2.0", [UnsupportedTfm, Net472, "net48"])).IsNull();
        await Assert.That(TfmResolver.FindBestRefsTfmSlow("monoandroid90", [Net10])).IsNull();

        await Assert.That(TfmResolver.FindPreferredMajorVersionMatch([Net8, Net10Patch], [Net9, "net10.0-windows"])).IsEqualTo(Net10Patch);
        await Assert.That(TfmResolver.MatchesAnyPreference(Net10Patch, [Net9, "net10.0-windows"])).IsTrue();

        await Assert.That(TfmResolver.IsLegacyOnlyTfm(string.Empty)).IsFalse();
        await Assert.That(TfmResolver.IsLegacyOnlyTfm(UnsupportedTfm)).IsTrue();
        await Assert.That(TfmResolver.IsLegacyOnlyTfm("net45")).IsTrue();
        await Assert.That(TfmResolver.IsLegacyOnlyTfm(Net472)).IsFalse();
        await Assert.That(TfmResolver.IsLegacyDotNetFramework(new(ModernMajorSix, 0))).IsFalse();
        await Assert.That(TfmResolver.IsLegacyDotNetFramework(new(NetFxMajorFour, NetFxMinorFive))).IsTrue();
        await Assert.That(TfmResolver.IsLegacyDotNetFramework(new(NetFxMajorFour, NetFxMinorSeven, NetFxBuildTwo))).IsFalse();
    }
}
