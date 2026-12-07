// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Buffers;
using System.Globalization;
using CsCheck;
using SourceDocParser.Model;
using SourceDocParser.TestHelpers;
using SourceDocParser.Zensical.Options;
using SourceDocParser.Zensical.Pages;
using SourceDocParser.Zensical.Routing;

namespace SourceDocParser.Zensical.Tests;

/// <summary>Property-based fuzzer tests for Zensical routing, anchor slugs, escaping, and page planning invariants.</summary>
public class ZensicalFuzzTests
{
    /// <summary>Maximum string length for generated text and identifier fragments.</summary>
    private const int MaxTextLength = 32;

    /// <summary>Maximum collection size for generated slug and type batches.</summary>
    private const int MaxBatchCount = 12;

    /// <summary>Maximum generic arity tested in formatting helpers.</summary>
    private const int MaxArity = 6;

    /// <summary>Maximum separate-page member threshold tested in page planning.</summary>
    private const int MaxThreshold = 6;

    /// <summary>Maximum page budget tested in page planning.</summary>
    private const int MaxBudget = 25;

    /// <summary>Modulo bucket divisor used to spread synthetic types across namespaces.</summary>
    private const int NamespaceAlternator = 2;

    /// <summary>Path separator search set for filename tail extraction.</summary>
    private static readonly SearchValues<char> PathSeparators = SearchValues.Create("/\\");

    /// <summary>Verifies <see cref="UidNormaliser.Normalise"/> and <see cref="UidNormaliser.ToAutorefId"/> are idempotent and backtick-free.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task UidNormaliserIsIdempotentAndAutorefSafe() =>
        await Assert.That(static () =>
        {
            var rawGen = Gen.OneOf(
                Gen.String[0, MaxTextLength],
                Gen.String[0, MaxTextLength].Select(static s => $"T:{s}"),
                Gen.Select(Gen.Char.AlphaNumeric.Array[1, MaxBatchCount], Gen.Int[1, MaxArity]).Select(static t =>
                    BuildConstructedGenericUid(new(t.Item1), t.Item2)));

            rawGen.Sample(static uid =>
            {
                var once = UidNormaliser.Normalise(uid);
                var twice = UidNormaliser.Normalise(once);
                var autoref = UidNormaliser.ToAutorefId(uid);
                return once == twice && !autoref.Contains('`', StringComparison.Ordinal);
            });
        }).ThrowsNothing();

    /// <summary>Verifies <see cref="AnchorSlugBuilder"/> produces distinct lowercase ASCII slugs for arbitrary colliding inputs.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task AnchorSlugBuilderProducesUniqueAsciiSlugs() =>
        await Assert.That(static () =>
        {
            var batchGen = Gen.Select(Gen.String[0, MaxTextLength], Gen.String[0, MaxBatchCount])
                .Array[1, MaxBatchCount];

            batchGen.Sample(static pairs =>
            {
                var builder = new AnchorSlugBuilder();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                for (var i = 0; i < pairs.Length; i++)
                {
                    var (scope, name) = pairs[i];
                    var slug = builder.AllocateMember(scope, name);
                    if (slug.Length == 0 || !seen.Add(slug) || !IsValidSlug(slug))
                    {
                        return false;
                    }
                }

                return true;
            });
        }).ThrowsNothing();

    /// <summary>Verifies <see cref="ZensicalEmitterHelpers.EscapeTableCell"/> removes raw line breaks and unescaped pipes.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task EscapeTableCellLeavesNoUnescapedPipesOrLineBreaks() =>
        await Assert.That(static () =>
            Gen.String[0, MaxTextLength].Sample(static input =>
            {
                var escaped = ZensicalEmitterHelpers.EscapeTableCell(input);
                if (escaped.Contains('\n', StringComparison.Ordinal) || escaped.Contains('\r', StringComparison.Ordinal))
                {
                    return false;
                }

                var inlineEscaped = ZensicalEmitterHelpers.EscapeInlinePipes(input);
                return HasAllPipesPrecededByBackslash(escaped) && HasAllPipesPrecededByBackslash(inlineEscaped);
            })).ThrowsNothing();

    /// <summary>Verifies <see cref="ZensicalEmitterHelpers.MemberFileStem"/> never returns the reserved directory index stem.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task MemberFileStemNeverCollidesWithIndexLandingPage() =>
        await Assert.That(static () =>
        {
            var nameGen = Gen.OneOf(
                Gen.String[1, MaxTextLength],
                Gen.Const("index"),
                Gen.Const("Index"),
                Gen.Const("Sub/INDEX"));

            nameGen.Sample(static name =>
            {
                var stem = ZensicalEmitterHelpers.MemberFileStem(name);
                var tail = stem[(stem.AsSpan().LastIndexOfAny(PathSeparators) + 1)..];
                return !string.Equals(tail, "index", StringComparison.OrdinalIgnoreCase)
                    && !stem.Contains('<', StringComparison.Ordinal)
                    && !stem.Contains('>', StringComparison.Ordinal)
                    && !stem.Contains(':', StringComparison.Ordinal);
            });
        }).ThrowsNothing();

