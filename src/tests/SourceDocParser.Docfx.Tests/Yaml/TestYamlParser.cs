// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace SourceDocParser.Docfx.Tests.Yaml;

/// <summary>
/// Minimal dependency-free YAML representation parser for verifying Docfx ManagedReference output in unit tests.
/// Supports document headers, nested mappings, sequences, quoted scalars, literal blocks (<c>|-</c>), and folded blocks (<c>&gt;-</c>).
/// </summary>
internal static class TestYamlParser
{
    /// <summary>Continuation indent spaces used by literal and folded blocks.</summary>
    private const int ContinuationSpaces = 2;

    /// <summary>Character length of the <c>"- "</c> sequence item prefix.</summary>
    private const int SequenceMarkerLength = 2;

    /// <summary>Character length of a two-digit <c>\xNN</c> hexadecimal escape code.</summary>
    private const int HexEscapeDigits = 2;

    /// <summary>Base node contract in the test YAML representation tree.</summary>
    internal interface INode
    {
        /// <summary>Returns the text representation of the node.</summary>
        /// <returns>Node string value.</returns>
        string ToString();
    }

    /// <summary>Parses all YAML mapping documents in <paramref name="yaml"/>.</summary>
    /// <param name="yaml">YAML text to parse.</param>
    /// <returns>Parsed root mapping documents.</returns>
    internal static IReadOnlyList<Mapping> ParseDocuments(string yaml)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        var normalized = yaml.Replace("\r\n", "\n", StringComparison.Ordinal);
        var rawLines = normalized.Split('\n');
        var lineCount = rawLines is [.., ""] ? rawLines.Length - 1 : rawLines.Length;
        var lines = rawLines[..lineCount];

        List<Mapping> documents = [];
        var index = 0;
        while (AdvanceToContentLine(lines, ref index))
        {
            if (lines[index] is "---")
            {
                index++;
                if (!AdvanceToContentLine(lines, ref index))
                {
                    break;
                }
            }

            var rootIndent = CountLeadingSpaces(lines[index]);
            documents.Add(ParseMapping(lines, ref index, rootIndent));
        }

