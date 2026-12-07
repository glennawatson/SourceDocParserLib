// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using SourceDocParser.LibCompilation;
using SourceDocParser.Merge;
using SourceDocParser.Model;
using SourceDocParser.SourceLink;
using SourceDocParser.Walk;

namespace SourceDocParser;

/// <summary>Orchestrates the documentation pipeline by composing an <see cref="IMetadataReader"/>, an <see cref="IMetadataGrouper"/>, and an <see cref="IDocumentationEmitter"/>.</summary>
[System.Diagnostics.DebuggerDisplay("MetadataExtractor: {_reader} -> {_grouper}")]
public sealed class MetadataExtractor : IMetadataExtractor
{
    /// <summary>Reader invoked to extract per-TFM catalogs from an assembly source.</summary>
    private readonly IMetadataReader _reader;

    /// <summary>Grouper invoked to merge, filter, and organize extracted catalogs.</summary>
    private readonly IMetadataGrouper _grouper;

    /// <summary>Initializes a new instance of the <see cref="MetadataExtractor"/> class with the default production collaborators.</summary>
    public MetadataExtractor()
        : this(new AssemblyMetadataReader(), MetadataGrouper.Instance)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="MetadataExtractor"/> class with the supplied walker and default loader / source-link collaborators.</summary>
    /// <param name="symbolWalker">Walker invoked for each loaded assembly.</param>
    public MetadataExtractor(ISymbolWalker? symbolWalker)
        : this(new AssemblyMetadataReader(symbolWalker), MetadataGrouper.Instance)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="MetadataExtractor"/> class with the supplied walker and loader factory.</summary>
    /// <param name="symbolWalker">Walker invoked for each loaded assembly.</param>
    /// <param name="loaderFactory">Factory invoked once per TFM group to create the loader for that group.</param>
    public MetadataExtractor(ISymbolWalker? symbolWalker, Func<ILogger, ICompilationLoader>? loaderFactory)
        : this(new AssemblyMetadataReader(symbolWalker, loaderFactory), MetadataGrouper.Instance)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="MetadataExtractor"/> class with custom symbol-walking collaborators.</summary>
    /// <param name="symbolWalker">Walker invoked for each loaded assembly.</param>
    /// <param name="loaderFactory">Factory invoked once per TFM group to create the loader for that group.</param>
    /// <param name="sourceLinkResolverFactory">Factory invoked once per assembly to create its scoped source-link resolver.</param>
    public MetadataExtractor(
        ISymbolWalker? symbolWalker,
        Func<ILogger, ICompilationLoader>? loaderFactory,
        Func<string, ISourceLinkResolver>? sourceLinkResolverFactory)
        : this(new AssemblyMetadataReader(symbolWalker, loaderFactory, sourceLinkResolverFactory), MetadataGrouper.Instance)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="MetadataExtractor"/> class with explicit reading and grouping strategies.</summary>
    /// <param name="reader">Reader used to extract unmerged catalogs from assembly sources.</param>
    /// <param name="grouper">Grouper used to merge, filter, and bucket API metadata.</param>
    public MetadataExtractor(IMetadataReader reader, IMetadataGrouper grouper)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(grouper);
        _reader = reader;
        _grouper = grouper;
    }

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task<ExtractionResult> RunAsync(
        IAssemblySource source,
        IPageSink sink,
        IDocumentationEmitter emitter) =>
        RunAsync(source, sink, emitter, null, CancellationToken.None);

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task<ExtractionResult> RunAsync(
        IAssemblySource source,
        IPageSink sink,
        IDocumentationEmitter emitter,
        ILogger? logger) =>
        RunAsync(source, sink, emitter, logger, CancellationToken.None);

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">When <paramref name="source"/>, <paramref name="sink"/>, or <paramref name="emitter"/> is null.</exception>
    /// <exception cref="InvalidOperationException">When the source produced no TFM groups.</exception>
    public Task<ExtractionResult> RunAsync(
        IAssemblySource source,
        IPageSink sink,
        IDocumentationEmitter emitter,
        ILogger? logger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(emitter);

        return RunInternalAsync(_reader, _grouper, source, sink, emitter, logger ?? NullLogger.Instance, cancellationToken);
    }

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task<DirectExtractionResult> ExtractAsync(IAssemblySource source) =>
        ExtractAsync(source, null, CancellationToken.None);

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task<DirectExtractionResult> ExtractAsync(IAssemblySource source, ILogger? logger) =>
        ExtractAsync(source, logger, CancellationToken.None);

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">When <paramref name="source"/> is null.</exception>
    /// <exception cref="InvalidOperationException">When the source produced no TFM groups.</exception>
    public Task<DirectExtractionResult> ExtractAsync(
        IAssemblySource source,
        ILogger? logger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        return ExtractInternalAsync(_reader, source, logger ?? NullLogger.Instance, cancellationToken);
    }

    /// <summary>Reads and groups metadata from <paramref name="source"/> using default logging and cancellation settings.</summary>
    /// <param name="source">Assembly source to read.</param>
    /// <param name="options">Grouping and filtering rules.</param>
    /// <returns>The grouped API metadata together with load-failure count.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task<(GroupedApiMetadata Metadata, int LoadFailures)> ExtractGroupedAsync(
        IAssemblySource source,
        MetadataGroupingOptions options) =>
        ExtractGroupedAsync(source, options, null, CancellationToken.None);

    /// <summary>Reads and groups metadata from <paramref name="source"/> without invoking an emitter.</summary>
    /// <param name="source">Assembly source to read.</param>
    /// <param name="options">Grouping and filtering rules.</param>
    /// <param name="logger">Optional logger; defaults to a no-op logger.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The grouped API metadata together with load-failure count.</returns>
    public Task<(GroupedApiMetadata Metadata, int LoadFailures)> ExtractGroupedAsync(
        IAssemblySource source,
        MetadataGroupingOptions options,
        ILogger? logger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        return ExtractGroupedInternalAsync(_reader, _grouper, source, options, logger ?? NullLogger.Instance, cancellationToken);
    }

    /// <summary>Internal implementation of the documentation pipeline.</summary>
    /// <param name="reader">Metadata reader.</param>
    /// <param name="grouper">Metadata grouper.</param>
    /// <param name="source">The assembly source.</param>
    /// <param name="sink">Destination sink the emitter writes pages through.</param>
    /// <param name="emitter">The documentation emitter.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Summary of extraction and emission.</returns>
    private static async Task<ExtractionResult> RunInternalAsync(
        IMetadataReader reader,
        IMetadataGrouper grouper,
        IAssemblySource source,
        IPageSink sink,
        IDocumentationEmitter emitter,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var readResult = await reader.ReadAsync(source, logger, cancellationToken).ConfigureAwait(false);

        ApiType[] merged;
        int pagesEmitted;
        if (emitter is IGroupedDocumentationEmitter groupedEmitter)
        {
            var grouped = grouper.Group(readResult, groupedEmitter.GroupingOptions);
            merged = grouped.CanonicalTypes;
            MetadataLoggingHelper.LogEmitting(logger, merged.Length, sink.GetType().Name, emitter.GetType().Name);
            pagesEmitted = await groupedEmitter.EmitGroupedAsync(grouped, sink, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            merged = TypeMerger.MergeCatalogs(readResult.Catalogs);
            MetadataLoggingHelper.LogEmitting(logger, merged.Length, sink.GetType().Name, emitter.GetType().Name);
            pagesEmitted = emitter is IPackageDocumentationEmitter packageEmitter
                ? await packageEmitter.EmitAsync(merged, readResult.Packages, sink, cancellationToken).ConfigureAwait(false)
                : await emitter.EmitAsync(merged, sink, cancellationToken).ConfigureAwait(false);
        }

        var sourceLinks = MetadataSourceLinkHelper.CollectSourceLinks(merged);
        MetadataLoggingHelper.LogEmitComplete(logger, merged.Length, pagesEmitted, sourceLinks.Length, readResult.LoadFailures);

        return new(
            CanonicalTypes: merged.Length,
            PagesEmitted: pagesEmitted,
            LoadFailures: readResult.LoadFailures,
            SourceLinks: sourceLinks);
    }

    /// <summary>Direct-mode core: reads and merges catalogs without writing files.</summary>
    /// <param name="reader">Metadata reader.</param>
    /// <param name="source">Assembly source.</param>
    /// <param name="logger">Resolved logger.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The merged catalog plus load-failure and SourceLink summaries.</returns>
    private static async Task<DirectExtractionResult> ExtractInternalAsync(
        IMetadataReader reader,
        IAssemblySource source,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var readResult = await reader.ReadAsync(source, logger, cancellationToken).ConfigureAwait(false);
        var merged = TypeMerger.MergeCatalogs(readResult.Catalogs);
        var sourceLinks = MetadataSourceLinkHelper.CollectSourceLinks(merged);
        MetadataLoggingHelper.LogDirectExtractComplete(logger, merged.Length, sourceLinks.Length, readResult.LoadFailures);
        return new(merged, readResult.LoadFailures, sourceLinks) { Packages = readResult.Packages };
    }

    /// <summary>Reads and groups metadata from <paramref name="source"/> using the supplied grouper.</summary>
    /// <param name="reader">Metadata reader.</param>
    /// <param name="grouper">Metadata grouper.</param>
    /// <param name="source">Assembly source.</param>
    /// <param name="options">Grouping options.</param>
    /// <param name="logger">Resolved logger.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Grouped metadata and load failures.</returns>
    private static async Task<(GroupedApiMetadata Metadata, int LoadFailures)> ExtractGroupedInternalAsync(
        IMetadataReader reader,
        IMetadataGrouper grouper,
        IAssemblySource source,
        MetadataGroupingOptions options,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var readResult = await reader.ReadAsync(source, logger, cancellationToken).ConfigureAwait(false);
        var grouped = grouper.Group(readResult, options);
        return (grouped, readResult.LoadFailures);
    }
}
