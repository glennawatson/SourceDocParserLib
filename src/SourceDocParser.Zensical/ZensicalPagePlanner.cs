// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;
using SourceDocParser.Model;
using SourceDocParser.Zensical.Options;

namespace SourceDocParser.Zensical;

/// <summary>Computes exact page counts for <see cref="GroupedApiMetadata"/> across every <see cref="ZensicalPageLayout"/> and resolves budget-bounded layouts before any files are written.</summary>
public static class ZensicalPagePlanner
{
    /// <summary>Gets the ordered layout progression from finest granularity to coarsest granularity.</summary>
    private static ReadOnlySpan<ZensicalPageLayout> CoarseningOrder =>
    [
        ZensicalPageLayout.MemberPages,
        ZensicalPageLayout.MemberKindPages,
        ZensicalPageLayout.TypePages,
        ZensicalPageLayout.NamespacePages,
        ZensicalPageLayout.PackagePages,
    ];

    /// <summary>Computes the exact number of Markdown pages <paramref name="options"/> would emit for <paramref name="metadata"/>.</summary>
    /// <param name="metadata">Pre-grouped API metadata.</param>
    /// <param name="options">Emitter options supplying layout, threshold, and page budget.</param>
    /// <returns>Total Markdown pages that will be written.</returns>
    public static int EstimatePageCount(GroupedApiMetadata metadata, ZensicalEmitterOptions options)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(options);

