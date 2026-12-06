// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;
using SourceDocParser.Model;

namespace SourceDocParser.Docfx.Yaml;

/// <summary>
/// Docfx-flavoured wrapper over <see cref="CatalogIndexes"/>. The
/// algorithm lives in the core library; this shell only contributes
/// the System.Object baseline UIDs in docfx's bare-name form (no
/// <c>M:</c> prefix -- docfx's xrefmap resolves them by name).
/// </summary>
[System.Diagnostics.DebuggerDisplay("DocfxCatalogIndexes: {_core}")]
public sealed class DocfxCatalogIndexes
{
    /// <summary>
    /// The well-known <see cref="object"/> members every class type
    /// inherits, in bare-name form (no commentId prefix) so docfx's
    /// xrefmap resolves them.
    /// </summary>
    private static readonly string[] _objectInheritedUids =
    [
        "System.Object.Equals(System.Object)",
        "System.Object.Equals(System.Object,System.Object)",
        "System.Object.GetHashCode",
        "System.Object.GetType",
        "System.Object.MemberwiseClone",
        "System.Object.ReferenceEquals(System.Object,System.Object)",
        "System.Object.ToString",
    ];

    /// <summary>The shared core indexes this wrapper delegates to.</summary>
    private readonly CatalogIndexes _core;

    /// <summary>Initializes a new instance of the <see cref="DocfxCatalogIndexes"/> class wrapping <paramref name="core"/>.</summary>
    /// <param name="core">The underlying core indexes.</param>
    private DocfxCatalogIndexes(CatalogIndexes core) => _core = core;

    /// <summary>Gets the empty index bundle -- used by callers that don't supply a catalog.</summary>
    public static DocfxCatalogIndexes Empty { get; } = new(CatalogIndexes.Empty);

    /// <summary>Gets the baseline <see cref="object"/> member UIDs in bare docfx xrefmap form.</summary>
    internal static string[] ObjectInheritedUids => _objectInheritedUids;

    /// <summary>
    /// Builds the indexes for <paramref name="types"/>, folding in
    /// the docfx <see cref="object"/> baseline. Returns the shared
    /// <see cref="Empty"/> singleton for an empty input so
    /// reference-equality checks in tests stay stable.
    /// </summary>
    /// <param name="types">All types about to be rendered.</param>
    /// <returns>The frozen index bundle.</returns>
    public static DocfxCatalogIndexes Build(ApiType[] types)
    {
        ArgumentNullException.ThrowIfNull(types);
        return types.Length == 0 ? Empty : new(CatalogIndexes.Build(types, _objectInheritedUids));
    }

    /// <summary>Returns the derived-class list for <paramref name="uid"/>; the shared empty array when none.</summary>
    /// <param name="uid">Type uid.</param>
    /// <returns>The derived class refs.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ApiTypeReference[] GetDerived(string uid) => _core.GetDerived(uid);

    /// <summary>Returns the extension methods that target <paramref name="uid"/>; empty when none.</summary>
    /// <param name="uid">Extended type uid.</param>
    /// <returns>The extension method members.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ApiMember[] GetExtensions(string uid) => _core.GetExtensions(uid);

    /// <summary>Returns the inherited member uids for <paramref name="uid"/>; empty when no entry.</summary>
    /// <param name="uid">Type uid.</param>
    /// <returns>The inherited member uids.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public string[] GetInherited(string uid) => _core.GetInherited(uid);

    /// <summary>Wraps a pre-built <see cref="CatalogIndexes"/> instance produced by <see cref="MetadataGrouper"/>.</summary>
    /// <param name="core">Underlying core indexes.</param>
    /// <returns>Wrapped docfx indexes.</returns>
    internal static DocfxCatalogIndexes Wrap(CatalogIndexes core) =>
        ReferenceEquals(core, CatalogIndexes.Empty) ? Empty : new(core);
}
