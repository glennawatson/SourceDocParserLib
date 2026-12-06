// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using SourceDocParser.Model;

namespace SourceDocParser;

/// <summary>
/// Extends <see cref="IPackageDocumentationEmitter"/> for emitters that consume pre-grouped
/// <see cref="GroupedApiMetadata"/> directly without repeating package, namespace, or member bucketing.
/// </summary>
public interface IGroupedDocumentationEmitter : IPackageDocumentationEmitter
{
    /// <summary>Gets the grouping rules the pipeline applies when building <see cref="GroupedApiMetadata"/> for this emitter.</summary>
    MetadataGroupingOptions GroupingOptions { get; }

    /// <summary>Emits documentation pages from pre-grouped and pre-indexed API metadata.</summary>
    /// <param name="metadata">Grouped API hierarchy and catalog indexes.</param>
    /// <param name="sink">Destination sink receiving rendered pages.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Total number of pages emitted.</returns>
    Task<int> EmitGroupedAsync(GroupedApiMetadata metadata, IPageSink sink, CancellationToken cancellationToken);
}
