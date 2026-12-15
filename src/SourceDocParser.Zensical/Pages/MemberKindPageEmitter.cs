// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Text;
using SourceDocParser.Model;
using SourceDocParser.XmlDoc;
using SourceDocParser.Zensical.Options;
using SourceDocParser.Zensical.Routing;

namespace SourceDocParser.Zensical.Pages;

/// <summary>
/// Renders Sandcastle / classic MSDN style member-category pages (for example <c>DemoClass/Methods.md</c>
/// or <c>DemoClass/Properties.md</c>) under <see cref="ZensicalPageLayout.MemberKindPages"/>.
/// </summary>
internal static class MemberKindPageEmitter
{
    /// <summary>Initial pooled StringBuilder capacity for a category page.</summary>
    private const int InitialPageCapacity = 4096;

    /// <summary>Renders and writes one member-category page through <paramref name="context"/>.</summary>
    /// <param name="containingType">Declaring API type.</param>
    /// <param name="category">Populated member category to emit.</param>
    /// <param name="context">Shared emit context.</param>
    internal static void Render(ApiType containingType, in ApiMemberKindGroup category, ZensicalEmitContext context)
    {
        ArgumentNullException.ThrowIfNull(containingType);
        ArgumentNullException.ThrowIfNull(context);

        using var rental = PageBuilderPool.Rent(InitialPageCapacity);
        BuildPage(rental.Builder, containingType, in category, context.Converter, context.Options);
        context.Sink.WritePage(PathFor(containingType, category.Kind, context.Options), rental.Builder);
    }

    /// <summary>Computes the relative path for a member-category page (for example <c>Pkg/Ns/Type/Methods.md</c>).</summary>
    /// <param name="containingType">Declaring API type.</param>
    /// <param name="kind">Member category.</param>
    /// <param name="options">Emitter options.</param>
    /// <returns>Relative page path.</returns>
    internal static string PathFor(ApiType containingType, ApiMemberKind kind, ZensicalEmitterOptions options)
    {
        ArgumentNullException.ThrowIfNull(containingType);
        ArgumentNullException.ThrowIfNull(options);

        var fileStem = InlineMemberRenderer.CategoryTitle(kind);
        var basePath = ZensicalEmitterHelpers.BuildMemberPath(
            containingType.Namespace,
            containingType.Name,
            containingType.Arity,
            fileStem,
            TypePageEmitter.FileExtension);

        var packageFolder = PackageRouter.ResolveFolder(containingType.AssemblyName, options.PackageRouting);
        return packageFolder is null ? basePath : $"{packageFolder}/{basePath}";
    }

    /// <summary>Composes a member-category Markdown page into <paramref name="sb"/>.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="containingType">Declaring API type.</param>
    /// <param name="category">Populated member category.</param>
    /// <param name="converter">XML-to-Markdown converter.</param>
    /// <param name="options">Emitter options.</param>
    internal static void BuildPage(
        StringBuilder sb,
        ApiType containingType,
        in ApiMemberKindGroup category,
        XmlDocToMarkdown converter,
        ZensicalEmitterOptions options)
    {
        var typeDisplayName = ZensicalEmitterHelpers.FormatMarkdownTypeName(containingType.Name, containingType.Arity);
        var typePageFile = Path.GetFileName(TypePageEmitter.PathFor(containingType, options));
        var categoryLabel = InlineMemberRenderer.CategoryTitle(category.Kind);
        var namespaceLabel = containingType.Namespace.Length > 0 ? containingType.Namespace : "(global)";

        _ = PageFrontmatter.AppendForMemberKind(sb, containingType, category.Kind, options);
        _ = sb.Append($"""
            # {typeDisplayName} {categoryLabel.ToLowerInvariant()}

            !!! info "Defined in"
                Type: [{typeDisplayName}](../{typePageFile})
                Namespace: `{namespaceLabel}`
                Assembly: `{containingType.AssemblyName}.dll`

            """);

        AppendAppliesToAdmonition(sb, containingType.AppliesTo);

        var scope = new InlineRenderScope(new AnchorSlugBuilder(), converter, options, ZensicalCatalogIndexes.Empty);
        InlineMemberRenderer.AppendInlineCategory(
            sb,
            containingType,
            in category,
            memberScopePrefix: string.Empty,
            categoryHeadingLevel: 0,
            in scope);
    }

    /// <summary>Appends the target-framework admonition when <paramref name="appliesTo"/> is populated.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="appliesTo">Target framework monikers.</param>
    private static void AppendAppliesToAdmonition(StringBuilder sb, string[] appliesTo)
    {
        if (appliesTo.Length == 0)
        {
            return;
        }

        _ = sb.Append("!!! tip \"Applies to\"\n    ");
        for (var i = 0; i < appliesTo.Length; i++)
        {
            if (i > 0)
            {
                _ = sb.Append(", ");
            }

            _ = sb.Append('`').Append(appliesTo[i]).Append('`');
        }

        _ = sb.Append("\n\n");
    }
}
