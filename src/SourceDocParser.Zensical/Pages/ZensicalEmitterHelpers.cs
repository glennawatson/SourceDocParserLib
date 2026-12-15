// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Buffers;
using System.Runtime.CompilerServices;

namespace SourceDocParser.Zensical.Pages;

/// <summary>Shared text/path formatting helpers for the Zensical emitters.</summary>
internal static class ZensicalEmitterHelpers
{
    /// <summary>Filename stem reserved for namespace landing pages.</summary>
    private const string LandingPageStem = "index";

    /// <summary>Distinguishes a type page from a directory landing page.</summary>
    private const string TypePageSuffix = "-type";

    /// <summary>Distinguishes a member page from a directory landing page.</summary>
    private const string MemberPageSuffix = "-member";

    /// <summary>Markdown table cell pipe character.</summary>
    private const char MarkdownPipe = '|';

    /// <summary>Markdown escape character (backslash).</summary>
    private const char MarkdownEscape = '\\';

    /// <summary>Markdown paragraph break.</summary>
    private const string MarkdownParagraphBreak = "\n\n";

    /// <summary>Display generic opening delimiter.</summary>
    private const char DisplayGenericOpen = '<';

    /// <summary>Display generic closing delimiter.</summary>
    private const char DisplayGenericClose = '>';

    /// <summary>Display generic opening delimiter as text.</summary>
    private const string DisplayGenericOpenText = "<";

    /// <summary>Display generic closing delimiter as text.</summary>
    private const string DisplayGenericCloseText = ">";

    /// <summary>Markdown generic opening delimiter, escaped so it is not parsed as raw HTML.</summary>
    private const string MarkdownGenericOpen = "\\<";

    /// <summary>Markdown generic closing delimiter, escaped so it is not parsed as raw HTML.</summary>
    private const string MarkdownGenericClose = "\\>";

    /// <summary>Path generic opening delimiter as text.</summary>
    private const string PathGenericOpenText = "{";

    /// <summary>Path generic closing delimiter as text.</summary>
    private const string PathGenericCloseText = "}";

    /// <summary>Mermaid generic delimiter as text.</summary>
    private const string MermaidGenericDelimiterText = "~";

    /// <summary>Display generic parameter separator.</summary>
    private const string DisplayGenericSeparator = ", ";

    /// <summary>Path generic opening delimiter.</summary>
    private const char PathGenericOpen = '{';

    /// <summary>Path generic closing delimiter.</summary>
    private const char PathGenericClose = '}';

    /// <summary>Path generic parameter separator.</summary>
    private const string PathGenericSeparator = ",";

    /// <summary>Mermaid generic opening and closing delimiter.</summary>
    private const char MermaidGenericDelimiter = '~';

    /// <summary>Mermaid generic parameter separator.</summary>
    private const string MermaidGenericSeparator = ",";

    /// <summary>Path separator character.</summary>
    private const char PathSeparator = '/';

    /// <summary>Namespace separator character.</summary>
    private const char NamespaceSeparator = '.';

    /// <summary>Line terminators replaced when rendering one Markdown line.</summary>
    private static readonly SearchValues<char> LineTerminators = SearchValues.Create("\r\n");

    /// <summary>Formats a type name with angle-bracket generic placeholders.</summary>
    /// <param name="name">Base type name.</param>
    /// <param name="arity">Generic arity.</param>
    /// <returns>The formatted display name.</returns>
    internal static string FormatDisplayTypeName(string name, int arity)
    {
        if (arity is 0)
        {
            return name;
        }

        var suffix = new GenericPlaceholderFormatter(arity, DisplayGenericOpenText, DisplayGenericCloseText, DisplayGenericSeparator);
        return string.Create(
            name.Length + suffix.Length,
            (Name: name, Suffix: suffix),
            static (dest, state) =>
            {
                state.Name.CopyTo(dest);
                _ = state.Suffix.WriteTo(dest[state.Name.Length..]);
            });
    }

