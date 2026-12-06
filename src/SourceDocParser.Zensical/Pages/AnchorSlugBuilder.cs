// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using SourceDocParser.Model;

namespace SourceDocParser.Zensical.Pages;

/// <summary>
/// Allocates deterministic, collision-free HTML/Markdown heading anchor slugs within a single rendered page
/// so summary-table links (<c>#slug</c>) and <c>attr_list</c> headings (<c>{#slug}</c>) stay strictly aligned.
/// </summary>
[System.Diagnostics.DebuggerDisplay("AnchorSlugBuilder: {_used.Count} slug(s)")]
internal readonly record struct AnchorSlugBuilder
{
    /// <summary>Initial capacity for tracking per-page slugs.</summary>
    private const int InitialSlugSetCapacity = 32;

    /// <summary>Initial capacity for composing sanitized ASCII slugs.</summary>
    private const int InitialBufferCapacity = 48;

    /// <summary>First numeric suffix used when disambiguating colliding slugs.</summary>
    private const int FirstCollisionSuffix = 2;

    /// <summary>Tracks slugs already assigned on the current page.</summary>
    private readonly HashSet<string> _used;

    /// <summary>Initializes a new instance of the <see cref="AnchorSlugBuilder"/> struct.</summary>
    public AnchorSlugBuilder() =>
        _used = [with(InitialSlugSetCapacity, StringComparer.Ordinal)];

    /// <summary>Normalises <paramref name="scopePrefix"/> and <paramref name="rawText"/> into lowercase <c>[a-z0-9-]</c> characters.</summary>
    /// <param name="kindPrefix">Leading category prefix (always lowercase ASCII letters).</param>
    /// <param name="scopePrefix">Optional scope text to sanitize before the body.</param>
    /// <param name="rawText">Identifier text to sanitize.</param>
    /// <returns>Sanitized base slug.</returns>
    internal static string BuildBaseSlug(string kindPrefix, string scopePrefix, string rawText)
    {
        var sb = new StringBuilder(InitialBufferCapacity);
        _ = sb.Append(kindPrefix);
        if (scopePrefix.Length > 0)
        {
            AppendSanitizedSegment(sb, scopePrefix, writeFallbackWhenEmpty: false);
        }

        AppendSanitizedSegment(sb, rawText, writeFallbackWhenEmpty: true);
        return sb.ToString();
    }

    /// <summary>Appends a hyphen-prefixed sanitized <c>[a-z0-9-]</c> segment to <paramref name="sb"/>.</summary>
    /// <param name="sb">Destination builder.</param>
    /// <param name="rawSegment">Raw text to sanitize.</param>
    /// <param name="writeFallbackWhenEmpty">Whether to append <c>-item</c> when no ASCII alphanumeric characters exist.</param>
    internal static void AppendSanitizedSegment(StringBuilder sb, string rawSegment, bool writeFallbackWhenEmpty)
    {
        var pendingHyphen = true;
        var wroteAny = false;

        for (var i = 0; i < rawSegment.Length; i++)
        {
            var c = rawSegment[i];
            if (char.IsAsciiLetterOrDigit(c))
            {
                if (pendingHyphen)
                {
                    _ = sb.Append('-');
                }

                _ = sb.Append(char.ToLowerInvariant(c));
                pendingHyphen = false;
                wroteAny = true;
                continue;
            }

            pendingHyphen = true;
        }

        if (!wroteAny && writeFallbackWhenEmpty)
        {
            _ = sb.Append("-item");
        }
    }

    /// <summary>Allocates a unique anchor slug for a namespace section on a package page.</summary>
    /// <param name="namespaceDisplayName">Namespace display name.</param>
    /// <returns>Unique anchor ID without the leading <c>#</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal string AllocateNamespace(string namespaceDisplayName) =>
        AllocateUnique("ns", string.Empty, namespaceDisplayName);

    /// <summary>Allocates a unique anchor slug for a type section on a namespace or package page.</summary>
    /// <param name="scopePrefix">Optional parent scope slug (empty on namespace pages; namespace slug on package pages).</param>
    /// <param name="type">Type being anchored.</param>
    /// <returns>Unique anchor ID without the leading <c>#</c>.</returns>
    internal string AllocateType(string scopePrefix, ApiType type)
    {
        var rawStem = type.Arity > 0
            ? $"{type.Name}-{type.Arity.ToString(CultureInfo.InvariantCulture)}"
            : type.Name;
        return AllocateUnique("type", scopePrefix, rawStem);
    }

    /// <summary>Allocates a unique anchor slug for a member overload group on a type, category, namespace, or package page.</summary>
    /// <param name="scopePrefix">Optional parent scope slug to prevent cross-type collisions on multi-type pages.</param>
    /// <param name="memberName">Member metadata name.</param>
    /// <returns>Unique anchor ID without the leading <c>#</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal string AllocateMember(string scopePrefix, string memberName) =>
        AllocateUnique("member", scopePrefix, memberName);

    /// <summary>Returns a unique slug derived from <paramref name="kindPrefix"/>, <paramref name="scopePrefix"/>, and <paramref name="rawText"/>.</summary>
    /// <param name="kindPrefix">Leading category prefix.</param>
    /// <param name="scopePrefix">Optional scope text.</param>
    /// <param name="rawText">Raw identifier text.</param>
    /// <returns>Unique slug registered in <see cref="_used"/>.</returns>
    private string AllocateUnique(string kindPrefix, string scopePrefix, string rawText)
    {
        var baseSlug = BuildBaseSlug(kindPrefix, scopePrefix, rawText);
        if (_used.Add(baseSlug))
        {
            return baseSlug;
        }

        var counter = FirstCollisionSuffix;
        while (true)
        {
            var candidate = $"{baseSlug}-{counter.ToString(CultureInfo.InvariantCulture)}";
            if (_used.Add(candidate))
            {
                return candidate;
            }

            counter++;
        }
    }
}
