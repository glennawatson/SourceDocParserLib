// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Text.Json;
using CsCheck;
using SourceDocParser.NuGet.Infrastructure;
using SourceDocParser.NuGet.Readers;
using SourceDocParser.TestHelpers;

namespace SourceDocParser.NuGet.Tests;

/// <summary>Property-based fuzzer tests for NuGet exclusion filters, path normalisers, credential unescaping, and config readers.</summary>
public class NuGetFuzzTests
{
    /// <summary>Maximum string length for generated package IDs, paths, and config fragments.</summary>
    private const int MaxTextLength = 32;

    /// <summary>Maximum collection size for generated exclude rules.</summary>
    private const int MaxRuleCount = 6;

    /// <summary>Verifies <see cref="PackageExclusionFilter.IsExcludedByUser"/> and <see cref="PackageExclusionFilter.IsDefaultTransitiveSkip"/> are case-insensitive.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task PackageExclusionFilterIsCaseInsensitiveAndMatchesRuntimePrefixes() =>
        await Assert.That(static () =>
        {
            var strGen = Gen.String[0, MaxTextLength];
            var arrGen = strGen.Array[0, MaxRuleCount];

            Gen.Select(strGen, arrGen, arrGen).Sample(static (id, exact, prefixes) =>
            {
                var lower = PackageExclusionFilter.IsExcludedByUser(id.ToLowerInvariant(), exact, prefixes);
                var upper = PackageExclusionFilter.IsExcludedByUser(id.ToUpperInvariant(), exact, prefixes);
                var skipLower = PackageExclusionFilter.IsDefaultTransitiveSkip(id.ToLowerInvariant());
                var skipUpper = PackageExclusionFilter.IsDefaultTransitiveSkip(id.ToUpperInvariant());
                return lower == upper && skipLower == skipUpper;
            });

            Gen.Char.AlphaNumeric.Array[1, MaxRuleCount].Select(static c => new string(c)).Sample(static suffix =>
                PackageExclusionFilter.IsDefaultTransitiveSkip($"runtime.{suffix}")
                && PackageExclusionFilter.IsDefaultTransitiveSkip($"Microsoft.NETCore.Platforms.{suffix}")
                && PackageExclusionFilter.IsDefaultTransitiveSkip($"Microsoft.NET.Native.{suffix}"));
        }).ThrowsNothing();

    /// <summary>Verifies <see cref="PathSeparatorHelpers"/> normalises mixed slashes and ensures a single trailing forward slash.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task PathSeparatorHelpersNormaliseMixedSlashesIdempotently() =>
        await Assert.That(static () =>
        {
            var segGen = Gen.Char.AlphaNumeric.Array[1, MaxRuleCount].Select(static c => new string(c));
            var pathGen = Gen.Select(segGen, segGen, Gen.Bool).Select(static t =>
                t.Item3 ? $"{t.Item1}\\{t.Item2}" : $"{t.Item1}/{t.Item2}");

            pathGen.Sample(static rawPath =>
            {
                var archivePrefix = PathSeparatorHelpers.EnsureTrailingForwardSlash(rawPath);
                var secondPass = PathSeparatorHelpers.EnsureTrailingForwardSlash(archivePrefix);
                var platformPath = PathSeparatorHelpers.ToPlatformPath(rawPath);
                var oppositeSep = Path.DirectorySeparatorChar == '/' ? '\\' : '/';
                return archivePrefix == secondPass
                    && archivePrefix.EndsWith('/')
                    && !archivePrefix.Contains('\\', StringComparison.Ordinal)
                    && !platformPath.Contains(oppositeSep, StringComparison.Ordinal);
            });
        }).ThrowsNothing();

    /// <summary>Verifies <see cref="TextHelpers"/> predicates and trailing slash helper agree with string primitives.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task TextHelpersPredicatesMatchStringSemantics() =>
        await Assert.That(static () =>
            Gen.String[0, MaxTextLength].Sample(static text =>
            {
                var hasVal = TextHelpers.HasValue(text) == !string.IsNullOrEmpty(text);
                var hasNonWs = TextHelpers.HasNonWhitespace(text) == !string.IsNullOrWhiteSpace(text);
                var withSlash = TextHelpers.EnsureTrailingSlash(text);
                return hasVal && hasNonWs && withSlash.EndsWith('/') && TextHelpers.EnsureTrailingSlash(withSlash) == withSlash;
            })).ThrowsNothing();

    /// <summary>Verifies <see cref="PackageSourceCredentialParser"/> decodes <c>_x0020_</c> escapes and preserves unknown <c>%VAR%</c> tokens.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task PackageSourceCredentialParserUnescapesSpacesAndPreservesUnsetVariables() =>
        await Assert.That(static () =>
        {
            var wordGen = Gen.Char.AlphaNumeric.Array[1, MaxRuleCount].Select(static c => new string(c));
            Gen.Select(wordGen, wordGen).Sample(static (left, right) =>
            {
                var escaped = $"{left}_x0020_{right}";
                var unescaped = PackageSourceCredentialParser.UnescapeSourceName(escaped);
                var unknownEnv = $"%UNSET_SOURCEDOC_FUZZ_{left}_{right}%";
                var expanded = PackageSourceCredentialParser.ExpandEnvironmentVariables(unknownEnv);
                return unescaped == $"{left} {right}" && expanded == unknownEnv;
            });
        }).ThrowsNothing();

    /// <summary>Verifies <see cref="PackageConfigReader.Read(string)"/> rejects malformed JSON files with <see cref="JsonException"/>.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task PackageConfigReaderHandlesMalformedPayloadsCleanly() =>
        await Assert.That(static () =>
        {
            using var scratch = new ScratchDirectory();
            var rootDir = scratch.Path;
            var payloadGen = Gen.OneOf(
                Gen.String[0, MaxTextLength],
                Gen.Const("{\"nugetPackageOwners\":[\"demo\"],\"tfmPreference\":[\"net11.0\"]}"));

            payloadGen.Sample(payload =>
            {
                var configPath = Path.Combine(rootDir, $"{Guid.NewGuid():N}.json");
                File.WriteAllText(configPath, payload);
                try
                {
                    var config = PackageConfigReader.Read(configPath);
                    return config is not null;
                }
                catch (JsonException)
                {
                    return true;
                }
            });
        }).ThrowsNothing();
}
