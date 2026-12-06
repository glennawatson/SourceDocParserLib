// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using SourceDocParser.Model;
using SourceDocParser.Zensical.Options;
using SourceDocParser.Zensical.Pages;

namespace SourceDocParser.Zensical.Navigation;

/// <summary>
/// Builds a typed, immutable <see cref="NavigationGraph"/> describing the API pages
/// <see cref="ZensicalDocumentationEmitter"/> writes for any <see cref="ZensicalPageLayout"/>.
/// Page paths use forward slashes regardless of host OS so the graph is portable across build agents.
/// </summary>
[System.Diagnostics.DebuggerDisplay("NavigationGraphBuilder: {_options}")]
public sealed class NavigationGraphBuilder
{
    /// <summary>The namespace key surfaced for types whose namespace is empty.</summary>
    private const string GlobalNamespaceKey = "(global)";

    /// <summary>The on-disk folder used for the global namespace bucket.</summary>
    private const string GlobalNamespaceFolder = "_global";

    /// <summary>Filename of the per-package and per-namespace landing page.</summary>
    private const string IndexFileName = "index.md";

    /// <summary>Routing and layout options driving the navigation tree shape.</summary>
    private readonly ZensicalEmitterOptions _options;

    /// <summary>Initializes a new instance of the <see cref="NavigationGraphBuilder"/> class.</summary>
    /// <param name="options">Layout and routing tunables.</param>
    public NavigationGraphBuilder(ZensicalEmitterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    /// <summary>Builds the navigation graph for <paramref name="types"/> using the configured layout and routing rules.</summary>
    /// <param name="types">Canonical API types.</param>
    /// <returns>The ordered navigation graph matching the emitted Markdown pages.</returns>
    public NavigationGraph Build(ApiType[] types)
    {
        ArgumentNullException.ThrowIfNull(types);

        var grouped = MetadataGrouper.Instance.Group(types, [], _options.ToGroupingOptions([]));
        return BuildGrouped(grouped);
    }

    /// <summary>Builds the navigation graph directly from pre-grouped <see cref="GroupedApiMetadata"/> without re-bucketing.</summary>
    /// <param name="metadata">Grouped API metadata.</param>
    /// <returns>The ordered navigation graph matching the emitted Markdown pages.</returns>
    public NavigationGraph BuildGrouped(GroupedApiMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        var groupedPackages = metadata.Packages;
        if (groupedPackages.Length == 0)
        {
            return new([]);
        }

        var resolvedLayout = ZensicalPagePlanner.ResolveLayout(metadata, _options);
        var navPackages = new NavigationPackage[groupedPackages.Length];
        for (var p = 0; p < groupedPackages.Length; p++)
        {
            navPackages[p] = BuildPackageNode(groupedPackages[p], resolvedLayout, _options);
        }

        return new(navPackages);
    }

    /// <summary>Builds one <see cref="NavigationPackage"/> node shaped for <paramref name="resolvedLayout"/>.</summary>
    /// <param name="packageGroup">Grouped package metadata.</param>
    /// <param name="resolvedLayout">Effective page layout.</param>
    /// <param name="options">Emitter options.</param>
    /// <returns>Materialised navigation package node.</returns>
    private static NavigationPackage BuildPackageNode(
        ApiPackageGroup packageGroup,
        ZensicalPageLayout resolvedLayout,
        ZensicalEmitterOptions options)
    {
        var packageName = packageGroup.Name;
        var packageLanding = $"{packageName}/{IndexFileName}";
        if (resolvedLayout == ZensicalPageLayout.PackagePages)
        {
            return new(packageName, packageName, packageLanding, []);
        }

        var groupedNamespaces = packageGroup.Namespaces;
        var navNamespaces = new NavigationNamespace[groupedNamespaces.Length];
        for (var n = 0; n < groupedNamespaces.Length; n++)
        {
            navNamespaces[n] = BuildNamespaceNode(packageName, groupedNamespaces[n], resolvedLayout, options);
        }

        return new(packageName, packageName, packageLanding, navNamespaces);
    }

    /// <summary>Builds one <see cref="NavigationNamespace"/> node shaped for <paramref name="resolvedLayout"/>.</summary>
    /// <param name="packageFolder">Owning package folder.</param>
    /// <param name="namespaceGroup">Grouped namespace metadata.</param>
    /// <param name="resolvedLayout">Effective page layout.</param>
    /// <param name="options">Emitter options.</param>
    /// <returns>Materialised navigation namespace node.</returns>
    private static NavigationNamespace BuildNamespaceNode(
        string packageFolder,
        ApiNamespaceGroup namespaceGroup,
        ZensicalPageLayout resolvedLayout,
        ZensicalEmitterOptions options)
    {
        var folder = NamespaceFolder(namespaceGroup.DisplayName);
        var landingPath = $"{packageFolder}/{folder}/{IndexFileName}";
        if (resolvedLayout == ZensicalPageLayout.NamespacePages)
        {
            return new(namespaceGroup.DisplayName, folder, landingPath, []);
        }

        var groupedTypes = namespaceGroup.Types;
        var entries = new NavigationEntry[groupedTypes.Length];
        for (var t = 0; t < groupedTypes.Length; t++)
        {
            var type = groupedTypes[t].Type;
            entries[t] = new(
                Title: ZensicalEmitterHelpers.FormatDisplayTypeName(type.Name, type.Arity),
                Path: TypePageEmitter.PathFor(type, options),
                Kind: ClassifyKind(type),
                Arity: type.Arity,
                TypeParameters: type.TypeParameters);
        }

        return new(namespaceGroup.DisplayName, folder, landingPath, entries);
    }

    /// <summary>Maps a namespace display name onto its POSIX relative folder path.</summary>
    /// <param name="namespaceName">Namespace display key.</param>
    /// <returns>POSIX relative folder path.</returns>
    private static string NamespaceFolder(string namespaceName) =>
        namespaceName == GlobalNamespaceKey
            ? GlobalNamespaceFolder
            : namespaceName.Replace('.', '/');

    /// <summary>Maps an <see cref="ApiType"/> onto its coarse <see cref="NavigationTypeKind"/>.</summary>
    /// <param name="type">Documented API type.</param>
    /// <returns>Navigation type classification.</returns>
    private static NavigationTypeKind ClassifyKind(ApiType type) => type switch
    {
        ApiObjectType { Kind: ApiObjectKind.Struct } => NavigationTypeKind.Struct,
        ApiObjectType { Kind: ApiObjectKind.Interface } => NavigationTypeKind.Interface,
        ApiObjectType { Kind: ApiObjectKind.Record } => NavigationTypeKind.Record,
        ApiObjectType { Kind: ApiObjectKind.RecordStruct } => NavigationTypeKind.RecordStruct,
        ApiObjectType => NavigationTypeKind.Class,
        ApiEnumType => NavigationTypeKind.Enum,
        ApiDelegateType => NavigationTypeKind.Delegate,
        _ => NavigationTypeKind.Union,
    };
}
