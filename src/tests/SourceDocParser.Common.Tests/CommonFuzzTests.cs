// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using CsCheck;

namespace SourceDocParser.Common.Tests;

/// <summary>Property-based fuzzer tests for <c>SourceDocParser.Common</c> string, UID, and filter utilities.</summary>
public class CommonFuzzTests
{
    /// <summary>Minimum string length for arbitrary non-empty suffix generation.</summary>
    private const int MinSuffixLength = 1;

    /// <summary>Maximum string length for generated identifier fragments.</summary>
    private const int MaxSegmentLength = 24;

    /// <summary>Maximum parameter count for generated member parameter lists.</summary>
    private const int MaxParameterCount = 8;

    /// <summary>Prefix length for standard two-character Roslyn comment IDs.</summary>
    private const int CommentPrefixLength = 2;

    /// <summary>Verifies <see cref="MemberDisplayFormatter.FormatWithParens"/> matches reference formatting across arbitrary inputs.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task FormatWithParensMatchesReferenceStringJoin() =>
        await Assert.That(static () =>
        {
            var labelGen = Gen.String[0, MaxSegmentLength];
            var paramsGen = Gen.String[0, MaxSegmentLength].Array[0, MaxParameterCount];
            Gen.Select(labelGen, paramsGen).Sample(static (label, parameters) =>
                MemberDisplayFormatter.FormatWithParens(label, parameters) == $"{label}({string.Join(", ", parameters)})");
        }).ThrowsNothing();

    /// <summary>Verifies <see cref="MemberDisplayFormatter.Concat"/> matches empty-prefix short-circuit and separator joining.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task ConcatMatchesReferenceConcatenation() =>
        await Assert.That(static () =>
        {
            var partGen = Gen.String[0, MaxSegmentLength];
            Gen.Select(partGen, Gen.Char, partGen).Sample(static (prefix, separator, suffix) =>
                MemberDisplayFormatter.Concat(prefix, separator, suffix) == (prefix.Length == 0 ? suffix : $"{prefix}{separator}{suffix}"));
        }).ThrowsNothing();

    /// <summary>Verifies <see cref="CommentIdPrefix.Strip"/> and <see cref="CommentIdPrefix.StripSpan"/> always agree.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task CommentIdPrefixStripAndStripSpanAgree() =>
        await Assert.That(static () =>
            Gen.String[0, MaxSegmentLength].Sample(static input =>
            {
                var stripped = CommentIdPrefix.Strip(input);
                var span = CommentIdPrefix.StripSpan(input);
                var hasPrefix = input.Length >= CommentPrefixLength && input[1] == ':';
                var expected = hasPrefix ? input[CommentPrefixLength..] : input;
                return stripped == expected && span.SequenceEqual(expected.AsSpan());
            })).ThrowsNothing();

    /// <summary>Verifies <see cref="CompilerGeneratedNames.IsCompilerGenerated(string)"/> matches span overload and angle-bracket presence.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task CompilerGeneratedNamesStringAndSpanOverloadsAgree() =>
        await Assert.That(static () =>
            Gen.String[0, MaxSegmentLength].Sample(static symbolName =>
            {
                var fromString = CompilerGeneratedNames.IsCompilerGenerated(symbolName);
                var fromSpan = CompilerGeneratedNames.IsCompilerGenerated(symbolName.AsSpan());
                var expected = symbolName.Contains('<', StringComparison.Ordinal) || symbolName.Contains('>', StringComparison.Ordinal);
                return fromString == expected && fromSpan == expected;
            })).ThrowsNothing();

    /// <summary>Verifies <see cref="BclTypeAliases"/> preserves arbitrary non-primitive strings and round-trips known primitives.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task BclTypeAliasesRoundTripsAndPreservesFallbacks() =>
        await Assert.That(static () =>
            Gen.Select(Gen.String[0, MaxSegmentLength], Gen.String[0, MaxSegmentLength]).Sample(static (candidate, fallback) =>
            {
                var clr = BclTypeAliases.ToClr(candidate);
                var keyword = BclTypeAliases.ToKeyword(candidate, fallback);
                return clr != candidate
                    ? BclTypeAliases.ToKeyword(clr, string.Empty) == candidate
                    : keyword == fallback || BclTypeAliases.ToClr(keyword) == candidate;
            })).ThrowsNothing();

    /// <summary>Verifies <see cref="AttributeFilterRules.IsExcluded"/> excludes compiler-services children except ExtensionAttribute.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task AttributeFilterRulesHonoursDenylistAndAllowlist() =>
        await Assert.That(static () =>
        {
            var suffixGen = Gen.Char.AlphaNumeric.Array[MinSuffixLength, MaxSegmentLength].Select(static chars => new string(chars));
            Gen.Select(Gen.String[0, MaxSegmentLength], suffixGen).Sample(static (arbitrary, typeName) =>
            {
                _ = AttributeFilterRules.IsExcluded(arbitrary);
                var uid = $"T:System.Runtime.CompilerServices.{typeName}";
                var excluded = AttributeFilterRules.IsExcluded(uid);
                return excluded == !string.Equals(typeName, "ExtensionAttribute", StringComparison.Ordinal);
            });
        }).ThrowsNothing();
}
