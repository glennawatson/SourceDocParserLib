// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;
using System.Text;
using SourceDocParser.Model;
using SourceDocParser.XmlDoc;
using SourceDocParser.Zensical.Options;
using SourceDocParser.Zensical.Routing;

namespace SourceDocParser.Zensical.Pages;

/// <summary>Renders an <see cref="ApiType"/> as a Zensical-flavoured Markdown page or embedded type section.</summary>
internal static class TypePageEmitter
{
    /// <summary>Default output filename suffix.</summary>
    public const string FileExtension = ".md";

    /// <summary>Initial StringBuilder capacity for a rendered page.</summary>
    private const int InitialPageCapacity = 4096;

    /// <summary>Initial StringBuilder capacity for the modifier list.</summary>
    private const int InitialModifierCapacity = 32;

    /// <summary>Typical size of a short inheritance diagram.</summary>
    private const int InitialDiagramCapacity = 128;

    /// <summary>Typical space required for one union-case row.</summary>
    private const int UnionCaseCapacity = 256;

    /// <summary>Length of the XML-doc cref prefix (for example <c>T:</c> or <c>M:</c>).</summary>
    private const int CrefPrefixLength = 2;

    /// <summary>Mermaid class declaration prefix including indentation.</summary>
    private const string MermaidClassDeclarationPrefix = "    class ";

    /// <summary>ATX heading level used for top-level subsections on standalone type pages.</summary>
    private const int StandaloneSubsectionLevel = 2;

    /// <summary>Markdown table separator between two inline-code cells.</summary>
    private const string InlineCodeTablePipe = "` | `";

    /// <summary>Renders <paramref name="type"/> into a Markdown string with the default cross-link routing.</summary>
    /// <param name="type">The type to render.</param>
    /// <returns>The rendered Markdown string.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string Render(ApiType type) => Render(type, ZensicalEmitterOptions.Default);

    /// <summary>Renders <paramref name="type"/> into a Markdown string, honouring the cross-link routing rules in <paramref name="options"/>.</summary>
    /// <param name="type">The type to render.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    /// <returns>The rendered Markdown string.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string Render(ApiType type, ZensicalEmitterOptions options) =>
        Render(type, options, ZensicalCatalogIndexes.Empty);

    /// <summary>Renders <paramref name="type"/> with derived-type, inherited-member, and extension-member sections from <paramref name="indexes"/>.</summary>
    /// <param name="type">The type to render.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    /// <param name="indexes">Catalog rollups; pass <see cref="ZensicalCatalogIndexes.Empty"/> to skip them.</param>
    /// <returns>The rendered Markdown string.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string Render(ApiType type, ZensicalEmitterOptions options, ZensicalCatalogIndexes indexes) =>
        Render(type, BuildDefaultConverter(), options, indexes);

    /// <summary>Sink-routed render entry point consuming pre-grouped <see cref="ApiTypeGroup"/> metadata.</summary>
    /// <param name="typeGroup">Pre-grouped type and member categories.</param>
    /// <param name="resolvedLayout">Effective layout resolved for the emit run.</param>
    /// <param name="context">Shared emit context.</param>
    internal static void RenderGrouped(ApiTypeGroup typeGroup, ZensicalPageLayout resolvedLayout, ZensicalEmitContext context)
    {
        ArgumentNullException.ThrowIfNull(typeGroup);
        ArgumentNullException.ThrowIfNull(context);
        using var rental = PageBuilderPool.Rent(InitialPageCapacity);
        BuildGroupedPage(rental.Builder, typeGroup, resolvedLayout, context.Converter, context.Options, context.Indexes);
        context.Sink.WritePage(PathFor(typeGroup.Type, context.Options), rental.Builder);
    }

    /// <summary>Appends a complete type section inline onto a consolidated namespace or package page.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="typeGroup">Pre-grouped type to render.</param>
    /// <param name="typeSlug">Page-unique anchor slug assigned to this type heading.</param>
    /// <param name="typeHeadingLevel">ATX heading level for the type title (<c>2</c> on namespace pages, <c>3</c> on package pages).</param>
    /// <param name="scope">Page-scoped slug allocator, converter, options, and indexes.</param>
    internal static void AppendEmbeddedTypeSection(
        StringBuilder sb,
        ApiTypeGroup typeGroup,
        string typeSlug,
        int typeHeadingLevel,
        in InlineRenderScope scope)
    {
        var type = typeGroup.Type;
        var doc = new RenderedDoc(type.Documentation, scope.Converter);
        AppendEmbeddedTypeAnchors(sb, type);
        InlineMemberRenderer.AppendHeadingHashes(sb, typeHeadingLevel);
        _ = sb.Append(RenderHeading(type)).Append(" {#").Append(typeSlug).AppendLine("}");
        _ = sb.Append(RenderDeprecationAdmonition(type.IsObsolete, type.ObsoleteMessage));
        _ = sb.Append(RenderAttributesLine(type.Attributes));
        AppendCompactTypeMetadata(sb, type);

        if (doc.Summary.Length > 0)
        {
            _ = sb.AppendLine().AppendLine(doc.Summary).AppendLine();
        }

        AppendHierarchy(sb, type, scope.Options);
        AppendEmbeddedBodyDetails(sb, typeGroup, doc, typeSlug, typeHeadingLevel + 1, in scope);
    }

