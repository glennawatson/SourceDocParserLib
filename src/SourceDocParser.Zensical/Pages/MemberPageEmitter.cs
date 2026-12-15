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

/// <summary>
/// Renders a single overload-group page for a documented type's
/// member. Mirrors the Microsoft Learn convention: <c>Foo.md</c>
/// holds every overload of <c>Foo</c> on a given type, with each
/// overload getting its own signature block, parameter table,
/// returns description and remarks.
/// Uses raw string literals for the larger Markdown chunks so the
/// page layout is readable when reviewing this code; per-overload
/// detail is appended via small helpers that keep StringBuilder
/// growth bounded.
/// </summary>
internal static class MemberPageEmitter
{
    /// <summary>
    /// Initial StringBuilder capacity for a member-group page. Pages
    /// scale with overload count -- most are 2-6 KB total -- so 4 KB
    /// covers the common case without over-allocating for the long
    /// tail of single-overload members.
    /// </summary>
    private const int InitialPageCapacity = 4096;

    /// <summary>Length of the XML-doc cref prefix (for example <c>T:</c> or <c>M:</c>).</summary>
    private const int CrefPrefixLength = 2;

    /// <summary>Markdown level 3 heading prefix.</summary>
    private const string MarkdownH3Prefix = "### ";

    /// <summary>Length of one <c>../</c> path-up segment.</summary>
    private const int ParentDirectorySegmentLength = 3;

    /// <summary>Renders the Markdown for a set of overloads.</summary>
    /// <param name="containingType">The declaring type.</param>
    /// <param name="memberName">The member name.</param>
    /// <param name="overloads">The overloads to render.</param>
    /// <returns>The rendered Markdown.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string Render(ApiType containingType, string memberName, ApiMember[] overloads) =>
        Render(containingType, memberName, overloads, ZensicalEmitterOptions.Default);

    /// <summary>Renders the Markdown for a set of overloads, honouring per-package routing rules from <paramref name="options"/>.</summary>
    /// <param name="containingType">The declaring type.</param>
    /// <param name="memberName">The member name.</param>
    /// <param name="overloads">The overloads to render.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    /// <returns>The rendered Markdown.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string Render(ApiType containingType, string memberName, ApiMember[] overloads, ZensicalEmitterOptions options) =>
        Render(containingType, memberName, overloads, BuildDefaultConverter(), options);

    /// <summary>Sink-routed render entry point used by the streaming emit path.</summary>
    /// <param name="containingType">Declaring type.</param>
    /// <param name="memberName">Shared overload group name.</param>
    /// <param name="overloads">The overloads.</param>
    /// <param name="context">Render context built once per emit run; carries the destination sink.</param>
    internal static void Render(
        ApiType containingType,
        string memberName,
        ApiMember[] overloads,
        ZensicalEmitContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(overloads);
        using var rental = PageBuilderPool.Rent(InitialPageCapacity);
        BuildPage(rental.Builder, containingType, memberName, overloads, context.Converter, context.Options);
        context.Sink.WritePage(PathFor(containingType, memberName, context.Options), rental.Builder);
    }

    /// <summary>
    /// Production render path that consumes raw walker output and
    /// folds XML->Markdown conversion lazily at the section level via
    /// <see cref="RenderedDoc"/>. Each overload's documentation is
    /// converted exactly once even if multiple sections read from it.
    /// </summary>
    /// <param name="containingType">The declaring type -- raw walker output.</param>
    /// <param name="memberName">The shared overload-group name.</param>
    /// <param name="overloads">The overloads to render -- raw walker output.</param>
    /// <param name="converter">Markdown converter wired with the emitter's <see cref="ICrefResolver"/>.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    /// <returns>The rendered Markdown.</returns>
    internal static string Render(
        ApiType containingType,
        string memberName,
        ApiMember[] overloads,
        XmlDocToMarkdown converter,
        ZensicalEmitterOptions options)
    {
        using var rental = PageBuilderPool.Rent(InitialPageCapacity);
        BuildPage(rental.Builder, containingType, memberName, overloads, converter, options);
        return rental.Builder.ToString();
    }