    /// <summary>Formats a type name for Markdown prose, link labels and headings, with generic angle brackets backslash-escaped.</summary>
    /// <param name="name">Base type name.</param>
    /// <param name="arity">Generic arity.</param>
    /// <returns>The Markdown-safe display name.</returns>
    internal static string FormatMarkdownTypeName(string name, int arity)
    {
        if (arity is 0)
        {
            return name;
        }

        var suffix = new GenericPlaceholderFormatter(arity, MarkdownGenericOpen, MarkdownGenericClose, DisplayGenericSeparator);
        return string.Create(
            name.Length + suffix.Length,
            (Name: name, Suffix: suffix),
            static (dest, state) =>
            {
                state.Name.CopyTo(dest);
                _ = state.Suffix.WriteTo(dest[state.Name.Length..]);
            });
    }

    /// <summary>Backslash-escapes angle brackets so a name taken from the metadata renders as text in Markdown.</summary>
    /// <param name="text">Display text containing generic angle brackets.</param>
    /// <returns>The escaped text, or <paramref name="text"/> when it has no angle brackets.</returns>
    internal static string EscapeAngleBrackets(string text) =>
        text.AsSpan().IndexOfAny(DisplayGenericOpen, DisplayGenericClose) < 0
            ? text
            : text.Replace("<", MarkdownGenericOpen, StringComparison.Ordinal).Replace(">", MarkdownGenericClose, StringComparison.Ordinal);

    /// <summary>Formats a type name for use as a folder/file stem.</summary>
    /// <param name="name">Base type name.</param>
    /// <param name="arity">Generic arity.</param>
    /// <returns>The formatted path stem.</returns>
    internal static string FormatPathTypeName(string name, int arity)
    {
        if (arity is 0)
        {
            return name;
        }

        var suffix = new GenericPlaceholderFormatter(arity, PathGenericOpenText, PathGenericCloseText, PathGenericSeparator);
        return string.Create(
            name.Length + suffix.Length,
            (Name: name, Suffix: suffix),
            static (dest, state) =>
            {
                state.Name.CopyTo(dest);
                _ = state.Suffix.WriteTo(dest[state.Name.Length..]);
            });
    }

    /// <summary>Formats a Mermaid-safe node name for a generic type.</summary>
    /// <param name="name">Base type name.</param>
    /// <param name="arity">Generic arity.</param>
    /// <returns>The Mermaid-safe node name.</returns>
    internal static string FormatMermaidTypeName(string name, int arity)
    {
        if (arity is 0)
        {
            return name;
        }

        var suffix = new GenericPlaceholderFormatter(arity, MermaidGenericDelimiterText, MermaidGenericDelimiterText, MermaidGenericSeparator);
        return string.Create(
            name.Length + suffix.Length,
            (Name: name, Suffix: suffix),
            static (dest, state) =>
            {
                state.Name.CopyTo(dest);
                _ = state.Suffix.WriteTo(dest[state.Name.Length..]);
            });
    }

    /// <summary>Rewrites angle brackets to Mermaid-safe tildes.</summary>
    /// <param name="text">Source text.</param>
    /// <returns>The Mermaid-safe text.</returns>
    internal static string EscapeMermaidText(string text)
    {
        var replacementIndex = text.IndexOfAny(DisplayGenericOpen, DisplayGenericClose);
        return replacementIndex < 0
            ? text
            : string.Create(
            text.Length,
            (Text: text, ReplacementIndex: replacementIndex),
            static (dest, state) =>
            {
                state.Text.AsSpan(0, state.ReplacementIndex).CopyTo(dest);
                for (var i = state.ReplacementIndex; i < state.Text.Length; i++)
                {
                    dest[i] = state.Text[i] switch
                    {
                        DisplayGenericOpen or DisplayGenericClose => MermaidGenericDelimiter,
                        var c => c,
                    };
                }
            });
    }

