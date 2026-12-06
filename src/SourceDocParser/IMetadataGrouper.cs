// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using SourceDocParser.Model;

namespace SourceDocParser;

/// <summary>
/// Organizes extracted API catalogs or merged types into an immutable <see cref="GroupedApiMetadata"/> hierarchy
/// ready for documentation emitters or custom consumers.
/// </summary>
public interface IMetadataGrouper
{
    /// <summary>Merges per-TFM catalogs from <paramref name="readResult"/> and organizes them according to <paramref name="options"/>.</summary>
    /// <param name="readResult">Unmerged catalogs and package graphs produced by an <see cref="IMetadataReader"/>.</param>
    /// <param name="options">Filtering, package-routing, and index baseline rules.</param>
    /// <returns>The merged, filtered, and hierarchically grouped metadata.</returns>
    GroupedApiMetadata Group(MetadataReadResult readResult, MetadataGroupingOptions options);

    /// <summary>Merges <paramref name="catalogs"/> across TFMs and organizes them according to <paramref name="options"/>.</summary>
    /// <param name="catalogs">Per-TFM API catalogs to merge.</param>
    /// <param name="packages">Resolved package dependency graphs.</param>
    /// <param name="options">Filtering, package-routing, and index baseline rules.</param>
    /// <returns>The merged, filtered, and hierarchically grouped metadata.</returns>
    GroupedApiMetadata Group(ApiCatalog[] catalogs, ApiPackageGraph[] packages, MetadataGroupingOptions options);

    /// <summary>Organizes already-merged <paramref name="canonicalTypes"/> into a <see cref="GroupedApiMetadata"/> hierarchy.</summary>
    /// <param name="canonicalTypes">Merged canonical API types.</param>
    /// <param name="packages">Resolved package dependency graphs.</param>
    /// <param name="options">Filtering, package-routing, and index baseline rules.</param>
    /// <returns>The filtered and hierarchically grouped metadata.</returns>
    GroupedApiMetadata Group(ApiType[] canonicalTypes, ApiPackageGraph[] packages, MetadataGroupingOptions options);
}