    /// <summary>Gets the documentation path for a member.</summary>
    /// <param name="containingType">The declaring type.</param>
    /// <param name="memberName">The member name.</param>
    /// <returns>The relative path.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string PathFor(ApiType containingType, string memberName) =>
        PathFor(containingType, memberName, ZensicalEmitterOptions.Default);

    /// <summary>Gets the documentation path for a member, prefixed by the package folder when <paramref name="options"/> declares a matching <see cref="PackageRoutingRule"/>.</summary>
    /// <param name="containingType">The declaring type.</param>
    /// <param name="memberName">The member name.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    /// <returns>The relative path.</returns>
    internal static string PathFor(ApiType containingType, string memberName, ZensicalEmitterOptions options)
    {
        ArgumentNullException.ThrowIfNull(containingType);
        ArgumentException.ThrowIfNullOrWhiteSpace(memberName);
        ArgumentNullException.ThrowIfNull(options);

        var basePath = ZensicalEmitterHelpers.BuildMemberPath(
            containingType.Namespace,
            containingType.Name,
            containingType.Arity,
            ZensicalEmitterHelpers.MemberFileStem(memberName),
            TypePageEmitter.FileExtension);

        var packageFolder = PackageRouter.ResolveFolder(containingType.AssemblyName, options.PackageRouting);
        return packageFolder is null ? basePath : $"{packageFolder}/{basePath}";
    }

    /// <summary>Appends the signature block and standard documentation sections for a single member overload.</summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="member">Member overload to render.</param>
    /// <param name="converter">Markdown converter wired with the emitter's resolver.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void AppendOverloadBody(StringBuilder sb, ApiMember member, XmlDocToMarkdown converter, ZensicalEmitterOptions options) =>
        AppendSingleOverload(sb, member, converter, options);

    /// <summary>Appends the quick-jump numbered signature list for a multi-overload member group.</summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="overloads">Overloads in the group.</param>
    internal static void AppendOverloadSignaturesSummary(StringBuilder sb, ApiMember[] overloads)
    {
        for (var i = 0; i < overloads.Length; i++)
        {
            _ = sb.Append(i + 1).Append(". `").Append(overloads[i].Signature).AppendLine("`");
        }

        _ = sb.AppendLine();
    }