    /// <summary>Builds the relative path for a type page.</summary>
    /// <param name="namespaceName">Namespace of the type.</param>
    /// <param name="typeName">Simple type name.</param>
    /// <param name="arity">Generic arity.</param>
    /// <param name="extension">Output file extension.</param>
    /// <returns>The relative path.</returns>
    internal static string BuildTypePath(string namespaceName, string typeName, int arity, string extension)
    {
        var namespacePrefix = new NamespacePathFormatter(namespaceName);
        var typeNameFormatter = new PathTypeNameFormatter(typeName, arity);
        var suffix = arity is 0 && string.Equals(typeName, LandingPageStem, StringComparison.OrdinalIgnoreCase)
            ? TypePageSuffix
            : string.Empty;
        return string.Create(
            namespacePrefix.Length + typeNameFormatter.Length + suffix.Length + extension.Length,
            (NamespacePrefix: namespacePrefix, TypeName: typeNameFormatter, Suffix: suffix, Extension: extension),
            static (dest, state) =>
            {
                var written = state.NamespacePrefix.WriteTo(dest);
                written += state.TypeName.WriteTo(dest[written..]);
                state.Suffix.CopyTo(dest[written..]);
                written += state.Suffix.Length;
                state.Extension.CopyTo(dest[written..]);
            });
    }

    /// <summary>Builds the relative path for a member page.</summary>
    /// <param name="namespaceName">Namespace of the declaring type.</param>
    /// <param name="typeName">Simple declaring type name.</param>
    /// <param name="arity">Generic arity of the declaring type.</param>
    /// <param name="memberName">Sanitised member file stem.</param>
    /// <param name="extension">Output file extension.</param>
    /// <returns>The relative path.</returns>
    internal static string BuildMemberPath(
        string namespaceName,
        string typeName,
        int arity,
        string memberName,
        string extension)
    {
        var namespacePrefix = new NamespacePathFormatter(namespaceName);
        var typeFolder = new PathTypeNameFormatter(typeName, arity);
        return string.Create(
            namespacePrefix.Length + typeFolder.Length + memberName.Length + extension.Length + 1,
            (NamespacePrefix: namespacePrefix, TypeFolder: typeFolder, MemberName: memberName, Extension: extension),
            static (dest, state) =>
            {
                var written = state.NamespacePrefix.WriteTo(dest);
                written += state.TypeFolder.WriteTo(dest[written..]);
                dest[written] = PathSeparator;
                written++;
                state.MemberName.CopyTo(dest[written..]);
                written += state.MemberName.Length;
                state.Extension.CopyTo(dest[written..]);
            });
    }

    /// <summary>Sanitises a string for safe use in a file name.</summary>
    /// <param name="name">Source text.</param>
    /// <returns>The sanitised name.</returns>
    internal static string SanitiseForFilename(string name)
    {
        var replacementIndex = IndexOfFilenameReplacement(name);
        return replacementIndex < 0
            ? name
            : string.Create(
            name.Length,
            (Name: name, ReplacementIndex: replacementIndex),
            static (dest, state) =>
            {
                state.Name.AsSpan(0, state.ReplacementIndex).CopyTo(dest);
                for (var i = state.ReplacementIndex; i < state.Name.Length; i++)
                {
                    dest[i] = state.Name[i] switch
                    {
                        NamespaceSeparator or ':' => '_',
                        DisplayGenericOpen => PathGenericOpen,
                        DisplayGenericClose => PathGenericClose,
                        var c => c,
                    };
                }
            });
    }

