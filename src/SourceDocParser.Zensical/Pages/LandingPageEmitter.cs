// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;
using SourceDocParser.Model;

namespace SourceDocParser.Zensical.Pages;

/// <summary>
/// Renders the per-package and per-namespace <c>index.md</c> landing pages that sit alongside
/// type pages in the API tree. Package landings list child namespaces; namespace landings list child types.
/// </summary>
internal static class LandingPageEmitter
{
    /// <summary>Filename used for every landing page.</summary>
    public const string IndexFileName = "index.md";

    /// <summary>Initial StringBuilder capacity for a landing page.</summary>
    private const int InitialPageCapacity = 1024;

    /// <summary>Writes package and namespace landing pages directly from pre-grouped <see cref="ApiPackageGroup"/> nodes.</summary>
    /// <param name="packages">Grouped packages.</param>
    /// <param name="context">Shared emit context.</param>
    /// <returns>Total landing pages written.</returns>
    internal static int EmitGrouped(ApiPackageGroup[] packages, ZensicalEmitContext context)
    {
        var written = 0;
        for (var p = 0; p < packages.Length; p++)
        {
            var packageGroup = packages[p];
            WriteGroupedPackageIndex(context.Sink, packageGroup);
            written++;

            var namespaces = packageGroup.Namespaces;
            for (var n = 0; n < namespaces.Length; n++)
            {
                WriteGroupedNamespaceIndex(context.Sink, packageGroup.Name, namespaces[n], context);
                written++;
            }
        }

        return written;
    }

    /// <summary>Writes the per-package index page for a pre-grouped <see cref="ApiPackageGroup"/>.</summary>
    /// <param name="sink">Destination sink.</param>
    /// <param name="packageGroup">Package group to render.</param>
    internal static void WriteGroupedPackageIndex(IPageSink sink, ApiPackageGroup packageGroup)
    {
        using var rental = PageBuilderPool.Rent(InitialPageCapacity);
        var sb = rental.Builder
            .Append("# ").Append(packageGroup.Name).AppendLine(" package")
            .AppendLine();
        PackageVersionSection.AppendIdentity(sb, packageGroup.PackageGraphs);
        _ = sb
            .AppendLine("Namespaces in this package:")
            .AppendLine();

        var namespaces = packageGroup.Namespaces;
        for (var n = 0; n < namespaces.Length; n++)
        {
            var namespaceGroup = namespaces[n];
            var slug = FormatPosixNamespaceFolder(namespaceGroup.DisplayName);
            _ = sb.Append("- [").Append(namespaceGroup.DisplayName).Append("](").Append(slug).Append('/').Append(IndexFileName).Append(") -- ")
              .Append(namespaceGroup.Types.Length).AppendLine(" types");
        }

        PackageVersionSection.AppendDependencies(sb, packageGroup.PackageGraphs);
        sink.WritePage($"{packageGroup.Name}/{IndexFileName}", sb);
    }

    /// <summary>Maps a namespace display name onto its relative folder path.</summary>
    /// <param name="namespaceName">Display namespace.</param>
    /// <returns>Relative folder path.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string FormatNamespaceFolder(string namespaceName) => NamespaceFolderName(namespaceName);

    /// <summary>Returns the human-readable kind label for <paramref name="type"/>.</summary>
    /// <param name="type">Type to label.</param>
    /// <returns>Short kind label.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string KindLabelForType(ApiType type) => KindLabelFor(type);

    /// <summary>Writes the per-namespace index page for a pre-grouped <see cref="ApiNamespaceGroup"/>.</summary>
    /// <param name="sink">Destination sink.</param>
    /// <param name="packageFolder">Owning package folder name.</param>
    /// <param name="namespaceGroup">Grouped namespace.</param>
    /// <param name="context">Shared emit context.</param>
    private static void WriteGroupedNamespaceIndex(
        IPageSink sink,
        string packageFolder,
        ApiNamespaceGroup namespaceGroup,
        ZensicalEmitContext context)
    {
        using var rental = PageBuilderPool.Rent(InitialPageCapacity);
        var sb = rental.Builder
            .Append("# ").Append(namespaceGroup.DisplayName).AppendLine(" namespace")
            .AppendLine()
            .Append("Part of the `").Append(packageFolder).AppendLine("` package.")
            .AppendLine()
            .AppendLine("| Type | Kind | Summary |")
            .AppendLine("| ---- | ---- | ------- |");

        var types = namespaceGroup.Types;
        for (var i = 0; i < types.Length; i++)
        {
            var type = types[i].Type;
            var title = ZensicalEmitterHelpers.FormatMarkdownTypeName(type.Name, type.Arity);
            var fileName = Path.GetFileName(TypePageEmitter.PathFor(type, context.Options));
            var summary = OneLineSummary(context.Converter.Convert(type.Documentation.Summary));
            _ = sb.Append("| [").Append(title).Append("](").Append(fileName).Append(") | ")
              .Append(KindLabelFor(type)).Append(" | ")
              .Append(summary).AppendLine(" |");
        }

        var folder = NamespaceFolderName(namespaceGroup.DisplayName);
        sink.WritePage($"{packageFolder}/{folder}/{IndexFileName}", sb);
    }

    /// <summary>Maps a namespace display name onto its POSIX forward-slash link path.</summary>
    /// <param name="namespaceName">Display namespace.</param>
    /// <returns>POSIX relative folder path.</returns>
    private static string FormatPosixNamespaceFolder(string namespaceName) =>
        namespaceName == "(global)"
            ? "_global"
            : namespaceName.Replace('.', '/');

    /// <summary>Maps a namespace display name to its on-disk folder name.</summary>
    /// <param name="namespaceName">The display namespace.</param>
    /// <returns>The folder name (dots become directory separators; global namespace folds to <c>_global</c>).</returns>
    private static string NamespaceFolderName(string namespaceName) =>
        namespaceName == "(global)"
            ? "_global"
            : namespaceName.Replace('.', Path.DirectorySeparatorChar);

    /// <summary>Returns the human-readable kind label used in the namespace listing.</summary>
    /// <param name="type">The type to label.</param>
    /// <returns>The kind label.</returns>
    private static string KindLabelFor(ApiType type) => type switch
    {
        ApiObjectType { Kind: ApiObjectKind.Struct } => "struct",
        ApiObjectType { Kind: ApiObjectKind.Interface } => "interface",
        ApiObjectType { Kind: ApiObjectKind.Record } => "record",
        ApiObjectType { Kind: ApiObjectKind.RecordStruct } => "record struct",
        ApiObjectType => "class",
        ApiEnumType => "enum",
        ApiDelegateType => "delegate",
        _ => "union",
    };

    /// <summary>Collapses a documentation summary to a single, table-cell-safe line.</summary>
    /// <param name="summary">The raw documentation summary.</param>
    /// <returns>A single-line summary suitable for the listing table.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string OneLineSummary(string summary) =>
        ZensicalEmitterHelpers.FirstParagraphAsSingleLine(summary, escapePipes: true);
}