    /// <summary>Returns a relative file path for the type's page using default options.</summary>
    /// <param name="type">The type whose page path to compute.</param>
    /// <returns>The relative file path for the type's page.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string PathFor(ApiType type) => PathFor(type, ZensicalEmitterOptions.Default);

    /// <summary>Returns a relative file path for the type's page, prefixed by the package folder when routed.</summary>
    /// <param name="type">The type whose page path to compute.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    /// <returns>The relative file path for the type's page.</returns>
    internal static string PathFor(ApiType type, ZensicalEmitterOptions options)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(options);

        var basePath = ZensicalEmitterHelpers.BuildTypePath(type.Namespace, type.Name, type.Arity, FileExtension);
        var packageFolder = PackageRouter.ResolveFolder(type.AssemblyName, options.PackageRouting);
        return packageFolder is null ? basePath : $"{packageFolder}/{basePath}";
    }

    /// <summary>Renders an "Inherited members" collapsible admonition when <paramref name="inherited"/> is non-empty.</summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="inherited">Inherited member uids from <see cref="ZensicalCatalogIndexes.GetInherited"/>.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    internal static void AppendInheritedMembers(StringBuilder sb, string[] inherited, ZensicalEmitterOptions options)
    {
        if (inherited.Length == 0)
        {
            return;
        }

        _ = sb.Append("\n??? abstract \"Inherited members\"\n");
        for (var i = 0; i < inherited.Length; i++)
        {
            var uid = inherited[i];
            var label = uid.Length >= CrefPrefixLength && uid[1] == ':' ? uid[CrefPrefixLength..] : uid;
            _ = sb.Append("    - ").AppendLine(CrossLinkRouter.Format(new($"`{label}`", uid), options));
        }
    }

    /// <summary>Emits a collapsible class-hierarchy admonition or plain inheritance links when hierarchy diagrams are disabled.</summary>
    /// <param name="sb">The destination string builder.</param>
    /// <param name="type">The type to diagram.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    private static void AppendHierarchy(StringBuilder sb, ApiType type, ZensicalEmitterOptions options)
    {
        if (type is ApiDelegateType or ApiEnumType)
        {
            return;
        }

        if (type.BaseType is null && type.Interfaces.Length == 0)
        {
            return;
        }

        var inheritsLine = type.BaseType is { } baseTypeRef
            ? $"**Inherits from:** {FormatReference(baseTypeRef, options)}\n\n"
            : string.Empty;
        var implementsLine = type.Interfaces.Length > 0
            ? $"**Implements:** {FormatReferenceList(type.Interfaces, options)}\n\n"
            : string.Empty;

        if (!options.IncludeHierarchyDiagrams)
        {
            _ = sb.Append('\n').Append(inheritsLine).Append(implementsLine);
            return;
        }

        var typeNode = MermaidNodeName(type.Name, type.Arity);
        var diagramBody = RenderDiagramBody(type, typeNode);

        _ = sb.Append($"""

            ??? abstract "Class hierarchy"

                ```mermaid
                classDiagram
            {diagramBody}    ```

            {inheritsLine}{implementsLine}
            """);
    }

    /// <summary>Builds the body lines of the Mermaid classDiagram.</summary>
    /// <param name="type">The type whose hierarchy to diagram.</param>
    /// <param name="typeNode">The pre-formatted Mermaid node name for the type.</param>
    /// <returns>The diagram body lines.</returns>
    private static string RenderDiagramBody(ApiType type, string typeNode)
    {
        var sb = new StringBuilder(capacity: InitialDiagramCapacity);
        _ = sb.Append(MermaidClassDeclarationPrefix).AppendLine(typeNode);

        if (type.BaseType is { } baseType)
        {
            var baseNode = MermaidNodeName(baseType.DisplayName);
            _ = sb.Append(MermaidClassDeclarationPrefix).AppendLine(baseNode)
                .Append("    ").Append(baseNode).Append(" <|-- ").AppendLine(typeNode);
        }

        for (var i = 0; i < type.Interfaces.Length; i++)
        {
            var iface = type.Interfaces[i];
            var ifaceNode = MermaidNodeName(iface.DisplayName);
            _ = sb.Append(MermaidClassDeclarationPrefix).Append(ifaceNode).AppendLine(" {")
                .AppendLine("        <<interface>>")
                .AppendLine("    }")
                .Append("    ").Append(ifaceNode).Append(" <|.. ").AppendLine(typeNode);
        }

        return sb.ToString();
    }

    /// <summary>Appends the "Applies to" admonition listing every TFM the merged canonical type appears in.</summary>
    /// <param name="sb">The destination string builder.</param>
    /// <param name="appliesTo">The ordered TFM list.</param>
    private static void AppendAppliesTo(StringBuilder sb, string[] appliesTo)
    {
        if (appliesTo.Length == 0)
        {
            return;
        }

        var joined = JoinTfms(appliesTo);
        _ = sb.Append($"""

            !!! tip "Applies to"
                {joined}

            """);
    }

    /// <summary>Joins the TFM list into a comma-separated string of inline-code spans.</summary>
    /// <param name="appliesTo">The TFMs to join.</param>
    /// <returns>A comma-separated list of formatted TFMs.</returns>
    private static string JoinTfms(string[] appliesTo)
    {
        var sb = new StringBuilder(capacity: appliesTo.Length * InitialModifierCapacity);
        for (var i = 0; i < appliesTo.Length; i++)
        {
            if (i > 0)
            {
                _ = sb.Append(", ");
            }

            _ = sb.Append('`').Append(appliesTo[i]).Append('`');
        }

        return sb.ToString();
    }

    /// <summary>Renders the body of the union Mermaid diagram.</summary>
    /// <param name="cases">The case type references.</param>
    /// <param name="unionNode">The pre-formatted Mermaid node name for the union.</param>
    /// <returns>The union diagram body lines.</returns>
    private static string RenderUnionDiagramBody(ApiTypeReference[] cases, string unionNode)
    {
        var sb = new StringBuilder(capacity: cases.Length * InitialModifierCapacity);
        _ = sb.Append(MermaidClassDeclarationPrefix).Append(unionNode).AppendLine(" {")
            .AppendLine("        <<union>>")
            .AppendLine("    }");

        for (var i = 0; i < cases.Length; i++)
        {
            var caseRef = cases[i];
            var caseNode = MermaidNodeName(caseRef.DisplayName);
            _ = sb.Append(MermaidClassDeclarationPrefix).AppendLine(caseNode)
                .Append("    ").Append(unionNode).Append(" o-- ").AppendLine(caseNode);
        }

        return sb.ToString();
    }

    /// <summary>Renders the union-cases table.</summary>
    /// <param name="cases">The case type references.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    /// <returns>The Markdown table rows for the union cases.</returns>
    private static string RenderUnionCaseRows(ApiTypeReference[] cases, ZensicalEmitterOptions options)
    {
        var sb = new StringBuilder(capacity: cases.Length * UnionCaseCapacity);
        _ = sb.Append("| Case | Description |\n| ---- | ----------- |\n");

        for (var i = 0; i < cases.Length; i++)
        {
            _ = sb.Append("| ").Append(FormatReference(cases[i], options)).AppendLine(" |  |");
        }

        return sb.ToString();
    }

    /// <summary>Joins a list of type references into a comma-separated Markdown string.</summary>
    /// <param name="references">The references to format.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    /// <returns>A comma-separated list of formatted references.</returns>
    private static string FormatReferenceList(ApiTypeReference[] references, ZensicalEmitterOptions options)
    {
        var sb = new StringBuilder(capacity: references.Length * InitialModifierCapacity);
        for (var i = 0; i < references.Length; i++)
        {
            if (i > 0)
            {
                _ = sb.Append(", ");
            }

            _ = sb.Append(FormatReference(references[i], options));
        }

        return sb.ToString();
    }

    /// <summary>Renders an <see cref="ApiTypeReference"/> as a Markdown string.</summary>
    /// <param name="reference">The reference to render.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    /// <returns>The formatted reference string.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string FormatReference(ApiTypeReference reference, ZensicalEmitterOptions options) =>
        CrossLinkRouter.Format(reference, options);

    /// <summary>Renders the danger-style admonition shown when a symbol is decorated with <c>[Obsolete]</c>.</summary>
    /// <param name="isObsolete">Whether the symbol is obsolete.</param>
    /// <param name="message">Optional message from <c>[Obsolete(...)]</c>.</param>
    /// <returns>The deprecation admonition, or empty.</returns>
    private static string RenderDeprecationAdmonition(bool isObsolete, string? message)
    {
        if (!isObsolete)
        {
            return string.Empty;
        }

        var body = !string.IsNullOrEmpty(message) ? message : "This API is obsolete and may be removed in a future release.";
        return $"\n!!! danger \"Deprecated\"\n    {body}\n\n";
    }

    /// <summary>Renders the inline attributes line that sits under the type heading.</summary>
    /// <param name="attributes">Attributes attached to the symbol.</param>
    /// <returns>The attributes line, or empty.</returns>
    private static string RenderAttributesLine(ApiAttribute[] attributes)
    {
        var rendered = AttributeFilter.RenderInlineList(attributes);
        return rendered.Length > 0 ? $"\n**Attributes:** {rendered}\n\n" : string.Empty;
    }

    /// <summary>Builds a Mermaid-safe node name from a type display name.</summary>
    /// <param name="displayName">The type display name.</param>
    /// <returns>A Mermaid-safe node name.</returns>
    private static string MermaidNodeName(string displayName)
    {
        var name = displayName;
        var lastDot = name.LastIndexOf('.');
        if (lastDot >= 0 && !name.AsSpan(lastDot).StartsWith(".<"))
        {
            name = name[(lastDot + 1)..];
        }

        return ZensicalEmitterHelpers.EscapeMermaidText(name);
    }

    /// <summary>Mermaid node name for the type being documented.</summary>
    /// <param name="name">The simple type name.</param>
    /// <param name="arity">The generic arity.</param>
    /// <returns>A Mermaid-safe node name including generic placeholders.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string MermaidNodeName(string name, int arity) =>
        ZensicalEmitterHelpers.FormatMermaidTypeName(name, arity);

    /// <summary>Builds the page heading text.</summary>
    /// <param name="type">The type whose heading to format.</param>
    /// <returns>The formatted heading text.</returns>
    private static string RenderHeading(ApiType type)
    {
        var kindLabel = type switch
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

        return $"{ZensicalEmitterHelpers.FormatMarkdownTypeName(type.Name, type.Arity)} {kindLabel}";
    }

    /// <summary>Returns the folder name a type's member pages live in.</summary>
    /// <param name="type">The type to compute the folder for.</param>
    /// <returns>The folder name for the type's member pages.</returns>
    private static string TypeFolderName(ApiType type) => type.Arity > 0
        ? ZensicalEmitterHelpers.FormatPathTypeName(type.Name, type.Arity)
        : type.Name;

    /// <summary>Joins type-level modifiers into a space-separated string.</summary>
    /// <param name="type">The type whose modifiers to format.</param>
    /// <returns>A space-separated string of modifiers.</returns>
    private static string JoinModifiers(ApiType type) => type switch
    {
        { IsStatic: true } => "public static",
        { IsAbstract: true, IsSealed: true } => "public abstract sealed",
        { IsAbstract: true } => "public abstract",
        { IsSealed: true } => "public sealed",
        _ => "public",
    };

    /// <summary>Escapes Markdown metacharacters in inline text.</summary>
    /// <param name="text">The text to escape.</param>
    /// <returns>The escaped Markdown text.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string MarkdownEscape(string text) => ZensicalEmitterHelpers.EscapeInlinePipes(text);

    /// <summary>Constructs the default per-call <see cref="XmlDocToMarkdown"/> the converter-less Render overloads use.</summary>
    /// <returns>A fresh converter.</returns>
    private static XmlDocToMarkdown BuildDefaultConverter() => new(DefaultCrefResolver.Instance);

    /// <summary>Renders <paramref name="type"/> through a pooled page builder.</summary>
    /// <param name="type">The type to render.</param>
    /// <param name="converter">Markdown converter wired with the emitter's <see cref="ICrefResolver"/>.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    /// <param name="indexes">Pre-built catalog rollups.</param>
    /// <returns>The rendered Markdown string.</returns>
    private static string Render(ApiType type, XmlDocToMarkdown converter, ZensicalEmitterOptions options, ZensicalCatalogIndexes indexes)
    {
        using var rental = PageBuilderPool.Rent(InitialPageCapacity);
        BuildPage(rental.Builder, type, converter, options, indexes);
        return rental.Builder.ToString();
    }

    /// <summary>Composes the type page into <paramref name="sb"/>.</summary>
    /// <param name="sb">Destination builder; appended to in place.</param>
    /// <param name="type">The type to render.</param>
    /// <param name="converter">XML to Markdown converter.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    /// <param name="indexes">Pre-built catalog rollups.</param>
    private static void BuildPage(StringBuilder sb, ApiType type, XmlDocToMarkdown converter, ZensicalEmitterOptions options, ZensicalCatalogIndexes indexes)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(converter);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(indexes);
        var grouped = MetadataGrouper.Instance.Group([type], [], options.ToGroupingOptions([]));
        var typeGroup = grouped.Packages.Length > 0
            ? grouped.Packages[0].Namespaces[0].Types[0]
            : new ApiTypeGroup(type, type.AssemblyName, [], []);
        BuildGroupedPage(sb, typeGroup, options.Layout, converter, options, indexes);
    }

    /// <summary>Composes a type page from pre-grouped <see cref="ApiTypeGroup"/> metadata.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="typeGroup">Pre-grouped type metadata.</param>
    /// <param name="resolvedLayout">Effective layout resolved for the emit run.</param>
    /// <param name="converter">XML-to-Markdown converter.</param>
    /// <param name="options">Emitter options.</param>
    /// <param name="indexes">Catalog rollups.</param>
    private static void BuildGroupedPage(
        StringBuilder sb,
        ApiTypeGroup typeGroup,
        ZensicalPageLayout resolvedLayout,
        XmlDocToMarkdown converter,
        ZensicalEmitterOptions options,
        ZensicalCatalogIndexes indexes)
    {
        var type = typeGroup.Type;
        var doc = new RenderedDoc(type.Documentation, converter);
        AppendTypePageHero(sb, type, doc, options);
        AppendAppliesTo(sb, type.AppliesTo);
        AppendHierarchy(sb, type, options);
        AppendUnionCasesAtLevel(sb, type, options, StandaloneSubsectionLevel, includeShapeDiagram: options.IncludeHierarchyDiagrams);
        AppendRemarksIfAny(sb, doc.Remarks, StandaloneSubsectionLevel);
        AppendExamplesAtLevel(sb, doc.Examples, StandaloneSubsectionLevel);
        AppendLayoutMembers(sb, typeGroup, resolvedLayout, converter, options);
        AppendEnumValuesAtLevel(sb, type, converter, StandaloneSubsectionLevel);
        AppendDelegateSignatureAtLevel(sb, type, StandaloneSubsectionLevel);
        AppendDerivedTypesAtLevel(sb, indexes.GetDerived(type.Uid), options, StandaloneSubsectionLevel);
        AppendInheritedMembers(sb, indexes.GetInherited(type.Uid), options);
        AppendExtensionMembersAtLevel(sb, indexes.GetExtensions(type.Uid), options, StandaloneSubsectionLevel);
        AppendExtensionBlocksAtLevel(sb, type is ApiObjectType obj ? obj.ExtensionBlocks : [], options, StandaloneSubsectionLevel);
        AppendSeeAlsoAtLevel(sb, doc.SeeAlso, options, StandaloneSubsectionLevel);
    }

    /// <summary>Appends frontmatter, H1 heading, Defined-in admonition, and Summary section for a standalone type page.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="type">Documented API type.</param>
    /// <param name="doc">Lazy documentation wrapper.</param>
    /// <param name="options">Emitter options.</param>
    private static void AppendTypePageHero(StringBuilder sb, ApiType type, RenderedDoc doc, ZensicalEmitterOptions options)
    {
        var heading = RenderHeading(type);
        var fullDisplayName = ZensicalEmitterHelpers.FormatDisplayTypeName(type.FullName, type.Arity);
        var summary = doc.Summary.Length > 0
            ? doc.Summary
            : "_No description provided._";
        var inheritedNote = doc.InheritedFrom is { Length: > 0 } inheritedFrom
            ? $"\n!!! note \"Inherited documentation\"\n    These docs were inherited from `{inheritedFrom}`.\n\n"
            : string.Empty;
        var sourceLink = type.SourceUrl is { Length: > 0 } sourceUrl
            ? $"\n[:material-source-branch: View source]({sourceUrl})\n"
            : string.Empty;
        var modifiers = JoinModifiers(type);
        var deprecation = RenderDeprecationAdmonition(type.IsObsolete, type.ObsoleteMessage);
        var attributesLine = RenderAttributesLine(type.Attributes);

        _ = PageFrontmatter.AppendForType(sb, type, options);
        _ = sb.Append($"""
            # {heading}
            {deprecation}{attributesLine}
            !!! info "Defined in"
                Namespace: `{(type.Namespace.Length > 0 ? type.Namespace : "(global)")}`
                Assembly: `{type.AssemblyName}.dll`
                Full name: `{MarkdownEscape(fullDisplayName)}`
                Modifiers: `{modifiers}`

            ## Summary
            {inheritedNote}{sourceLink}
            {summary}

            """);
    }

    /// <summary>Dispatches member rendering on a type page according to <paramref name="resolvedLayout"/> and member threshold.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="typeGroup">Pre-grouped type metadata.</param>
    /// <param name="resolvedLayout">Effective layout.</param>
    /// <param name="converter">XML-to-Markdown converter.</param>
    /// <param name="options">Emitter options.</param>
    private static void AppendLayoutMembers(
        StringBuilder sb,
        ApiTypeGroup typeGroup,
        ZensicalPageLayout resolvedLayout,
        XmlDocToMarkdown converter,
        ZensicalEmitterOptions options)
    {
        var membersByKind = typeGroup.MembersByKind;
        if (membersByKind.Length == 0)
        {
            return;
        }

        if (!ZensicalPagePlanner.ShouldSplitMemberSubpages(typeGroup, resolvedLayout, options.MinimumMembersForSeparatePages))
        {
            var scope = new InlineRenderScope(new AnchorSlugBuilder(), converter, options, ZensicalCatalogIndexes.Empty);
            InlineMemberRenderer.AppendInlineCategories(
                sb,
                typeGroup.Type,
                membersByKind,
                memberScopePrefix: string.Empty,
                StandaloneSubsectionLevel,
                in scope);
            return;
        }

        if (resolvedLayout == ZensicalPageLayout.MemberKindPages)
        {
            AppendKindPageMemberTables(sb, typeGroup.Type, membersByKind, converter);
            return;
        }

        AppendMemberPageTables(sb, typeGroup.Type, membersByKind, converter);
    }

    /// <summary>Appends member summary tables whose rows link to per-overload-group Markdown pages (<c>Type/Member.md</c>).</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="containingType">Declaring API type.</param>
    /// <param name="membersByKind">Pre-bucketed member categories.</param>
    /// <param name="converter">XML-to-Markdown converter.</param>
    private static void AppendMemberPageTables(
        StringBuilder sb,
        ApiType containingType,
        ApiMemberKindGroup[] membersByKind,
        XmlDocToMarkdown converter)
    {
        var typeFolder = TypeFolderName(containingType);
        for (var k = 0; k < membersByKind.Length; k++)
        {
            var category = membersByKind[k];
            var categoryTitle = InlineMemberRenderer.CategoryTitle(category.Kind);
            _ = sb.AppendLine().Append("## ").AppendLine(categoryTitle).AppendLine()
                .AppendLine("| Name | Summary |")
                .AppendLine("| ---- | ------- |");

            var groups = category.OverloadGroups;
            for (var g = 0; g < groups.Length; g++)
            {
                var first = groups[g].Overloads[0];
                var name = MarkdownEscape(first.Name);
                var staticPrefix = first.IsStatic ? "_static_ " : string.Empty;
                var memberFile = ZensicalEmitterHelpers.MemberFileStem(first.Name) + FileExtension;
                var summary = InlineMemberRenderer.FormatOneLineSummary(converter.Convert(first.Documentation.Summary));
                _ = sb.Append("| ").Append(staticPrefix)
                    .Append('[').Append(name).Append("](").Append(typeFolder).Append('/').Append(memberFile).Append(')')
                    .Append(" | ").Append(summary).AppendLine(" |");
            }
        }
    }

    /// <summary>Appends member summary tables whose rows link into per-category pages (<c>Type/Methods.md#slug</c>).</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="containingType">Declaring API type.</param>
    /// <param name="membersByKind">Pre-bucketed member categories.</param>
    /// <param name="converter">XML-to-Markdown converter.</param>
    private static void AppendKindPageMemberTables(
        StringBuilder sb,
        ApiType containingType,
        ApiMemberKindGroup[] membersByKind,
        XmlDocToMarkdown converter)
    {
        var typeFolder = TypeFolderName(containingType);
        for (var k = 0; k < membersByKind.Length; k++)
        {
            var category = membersByKind[k];
            var categoryTitle = InlineMemberRenderer.CategoryTitle(category.Kind);
            var slugBuilder = new AnchorSlugBuilder();
            var slugs = InlineMemberRenderer.AllocateGroupSlugs(category.OverloadGroups, slugBuilder, string.Empty);
            var targetPrefix = $"{typeFolder}/{categoryTitle}{FileExtension}";

            _ = sb.AppendLine().Append("## ").AppendLine(categoryTitle).AppendLine();
            InlineMemberRenderer.AppendSummaryTableWithSlugs(sb, category.OverloadGroups, slugs, targetPrefix, converter);
        }
    }

    /// <summary>Appends UID anchors for a type and any enum values when rendered inline on a consolidated page.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="type">Documented API type.</param>
    private static void AppendEmbeddedTypeAnchors(StringBuilder sb, ApiType type)
    {
        _ = sb.AppendLine();
        PageFrontmatter.AppendUidAnchorLine(sb, type.Uid);
        if (type is not ApiEnumType { Values: var values })
        {
            return;
        }

        for (var i = 0; i < values.Length; i++)
        {
            PageFrontmatter.AppendUidAnchorLine(sb, values[i].Uid);
        }
    }

    /// <summary>Appends a concise single-line metadata summary for types embedded on consolidated namespace or package pages.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="type">Documented API type.</param>
    private static void AppendCompactTypeMetadata(StringBuilder sb, ApiType type)
    {
        _ = sb.AppendLine()
            .Append("**Assembly:** `").Append(type.AssemblyName).Append(".dll` | **Modifiers:** `").Append(JoinModifiers(type)).Append('`');
        if (type.AppliesTo.Length > 0)
        {
            _ = sb.Append(" | **Applies to:** ").Append(JoinTfms(type.AppliesTo));
        }

        if (!string.IsNullOrEmpty(type.SourceUrl))
        {
            _ = sb.Append(" | [:material-source-branch: View source](").Append(type.SourceUrl).Append(')');
        }

        _ = sb.AppendLine().AppendLine();
    }

    /// <summary>Appends body subsections for an embedded type at <paramref name="subHeadingLevel"/>.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="typeGroup">Pre-grouped type metadata.</param>
    /// <param name="doc">Lazy documentation wrapper.</param>
    /// <param name="typeSlug">Parent type slug scoping member anchors.</param>
    /// <param name="subHeadingLevel">ATX heading level for subsections under the type.</param>
    /// <param name="scope">Page-scoped slug allocator, converter, options, and indexes.</param>
    private static void AppendEmbeddedBodyDetails(
        StringBuilder sb,
        ApiTypeGroup typeGroup,
        RenderedDoc doc,
        string typeSlug,
        int subHeadingLevel,
        in InlineRenderScope scope)
    {
        var type = typeGroup.Type;
        AppendUnionCasesAtLevel(sb, type, scope.Options, subHeadingLevel, includeShapeDiagram: false);
        AppendRemarksIfAny(sb, doc.Remarks, subHeadingLevel);
        AppendExamplesAtLevel(sb, doc.Examples, subHeadingLevel);
        InlineMemberRenderer.AppendInlineCategories(
            sb,
            type,
            typeGroup.MembersByKind,
            typeSlug,
            subHeadingLevel,
            in scope);
        AppendEnumValuesAtLevel(sb, type, scope.Converter, subHeadingLevel);
        AppendDelegateSignatureAtLevel(sb, type, subHeadingLevel);
        AppendDerivedTypesAtLevel(sb, scope.Indexes.GetDerived(type.Uid), scope.Options, subHeadingLevel);
        AppendInheritedMembers(sb, scope.Indexes.GetInherited(type.Uid), scope.Options);
        AppendExtensionMembersAtLevel(sb, scope.Indexes.GetExtensions(type.Uid), scope.Options, subHeadingLevel);
        AppendExtensionBlocksAtLevel(sb, type is ApiObjectType obj ? obj.ExtensionBlocks : [], scope.Options, subHeadingLevel);
        AppendSeeAlsoAtLevel(sb, doc.SeeAlso, scope.Options, subHeadingLevel);
    }

    /// <summary>Appends a Remarks subsection at <paramref name="headingLevel"/> when non-empty.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="remarks">Rendered remarks Markdown.</param>
    /// <param name="headingLevel">ATX heading level.</param>
    private static void AppendRemarksIfAny(StringBuilder sb, string remarks, int headingLevel)
    {
        if (remarks.Length == 0)
        {
            return;
        }

        _ = sb.AppendLine();
        InlineMemberRenderer.AppendHeadingHashes(sb, headingLevel);
        _ = sb.AppendLine("Remarks").AppendLine().AppendLine(remarks).AppendLine();
    }

    /// <summary>Appends an Examples subsection at <paramref name="headingLevel"/> when populated.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="examples">Rendered example fragments.</param>
    /// <param name="headingLevel">ATX heading level.</param>
    private static void AppendExamplesAtLevel(StringBuilder sb, string[] examples, int headingLevel)
    {
        if (examples.Length == 0)
        {
            return;
        }

        _ = sb.AppendLine();
        InlineMemberRenderer.AppendHeadingHashes(sb, headingLevel);
        _ = sb.AppendLine("Examples");
        for (var i = 0; i < examples.Length; i++)
        {
            _ = sb.AppendLine().AppendLine(examples[i]);
        }
    }

    /// <summary>Appends union case tables and optional shape diagram at <paramref name="headingLevel"/>.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="type">Candidate type.</param>
    /// <param name="options">Emitter options.</param>
    /// <param name="headingLevel">ATX heading level.</param>
    /// <param name="includeShapeDiagram">Whether to include the Mermaid union-shape diagram.</param>
    private static void AppendUnionCasesAtLevel(
        StringBuilder sb,
        ApiType type,
        ZensicalEmitterOptions options,
        int headingLevel,
        bool includeShapeDiagram)
    {
        if (type is not ApiUnionType union || union.Cases.Length == 0)
        {
            return;
        }

        _ = sb.AppendLine();
        InlineMemberRenderer.AppendHeadingHashes(sb, headingLevel);
        _ = sb.AppendLine("Cases").AppendLine().Append(RenderUnionCaseRows(union.Cases, options)).AppendLine();
        if (!includeShapeDiagram)
        {
            return;
        }

        var unionNode = MermaidNodeName(union.Name, union.Arity);
        var diagramBody = RenderUnionDiagramBody(union.Cases, unionNode);
        _ = sb.Append($"""

            ??? abstract "Union shape"

                ```mermaid
                classDiagram
            {diagramBody}    ```

            """);
    }

    /// <summary>Appends enum values at <paramref name="headingLevel"/>.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="type">Candidate type.</param>
    /// <param name="converter">XML-to-Markdown converter.</param>
    /// <param name="headingLevel">ATX heading level.</param>
    private static void AppendEnumValuesAtLevel(StringBuilder sb, ApiType type, XmlDocToMarkdown converter, int headingLevel)
    {
        if (type is not ApiEnumType enumType || enumType.Values.Length == 0)
        {
            return;
        }

        _ = sb.AppendLine();
        InlineMemberRenderer.AppendHeadingHashes(sb, headingLevel);
        _ = sb.Append("Values\n\n| Name | Value | Description |\n| --- | --- | --- |\n");
        for (var i = 0; i < enumType.Values.Length; i++)
        {
            var value = enumType.Values[i];
            var converted = converter.Convert(value.Documentation.Summary);
            var summary = converted.Length > 0 ? converted.ReplaceLineEndings(" ") : string.Empty;
            _ = sb.Append("| `").Append(value.Name)
                .Append(InlineCodeTablePipe).Append(value.Value)
                .Append("` | ").Append(summary).AppendLine(" |");
        }
    }

    /// <summary>Appends delegate signature and parameter tables at <paramref name="headingLevel"/>.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="type">Candidate type.</param>
    /// <param name="headingLevel">ATX heading level.</param>
    private static void AppendDelegateSignatureAtLevel(StringBuilder sb, ApiType type, int headingLevel)
    {
        if (type is not ApiDelegateType delegateType)
        {
            return;
        }

        var invoke = delegateType.Invoke;
        _ = sb.AppendLine();
        InlineMemberRenderer.AppendHeadingHashes(sb, headingLevel);
        _ = sb.Append("Signature\n\n```csharp\n").Append(invoke.Signature).Append("\n```\n");
        if (invoke.Parameters.Length == 0)
        {
            return;
        }

        _ = sb.AppendLine();
        InlineMemberRenderer.AppendHeadingHashes(sb, headingLevel);
        _ = sb.Append("Parameters\n\n| Name | Type |\n| --- | --- |\n");
        for (var i = 0; i < invoke.Parameters.Length; i++)
        {
            var p = invoke.Parameters[i];
            _ = sb.Append("| `").Append(p.Name).Append(InlineCodeTablePipe).Append(p.Type.DisplayName).AppendLine("` |");
        }
    }

    /// <summary>Appends derived types at <paramref name="headingLevel"/>.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="derived">Derived type references.</param>
    /// <param name="options">Emitter options.</param>
    /// <param name="headingLevel">ATX heading level.</param>
    private static void AppendDerivedTypesAtLevel(StringBuilder sb, ApiTypeReference[] derived, ZensicalEmitterOptions options, int headingLevel)
    {
        if (derived.Length == 0)
        {
            return;
        }

        _ = sb.AppendLine();
        InlineMemberRenderer.AppendHeadingHashes(sb, headingLevel);
        _ = sb.AppendLine("Derived types").AppendLine();
        for (var i = 0; i < derived.Length; i++)
        {
            _ = sb.Append("- ").AppendLine(CrossLinkRouter.Format(derived[i], options));
        }
    }

    /// <summary>Appends extension members at <paramref name="headingLevel"/>.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="extensions">Extension methods targeting this type.</param>
    /// <param name="options">Emitter options.</param>
    /// <param name="headingLevel">ATX heading level.</param>
    private static void AppendExtensionMembersAtLevel(StringBuilder sb, ApiMember[] extensions, ZensicalEmitterOptions options, int headingLevel)
    {
        if (extensions.Length == 0)
        {
            return;
        }

        _ = sb.AppendLine();
        InlineMemberRenderer.AppendHeadingHashes(sb, headingLevel);
        _ = sb.AppendLine("Extension members").AppendLine();
        for (var i = 0; i < extensions.Length; i++)
        {
            var member = extensions[i];
            _ = sb.Append("- ").AppendLine(CrossLinkRouter.Format(new($"`{member.ContainingTypeName}.{member.Name}`", member.Uid), options));
        }
    }

    /// <summary>Appends C# 14 extension blocks at <paramref name="headingLevel"/>.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="blocks">Declared extension blocks.</param>
    /// <param name="options">Emitter options.</param>
    /// <param name="headingLevel">ATX heading level.</param>
    private static void AppendExtensionBlocksAtLevel(StringBuilder sb, ApiExtensionBlock[] blocks, ZensicalEmitterOptions options, int headingLevel)
    {
        if (blocks.Length == 0)
        {
            return;
        }

        _ = sb.AppendLine();
        InlineMemberRenderer.AppendHeadingHashes(sb, headingLevel);
        _ = sb.AppendLine("Extension blocks").AppendLine();
        for (var i = 0; i < blocks.Length; i++)
        {
            var block = blocks[i];
            InlineMemberRenderer.AppendHeadingHashes(sb, headingLevel + 1);
            _ = sb.Append("extension(").Append(CrossLinkRouter.Format(block.Receiver, options))
              .Append(' ').Append(block.ReceiverName).Append(")\n\n");
            for (var m = 0; m < block.Members.Length; m++)
            {
                var member = block.Members[m];
                _ = sb.Append("- ").AppendLine(CrossLinkRouter.Format(new($"`{member.Name}`", member.Uid), options));
            }

            _ = sb.AppendLine();
        }
    }

    /// <summary>Appends see-also entries at <paramref name="headingLevel"/>.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="seealso">See-also cref strings.</param>
    /// <param name="options">Emitter options.</param>
    /// <param name="headingLevel">ATX heading level.</param>
    private static void AppendSeeAlsoAtLevel(StringBuilder sb, string[] seealso, ZensicalEmitterOptions options, int headingLevel)
    {
        if (seealso.Length == 0)
        {
            return;
        }

        _ = sb.AppendLine();
        InlineMemberRenderer.AppendHeadingHashes(sb, headingLevel);
        _ = sb.AppendLine("See also").AppendLine();
        for (var i = 0; i < seealso.Length; i++)
        {
            var cref = seealso[i];
            var displayName = cref is [_, ':', ..] ? cref[CrefPrefixLength..] : cref;
            _ = sb.Append("- ").AppendLine(CrossLinkRouter.Format(new(displayName, cref), options));
        }
    }
}