    /// <summary>Formats a member filename without occupying a directory landing page.</summary>
    /// <param name="name">Member name from metadata.</param>
    /// <returns>The filename-safe member path stem.</returns>
    internal static string MemberFileStem(string name)
    {
        var sanitized = SanitiseForFilename(name);
        var lastSeparator = sanitized.AsSpan().LastIndexOfAny('/', '\\');
        return !sanitized.AsSpan(lastSeparator + 1).Equals(LandingPageStem, StringComparison.OrdinalIgnoreCase)
            ? sanitized
            : string.Create(
            sanitized.Length + MemberPageSuffix.Length,
            sanitized,
            static (span, value) =>
            {
                value.AsSpan().CopyTo(span);
                MemberPageSuffix.AsSpan().CopyTo(span[value.Length..]);
            });
    }

    /// <summary>Escapes pipes and normalises line endings for a Markdown table cell.</summary>
    /// <param name="text">The cell content.</param>
    /// <returns>The escaped table cell content.</returns>
    internal static string EscapeTableCell(string text)
    {
        var firstEscapeIndex = text.AsSpan().IndexOfAny([MarkdownPipe, '\n', '\r']);
        return firstEscapeIndex < 0
            ? text
            : string.Create(
            text.Length + CountEscapedPipes(text.AsSpan(firstEscapeIndex)),
            (Text: text, FirstEscapeIndex: firstEscapeIndex),
            static (dest, state) =>
            {
                state.Text.AsSpan(0, state.FirstEscapeIndex).CopyTo(dest);
                var destIndex = state.FirstEscapeIndex;
                for (var i = state.FirstEscapeIndex; i < state.Text.Length; i++)
                {
                    switch (state.Text[i])
                    {
                        case MarkdownPipe:
                            {
                                dest[destIndex] = MarkdownEscape;
                                destIndex++;
                                dest[destIndex] = MarkdownPipe;
                                destIndex++;
                                break;
                            }

                        case '\n' or '\r':
                            {
                                dest[destIndex] = ' ';
                                destIndex++;
                                break;
                            }

                        default:
                            {
                                dest[destIndex] = state.Text[i];
                                destIndex++;
                                break;
                            }
                    }
                }
            });
    }

    /// <summary>Escapes pipe characters for inline Markdown code and text.</summary>
    /// <param name="text">Source text.</param>
    /// <returns>The escaped text.</returns>
    internal static string EscapeInlinePipes(string text)
    {
        var firstPipeIndex = text.IndexOf(MarkdownPipe);
        return firstPipeIndex < 0
            ? text
            : string.Create(
            text.Length + CountEscapedPipes(text.AsSpan(firstPipeIndex)),
            (Text: text, FirstPipeIndex: firstPipeIndex),
            static (dest, state) =>
            {
                state.Text.AsSpan(0, state.FirstPipeIndex).CopyTo(dest);
                var destIndex = state.FirstPipeIndex;
                for (var i = state.FirstPipeIndex; i < state.Text.Length; i++)
                {
                    if (state.Text[i] == MarkdownPipe)
                    {
                        dest[destIndex] = MarkdownEscape;
                        destIndex++;
                    }

                    dest[destIndex] = state.Text[i];
                    destIndex++;
                }
            });
    }

    /// <summary>Trims a summary, keeps only the first paragraph, and flattens it to a single line.</summary>
    /// <param name="summary">Raw summary text.</param>
    /// <returns>The flattened summary.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string FirstParagraphAsSingleLine(string summary) =>
        FirstParagraphAsSingleLine(summary, false);

    /// <summary>Trims a summary, keeps only the first paragraph, and flattens it to a single line.</summary>
    /// <param name="summary">Raw summary text.</param>
    /// <param name="escapePipes">Whether pipe characters should be escaped.</param>
    /// <returns>The flattened summary.</returns>
    internal static string FirstParagraphAsSingleLine(string summary, bool escapePipes)
    {
        if (summary.Length == 0)
        {
            return string.Empty;
        }

        var trimmed = summary.AsSpan().Trim();
        var paragraphBreak = trimmed.IndexOf(MarkdownParagraphBreak, StringComparison.Ordinal);
        var firstParagraph = paragraphBreak >= 0 ? trimmed[..paragraphBreak] : trimmed;
        return ToSingleLine(firstParagraph, escapePipes).Trim();
    }

