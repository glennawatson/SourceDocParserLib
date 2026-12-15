// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Text;
using SourceDocParser.Model;
using SourceDocParser.XmlDoc;

namespace SourceDocParser.Zensical.Pages;

/// <summary>
/// Renders consolidated single-page-per-namespace (<see cref="Options.ZensicalPageLayout.NamespacePages"/>)
/// and single-page-per-package (<see cref="Options.ZensicalPageLayout.PackagePages"/>) Markdown files.
/// </summary>
internal static class ConsolidatedPageEmitter
{
    /// <summary>Initial pooled StringBuilder capacity for a consolidated namespace or package page.</summary>
    private const int InitialConsolidatedCapacity = 8192;

    /// <summary>ATX heading level used for top-level types on a consolidated namespace page.</summary>
    private const int NamespacePageTypeHeadingLevel = 2;

    /// <summary>ATX heading level used for namespace headings on a consolidated package page.</summary>
    private const int PackagePageNamespaceHeadingLevel = 2;

    /// <summary>ATX heading level used for type headings on a consolidated package page.</summary>
    private const int PackagePageTypeHeadingLevel = 3;

    /// <summary>Emits one package index page per package plus one consolidated namespace page per namespace.</summary>
    /// <param name="packages">Grouped packages to emit.</param>
    /// <param name="context">Shared emit context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Total pages written.</returns>
    internal static int EmitNamespacePages(
        ApiPackageGroup[] packages,
        ZensicalEmitContext context,
        CancellationToken cancellationToken)
    {
        var written = 0;
        for (var p = 0; p < packages.Length; p++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var package = packages[p];
            LandingPageEmitter.WriteGroupedPackageIndex(context.Sink, package);
            written++;

            var namespaces = package.Namespaces;
            for (var n = 0; n < namespaces.Length; n++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                WriteConsolidatedNamespacePage(package.Name, namespaces[n], context);
                written++;
            }
        }

        return written;
    }

    /// <summary>Emits one consolidated Markdown page per package containing all namespaces, types, and members.</summary>
    /// <param name="packages">Grouped packages to emit.</param>
    /// <param name="context">Shared emit context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Total pages written.</returns>
    internal static int EmitPackagePages(
        ApiPackageGroup[] packages,
        ZensicalEmitContext context,
        CancellationToken cancellationToken)
    {
        var written = 0;
        for (var p = 0; p < packages.Length; p++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WriteConsolidatedPackagePage(packages[p], context);
            written++;
        }

        return written;
    }

    /// <summary>Renders and writes one consolidated namespace page (<c>Pkg/Ns/index.md</c>).</summary>
    /// <param name="packageName">Logical package name.</param>
    /// <param name="namespaceGroup">Namespace group to render.</param>
    /// <param name="context">Shared emit context.</param>
    private static void WriteConsolidatedNamespacePage(
        string packageName,
        ApiNamespaceGroup namespaceGroup,
        ZensicalEmitContext context)
    {
        using var rental = PageBuilderPool.Rent(InitialConsolidatedCapacity);
        var sb = rental.Builder;
        var slugBuilder = new AnchorSlugBuilder();
        var types = namespaceGroup.Types;
        var typeSlugs = AllocateTypeSlugs(types, slugBuilder, scopePrefix: string.Empty);

        _ = PageFrontmatter.AppendForNamespace(sb, packageName, namespaceGroup.DisplayName, context.Options);
        _ = sb.Append("# ").Append(namespaceGroup.DisplayName).AppendLine(" namespace")
            .AppendLine()
            .Append("Part of the `").Append(packageName).AppendLine("` package.")
            .AppendLine();

        AppendTypesSummaryTable(sb, types, typeSlugs, context.Converter);

        var scope = new InlineRenderScope(slugBuilder, context.Converter, context.Options, context.Indexes);
        for (var t = 0; t < types.Length; t++)
        {
            TypePageEmitter.AppendEmbeddedTypeSection(
                sb,
                types[t],
                typeSlugs[t],
                NamespacePageTypeHeadingLevel,
                in scope);
        }

        var folder = LandingPageEmitter.FormatNamespaceFolder(namespaceGroup.DisplayName);
        context.Sink.WritePage($"{packageName}/{folder}/{LandingPageEmitter.IndexFileName}", sb);
    }