    /// <summary>Verifies <see cref="ZensicalPagePlanner.EstimatePageCount(GroupedApiMetadata, ZensicalEmitterOptions)"/> is monotonic and matches emitted page count.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task PagePlannerIsMonotonicAndMatchesActualEmittedPages()
    {
        var specGen = Gen.Select(
            Gen.Int[1, MaxArity].Array[0, MaxArity],
            Gen.Int[0, MaxThreshold],
            Gen.Int[1, MaxBudget]);

        await specGen.SampleAsync(static async (memberCounts, threshold, budget) =>
        {
            var grouped = BuildSyntheticGroupedMetadata(memberCounts);
            var memberCount = ZensicalPagePlanner.EstimatePageCount(grouped, ZensicalPageLayout.MemberPages, threshold);
            var kindCount = ZensicalPagePlanner.EstimatePageCount(grouped, ZensicalPageLayout.MemberKindPages, threshold);
            var typeCount = ZensicalPagePlanner.EstimatePageCount(grouped, ZensicalPageLayout.TypePages, threshold);
            var namespaceCount = ZensicalPagePlanner.EstimatePageCount(grouped, ZensicalPageLayout.NamespacePages, threshold);
            var packageCount = ZensicalPagePlanner.EstimatePageCount(grouped, ZensicalPageLayout.PackagePages, threshold);

            if (!(memberCount >= kindCount && kindCount >= typeCount && typeCount >= namespaceCount && namespaceCount >= packageCount))
            {
                return false;
            }

            var options = ZensicalEmitterOptions.Default with { Layout = ZensicalPageLayout.MemberPages, MinimumMembersForSeparatePages = threshold, MaxPages = budget };
            var planned = ZensicalPagePlanner.EstimatePageCount(grouped, options);
            var sink = new CountingPageSink();
            await new ZensicalDocumentationEmitter(options).EmitGroupedAsync(grouped, sink, CancellationToken.None);
            return planned == sink.Count && (planned <= budget || planned == packageCount);
        });
    }

    /// <summary>Builds a constructed generic UID string like <c>T:Ns.Foo{`0,`1}</c> without LINQ.</summary>
    /// <param name="name">Simple type name.</param>
    /// <param name="arity">Number of generic parameters.</param>
    /// <returns>Constructed generic UID.</returns>
    private static string BuildConstructedGenericUid(string name, int arity)
    {
        var args = new string[arity];
        for (var i = 0; i < arity; i++)
        {
            args[i] = $"`{i.ToString(CultureInfo.InvariantCulture)}";
        }

        return $"T:Ns.{name}{{{string.Join(",", args)}}}";
    }

    /// <summary>Checks that a generated anchor slug contains only lowercase ASCII letters, digits, or hyphens.</summary>
    /// <param name="slug">Slug to validate.</param>
    /// <returns><see langword="true"/> when valid.</returns>
    private static bool IsValidSlug(string slug)
    {
        for (var i = 0; i < slug.Length; i++)
        {
            if (slug[i] is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '-'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Checks that every pipe character in <paramref name="text"/> is immediately preceded by a backslash.</summary>
    /// <param name="text">Escaped text to inspect.</param>
    /// <returns><see langword="true"/> when every pipe has a preceding backslash.</returns>
    private static bool HasAllPipesPrecededByBackslash(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '|' && (i == 0 || text[i - 1] != '\\'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Builds a deterministic grouped catalog with one object type per entry in <paramref name="memberCounts"/>.</summary>
    /// <param name="memberCounts">Overload group counts per type.</param>
    /// <returns>Grouped API metadata.</returns>
    private static GroupedApiMetadata BuildSyntheticGroupedMetadata(int[] memberCounts)
    {
        var types = new ApiType[memberCounts.Length];
        for (var i = 0; i < memberCounts.Length; i++)
        {
            var typeUid = $"T:Demo.Type{i.ToString(CultureInfo.InvariantCulture)}";
            var typeName = $"Type{i.ToString(CultureInfo.InvariantCulture)}";
            var count = memberCounts[i];
            var members = new ApiMember[count];
            for (var m = 0; m < count; m++)
            {
                var methodName = $"Method{m.ToString(CultureInfo.InvariantCulture)}";
                members[m] = new(
                    Name: methodName,
                    Uid: $"M:Demo.{typeName}.{methodName}",
                    Kind: ApiMemberKind.Method,
                    IsStatic: false,
                    IsExtension: false,
                    IsRequired: false,
                    IsVirtual: false,
                    IsOverride: false,
                    IsAbstract: false,
                    IsSealed: false,
                    Signature: $"public void {methodName}()",
                    Parameters: [],
                    TypeParameters: [],
                    ReturnType: null,
                    ContainingTypeUid: typeUid,
                    ContainingTypeName: typeName,
                    SourceUrl: null,
                    Documentation: ApiDocumentation.Empty,
                    IsObsolete: false,
                    ObsoleteMessage: null,
                    Attributes: []);
            }

            types[i] = TestData.ObjectType(typeUid, "DemoPkg") with
            {
                Name = typeName,
                Namespace = i % NamespaceAlternator == 0 ? "Demo.Core" : "Demo.Extra",
                Members = members,
            };
        }

        return new MetadataGrouper().Group(types, [], MetadataGroupingOptions.Default);
    }

    /// <summary>Thread-safe in-memory page counter for parallel property sampling.</summary>
    private sealed class CountingPageSink : IPageSink
    {
        /// <summary>Backing page counter updated atomically across worker threads.</summary>
        private int _count;

        /// <summary>Gets the number of pages written.</summary>
        public int Count => Volatile.Read(ref _count);

        /// <inheritdoc />
        public void WritePage(string relativePath, System.Text.StringBuilder builder) =>
            _ = Interlocked.Increment(ref _count);

        /// <inheritdoc />
        public Task WritePageAsync(string relativePath, System.Text.StringBuilder builder, CancellationToken cancellationToken)
        {
            _ = Interlocked.Increment(ref _count);
            return Task.CompletedTask;
        }
    }
}