    /// <summary>Flattens a span to a single line and optionally escapes pipes.</summary>
    /// <param name="text">Source text.</param>
    /// <param name="escapePipes">Whether pipe characters should be escaped.</param>
    /// <returns>The flattened string.</returns>
    private static string ToSingleLine(in ReadOnlySpan<char> text, bool escapePipes)
    {
        var firstEscapeIndex = escapePipes
            ? text.IndexOfAny([MarkdownPipe, '\n', '\r'])
            : text.IndexOfAny(LineTerminators);
        if (firstEscapeIndex < 0)
        {
            return text.ToString();
        }

        return string.Create(
            text.Length + (escapePipes ? CountEscapedPipes(text[firstEscapeIndex..]) : 0),
            (Text: text.ToString(), FirstEscapeIndex: firstEscapeIndex, EscapePipes: escapePipes),
            static (dest, state) =>
            {
                state.Text.AsSpan(0, state.FirstEscapeIndex).CopyTo(dest);
                var destIndex = state.FirstEscapeIndex;
                for (var i = state.FirstEscapeIndex; i < state.Text.Length; i++)
                {
                    var current = state.Text[i];
                    if (current is '\n' or '\r')
                    {
                        dest[destIndex] = ' ';
                        destIndex++;
                        continue;
                    }

                    if (state.EscapePipes && current == MarkdownPipe)
                    {
                        dest[destIndex] = MarkdownEscape;
                        destIndex++;
                    }

                    dest[destIndex] = current;
                    destIndex++;
                }
            });
    }

    /// <summary>Counts pipes in the span so the escaped table-cell length can be computed up front.</summary>
    /// <param name="text">Text to scan.</param>
    /// <returns>The number of extra backslashes needed.</returns>
    private static int CountEscapedPipes(in ReadOnlySpan<char> text)
    {
        var count = 0;
        for (var i = 0; i < text.Length; i++)
        {
            count += text[i] == MarkdownPipe ? 1 : 0;
        }

        return count;
    }

    /// <summary>Finds the first filename character that needs replacement.</summary>
    /// <param name="text">Source text.</param>
    /// <returns>The first replacement index, or -1.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int IndexOfFilenameReplacement(string text) => text.AsSpan().IndexOfAny([NamespaceSeparator, DisplayGenericOpen, DisplayGenericClose, ':']);