    /// <summary>Composes the overload-group page into <paramref name="sb"/>.</summary>
    /// <param name="sb">Destination builder; appended to in place.</param>
    /// <param name="containingType">The declaring type.</param>
    /// <param name="memberName">The shared overload-group name.</param>
    /// <param name="overloads">The overloads to render.</param>
    /// <param name="converter">XML to Markdown converter.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    private static void BuildPage(
        StringBuilder sb,
        ApiType containingType,
        string memberName,
        ApiMember[] overloads,
        XmlDocToMarkdown converter,
        ZensicalEmitterOptions options)
    {
        ArgumentNullException.ThrowIfNull(containingType);
        ArgumentException.ThrowIfNullOrWhiteSpace(memberName);
        ArgumentNullException.ThrowIfNull(overloads);
        ArgumentNullException.ThrowIfNull(converter);
        ArgumentNullException.ThrowIfNull(options);
        var first = overloads[0];
        var heading = ZensicalMemberDisplayName.Heading(first, containingType);
        var kindLabel = MemberKindLabel(first.Kind);
        var typePagePath = TypePageEmitter.PathFor(containingType, options);
        var typeName = ZensicalEmitterHelpers.FormatMarkdownTypeName(containingType.Name, containingType.Arity);
        var typeLink = BuildTypeBackLink(memberName, typePagePath);

        _ = PageFrontmatter.AppendForMember(sb, containingType, first, overloads, options);
        _ = sb.Append($"""
            # {heading} {kindLabel}

            !!! info "Defined in"
                Type: [{typeName}]({typeLink})
                Namespace: `{(containingType.Namespace.Length > 0 ? containingType.Namespace : "(global)")}`
                Assembly: `{containingType.AssemblyName}.dll`

            """);

        if (containingType.AppliesTo.Length > 0)
        {
            var appliesTo = containingType.AppliesTo;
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

        if (overloads.Length == 1)
        {
            AppendSingleOverload(sb, overloads[0], converter, options);
            return;
        }

        AppendOverloadList(sb, overloads);
        for (var i = 0; i < overloads.Length; i++)
        {
            AppendNumberedOverload(sb, overloads[i], i + 1, converter, options);
        }
    }

    /// <summary>Appends the body for a single (non-overloaded) member: signature block followed by the standard sections.</summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="member">Member to render.</param>
    /// <param name="converter">Markdown converter wired with the emitter's resolver.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    private static void AppendSingleOverload(StringBuilder sb, ApiMember member, XmlDocToMarkdown converter, ZensicalEmitterOptions options)
    {
        AppendSignatureBlock(sb, member);
        AppendSections(sb, member, converter, options);
    }

    /// <summary>
    /// For multi-overload pages, prepends a quick-jump list so readers
    /// can skim the available shapes before diving into per-overload
    /// detail. Each entry is a Markdown anchor link; the per-overload
    /// section uses <c>### N. signature</c> headings that GFM auto-
    /// links match against.
    /// </summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="overloads">The overloads.</param>
    private static void AppendOverloadList(StringBuilder sb, ApiMember[] overloads)
    {
        _ = sb.Append("""

            ## Overloads

            """);

        for (var i = 0; i < overloads.Length; i++)
        {
            _ = sb.Append(i + 1).Append(". `").Append(overloads[i].Signature).AppendLine("`").AppendLine();
        }

        _ = sb.AppendLine();
    }

    /// <summary>
    /// Appends one numbered overload section: <c>### N. signature</c>
    /// heading followed by the signature block and the standard
    /// sections.
    /// </summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="member">Overload to render.</param>
    /// <param name="ordinal">1-based overload index for the heading.</param>
    /// <param name="converter">Markdown converter wired with the emitter's resolver.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    private static void AppendNumberedOverload(StringBuilder sb, ApiMember member, int ordinal, XmlDocToMarkdown converter, ZensicalEmitterOptions options)
    {
        _ = sb.Append('\n').Append(MarkdownH3Prefix).Append(ordinal).Append(". Overload\n\n");
        AppendSignatureBlock(sb, member);
        AppendSections(sb, member, converter, options);
    }

    /// <summary>
    /// Emits the fenced csharp signature block for a member, plus a
    /// trailing "[View source]" link when the symbol resolved to a
    /// SourceLink-backed URL. The link sits on its own line so it
    /// doesn't disrupt the signature copy/paste.
    /// </summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="member">Member to render.</param>
    private static void AppendSignatureBlock(StringBuilder sb, ApiMember member)
    {
        if (member.IsObsolete)
        {
            var detail = member.ObsoleteMessage is { Length: > 0 } message
                ? message
                : "This API is obsolete and may be removed in a future release.";
            _ = sb.Append("!!! danger \"Deprecated\"\n    ").Append(detail).Append("\n\n");
        }

        var attributesLine = AttributeFilter.RenderInlineList(member.Attributes);
        if (attributesLine.Length > 0)
        {
            _ = sb.Append("**Attributes:** ").Append(attributesLine).Append("\n\n");
        }

        _ = sb.Append("```csharp\n").Append(member.Signature).Append("\n```\n\n");

        if (string.IsNullOrEmpty(member.SourceUrl))
        {
            return;
        }

        _ = sb.Append("[:material-source-branch: View source](").Append(member.SourceUrl).Append(")\n\n");
    }

    /// <summary>
    /// Appends the standard per-overload sections in conventional
    /// order: summary -> type parameters -> parameters -> returns ->
    /// remarks -> exceptions -> examples -> see also. Each section is
    /// only emitted when it has content.
    /// </summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="member">Member to render.</param>
    /// <param name="converter">Markdown converter wired with the emitter's resolver.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    private static void AppendSections(StringBuilder sb, ApiMember member, XmlDocToMarkdown converter, ZensicalEmitterOptions options)
    {
        var doc = new RenderedDoc(member.Documentation, converter);

        AppendInheritedDocumentationSection(sb, doc);
        AppendSummarySection(sb, doc);

        if (member.TypeParameters.Length > 0)
        {
            AppendTypeParametersSection(sb, member, doc);
        }

        if (member.Parameters.Length > 0)
        {
            AppendParametersSection(sb, member, doc, options);
        }

        if (member.ReturnType is { } returnType)
        {
            AppendReturnsSection(sb, returnType, doc.Returns, options);
        }

        AppendValueSection(sb, doc);
        AppendRemarksSection(sb, doc);

        if (doc.Exceptions.Length > 0)
        {
            AppendExceptionsSection(sb, doc.Exceptions, options);
        }

        if (doc.Examples.Length > 0)
        {
            AppendExamplesSection(sb, doc.Examples);
        }

        AppendSeeAlsoSectionIfAny(sb, doc, options);
    }

    /// <summary>Appends the inherited-documentation admonition when this member pulls its docs from another API.</summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="doc">Member documentation payload.</param>
    private static void AppendInheritedDocumentationSection(StringBuilder sb, RenderedDoc doc)
    {
        if (string.IsNullOrEmpty(doc.InheritedFrom))
        {
            return;
        }

        _ = sb.Append($"""
            !!! note "Inherited documentation"
                These docs were inherited from `{doc.InheritedFrom}`. The member doesn't override them on this type.


            """);
    }

    /// <summary>Appends the summary section when present.</summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="doc">Member documentation payload.</param>
    private static void AppendSummarySection(StringBuilder sb, RenderedDoc doc)
    {
        if (doc.Summary.Length == 0)
        {
            return;
        }

        _ = sb.Append("**Summary:** ").Append(doc.Summary).Append("\n\n");
    }

    /// <summary>Appends the value section when present.</summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="doc">Member documentation payload.</param>
    private static void AppendValueSection(StringBuilder sb, RenderedDoc doc)
    {
        if (doc.Value.Length == 0)
        {
            return;
        }

        _ = sb.Append("**Value:** ").Append(doc.Value).Append("\n\n");
    }

    /// <summary>Appends the remarks section when present.</summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="doc">Member documentation payload.</param>
    private static void AppendRemarksSection(StringBuilder sb, RenderedDoc doc)
    {
        if (doc.Remarks.Length == 0)
        {
            return;
        }

        _ = sb.Append("**Remarks**\n\n").Append(doc.Remarks).Append("\n\n");
    }

    /// <summary>Appends the see-also section when present.</summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="doc">Member documentation payload.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    private static void AppendSeeAlsoSectionIfAny(StringBuilder sb, RenderedDoc doc, ZensicalEmitterOptions options)
    {
        if (doc.SeeAlso.Length == 0)
        {
            return;
        }

        AppendSeeAlsoSection(sb, doc.SeeAlso, options);
    }

    /// <summary>
    /// Renders a Type parameters table -- one row per declared type
    /// parameter with whatever description the doc author wrote (or
    /// an em-dash placeholder when undocumented).
    /// </summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="member">Member with the type parameters.</param>
    /// <param name="doc">Member documentation containing the typeparam descriptions.</param>
    private static void AppendTypeParametersSection(StringBuilder sb, ApiMember member, RenderedDoc doc)
    {
        _ = sb.Append("**Type parameters**\n\n| Name | Description |\n| ---- | ----------- |\n");
        for (var i = 0; i < member.TypeParameters.Length; i++)
        {
            var name = member.TypeParameters[i];
            _ = sb.Append("| `").Append(name).Append("` | ").Append(TableEscape(LookupDescription(doc.TypeParameters, name))).Append(" |\n");
        }

        _ = sb.Append('\n');
    }

    /// <summary>
    /// Renders a Parameters table including each parameter's modifiers
    /// (ref/out/in/params), type, default value when applicable, and
    /// the doc description matched up by name.
    /// </summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="member">Member with the parameters.</param>
    /// <param name="doc">Member documentation containing the param descriptions.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    private static void AppendParametersSection(StringBuilder sb, ApiMember member, RenderedDoc doc, ZensicalEmitterOptions options)
    {
        _ = sb.Append("**Parameters**\n\n| Name | Type | Description |\n| ---- | ---- | ----------- |\n");
        for (var i = 0; i < member.Parameters.Length; i++)
        {
            var p = member.Parameters[i];
            var modifier = ModifierLabel(p);
            _ = sb.Append("| `").Append(modifier).Append(p.Name);
            if (p is { IsOptional: true, DefaultValue: { } def })
            {
                _ = sb.Append(" = ").Append(def);
            }

            _ = sb.Append("` | ").Append(FormatTypeReference(p.Type, options))
              .Append(" | ").Append(TableEscape(LookupDescription(doc.Parameters, p.Name))).Append(" |\n");
        }

        _ = sb.Append('\n');
    }

    /// <summary>Renders the Returns section: type then optional description.</summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="returnType">The return type reference.</param>
    /// <param name="returnsDoc">The returns doc text, or empty.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    private static void AppendReturnsSection(StringBuilder sb, ApiTypeReference returnType, string returnsDoc, ZensicalEmitterOptions options)
    {
        _ = sb.Append("**Returns:** ").Append(FormatTypeReference(returnType, options));
        if (returnsDoc.Length > 0)
        {
            _ = sb.Append(" -- ").Append(returnsDoc);
        }

        _ = sb.Append("\n\n");
    }

    /// <summary>Renders the Exceptions table.</summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="exceptions">Exception entries.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    private static void AppendExceptionsSection(StringBuilder sb, DocEntry[] exceptions, ZensicalEmitterOptions options)
    {
        _ = sb.Append("**Exceptions**\n\n| Type | Condition |\n| ---- | --------- |\n");
        for (var i = 0; i < exceptions.Length; i++)
        {
            var (name, value) = exceptions[i];
            _ = sb.Append("| ").Append(FormatXref(name, options)).Append(" | ").Append(TableEscape(value)).Append(" |\n");
        }

        _ = sb.Append('\n');
    }

    /// <summary>Renders the Examples section.</summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="examples">Example bodies.</param>
    private static void AppendExamplesSection(StringBuilder sb, string[] examples)
    {
        _ = sb.Append("**Examples**\n\n");
        for (var i = 0; i < examples.Length; i++)
        {
            _ = sb.Append(examples[i]).Append("\n\n");
        }
    }

    /// <summary>Renders the See also list.</summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="seeAlso">Related symbol UIDs.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    private static void AppendSeeAlsoSection(StringBuilder sb, string[] seeAlso, ZensicalEmitterOptions options)
    {
        _ = sb.Append("**See also**\n\n");
        for (var i = 0; i < seeAlso.Length; i++)
        {
            _ = sb.Append("- ").AppendLine(FormatXref(seeAlso[i], options));
        }

        _ = sb.AppendLine();
    }

    /// <summary>Returns the modifier keyword.</summary>
    /// <param name="parameter">The parameter.</param>
    /// <returns>The modifier string.</returns>
    private static string ModifierLabel(ApiParameter parameter) => parameter switch
    {
        { IsParams: true } => "params ",
        { IsIn: true } => "in ",
        { IsOut: true } => "out ",
        { IsRef: true } => "ref ",
        _ => string.Empty,
    };

    /// <summary>Returns the member kind label.</summary>
    /// <param name="kind">The member kind.</param>
    /// <returns>The label.</returns>
    private static string MemberKindLabel(ApiMemberKind kind) => kind switch
    {
        ApiMemberKind.Constructor => "constructor",
        ApiMemberKind.Property => "property",
        ApiMemberKind.Field => "field",
        ApiMemberKind.Method => "method",
        ApiMemberKind.Operator => "operator",
        ApiMemberKind.Event => "event",
        ApiMemberKind.EnumValue => "enum value",
        _ => "member",
    };

    /// <summary>Looks up a description by name.</summary>
    /// <param name="entries">Documentation entries.</param>
    /// <param name="name">Name to look up.</param>
    /// <returns>The description text.</returns>
    private static string LookupDescription(DocEntry[] entries, string name)
    {
        for (var i = 0; i < entries.Length; i++)
        {
            if (string.Equals(entries[i].Name, name, StringComparison.Ordinal))
            {
                return entries[i].Value;
            }
        }

        return "--";
    }

    /// <summary>Renders a type reference.</summary>
    /// <param name="reference">The reference.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    /// <returns>The rendered text.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string FormatTypeReference(ApiTypeReference reference, ZensicalEmitterOptions options) =>
        CrossLinkRouter.Format(reference, options);

    /// <summary>Renders a cross-reference cref UID by routing it through the same BCL/autoref/fallback rules as type references.</summary>
    /// <param name="cref">The cref UID.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    /// <returns>The rendered link.</returns>
    private static string FormatXref(string cref, ZensicalEmitterOptions options) =>
        cref is [_, ':', ..]
            ? CrossLinkRouter.Format(new(cref[CrefPrefixLength..], cref), options)
            : $"`{cref}`";

    /// <summary>Escapes text for a Markdown table.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The escaped text.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string TableEscape(string text) => ZensicalEmitterHelpers.EscapeTableCell(text);

    /// <summary>
    /// Builds the relative link from this member page back to its
    /// containing type's page. Most members sit one folder deep inside
    /// the type folder so a single <c>../</c> suffices, but member
    /// names that contain forward slashes (e.g. Avalonia's compiled-
    /// XAML helpers expose methods named <c>Build_/Themes/Index.axaml</c>)
    /// produce multi-folder file paths and need an extra <c>../</c>
    /// per slash.
    /// </summary>
    /// <param name="memberName">Raw (un-sanitised) member name -- slashes here become folder boundaries on disk.</param>
    /// <param name="typePagePath">Routed type-page path; only the filename portion is used.</param>
    /// <returns>The relative href to the type page.</returns>
    private static string BuildTypeBackLink(string memberName, string typePagePath)
    {
        var sanitised = ZensicalEmitterHelpers.MemberFileStem(memberName);
        var depth = 1;
        for (var i = 0; i < sanitised.Length; i++)
        {
            if (sanitised[i] is '/' or '\\')
            {
                depth++;
            }
        }

        var filename = Path.GetFileName(typePagePath);
        return string.Create(
            (depth * ParentDirectorySegmentLength) + filename.Length,
            (Depth: depth, Filename: filename),
            static (dest, state) =>
            {
                var written = 0;
                for (var i = 0; i < state.Depth; i++)
                {
                    dest[written] = '.';
                    written++;
                    dest[written] = '.';
                    written++;
                    dest[written] = '/';
                    written++;
                }

                state.Filename.AsSpan().CopyTo(dest[written..]);
            });
    }

    /// <summary>
    /// Constructs the default per-call <see cref="XmlDocToMarkdown"/> the
    /// converter-less Render overloads use -- wired with the
    /// <see cref="DefaultCrefResolver"/> so unrouted call sites still
    /// resolve crefs through the legacy <c>[name][uid]</c> autoref form.
    /// Production emit paths supply their own resolver-aware converter.
    /// </summary>
    /// <returns>A fresh converter; cheap, single-purpose, not cached.</returns>
    private static XmlDocToMarkdown BuildDefaultConverter() => new(DefaultCrefResolver.Instance);
}
