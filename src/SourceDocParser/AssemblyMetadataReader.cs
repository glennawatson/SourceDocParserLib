// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using SourceDocParser.LibCompilation;
using SourceDocParser.Model;
using SourceDocParser.SourceLink;
using SourceDocParser.Walk;
using CompilationLoader = SourceDocParser.LibCompilation.CompilationLoader;

namespace SourceDocParser;

/// <summary>
/// Default <see cref="IMetadataReader"/> that loads compiled assemblies into Roslyn compilations,
/// walks their public symbol trees, and expands broadcast target frameworks without merging or grouping.
/// </summary>
[System.Diagnostics.DebuggerDisplay("AssemblyMetadataReader: {_symbolWalker}")]
public sealed class AssemblyMetadataReader : IMetadataReader
{
    /// <summary>Upper bound on concurrent Roslyn compilations to bound ref-pack memory growth.</summary>
    private const int MaxParallelCompilations = 3;

    /// <summary>Walker invoked for each loaded assembly.</summary>
    private readonly ISymbolWalker _symbolWalker;

    /// <summary>Optional factory invoked once per TFM group to create its compilation loader.</summary>
    private readonly Func<ILogger, ICompilationLoader>? _loaderFactory;

    /// <summary>Factory invoked once per assembly to create its scoped source-link resolver.</summary>
    private readonly Func<string, ISourceLinkResolver> _sourceLinkResolverFactory;