        return documents;
    }

    /// <summary>Parses <paramref name="yaml"/> and returns the first document's root mapping node.</summary>
    /// <param name="yaml">YAML text to parse.</param>
    /// <returns>Root mapping node of the first document.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Mapping ParseSingleDocument(string yaml) =>
        ParseDocuments(yaml)[0];

    /// <summary>Parses a mapping block at <paramref name="expectedIndent"/>.</summary>
    /// <param name="lines">Normalized input lines.</param>
    /// <param name="index">Current line cursor.</param>
    /// <param name="expectedIndent">Expected leading space count.</param>
    /// <returns>Parsed mapping node.</returns>
    private static Mapping ParseMapping(string[] lines, ref int index, int expectedIndent)
    {
        Dictionary<string, INode> entries = [with(StringComparer.Ordinal)];
        ParseMappingEntries(entries, lines, ref index, expectedIndent);
        return new(entries);
    }

    /// <summary>Populates <paramref name="entries"/> with all sibling mapping keys at <paramref name="expectedIndent"/>.</summary>
    /// <param name="entries">Destination entry map.</param>
    /// <param name="lines">Normalized input lines.</param>
    /// <param name="index">Current line cursor.</param>
    /// <param name="expectedIndent">Expected leading space count.</param>
    /// <exception cref="FormatException">Thrown when a line carries an unexpected indentation level.</exception>
    private static void ParseMappingEntries(Dictionary<string, INode> entries, string[] lines, ref int index, int expectedIndent)
    {
        while (AdvanceToContentLine(lines, ref index))
        {
            var line = lines[index];
            if (line is "---")
            {
                break;
            }

            var indent = CountLeadingSpaces(line);
            if (indent < expectedIndent)
            {
                break;
            }

            if (indent > expectedIndent)
            {
                throw new FormatException($"Unexpected YAML indentation {indent} (expected {expectedIndent}) on line {index + 1}.");
            }

            var content = line.AsSpan(indent);
            if (IsSequencePrefix(content))
            {
                break;
            }

            index++;
            ParseKeyValueLine(entries, content.ToString(), lines, ref index, expectedIndent);
        }
    }

    /// <summary>Parses a single <c>key: value</c> line and any nested block beneath it.</summary>
    /// <param name="entries">Destination entry map.</param>
    /// <param name="content">Unindented line content.</param>
    /// <param name="lines">Normalized input lines.</param>
    /// <param name="index">Current line cursor.</param>
    /// <param name="keyIndent">Indentation of the enclosing key.</param>
    /// <exception cref="FormatException">Thrown when <paramref name="content"/> lacks a valid key separator colon.</exception>
    private static void ParseKeyValueLine(Dictionary<string, INode> entries, string content, string[] lines, ref int index, int keyIndent)
    {
        var colon = FindMappingColon(content);
        if (colon <= 0)
        {
            throw new FormatException($"Invalid YAML mapping entry '{content}'.");
        }

        var fieldName = content[..colon];
        var afterColon = content.AsSpan(colon + 1);
        if (afterColon is [' ', ..])
        {
            afterColon = afterColon[1..];
        }

        if (afterColon.IsEmpty)
        {
            entries[fieldName] = ParseNestedBlock(lines, ref index, keyIndent);
            return;
        }

        entries[fieldName] = afterColon[0] switch
        {
            '|' => new Scalar(ParseLiteralBlock(lines, ref index, keyIndent + ContinuationSpaces)),
            '>' => new Scalar(ParseFoldedBlock(lines, ref index, keyIndent + ContinuationSpaces)),
            _ => new Scalar(ParseInlineScalar(afterColon.ToString())),
        };
    }

    /// <summary>Parses a nested sequence or child mapping beneath an empty-valued key line.</summary>
    /// <param name="lines">Normalized input lines.</param>
    /// <param name="index">Current line cursor.</param>
    /// <param name="parentIndent">Indentation of the parent key.</param>
    /// <returns>Parsed child sequence, child mapping, or empty scalar.</returns>
    private static INode ParseNestedBlock(string[] lines, ref int index, int parentIndent)
    {
        if (!AdvanceToContentLine(lines, ref index) || lines[index] is "---")
        {
            return new Scalar(string.Empty);
        }

        var childIndent = CountLeadingSpaces(lines[index]);
        var childContent = lines[index].AsSpan(childIndent);
        if (childIndent >= parentIndent && IsSequencePrefix(childContent))
        {
            return ParseSequence(lines, ref index, childIndent);
        }

        return childIndent > parentIndent
            ? ParseMapping(lines, ref index, childIndent)
            : new Scalar(string.Empty);
    }

    /// <summary>Parses a YAML block sequence whose items align at <paramref name="seqIndent"/>.</summary>
    /// <param name="lines">Normalized input lines.</param>
    /// <param name="index">Current line cursor.</param>
    /// <param name="seqIndent">Leading space count of each sequence item marker.</param>
    /// <returns>Parsed sequence node.</returns>
    private static Sequence ParseSequence(string[] lines, ref int index, int seqIndent)
    {
        List<INode> items = [];
        while (AdvanceToContentLine(lines, ref index))
        {
            var line = lines[index];
            if (line is "---")
            {
                break;
            }

            var indent = CountLeadingSpaces(line);
            if (indent != seqIndent)
            {
                break;
            }

            var content = line.AsSpan(indent);
            if (!IsSequencePrefix(content))
            {
                break;
            }

            index++;
            var itemRest = content.Length > SequenceMarkerLength ? content[SequenceMarkerLength..].ToString() : string.Empty;
            items.Add(ParseSequenceItem(itemRest, lines, ref index, seqIndent + SequenceMarkerLength));
        }

        return new(items);
    }

    /// <summary>Parses one sequence item as either an inline-started mapping or a scalar.</summary>
    /// <param name="itemRest">Remainder of the sequence line after <c>"- "</c>.</param>
    /// <param name="lines">Normalized input lines.</param>
    /// <param name="index">Current line cursor.</param>
    /// <param name="itemIndent">Indentation of mapping continuations inside the sequence item.</param>
    /// <returns>Parsed item node.</returns>
    private static INode ParseSequenceItem(string itemRest, string[] lines, ref int index, int itemIndent)
    {
        if (itemRest is not ['"' or '\'', ..] && FindMappingColon(itemRest) > 0)
        {
            Dictionary<string, INode> entries = [with(StringComparer.Ordinal)];
            ParseKeyValueLine(entries, itemRest, lines, ref index, itemIndent);
            ParseMappingEntries(entries, lines, ref index, itemIndent);
            return new Mapping(entries);
        }

        return new Scalar(ParseInlineScalar(itemRest));
    }

    /// <summary>Reads an indented literal block (<c>|-</c> or <c>|2-</c>) stripping <paramref name="bodyIndent"/> leading spaces per line.</summary>
    /// <param name="lines">Normalized input lines.</param>
    /// <param name="index">Current line cursor.</param>
    /// <param name="bodyIndent">Block body indentation width.</param>
    /// <returns>Joined literal block text.</returns>
    private static string ParseLiteralBlock(string[] lines, ref int index, int bodyIndent)
    {
        var bodyLines = CollectBlockLines(lines, ref index, bodyIndent);
        return string.Join('\n', bodyLines);
    }

    /// <summary>Reads an indented folded block (<c>&gt;-</c>) unfolding single line breaks to spaces and blank runs to newlines.</summary>
    /// <param name="lines">Normalized input lines.</param>
    /// <param name="index">Current line cursor.</param>
    /// <param name="bodyIndent">Block body indentation width.</param>
    /// <returns>Unfolded scalar text.</returns>
    private static string ParseFoldedBlock(string[] lines, ref int index, int bodyIndent)
    {
        var rawLines = CollectBlockLines(lines, ref index, bodyIndent);
        var sb = new StringBuilder();
        var blankRun = 0;
        var hasContent = false;

        for (var i = 0; i < rawLines.Count; i++)
        {
            var current = rawLines[i];
            if (current.Length == 0)
            {
                blankRun++;
                continue;
            }

            if (hasContent)
            {
                _ = blankRun == 0 ? sb.Append(' ') : sb.Append('\n', blankRun);
            }

            blankRun = 0;
            hasContent = true;
            _ = sb.Append(current);
        }

        return sb.ToString();
    }

    /// <summary>Collects contiguous block-scalar lines belonging to <paramref name="bodyIndent"/> and trims trailing blank lines.</summary>
    /// <param name="lines">Normalized input lines.</param>
    /// <param name="index">Current line cursor.</param>
    /// <param name="bodyIndent">Block body indentation width.</param>
    /// <returns>Collected stripped block lines.</returns>
    private static List<string> CollectBlockLines(string[] lines, ref int index, int bodyIndent)
    {
        List<string> collected = [];
        while (index < lines.Length)
        {
            var line = lines[index];
            var leading = CountLeadingSpaces(line);
            if (leading < line.Length && leading < bodyIndent)
            {
                break;
            }

            var stripCount = Math.Min(line.Length, bodyIndent);
            collected.Add(line[stripCount..]);
            index++;
        }

        while (collected is [.., ""] && collected.Count > 1 && lines[index - 1].Length == 0)
        {
            collected.RemoveAt(collected.Count - 1);
        }

        return collected;
    }

    /// <summary>Decodes an inline plain, single-quoted empty, or double-quoted scalar.</summary>
    /// <param name="text">Raw inline scalar slice.</param>
    /// <returns>Decoded scalar string.</returns>
    /// <exception cref="FormatException">Thrown when an unquoted plain scalar carries YAML indicator syntax.</exception>
    private static string ParseInlineScalar(string text)
    {
        if (text is "''")
        {
            return string.Empty;
        }

        if (text is ['"', .., '"'] && text.Length >= ContinuationSpaces)
        {
            return UnescapeDoubleQuoted(text.AsSpan(1, text.Length - ContinuationSpaces));
        }

        if (text.StartsWith("- ", StringComparison.Ordinal)
            || text.StartsWith(": ", StringComparison.Ordinal)
            || text.Contains(": ", StringComparison.Ordinal))
        {
            throw new FormatException($"Unquoted YAML plain scalar contains indicator characters: '{text}'.");
        }

        return text;
    }

    /// <summary>Unescapes a double-quoted YAML scalar body.</summary>
    /// <param name="body">Double-quoted content without outer quote marks.</param>
    /// <returns>Unescaped string.</returns>
    private static string UnescapeDoubleQuoted(in ReadOnlySpan<char> body)
    {
        var sb = new StringBuilder(body.Length);
        for (var i = 0; i < body.Length; i++)
        {
            var ch = body[i];
            if (ch != '\\' || i + 1 >= body.Length)
            {
                _ = sb.Append(ch);
                continue;
            }

            i++;
            var next = body[i];
            if (next == 'x' && i + HexEscapeDigits < body.Length)
            {
                var hex = int.Parse(body.Slice(i + 1, HexEscapeDigits), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                _ = sb.Append((char)hex);
                i += HexEscapeDigits;
                continue;
            }

            var decoded = next switch
            {
                '"' => '"',
                '\\' => '\\',
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                _ => next,
            };
            _ = sb.Append(decoded);
        }

        return sb.ToString();
    }

    /// <summary>Advances <paramref name="index"/> past blank and comment-only lines.</summary>
    /// <param name="lines">Normalized input lines.</param>
    /// <param name="index">Current line cursor.</param>
    /// <returns><see langword="true"/> when positioned on a content line; otherwise, <see langword="false"/>.</returns>
    private static bool AdvanceToContentLine(string[] lines, ref int index)
    {
        while (index < lines.Length)
        {
            var span = lines[index].AsSpan().TrimStart(' ');
            if (!span.IsEmpty && span[0] != '#')
            {
                return true;
            }

            index++;
        }

        return false;
    }

    /// <summary>Finds a YAML key separator colon (at end-of-line or followed by a space), or <c>-1</c> when absent.</summary>
    /// <param name="text">Line text to inspect.</param>
    /// <returns>Zero-based colon index, or <c>-1</c>.</returns>
    private static int FindMappingColon(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == ':' && (i == text.Length - 1 || text[i + 1] == ' '))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Counts leading ASCII spaces on <paramref name="line"/>.</summary>
    /// <param name="line">Line to measure.</param>
    /// <returns>Number of leading spaces.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CountLeadingSpaces(string line)
    {
        var nonSpace = line.AsSpan().IndexOfAnyExcept(' ');
        return nonSpace < 0 ? line.Length : nonSpace;
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="content"/> begins a YAML block sequence item.</summary>
    /// <param name="content">Trimmed line content.</param>
    /// <returns><see langword="true"/> when <paramref name="content"/> starts a sequence item.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSequencePrefix(in ReadOnlySpan<char> content) =>
        content is ['-'] or ['-', ' ', ..];

    /// <summary>Scalar YAML node.</summary>
    /// <param name="value">Decoded scalar value.</param>
    internal sealed class Scalar(string value) : INode
    {
        /// <summary>Gets the decoded scalar string.</summary>
        internal string Value { get; } = value;

        /// <inheritdoc />
        public override string ToString() => Value;
    }

    /// <summary>Sequence YAML node.</summary>
    /// <param name="children">Ordered sequence elements.</param>
    internal sealed class Sequence(List<INode> children) : INode
    {
        /// <summary>Gets the ordered child elements.</summary>
        internal IReadOnlyList<INode> Children { get; } = children;

        /// <inheritdoc />
        public override string ToString() => $"[{Children.Count}]";
    }

    /// <summary>Mapping YAML node.</summary>
    /// <param name="entries">Field dictionary.</param>
    internal sealed class Mapping(Dictionary<string, INode> entries) : INode
    {
        /// <summary>Gets the mapping entries keyed ordinally by field name.</summary>
        internal IReadOnlyDictionary<string, INode> Children => entries;

        /// <summary>Gets the child node mapped under <paramref name="fieldName"/>.</summary>
        /// <param name="fieldName">Field name.</param>
        /// <returns>Mapped child node.</returns>
        internal INode this[string fieldName] => entries[fieldName];

        /// <inheritdoc />
        public override string ToString() => $"{{{entries.Count}}}";
    }
}