    /// <summary>Represents a generic placeholder suffix as one unit so the length and write paths evolve together.</summary>
    /// <param name="Arity">Generic arity.</param>
    /// <param name="Open">Opening delimiter.</param>
    /// <param name="Close">Closing delimiter.</param>
    /// <param name="Separator">Separator between placeholders.</param>
    private readonly record struct GenericPlaceholderFormatter(int Arity, string Open, string Close, string Separator)
    {
        /// <summary>Decimal base for integer conversions.</summary>
        private const int DecimalBase = 10;

        /// <summary>Gets the total rendered length including the delimiters.</summary>
        public int Length => GetPlaceholderContentLength() + Open.Length + Close.Length;

        /// <summary>Writes the formatted suffix into <paramref name="dest"/>.</summary>
        /// <param name="dest">Destination span.</param>
        /// <returns>Characters written.</returns>
        public int WriteTo(in Span<char> dest)
        {
            var index = 0;
            Open.CopyTo(dest);
            index += Open.Length;
            for (var i = 0; i < Arity; i++)
            {
                if (i > 0)
                {
                    Separator.CopyTo(dest[index..]);
                    index += Separator.Length;
                }
                else if (Arity == 1)
                {
                    dest[index] = 'T';
                    index++;
                    continue;
                }

                dest[index] = 'T';
                index++;
                index += WritePositiveInt(dest[index..], i + 1);
            }

            Close.CopyTo(dest[index..]);
            index += Close.Length;
            return index;
        }

        /// <summary>Writes a positive integer into the destination span.</summary>
        /// <param name="dest">Destination span.</param>
        /// <param name="value">Positive integer value.</param>
        /// <returns>Characters written.</returns>
        private static int WritePositiveInt(in Span<char> dest, int value)
        {
            var digits = CountDigits(value);
            for (var i = digits - 1; i >= 0; i--)
            {
                dest[i] = (char)('0' + (value % DecimalBase));
                value /= DecimalBase;
            }

            return digits;
        }

        /// <summary>Counts decimal digits in a positive integer.</summary>
        /// <param name="value">Value to count digits for.</param>
        /// <returns>Decimal digit count.</returns>
        private static int CountDigits(int value)
        {
            var digits = 1;
            while (value >= DecimalBase)
            {
                value /= DecimalBase;
                digits++;
            }

            return digits;
        }

        /// <summary>Returns the rendered length excluding the surrounding delimiters.</summary>
        /// <returns>Placeholder content length.</returns>
        private int GetPlaceholderContentLength()
        {
            if (Arity == 1)
            {
                return 1;
            }

            var length = 0;
            for (var i = 1; i <= Arity; i++)
            {
                length += 1 + CountDigits(i);
            }

            return length + ((Arity - 1) * Separator.Length);
        }
    }

    /// <summary>Represents a namespace path prefix as one unit so the rendered length and write path stay aligned.</summary>
    /// <param name="NamespaceName">Namespace to render.</param>
    private readonly record struct NamespacePathFormatter(string NamespaceName)
    {
        /// <summary>Folder under which symbols in the global (unnamed) namespace are emitted.</summary>
        private const string GlobalNamespaceFolder = "_global/";

        /// <summary>Gets the rendered length including the trailing slash.</summary>
        public int Length => NamespaceName.Length == 0 ? GlobalNamespaceFolder.Length : NamespaceName.Length + 1;

        /// <summary>Writes the namespace prefix into <paramref name="dest"/>.</summary>
        /// <param name="dest">Destination span.</param>
        /// <returns>Characters written.</returns>
        public int WriteTo(in Span<char> dest)
        {
            if (NamespaceName.Length == 0)
            {
                GlobalNamespaceFolder.AsSpan().CopyTo(dest);
                return GlobalNamespaceFolder.Length;
            }

            for (var i = 0; i < NamespaceName.Length; i++)
            {
                dest[i] = NamespaceName[i] == NamespaceSeparator ? PathSeparator : NamespaceName[i];
            }

            dest[NamespaceName.Length] = PathSeparator;
            return NamespaceName.Length + 1;
        }
    }

    /// <summary>Represents a type name rendered for a path segment, including any generic placeholders.</summary>
    /// <param name="Name">Base type name.</param>
    /// <param name="Arity">Generic arity.</param>
    private readonly record struct PathTypeNameFormatter(string Name, int Arity)
    {
        /// <summary>Gets the rendered path length.</summary>
        public int Length => Arity == 0
            ? Name.Length
            : Name.Length + new GenericPlaceholderFormatter(Arity, PathGenericOpenText, PathGenericCloseText, PathGenericSeparator).Length;

        /// <summary>Writes the formatted path name into <paramref name="dest"/>.</summary>
        /// <param name="dest">Destination span.</param>
        /// <returns>Characters written.</returns>
        public int WriteTo(in Span<char> dest)
        {
            Name.AsSpan().CopyTo(dest);
            if (Arity == 0)
            {
                return Name.Length;
            }

            var suffix = new GenericPlaceholderFormatter(Arity, PathGenericOpenText, PathGenericCloseText, PathGenericSeparator);
            return Name.Length + suffix.WriteTo(dest[Name.Length..]);
        }
    }
}