    /// <summary>Initializes a new instance of the <see cref="AssemblyMetadataReader"/> class with default collaborators.</summary>
    public AssemblyMetadataReader()
        : this(null, null, null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="AssemblyMetadataReader"/> class with the supplied walker.</summary>
    /// <param name="symbolWalker">Walker invoked for each loaded assembly.</param>
    public AssemblyMetadataReader(ISymbolWalker? symbolWalker)
        : this(symbolWalker, null, null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="AssemblyMetadataReader"/> class with the supplied walker and loader factory.</summary>
    /// <param name="symbolWalker">Walker invoked for each loaded assembly.</param>
    /// <param name="loaderFactory">Factory invoked once per TFM group to create its compilation loader.</param>
    public AssemblyMetadataReader(ISymbolWalker? symbolWalker, Func<ILogger, ICompilationLoader>? loaderFactory)
        : this(symbolWalker, loaderFactory, null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="AssemblyMetadataReader"/> class.</summary>
    /// <param name="symbolWalker">Walker invoked for each loaded assembly.</param>
    /// <param name="loaderFactory">Factory invoked once per TFM group to create its compilation loader.</param>
    /// <param name="sourceLinkResolverFactory">Factory invoked once per assembly to create its scoped source-link resolver.</param>
    public AssemblyMetadataReader(
        ISymbolWalker? symbolWalker,
        Func<ILogger, ICompilationLoader>? loaderFactory,
        Func<string, ISourceLinkResolver>? sourceLinkResolverFactory)
    {
        _symbolWalker = symbolWalker ?? new SymbolWalker();
        _loaderFactory = loaderFactory;
        _sourceLinkResolverFactory = sourceLinkResolverFactory ?? (static path => new SourceLinkResolver(path));
    }

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task<MetadataReadResult> ReadAsync(IAssemblySource source) =>
        ReadAsync(source, null, CancellationToken.None);

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task<MetadataReadResult> ReadAsync(IAssemblySource source, ILogger? logger) =>
        ReadAsync(source, logger, CancellationToken.None);

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">When <paramref name="source"/> is null.</exception>
    /// <exception cref="InvalidOperationException">When <paramref name="source"/> produces no TFM groups.</exception>
    public Task<MetadataReadResult> ReadAsync(
        IAssemblySource source,
        ILogger? logger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        return ReadInternalAsync(
            source,
            _symbolWalker,
            _loaderFactory,
            _sourceLinkResolverFactory,
            logger ?? NullLogger.Instance,
            cancellationToken);
    }

    /// <summary>Executes discovery, bounded parallel assembly walking, and broadcast catalog expansion.</summary>
    /// <param name="source">Source supplying TFM assembly groups.</param>
    /// <param name="symbolWalker">Symbol walker instance.</param>
    /// <param name="customLoaderFactory">Optional custom compilation loader factory.</param>
    /// <param name="sourceLinkResolverFactory">Per-assembly source-link resolver factory.</param>
    /// <param name="logger">Resolved logger.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Unmerged catalogs, load-failure count, and package graphs.</returns>
    private static async Task<MetadataReadResult> ReadInternalAsync(
        IAssemblySource source,
        ISymbolWalker symbolWalker,
        Func<ILogger, ICompilationLoader>? customLoaderFactory,
        Func<string, ISourceLinkResolver> sourceLinkResolverFactory,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        using var documentationCache = new XmlDocumentationCache();
        using var loaderRegistry = new LoaderRegistry();
        var loaderFactory = customLoaderFactory ?? (log => new CompilationLoader(log, true, documentationCache.Get));
        var groups = await MetadataDiscoveryHelper.DiscoverTfmGroupsAsync(source, loaderFactory, loaderRegistry, logger, cancellationToken).ConfigureAwait(false);

        var totalAssemblies = CountTotalAssemblies(groups);
        var walkedSlots = new ApiCatalog?[totalAssemblies];
        var loadFailureBox = new StrongBox<int>();
        var catalogCount = new StrongBox<int>();
        var typesByTfm = new ConcurrentDictionary<string, ConcurrentBag<ApiType[]>>(StringComparer.Ordinal);
        var context = new WalkContext(
            symbolWalker,
            sourceLinkResolverFactory,
            logger,
            Merger: null,
            catalogCount,
            loadFailureBox,
            typesByTfm) { WalkedCatalogs = walkedSlots };

        var workItems = MetadataWalkerHelper.BuildAssemblyWorkItems(groups, context);
        MetadataWalkerHelper.LogWalking(logger, workItems.Count, groups.Count, MaxParallelCompilations);

        await MetadataWalkerHelper.WalkAssembliesAsync(workItems, MaxParallelCompilations, cancellationToken).ConfigureAwait(false);

        MetadataWalkerHelper.LogWalkComplete(logger, catalogCount.Value);
        var catalogs = CollectCatalogs(walkedSlots, typesByTfm, groups);
        var packages = CollectPackageGraphs(groups);
        return new(catalogs, loadFailureBox.Value, packages);
    }

    /// <summary>Counts the total number of assembly paths across all discovered TFM groups.</summary>
    /// <param name="groups">Discovered TFM groups.</param>
    /// <returns>Total assembly count.</returns>
    private static int CountTotalAssemblies(List<TfmGroup> groups)
    {
        var total = 0;
        for (var i = 0; i < groups.Count; i++)
        {
            total += groups[i].Group.AssemblyPaths.Length;
        }

        return total;
    }

    /// <summary>Materialises non-null walked catalogs followed by synthetic broadcast TFM catalogs.</summary>
    /// <param name="walkedSlots">Indexed slots written during the parallel walk.</param>
    /// <param name="typesByTfm">Per-TFM walked type arrays used to populate broadcast catalogs.</param>
    /// <param name="groups">Discovered TFM groups carrying broadcast TFM declarations.</param>
    /// <returns>Combined array of walked and broadcast catalogs.</returns>
    private static ApiCatalog[] CollectCatalogs(
        ApiCatalog?[] walkedSlots,
        ConcurrentDictionary<string, ConcurrentBag<ApiType[]>> typesByTfm,
        List<TfmGroup> groups)
    {
        var broadcastUpperBound = 0;
        for (var i = 0; i < groups.Count; i++)
        {
            broadcastUpperBound += groups[i].Group.BroadcastTfms.Length;
        }

        var collected = new List<ApiCatalog>(walkedSlots.Length + broadcastUpperBound);
        for (var i = 0; i < walkedSlots.Length; i++)
        {
            if (walkedSlots[i] is { } catalog)
            {
                collected.Add(catalog);
            }
        }

        for (var i = 0; i < groups.Count; i++)
        {
            var broadcast = groups[i].Group.BroadcastTfms;
            if (broadcast.Length == 0)
            {
                continue;
            }

            if (!typesByTfm.TryGetValue(groups[i].Group.Tfm, out var bag) || bag.IsEmpty)
            {
                continue;
            }

            var types = FlattenTypeBag(bag);
            for (var b = 0; b < broadcast.Length; b++)
            {
                collected.Add(new(broadcast[b], types));
            }
        }

        return [.. collected];
    }

    /// <summary>Flattens a per-TFM bag of per-assembly type arrays into a single array reused across broadcast catalogs.</summary>
    /// <param name="bag">Per-assembly type batches accumulated during the walk.</param>
    /// <returns>The flattened type array.</returns>
    private static ApiType[] FlattenTypeBag(ConcurrentBag<ApiType[]> bag)
    {
        ApiType[][] batches = [.. bag];
        var total = 0;
        for (var i = 0; i < batches.Length; i++)
        {
            total += batches[i].Length;
        }

        var flat = new ApiType[total];
        var dest = 0;
        for (var i = 0; i < batches.Length; i++)
        {
            Array.Copy(batches[i], 0, flat, dest, batches[i].Length);
            dest += batches[i].Length;
        }

        return flat;
    }

    /// <summary>Extracts non-null <see cref="ApiPackageGraph"/> entries from discovered TFM groups.</summary>
    /// <param name="groups">Discovered TFM groups.</param>
    /// <returns>Array of resolved package graphs.</returns>
    private static ApiPackageGraph[] CollectPackageGraphs(List<TfmGroup> groups)
    {
        var packages = new List<ApiPackageGraph>(groups.Count);
        for (var i = 0; i < groups.Count; i++)
        {
            if (groups[i].Group.PackageGraph is { } package)
            {
                packages.Add(package);
            }
        }

        return [.. packages];
    }
}
