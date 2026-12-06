// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

namespace SourceDocParser.Model;

/// <summary>
/// Captures the unmerged per-TFM catalogs and resolved package graphs produced by an <see cref="IMetadataReader"/>
/// before any cross-TFM merging, filtering, or page grouping runs.
/// </summary>
/// <param name="Catalogs">Per-assembly and broadcast catalogs read from the source.</param>
/// <param name="LoadFailures">Number of assemblies that failed to load or walk.</param>
/// <param name="Packages">Independent resolved package graphs discovered alongside the assemblies.</param>
[System.Diagnostics.DebuggerDisplay("MetadataReadResult: {Catalogs.Length} catalog(s), {LoadFailures} failure(s)")]
public sealed record MetadataReadResult(
    ApiCatalog[] Catalogs,
    int LoadFailures,
    ApiPackageGraph[] Packages);
