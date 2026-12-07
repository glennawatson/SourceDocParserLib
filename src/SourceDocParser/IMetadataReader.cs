// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using SourceDocParser.Model;

namespace SourceDocParser;

/// <summary>
/// Reads assemblies from an <see cref="IAssemblySource"/> into unmerged per-TFM <see cref="ApiCatalog"/> instances.
/// Decouples symbol extraction from cross-TFM merging, metadata grouping, and page emission.
/// </summary>
public interface IMetadataReader
{
    /// <summary>Reads all discovered assembly groups using default logging and cancellation settings.</summary>
    /// <param name="source">Source supplying the per-TFM assembly groups.</param>
    /// <returns>Unmerged catalogs, resolved package graphs, and load-failure count.</returns>
    Task<MetadataReadResult> ReadAsync(IAssemblySource source);

    /// <summary>Reads all discovered assembly groups using the supplied logger.</summary>
    /// <param name="source">Source supplying the per-TFM assembly groups.</param>
    /// <param name="logger">Optional logger; defaults to a no-op logger.</param>
    /// <returns>Unmerged catalogs, resolved package graphs, and load-failure count.</returns>
    Task<MetadataReadResult> ReadAsync(IAssemblySource source, ILogger? logger);

    /// <summary>Reads all discovered assembly groups.</summary>
    /// <param name="source">Source supplying the per-TFM assembly groups.</param>
    /// <param name="logger">Optional logger; defaults to a no-op logger.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Unmerged catalogs, resolved package graphs, and load-failure count.</returns>
    Task<MetadataReadResult> ReadAsync(
        IAssemblySource source,
        ILogger? logger,
        CancellationToken cancellationToken);
}
