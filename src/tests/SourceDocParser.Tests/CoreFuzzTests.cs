// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text;
using System.Text.Json;
using CsCheck;
using SourceDocParser.Model;
using SourceDocParser.SourceLink;
using SourceDocParser.TestHelpers;
using SourceDocParser.XmlDoc;
using TfmModel = SourceDocParser.Tfm.Tfm;

namespace SourceDocParser.Tests;

/// <summary>Property-based fuzzer tests for core XML doc scanners, TFM parsing, SourceLink helpers, and metadata grouping.</summary>
public class CoreFuzzTests
{
    /// <summary>Maximum string length for generated XML, TFM, and query fragments.</summary>
    private const int MaxTextLength = 40;

    /// <summary>Maximum item count for generated catalog and parameter collections.</summary>
    private const int MaxCollectionLength = 8;

    /// <summary>Minimum modern .NET major version number.</summary>
    private const int MinModernMajor = 5;

    /// <summary>Maximum modern .NET major version number tested.</summary>
    private const int MaxModernMajor = 13;

    /// <summary>Modulo divisor for alternating synthetic assembly names.</summary>
    private const int AssemblyAlternator = 2;

    /// <summary>Candidate inline and block XML documentation tag names.</summary>
    private static readonly string[] _candidateXmlTags =
    [
        "summary",
        "remarks",
        "para",
        "c",
        "code",
        "see",
        "param",
        "list",
        "item",
        "b",
        "unknown",
    ];

    /// <summary>Verifies <see cref="DocXmlParser.Parse"/> and <see cref="XmlDocToMarkdown.Convert(string)"/> never throw or hang on arbitrary malformed XML.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task XmlDocScannerAndMarkdownConverterHandleArbitraryFragments() =>
        await Assert.That(static () =>
        {
            var tagGen = Gen.Int[0, _candidateXmlTags.Length - 1].Select(static i => _candidateXmlTags[i]);
            var fragmentGen = Gen.OneOf(
                Gen.String[0, MaxTextLength],
                Gen.Select(tagGen, Gen.String[0, MaxTextLength]).Select(static t => $"<{t.Item1} cref=\"T:{t.Item2}\">{t.Item2}</{t.Item1}>"),
                Gen.String[0, MaxTextLength].Select(static s => $"<summary>&amp;&lt;&gt;{s}<see cref=\"T:Foo\"/><list type=\"table\"><item><term>{s}</term></item></list></summary>"));

            fragmentGen.Sample(static fragment =>
            {
                var raw = DocXmlParser.Parse(fragment);
                var md = new XmlDocToMarkdown().Convert(fragment);
                return raw is not null && md is not null;
            });
        }).ThrowsNothing();

    /// <summary>Verifies <see cref="TfmModel.Parse"/> is case-insensitive cached and platform suffixes rank strictly lower than base TFMs.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task TfmParseIsDeterministicAndPlatformSuffixLowersModernNetRank() =>
        await Assert.That(static () =>
        {
            var modernGen = Gen.Select(
                Gen.Int[MinModernMajor, MaxModernMajor],
                Gen.Char.AlphaNumeric.Array[1, MaxCollectionLength].Select(static c => new string(c)));

            modernGen.Sample(static (major, platform) =>
            {
                var baseMoniker = $"net{major.ToString(CultureInfo.InvariantCulture)}.0";
                var platformMoniker = $"{baseMoniker}-{platform}";
                var baseTfm = TfmModel.Parse(baseMoniker);
                var upperBaseTfm = TfmModel.Parse(baseMoniker.ToUpperInvariant());
                var platformTfm = TfmModel.Parse(platformMoniker);
                return baseTfm.IsModernNet
                    && baseTfm.Rank == upperBaseTfm.Rank
                    && string.Equals(platformTfm.Platform, platform, StringComparison.OrdinalIgnoreCase)
                    && platformTfm.Rank < baseTfm.Rank;
            });

            Gen.String[0, MaxTextLength].Sample(static raw => TfmModel.Parse(raw).Raw.Length == raw.Length);
        }).ThrowsNothing();

    /// <summary>Verifies <see cref="QueryParameterParser.Extract"/> matches case-insensitively and preserves exact values.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task QueryParameterParserExtractsFirstCaseInsensitiveMatch() =>
        await Assert.That(static () =>
        {
            var keyGen = Gen.Char.AlphaNumeric.Array[1, MaxCollectionLength].Select(static c => new string(c));
            var valGen = Gen.Char['a', 'z'].Array[0, MaxCollectionLength].Select(static c => new string(c));
            Gen.Select(keyGen, valGen, valGen).Sample(static (key, firstVal, secondVal) =>
            {
                var query = $"other=1&{key.ToUpperInvariant()}={firstVal}&{key.ToLowerInvariant()}={secondVal}";
                return QueryParameterParser.Extract(query, key) == firstVal
                    && QueryParameterParser.Extract(query, "missing_param") is null;
            });
        }).ThrowsNothing();

