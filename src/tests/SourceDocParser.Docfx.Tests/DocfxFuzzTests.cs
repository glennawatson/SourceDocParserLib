// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text;
using System.Text.Json;
using CsCheck;
using SourceDocParser.Docfx.Config;
using SourceDocParser.Docfx.Yaml;

namespace SourceDocParser.Docfx.Tests;

/// <summary>Property-based fuzzer tests for Docfx YAML scalar quoting, literal blocks, UID normalization, and JSON reader resilience.</summary>
public class DocfxFuzzTests
{
    /// <summary>Maximum string length for generated scalar and UID fragments.</summary>
    private const int MaxScalarLength = 32;

    /// <summary>Maximum type argument count for synthetic generic UIDs.</summary>
    private const int MaxGenericArity = 6;

    /// <summary>Maximum leading space indentation tested in literal block formatting.</summary>
    private const int MaxLeadingSpaces = 8;

    /// <summary>Continuation spaces added beneath a YAML literal block header.</summary>
    private const int ContinuationSpaces = 2;

    /// <summary>Verifies <see cref="YamlScalarQuoting.CompositeNeedsQuoting"/> agrees with <see cref="YamlScalarQuoting.NeedsQuoting"/> across dot-separated identifiers.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task CompositeNeedsQuotingMatchesNeedsQuotingForDotSeparatedSegments() =>
        await Assert.That(static () =>
        {
            var nonEmptyGen = Gen.String[1, MaxScalarLength];
            Gen.Select(nonEmptyGen, nonEmptyGen).Sample(static (left, right) =>
            {
                var composite = YamlScalarQuoting.CompositeNeedsQuoting(left, '.', right);
                var combined = YamlScalarQuoting.NeedsQuoting($"{left}.{right}");
                return composite == combined;
            });
        }).ThrowsNothing();

    /// <summary>Verifies <see cref="YamlLiteralBlockFormatter.Format"/> indents every body line by leading spaces plus two.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task YamlLiteralBlockFormatterIndentsEveryBodyLine() =>
        await Assert.That(static () =>
        {
            var indentGen = Gen.Int[0, MaxLeadingSpaces];
            var bodyGen = Gen.Select(Gen.String[0, MaxScalarLength], Gen.String[0, MaxScalarLength])
                .Select(static t => $"{t.Item1}\n{t.Item2}");

            Gen.Select(indentGen, bodyGen).Sample(static (leadingSpaces, body) =>
            {
                var prefix = $"{new string(' ', leadingSpaces)}summary: ";
                var sb = new StringBuilder();
                _ = YamlLiteralBlockFormatter.Format(sb, prefix, body);
                var rendered = sb.ToString();
                var expectedIndent = new string(' ', leadingSpaces + ContinuationSpaces);
                var firstNewline = rendered.IndexOf('\n', StringComparison.Ordinal);
                if (firstNewline < 0)
                {
                    return false;
                }

                foreach (var line in rendered.AsSpan(firstNewline + 1).EnumerateLines())
                {
                    if (!line.IsEmpty && !line.StartsWith(expectedIndent, StringComparison.Ordinal))
                    {
                        return false;
                    }
                }

                return true;
            });
        }).ThrowsNothing();

    /// <summary>Verifies <see cref="UidNormalization"/> reconstructs arity, splits top-level arguments, and extracts parent namespaces.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task UidNormalizationPreservesTopLevelArityAndParentNamespace() =>
        await Assert.That(static () =>
        {
            var identGen = Gen.Char.AlphaNumeric.Array[1, MaxLeadingSpaces].Select(static c => new string(c));
            Gen.Select(identGen, identGen, Gen.Int[1, MaxGenericArity]).Sample(static (ns, typeName, arity) =>
            {
                var args = new string[arity];
                for (var i = 0; i < arity; i++)
                {
                    args[i] = i % ContinuationSpaces == 0 ? "System.Int32" : "System.Collections.Generic.List{System.String}";
                }

                var argList = string.Join(",", args);
                var constructedUid = $"T:{ns}.{typeName}{{{argList}}}";
                var openUid = UidNormalization.ToOpenGenericUid(constructedUid);
                var expectedOpen = $"T:{ns}.{typeName}`{arity.ToString(CultureInfo.InvariantCulture)}";
                var parent = UidNormalization.ParentOf($"{ns}.{typeName}`{arity.ToString(CultureInfo.InvariantCulture)}{{{argList}}}");
                var split = UidNormalization.SplitTopLevelArgs(argList, '{', '}');
                var count = UidNormalization.CountTopLevelArgs(argList, '{', '}');
                return openUid == expectedOpen
                    && parent == ns
                    && split.Count == arity
                    && count == arity
                    && UidNormalization.ToOpenGenericUid(openUid) == openUid;
            });
        }).ThrowsNothing();

    /// <summary>Verifies <see cref="DocfxConfigReader.Read(Stream)"/> never throws unexpected exceptions on arbitrary byte sequences.</summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task DocfxConfigReaderThrowsOnlyJsonExceptionOnMalformedPayloads() =>
        await Assert.That(static () =>
        {
            var payloadGen = Gen.OneOf(
                Gen.String[0, MaxScalarLength],
                Gen.String[0, MaxScalarLength].Select(static s => $"{{\"metadata\":{s}}}"),
                Gen.Const("{\"metadata\":[],\"build\":{\"dest\":\"_site\"}}"));

            payloadGen.Sample(static payload =>
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(payload));
                try
                {
                    var config = DocfxConfigReader.Read(stream);
                    return config.Metadata is not null && config.Build is not null;
                }
                catch (JsonException)
                {
                    return true;
                }
            });
        }).ThrowsNothing();
}
