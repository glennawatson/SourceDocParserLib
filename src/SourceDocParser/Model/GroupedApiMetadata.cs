// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;

namespace SourceDocParser.Model;

/// <summary>
/// Immutable, pre-indexed API metadata model produced by an <see cref="IMetadataGrouper"/>.
/// Separates cross-TFM merging, filtering, and package/namespace/member bucketing from both
/// assembly reading and format-specific page generation.
/// </summary>
/// <param name="CanonicalTypes">All canonical types merged across target frameworks.</param>
/// <param name="IncludedTypes">Types that survived package routing, compiler-artefact, and obsoletion filters.</param>
/// <param name="Packages">Top-level logical packages sorted ordinally, containing namespaces, types, and member buckets.</param>
/// <param name="PackageGraphs">All resolved package dependency graphs supplied with the input.</param>
/// <param name="Indexes">Pre-computed derived-type, extension-method, and inherited-member lookups.</param>
/// <param name="DocumentedUids">Ordinal set of every type, member, and enum-value UID included in the grouped output.</param>
[System.Diagnostics.DebuggerDisplay("GroupedApiMetadata: {IncludedTypes.Length} included / {CanonicalTypes.Length} canonical type(s), {Packages.Length} package(s)")]
public sealed record GroupedApiMetadata(
    ApiType[] CanonicalTypes,
    ApiType[] IncludedTypes,
    ApiPackageGroup[] Packages,
    ApiPackageGraph[] PackageGraphs,
    CatalogIndexes Indexes,
    HashSet<string> DocumentedUids)
{
    /// <summary>Gets an empty grouped metadata instance.</summary>
    public static GroupedApiMetadata Empty { get; } = new(
        [],
        [],
        [],
        [],
        CatalogIndexes.Empty,
        [with(StringComparer.Ordinal)]);

    /// <summary>Returns <see langword="true"/> when <paramref name="uid"/> belongs to a documented symbol in this group.</summary>
    /// <param name="uid">Canonical documentation comment ID to check.</param>
    /// <returns><see langword="true"/> if the symbol is documented; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ContainsUid(string uid) => DocumentedUids.Contains(uid);
}
