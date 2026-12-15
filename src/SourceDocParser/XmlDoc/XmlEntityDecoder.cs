// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace SourceDocParser.XmlDoc;

/// <summary>
/// XML entity-reference decoder. Handles the five standard entities
/// (<c>&amp;lt;</c>, <c>&amp;gt;</c>, <c>&amp;amp;</c>, <c>&amp;quot;</c>,
/// <c>&amp;apos;</c>) plus numeric character references in decimal
/// (<c>&amp;#42;</c>) or hex (<c>&amp;#x2A;</c>) form. Lifted out of
/// <see cref="DocXmlScanner"/> so the entity rules read at problem-
/// domain level and can be unit-tested without a scanner instance --
/// the scanner is a <c>ref struct</c>, so anything that lives on it
/// is awkward to construct from a test fixture.
/// </summary>
internal static class XmlEntityDecoder
{
    /// <summary>Standard XML entity name for the less-than sign.</summary>
    private const string EntityLt = "lt";

    /// <summary>Standard XML entity name for the greater-than sign.</summary>
    private const string EntityGt = "gt";

    /// <summary>Standard XML entity name for the ampersand.</summary>
    private const string EntityAmp = "amp";

    /// <summary>Standard XML entity name for the double-quote.</summary>
    private const string EntityQuot = "quot";

    /// <summary>Standard XML entity name for the apostrophe.</summary>
    private const string EntityApos = "apos";

    /// <summary>Maximum allowed value for a BMP code point (0xFFFF).</summary>
    private const int MaxBmpCodePoint = 65_535;

    /// <summary>
    /// Decodes the five standard entities + numeric character
    /// references into <paramref name="dest"/>. Unknown entities are
    /// silently dropped (matches XmlReader's behaviour for undefined
    /// entities); a malformed entity (no closing semicolon) is
    /// appended verbatim.
    /// </summary>
    /// <param name="dest">Destination buffer (appended to).</param>
    /// <param name="text">Raw text slice (entity-encoded).</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void AppendDecoded(StringBuilder dest, in ReadOnlySpan<char> text) =>
        AppendDecoded(dest, text, escapeAngles: false);

    /// <summary>
    /// Decodes entities like <see cref="AppendDecoded(StringBuilder, in ReadOnlySpan{char})"/>; when
    /// <paramref name="escapeAngles"/> is set, a decoded angle bracket is backslash-escaped so literal
    /// text such as a generic type name never parses as raw HTML in Markdown prose.
    /// </summary>
    /// <param name="dest">Destination buffer (appended to).</param>
    /// <param name="text">Raw text slice (entity-encoded).</param>
    /// <param name="escapeAngles">True when the output is Markdown prose rather than a code span or code block.</param>
    internal static void AppendDecoded(StringBuilder dest, in ReadOnlySpan<char> text, bool escapeAngles)
    {
        ArgumentNullException.ThrowIfNull(dest);

        // Tight inline loop: the per-symbol doc render runs this on
        // every plain-text fragment, so any per-iteration struct
        // construction or property access shows up in the
        // XmlDocToMarkdownBenchmarks. Stay with raw int offsets.
        var index = 0;
        while (index < text.Length)
        {
            var ampOffset = text[index..].IndexOf('&');
            if (ampOffset < 0)
            {
                _ = dest.Append(text[index..]);
                return;
            }

            var entityStart = index + ampOffset;
            _ = dest.Append(text[index..entityStart]);

            var semicolonOffset = text[entityStart..].IndexOf(';');
            if (semicolonOffset < 0)
            {
                _ = dest.Append(text[entityStart..]);
                return;
            }

            var semicolonIndex = entityStart + semicolonOffset;
            var entity = text[(entityStart + 1)..semicolonIndex];
            if (escapeAngles && entity is EntityLt or EntityGt)
            {
                _ = dest.Append('\\').Append(entity is EntityLt ? '<' : '>');
            }
            else
            {
                AppendDecodedEntity(dest, entity);
            }

            index = semicolonIndex + 1;
        }
    }

    /// <summary>
    /// Parses a numeric character reference body -- decimal digits or
    /// the hex form (leading <c>x</c> / <c>X</c> prefix). The leading
    /// hash sign is stripped by the caller. Code points outside the
    /// BMP (above 0xFFFF) are rejected; the scanner never produces
    /// them in practice and the rest of the pipeline is char-based.
    /// </summary>
    /// <param name="body">Numeric reference body.</param>
    /// <param name="rune">Decoded code point.</param>
    /// <returns>True when the reference parsed.</returns>
    internal static bool TryParseNumericRef(in ReadOnlySpan<char> body, out char rune)
    {
        rune = '\0';
        if (body is [])
        {
            return false;
        }

        int code;
        if (body[0] is 'x' or 'X')
        {
            if (!int.TryParse(body[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
            {
                return false;
            }
        }
        else if (!int.TryParse(body, NumberStyles.Integer, CultureInfo.InvariantCulture, out code))
        {
            return false;
        }

        if (code is < 0 or > MaxBmpCodePoint)
        {
            return false;
        }

        rune = (char)code;
        return true;
    }

    /// <summary>Appends a decoded entity, dropping unknown entities.</summary>
    /// <param name="dest">Destination buffer.</param>
    /// <param name="entity">Entity body without the leading ampersand or trailing semicolon.</param>
    internal static void AppendDecodedEntity(StringBuilder dest, ReadOnlySpan<char> entity)
    {
        if (TryAppendNamedEntity(dest, entity))
        {
            return;
        }

        if (!TryDecodeNumericEntity(entity, out var rune))
        {
            return;
        }

        _ = dest.Append(rune);
    }

    /// <summary>Appends a standard XML named entity when recognised.</summary>
    /// <param name="dest">Destination buffer.</param>
    /// <param name="entity">Entity body without the leading ampersand or trailing semicolon.</param>
    /// <returns>True when a named entity was recognised.</returns>
    internal static bool TryAppendNamedEntity(StringBuilder dest, ReadOnlySpan<char> entity)
    {
        switch (entity)
        {
            case EntityLt:
                {
                    _ = dest.Append('<');
                    return true;
                }

            case EntityGt:
                {
                    _ = dest.Append('>');
                    return true;
                }

            case EntityAmp:
                {
                    _ = dest.Append('&');
                    return true;
                }

            case EntityQuot:
                {
                    _ = dest.Append('"');
                    return true;
                }

            case EntityApos:
                {
                    _ = dest.Append('\'');
                    return true;
                }

            default:
                return false;
        }
    }

    /// <summary>Decodes a numeric entity body when valid.</summary>
    /// <param name="entity">Entity body without the leading ampersand or trailing semicolon.</param>
    /// <param name="rune">Decoded character.</param>
    /// <returns>True when the entity was numeric and valid.</returns>
    internal static bool TryDecodeNumericEntity(ReadOnlySpan<char> entity, out char rune)
    {
        rune = '\0';
        return entity.Length > 1
            && entity[0] == '#'
            && TryParseNumericRef(entity[1..], out rune);
    }
}