    /// <summary>Renders and writes one consolidated package page (<c>Pkg/index.md</c>).</summary>
    /// <param name="packageGroup">Package group to render.</param>
    /// <param name="context">Shared emit context.</param>
    private static void WriteConsolidatedPackagePage(ApiPackageGroup packageGroup, ZensicalEmitContext context)
    {
        using var rental = PageBuilderPool.Rent(InitialConsolidatedCapacity);
        var sb = rental.Builder;
        var slugBuilder = new AnchorSlugBuilder();
        var namespaces = packageGroup.Namespaces;
        var namespaceSlugs = new string[namespaces.Length];
        for (var n = 0; n < namespaces.Length; n++)
        {
            namespaceSlugs[n] = slugBuilder.AllocateNamespace(namespaces[n].DisplayName);
        }

        _ = PageFrontmatter.AppendForPackage(sb, packageGroup.Name, context.Options);
        _ = sb.Append("# ").Append(packageGroup.Name).AppendLine(" package").AppendLine();
        PackageVersionSection.AppendIdentity(sb, packageGroup.PackageGraphs);
        _ = sb.AppendLine("Namespaces in this package:").AppendLine();

        for (var n = 0; n < namespaces.Length; n++)
        {
            _ = sb.Append("- [").Append(namespaces[n].DisplayName).Append("](#").Append(namespaceSlugs[n]).Append(") -- ")
                .Append(namespaces[n].Types.Length).AppendLine(" types");
        }

        var scope = new InlineRenderScope(slugBuilder, context.Converter, context.Options, context.Indexes);
        for (var n = 0; n < namespaces.Length; n++)
        {
            AppendNamespaceSectionOnPackagePage(sb, namespaces[n], namespaceSlugs[n], in scope);
        }

        PackageVersionSection.AppendDependencies(sb, packageGroup.PackageGraphs);
        context.Sink.WritePage($"{packageGroup.Name}/{LandingPageEmitter.IndexFileName}", sb);
    }

    /// <summary>Appends one namespace section and all of its types onto a consolidated package page.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="namespaceGroup">Namespace group to render.</param>
    /// <param name="namespaceSlug">Assigned namespace anchor slug.</param>
    /// <param name="scope">Page-scoped slug allocator, converter, options, and indexes.</param>
    private static void AppendNamespaceSectionOnPackagePage(
        StringBuilder sb,
        ApiNamespaceGroup namespaceGroup,
        string namespaceSlug,
        in InlineRenderScope scope)
    {
        var types = namespaceGroup.Types;
        var typeSlugs = AllocateTypeSlugs(types, scope.SlugBuilder, namespaceSlug);

        _ = sb.AppendLine();
        InlineMemberRenderer.AppendHeadingHashes(sb, PackagePageNamespaceHeadingLevel);
        _ = sb.Append(namespaceGroup.DisplayName).Append(" namespace {#").Append(namespaceSlug).AppendLine("}").AppendLine();

        AppendTypesSummaryTable(sb, types, typeSlugs, scope.Converter);

        for (var t = 0; t < types.Length; t++)
        {
            TypePageEmitter.AppendEmbeddedTypeSection(
                sb,
                types[t],
                typeSlugs[t],
                PackagePageTypeHeadingLevel,
                in scope);
        }
    }

    /// <summary>Allocates one unique anchor slug per type in <paramref name="types"/>.</summary>
    /// <param name="types">Type groups in display order.</param>
    /// <param name="slugBuilder">Page-scoped slug allocator.</param>
    /// <param name="scopePrefix">Optional namespace scope prefix.</param>
    /// <returns>Array of slugs aligned with <paramref name="types"/>.</returns>
    private static string[] AllocateTypeSlugs(ApiTypeGroup[] types, AnchorSlugBuilder slugBuilder, string scopePrefix)
    {
        var slugs = new string[types.Length];
        for (var i = 0; i < types.Length; i++)
        {
            slugs[i] = slugBuilder.AllocateType(scopePrefix, types[i].Type);
        }

        return slugs;
    }

    /// <summary>Appends a summary table of types linking to in-page <c>#slug</c> headings.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="types">Types in display order.</param>
    /// <param name="typeSlugs">Pre-allocated type slugs.</param>
    /// <param name="converter">XML-to-Markdown converter.</param>
    private static void AppendTypesSummaryTable(
        StringBuilder sb,
        ApiTypeGroup[] types,
        string[] typeSlugs,
        XmlDocToMarkdown converter)
    {
        _ = sb.AppendLine("| Type | Kind | Summary |")
            .AppendLine("| ---- | ---- | ------- |");

        for (var i = 0; i < types.Length; i++)
        {
            var type = types[i].Type;
            var title = ZensicalEmitterHelpers.FormatMarkdownTypeName(type.Name, type.Arity);
            var kindLabel = LandingPageEmitter.KindLabelForType(type);
            var summary = ZensicalEmitterHelpers.FirstParagraphAsSingleLine(converter.Convert(type.Documentation.Summary), escapePipes: true);

            _ = sb.Append("| [").Append(title).Append("](#").Append(typeSlugs[i]).Append(") | ")
                .Append(kindLabel).Append(" | ")
                .Append(summary).AppendLine(" |");
        }
    }
}