        var resolvedLayout = ResolveLayout(metadata, options);
        return EstimatePageCount(metadata, resolvedLayout, options.MinimumMembersForSeparatePages);
    }

    /// <summary>Computes the exact number of Markdown pages a specific <paramref name="layout"/> produces for <paramref name="metadata"/>.</summary>
    /// <param name="metadata">Pre-grouped API metadata.</param>
    /// <param name="layout">Target page layout.</param>
    /// <param name="minimumMembersForSeparatePages">Minimum overload-group count before splitting member subpages.</param>
    /// <returns>Total Markdown pages for the given layout.</returns>
    public static int EstimatePageCount(
        GroupedApiMetadata metadata,
        ZensicalPageLayout layout,
        int minimumMembersForSeparatePages)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentOutOfRangeException.ThrowIfNegative(minimumMembersForSeparatePages);

        var packages = metadata.Packages;
        return packages.Length == 0
            ? 0
            : layout switch
            {
                ZensicalPageLayout.PackagePages => packages.Length,
                ZensicalPageLayout.NamespacePages => CountPackageAndNamespacePages(packages),
                ZensicalPageLayout.TypePages => CountTypeLevelPages(packages),
                ZensicalPageLayout.MemberKindPages =>
                    CountSubpagedLayoutPages(packages, ZensicalPageLayout.MemberKindPages, minimumMembersForSeparatePages),
                _ => CountSubpagedLayoutPages(packages, ZensicalPageLayout.MemberPages, minimumMembersForSeparatePages),
            };
    }

    /// <summary>
    /// Resolves the effective <see cref="ZensicalPageLayout"/> for <paramref name="metadata"/>, stepping to a
    /// coarser layout when <see cref="ZensicalEmitterOptions.MaxPages"/> is set and exceeded.
    /// </summary>
    /// <param name="metadata">Pre-grouped API metadata.</param>
    /// <param name="options">Emitter options carrying desired layout and optional page budget.</param>
    /// <returns>The layout that will be used for emission and navigation generation.</returns>
    public static ZensicalPageLayout ResolveLayout(GroupedApiMetadata metadata, ZensicalEmitterOptions options)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MinimumMembersForSeparatePages);

        if (options.MaxPages is not { } maxPages)
        {
            return options.Layout;
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxPages, 0);

        var coarseningOrder = CoarseningOrder;
        var startIndex = FindLayoutIndex(options.Layout);
        for (var i = startIndex; i < coarseningOrder.Length; i++)
        {
            var candidate = coarseningOrder[i];
            if (EstimatePageCount(metadata, candidate, options.MinimumMembersForSeparatePages) <= maxPages)
            {
                return candidate;
            }
        }

        return ZensicalPageLayout.PackagePages;
    }

    /// <summary>Determines whether <paramref name="typeGroup"/> emits separate member or kind subpages under <paramref name="resolvedLayout"/>.</summary>
    /// <param name="typeGroup">Grouped type to evaluate.</param>
    /// <param name="resolvedLayout">Effective layout resolved for the run.</param>
    /// <param name="minimumMembersForSeparatePages">Minimum overload-group count threshold.</param>
    /// <returns><see langword="true"/> when subpages are emitted; <see langword="false"/> when members render inline.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool ShouldSplitMemberSubpages(
        ApiTypeGroup typeGroup,
        ZensicalPageLayout resolvedLayout,
        int minimumMembersForSeparatePages) =>
        resolvedLayout is ZensicalPageLayout.MemberPages or ZensicalPageLayout.MemberKindPages
        && typeGroup.OverloadGroups.Length > 0
        && typeGroup.OverloadGroups.Length >= minimumMembersForSeparatePages;

    /// <summary>Counts package index pages plus namespace pages.</summary>
    /// <param name="packages">Grouped packages.</param>
    /// <returns>Total package and namespace pages.</returns>
    private static int CountPackageAndNamespacePages(ApiPackageGroup[] packages)
    {
        var count = packages.Length;
        for (var p = 0; p < packages.Length; p++)
        {
            count += packages[p].Namespaces.Length;
        }

        return count;
    }

    /// <summary>Counts package landing pages, namespace landing pages, and one page per type.</summary>
    /// <param name="packages">Grouped packages.</param>
    /// <returns>Total pages for <see cref="ZensicalPageLayout.TypePages"/>.</returns>
    private static int CountTypeLevelPages(ApiPackageGroup[] packages)
    {
        var count = packages.Length;
        for (var p = 0; p < packages.Length; p++)
        {
            var namespaces = packages[p].Namespaces;
            count += namespaces.Length;
            for (var n = 0; n < namespaces.Length; n++)
            {
                count += namespaces[n].Types.Length;
            }
        }

        return count;
    }

    /// <summary>Counts total pages for <see cref="ZensicalPageLayout.MemberKindPages"/> or <see cref="ZensicalPageLayout.MemberPages"/>.</summary>
    /// <param name="packages">Grouped packages.</param>
    /// <param name="layout">Target subpage layout.</param>
    /// <param name="minimumMembers">Threshold for separate subpages.</param>
    /// <returns>Total pages.</returns>
    private static int CountSubpagedLayoutPages(ApiPackageGroup[] packages, ZensicalPageLayout layout, int minimumMembers)
    {
        var count = CountTypeLevelPages(packages);
        for (var p = 0; p < packages.Length; p++)
        {
            var namespaces = packages[p].Namespaces;
            for (var n = 0; n < namespaces.Length; n++)
            {
                count += CountSubpagesInNamespace(namespaces[n].Types, layout, minimumMembers);
            }
        }

        return count;
    }

    /// <summary>Counts total member or kind subpages across the types in a namespace.</summary>
    /// <param name="types">Types in one namespace.</param>
    /// <param name="layout">Target subpage layout.</param>
    /// <param name="minimumMembers">Minimum overload groups required to split.</param>
    /// <returns>Subpage count.</returns>
    private static int CountSubpagesInNamespace(ApiTypeGroup[] types, ZensicalPageLayout layout, int minimumMembers)
    {
        var subpages = 0;
        for (var t = 0; t < types.Length; t++)
        {
            var typeGroup = types[t];
            if (ShouldSplitMemberSubpages(typeGroup, layout, minimumMembers))
            {
                subpages += layout == ZensicalPageLayout.MemberKindPages
                    ? typeGroup.MembersByKind.Length
                    : typeGroup.OverloadGroups.Length;
            }
        }

        return subpages;
    }

    /// <summary>Finds the index of <paramref name="layout"/> in <see cref="CoarseningOrder"/>.</summary>
    /// <param name="layout">Requested layout.</param>
    /// <returns>Zero-based index in the coarsening span.</returns>
    private static int FindLayoutIndex(ZensicalPageLayout layout)
    {
        var coarseningOrder = CoarseningOrder;
        for (var i = 0; i < coarseningOrder.Length; i++)
        {
            if (coarseningOrder[i] == layout)
            {
                return i;
            }
        }

        return 0;
    }
}