    /// <summary>Verifies <see cref="SourceLinkJsonParser.Parse"/> handles wildcard/exact pairs and malformed JSON cleanly.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task SourceLinkJsonParserClassifiesWildcardEntriesAndRejectsMalformedJson() =>
        await Assert.That(static () =>
        {
            var segGen = Gen.Char.AlphaNumeric.Array[1, MaxCollectionLength].Select(static c => new string(c));
            Gen.Select(segGen, segGen, Gen.Bool).Sample(static (localSeg, urlSeg, wildcard) =>
            {
                var suffix = wildcard ? "*" : string.Empty;
                var json = $"{{\"documents\":{{\"/src/{localSeg}{suffix}\":\"https://example.test/{urlSeg}{suffix}\"}}}}";
                var entries = new List<SourceLinkMapEntry>(SourceLinkJsonParser.Parse(Encoding.UTF8.GetBytes(json)));
                return entries is [var single] && single.IsWildcard == wildcard;
            });

            Gen.String[0, MaxTextLength].Sample(static arbitrary =>
            {
                try
                {
                    foreach (var entry in SourceLinkJsonParser.Parse(Encoding.UTF8.GetBytes(arbitrary)))
                    {
                        _ = entry.LocalPrefix;
                    }

                    return true;
                }
                catch (JsonException)
                {
                    return true;
                }
            });
        }).ThrowsNothing();

    /// <summary>Verifies <see cref="MetadataGrouper"/> produces sorted hierarchies and complete UID sets independent of input catalog order.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task MetadataGrouperProducesOrderIndependentSortedHierarchy() =>
        await Assert.That(static () =>
        {
            var typeSpecGen = Gen.Select(
                Gen.Char.AlphaNumeric.Array[1, MaxCollectionLength].Select(static c => new string(c)),
                Gen.Bool,
                Gen.Int[0, AssemblyAlternator + 1]).Array[0, MaxCollectionLength];

            typeSpecGen.Sample(static specs =>
            {
                var forwardTypes = BuildCatalogTypes(specs);
                var reverseTypes = (ApiType[])forwardTypes.Clone();
                Array.Reverse(reverseTypes);

                var grouper = new MetadataGrouper();
                var options = new MetadataGroupingOptions([]) { ExcludeObsolete = true };
                var forward = grouper.Group([TestData.Catalog("net10.0", forwardTypes), TestData.Catalog("net11.0", reverseTypes)], [], options);
                var reverse = grouper.Group([TestData.Catalog("net11.0", reverseTypes), TestData.Catalog("net10.0", forwardTypes)], [], options);

                return forward.CanonicalTypes.Length == reverse.CanonicalTypes.Length
                    && forward.DocumentedUids.Count == reverse.DocumentedUids.Count
                    && ArePackagesSorted(forward.Packages);
            });
        }).ThrowsNothing();

    /// <summary>Builds distinct synthetic types from generated specs.</summary>
    /// <param name="specs">Generated `(name, isObsolete, bucket)` tuples.</param>
    /// <returns>Array of synthetic API types.</returns>
    private static ApiType[] BuildCatalogTypes((string Name, bool IsObsolete, int Bucket)[] specs)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<ApiType>(specs.Length);
        for (var i = 0; i < specs.Length; i++)
        {
            var (rawName, isObsolete, bucket) = specs[i];
            var uid = $"T:Ns{bucket.ToString(CultureInfo.InvariantCulture)}.Type{rawName}";
            if (!seen.Add(uid))
            {
                continue;
            }

            var assembly = i % AssemblyAlternator == 0 ? "Alpha.Core" : "Beta.Extra";
            list.Add(TestData.ObjectType(uid, assembly) with
            {
                Name = $"Type{rawName}",
                Namespace = $"Ns{bucket.ToString(CultureInfo.InvariantCulture)}",
                IsObsolete = isObsolete,
            });
        }

        return [.. list];
    }

    /// <summary>Checks that packages and their child namespaces/types are sorted ordinally.</summary>
    /// <param name="packages">Grouped packages to inspect.</param>
    /// <returns><see langword="true"/> when sorted at every hierarchy level.</returns>
    private static bool ArePackagesSorted(ApiPackageGroup[] packages)
    {
        for (var p = 0; p < packages.Length; p++)
        {
            if (p > 0 && string.CompareOrdinal(packages[p - 1].Name, packages[p].Name) > 0)
            {
                return false;
            }

            if (!AreNamespacesSorted(packages[p].Namespaces))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Checks that namespaces and their child types are sorted ordinally.</summary>
    /// <param name="namespaces">Grouped namespaces to inspect.</param>
    /// <returns><see langword="true"/> when sorted.</returns>
    private static bool AreNamespacesSorted(ApiNamespaceGroup[] namespaces)
    {
        for (var n = 0; n < namespaces.Length; n++)
        {
            if (n > 0 && string.CompareOrdinal(namespaces[n - 1].DisplayName, namespaces[n].DisplayName) > 0)
            {
                return false;
            }

            if (!AreTypesSorted(namespaces[n].Types))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Checks that types within a namespace are sorted by name then generic arity.</summary>
    /// <param name="types">Grouped types to inspect.</param>
    /// <returns><see langword="true"/> when sorted.</returns>
    private static bool AreTypesSorted(ApiTypeGroup[] types)
    {
        for (var t = 1; t < types.Length; t++)
        {
            var nameCmp = string.CompareOrdinal(types[t - 1].Type.Name, types[t].Type.Name);
            if (nameCmp > 0 || (nameCmp == 0 && types[t - 1].Type.Arity > types[t].Type.Arity))
            {
                return false;
            }
        }

        return true;
    }
}
