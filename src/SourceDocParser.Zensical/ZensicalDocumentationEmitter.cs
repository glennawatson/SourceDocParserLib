// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using SourceDocParser.Model;
using SourceDocParser.XmlDoc;
using SourceDocParser.Zensical.Options;
using SourceDocParser.Zensical.Pages;
using SourceDocParser.Zensical.Routing;

namespace SourceDocParser.Zensical;

/// <summary>
/// <see cref="IGroupedDocumentationEmitter"/> implementation that renders API metadata as Zensical / MkDocs
/// Material Markdown using configurable page layouts (per-member, per-category, per-type, per-namespace,
/// or per-package) and optional page-count budgets.
/// </summary>
[System.Diagnostics.DebuggerDisplay("ZensicalDocumentationEmitter: {_options}")]
public sealed class ZensicalDocumentationEmitter : IGroupedDocumentationEmitter
{
    /// <summary>Emitter tunables (layout, budget, per-package routing, BCL link base URL).</summary>
    private readonly ZensicalEmitterOptions _options;

    /// <summary>Initializes a new instance of the <see cref="ZensicalDocumentationEmitter"/> class with the legacy flat-namespace layout.</summary>
    public ZensicalDocumentationEmitter()
        : this(ZensicalEmitterOptions.Default)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ZensicalDocumentationEmitter"/> class.</summary>
    /// <param name="options">Layout, routing rules, and cross-link tunables.</param>
    public ZensicalDocumentationEmitter(ZensicalEmitterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    /// <inheritdoc />
    public MetadataGroupingOptions GroupingOptions =>
        _options.ToGroupingOptions(ZensicalCatalogIndexes.ObjectInheritedUids);

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task<int> EmitAsync(ApiType[] types, IPageSink sink) =>
        EmitAsync(types, sink, CancellationToken.None);

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task<int> EmitAsync(ApiType[] types, IPageSink sink, CancellationToken cancellationToken) =>
        EmitAsync(types, [], sink, cancellationToken);

    /// <inheritdoc />
    public Task<int> EmitAsync(ApiType[] types, ApiPackageGraph[] packages, IPageSink sink, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(sink);

        var grouped = MetadataGrouper.Instance.Group(types, packages, GroupingOptions);
        return EmitGroupedAsync(grouped, sink, cancellationToken);
    }

    /// <inheritdoc />
    public Task<int> EmitGroupedAsync(GroupedApiMetadata metadata, IPageSink sink, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(sink);

        var resolvedLayout = ZensicalPagePlanner.ResolveLayout(metadata, _options);
        var indexes = ZensicalCatalogIndexes.Wrap(metadata.Indexes);
        var resolver = new ZensicalCrefResolver(metadata.DocumentedUids, _options);
        var converter = new XmlDocToMarkdown(resolver);
        var runOptions = _options with { Layout = resolvedLayout, Resolver = resolver };
        var context = new ZensicalEmitContext(runOptions, indexes, converter, sink);

        var pages = resolvedLayout switch
        {
            ZensicalPageLayout.PackagePages => ConsolidatedPageEmitter.EmitPackagePages(metadata.Packages, context, cancellationToken),
            ZensicalPageLayout.NamespacePages => ConsolidatedPageEmitter.EmitNamespacePages(metadata.Packages, context, cancellationToken),
            _ => EmitTypeLevelLayout(metadata.Packages, resolvedLayout, context, cancellationToken),
        };

        return Task.FromResult(pages);
    }

    /// <summary>
    /// Builds the frozen set of UIDs the emitter produces anchors for. Retained for internal test callers;
    /// delegates filtering and UID collection to <see cref="MetadataGrouper"/>.
    /// </summary>
    /// <param name="types">All canonical types considered for emission.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    /// <returns>The frozen set of documented UIDs.</returns>
    internal static FrozenSet<string> BuildEmittedUidSet(ApiType[] types, ZensicalEmitterOptions options)
    {
        var grouped = MetadataGrouper.Instance.Group(types, [], options.ToGroupingOptions([]));
        return grouped.DocumentedUids.ToFrozenSet(StringComparer.Ordinal);
    }

    /// <summary>Emits type pages, optional member/category subpages, and package/namespace landing pages.</summary>
    /// <param name="packages">Grouped packages.</param>
    /// <param name="resolvedLayout">Effective type-level layout.</param>
    /// <param name="context">Shared emit context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Total pages written.</returns>
    private static int EmitTypeLevelLayout(
        ApiPackageGroup[] packages,
        ZensicalPageLayout resolvedLayout,
        ZensicalEmitContext context,
        CancellationToken cancellationToken)
    {
        var pages = 0;
        var minMembers = context.Options.MinimumMembersForSeparatePages;

        for (var p = 0; p < packages.Length; p++)
        {
            var namespaces = packages[p].Namespaces;
            for (var n = 0; n < namespaces.Length; n++)
            {
                var types = namespaces[n].Types;
                for (var t = 0; t < types.Length; t++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var typeGroup = types[t];
                    TypePageEmitter.RenderGrouped(typeGroup, resolvedLayout, context);
                    pages++;

                    if (ZensicalPagePlanner.ShouldSplitMemberSubpages(typeGroup, resolvedLayout, minMembers))
                    {
                        pages += EmitMemberSubpages(typeGroup, resolvedLayout, context);
                    }
                }
            }
        }

        pages += LandingPageEmitter.EmitGrouped(packages, context);
        return pages;
    }

    /// <summary>Emits either per-overload-group subpages or per-member-category subpages for <paramref name="typeGroup"/>.</summary>
    /// <param name="typeGroup">Type whose members are split into subpages.</param>
    /// <param name="resolvedLayout">Effective layout.</param>
    /// <param name="context">Shared emit context.</param>
    /// <returns>Number of subpages written.</returns>
    private static int EmitMemberSubpages(
        ApiTypeGroup typeGroup,
        ZensicalPageLayout resolvedLayout,
        ZensicalEmitContext context)
    {
        if (resolvedLayout == ZensicalPageLayout.MemberKindPages)
        {
            var categories = typeGroup.MembersByKind;
            for (var k = 0; k < categories.Length; k++)
            {
                MemberKindPageEmitter.Render(typeGroup.Type, in categories[k], context);
            }

            return categories.Length;
        }

        var groups = typeGroup.OverloadGroups;
        for (var g = 0; g < groups.Length; g++)
        {
            var group = groups[g];
            MemberPageEmitter.Render(typeGroup.Type, group.Name, group.Overloads, context);
        }

        return groups.Length;
    }
}
