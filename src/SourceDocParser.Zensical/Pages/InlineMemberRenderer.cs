// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;
using System.Text;
using SourceDocParser.Model;
using SourceDocParser.XmlDoc;
using SourceDocParser.Zensical.Options;

namespace SourceDocParser.Zensical.Pages;

/// <summary>Renders member summary tables and inline member detail sections at configurable Markdown heading depths.</summary>
internal static class InlineMemberRenderer
{
    /// <summary>Maximum valid CommonMark ATX heading level.</summary>
    private const int MaxMarkdownHeadingLevel = 6;

    /// <summary>Initial pooled StringBuilder capacity when formatting collapsible member bodies.</summary>
    private const int CollapsibleBodyCapacity = 1024;

    /// <summary>Heading offset from the category heading to individual overload-group headings.</summary>
    private const int OverloadHeadingOffset = 2;

    /// <summary>Maximum length of a member-table summary before truncation.</summary>
    private const int SummaryMaxLength = 200;

    /// <summary>Minimum retained prefix before using a space-delimited summary cut.</summary>
    private const int MinimumSummaryWordBoundary = SummaryMaxLength / 2;

    /// <summary>Four-space indentation required inside Material <c>???</c> collapsible blocks.</summary>
    private const string DetailsBlockIndent = "    ";

    /// <summary>Maps an <see cref="ApiMemberKind"/> to its plural section heading and file stem.</summary>
    /// <param name="kind">Member category.</param>
    /// <returns>Plural category title.</returns>
    internal static string CategoryTitle(ApiMemberKind kind) => kind switch
    {
        ApiMemberKind.Constructor => "Constructors",
        ApiMemberKind.Property => "Properties",
        ApiMemberKind.Field => "Fields",
        ApiMemberKind.Method => "Methods",
        ApiMemberKind.Operator => "Operators",
        ApiMemberKind.Event => "Events",
        _ => "Members",
    };

    /// <summary>Renders all populated member categories inline on a type, namespace, or package page.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="containingType">Declaring API type.</param>
    /// <param name="membersByKind">Pre-grouped member categories.</param>
    /// <param name="memberScopePrefix">Scope prefix disambiguating members across multiple types on one page.</param>
    /// <param name="categoryHeadingLevel">Markdown heading level for category titles (for example <c>2</c> for <c>## Methods</c>).</param>
    /// <param name="scope">Page-scoped slug allocator, converter, and options.</param>
    internal static void AppendInlineCategories(
        StringBuilder sb,
        ApiType containingType,
        ApiMemberKindGroup[] membersByKind,
        string memberScopePrefix,
        int categoryHeadingLevel,
        in InlineRenderScope scope)
    {
        for (var k = 0; k < membersByKind.Length; k++)
        {
            AppendInlineCategory(
                sb,
                containingType,
                in membersByKind[k],
                memberScopePrefix,
                categoryHeadingLevel,
                in scope);
        }
    }

    /// <summary>Renders a summary table linking to <c>#slug</c> anchors plus the detailed overload groups for one category.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="containingType">Declaring API type.</param>
    /// <param name="category">Member category to render.</param>
    /// <param name="memberScopePrefix">Scope prefix disambiguating members across types.</param>
    /// <param name="categoryHeadingLevel">Markdown heading level for the category title; pass <c>0</c> when the caller already wrote the page title.</param>
    /// <param name="scope">Page-scoped slug allocator, converter, and options.</param>
    internal static void AppendInlineCategory(
        StringBuilder sb,
        ApiType containingType,
        in ApiMemberKindGroup category,
        string memberScopePrefix,
        int categoryHeadingLevel,
        in InlineRenderScope scope)
    {
        var groups = category.OverloadGroups;
        if (groups.Length == 0)
        {
            return;
        }

        var slugs = AllocateGroupSlugs(groups, scope.SlugBuilder, memberScopePrefix);
        if (categoryHeadingLevel > 0)
        {
            _ = sb.AppendLine();
            AppendHeadingHashes(sb, categoryHeadingLevel);
            _ = sb.AppendLine(CategoryTitle(category.Kind)).AppendLine();
        }

        AppendSummaryTableWithSlugs(sb, groups, slugs, targetPagePrefix: string.Empty, scope.Converter);

        var memberHeadingLevel = categoryHeadingLevel > 0 ? categoryHeadingLevel + 1 : OverloadHeadingOffset;
        for (var i = 0; i < groups.Length; i++)
        {
            AppendOverloadGroupDetail(
                sb,
                containingType,
                in groups[i],
                slugs[i],
                memberHeadingLevel,
                in scope);
        }
    }

    /// <summary>Appends a summary table whose rows link to <c>targetPagePrefix#slug</c> for each overload group.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="groups">Overload groups to list.</param>
    /// <param name="slugs">Pre-allocated anchor slugs matching <paramref name="groups"/> by index.</param>
    /// <param name="targetPagePrefix">Optional relative file path prefix (empty for in-page links).</param>
    /// <param name="converter">XML-to-Markdown converter.</param>
    internal static void AppendSummaryTableWithSlugs(
        StringBuilder sb,
        ApiMemberOverloadGroup[] groups,
        string[] slugs,
        string targetPagePrefix,
        XmlDocToMarkdown converter)
    {
        _ = sb.AppendLine("| Name | Summary |")
            .AppendLine("| ---- | ------- |");

        for (var i = 0; i < groups.Length; i++)
        {
            var first = groups[i].Overloads[0];
            var displayName = ZensicalEmitterHelpers.EscapeInlinePipes(first.Name);
            var staticPrefix = first.IsStatic ? "_static_ " : string.Empty;
            var summary = FormatOneLineSummary(converter.Convert(first.Documentation.Summary));

            _ = sb.Append("| ").Append(staticPrefix)
                .Append('[').Append(displayName).Append("](")
                .Append(targetPagePrefix).Append('#').Append(slugs[i]).Append(')')
                .Append(" | ").Append(summary).AppendLine(" |");
        }
    }

    /// <summary>Allocates one deterministic anchor slug per overload group in <paramref name="groups"/>.</summary>
    /// <param name="groups">Overload groups.</param>
    /// <param name="slugBuilder">Page-scoped slug allocator.</param>
    /// <param name="scopePrefix">Optional parent scope prefix.</param>
    /// <returns>Array of slugs aligned with <paramref name="groups"/>.</returns>
    internal static string[] AllocateGroupSlugs(
        ApiMemberOverloadGroup[] groups,
        AnchorSlugBuilder slugBuilder,
        string scopePrefix)
    {
        var slugs = new string[groups.Length];
        for (var i = 0; i < groups.Length; i++)
        {
            slugs[i] = slugBuilder.AllocateMember(scopePrefix, groups[i].Name);
        }

        return slugs;
    }

    /// <summary>Appends repeatable ATX heading hashes followed by a space, clamped to H6.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="level">Desired 1-based heading level.</param>
    internal static void AppendHeadingHashes(StringBuilder sb, int level)
    {
        var clamped = level > MaxMarkdownHeadingLevel ? MaxMarkdownHeadingLevel : level;
        for (var i = 0; i < clamped; i++)
        {
            _ = sb.Append('#');
        }

        _ = sb.Append(' ');
    }

    /// <summary>Formats a one-line table-escaped summary truncated near word boundaries.</summary>
    /// <param name="renderedSummary">Converted Markdown summary text.</param>
    /// <returns>Single-line table-safe summary.</returns>
    internal static string FormatOneLineSummary(string renderedSummary)
    {
        var oneLine = ZensicalEmitterHelpers.FirstParagraphAsSingleLine(renderedSummary);
        if (oneLine.Length > SummaryMaxLength)
        {
            var lastSpace = oneLine.LastIndexOf(' ', SummaryMaxLength - 1);
            oneLine = lastSpace > MinimumSummaryWordBoundary
                ? $"{oneLine[..lastSpace]}..."
                : $"{oneLine[..SummaryMaxLength]}...";
        }

        return ZensicalEmitterHelpers.EscapeTableCell(oneLine);
    }

    /// <summary>Renders one overload group's UID anchors, heading (or collapsible card), and per-overload bodies.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="containingType">Declaring API type.</param>
    /// <param name="group">Overload group to render.</param>
    /// <param name="slug">Assigned anchor slug.</param>
    /// <param name="headingLevel">ATX heading level for the group.</param>
    /// <param name="scope">Page-scoped converter and options.</param>
    private static void AppendOverloadGroupDetail(
        StringBuilder sb,
        ApiType containingType,
        in ApiMemberOverloadGroup group,
        string slug,
        int headingLevel,
        in InlineRenderScope scope)
    {
        _ = sb.AppendLine();
        var overloads = group.Overloads;
        for (var i = 0; i < overloads.Length; i++)
        {
            PageFrontmatter.AppendUidAnchorLine(sb, overloads[i].Uid);
        }

        var headingText = ZensicalMemberDisplayName.Heading(overloads[0], containingType);
        if (scope.Options.InlineMemberStyle == ZensicalInlineMemberStyle.Collapsible)
        {
            AppendCollapsibleGroup(sb, headingText, slug, overloads, scope.Converter, scope.Options);
            return;
        }

        AppendHeadingHashes(sb, headingLevel);
        _ = sb.Append(ZensicalEmitterHelpers.EscapeInlinePipes(headingText))
            .Append(" {#").Append(slug).AppendLine("}")
            .AppendLine();

        AppendExpandedOverloads(sb, overloads, headingLevel + 1, scope.Converter, scope.Options, boldOverloadLabels: false);
    }

    /// <summary>Renders single or numbered overloads directly into <paramref name="sb"/>.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="overloads">Overloads in the group.</param>
    /// <param name="overloadSubheadingLevel">ATX heading level for numbered overloads.</param>
    /// <param name="converter">XML-to-Markdown converter.</param>
    /// <param name="options">Emitter options.</param>
    /// <param name="boldOverloadLabels">True to label overloads with bold text instead of headings, for blocks nested under a heading that already sits at the deepest level.</param>
    private static void AppendExpandedOverloads(
        StringBuilder sb,
        ApiMember[] overloads,
        int overloadSubheadingLevel,
        XmlDocToMarkdown converter,
        ZensicalEmitterOptions options,
        bool boldOverloadLabels)
    {
        if (overloads.Length == 1)
        {
            MemberPageEmitter.AppendOverloadBody(sb, overloads[0], converter, options);
            return;
        }

        MemberPageEmitter.AppendOverloadSignaturesSummary(sb, overloads);
        for (var i = 0; i < overloads.Length; i++)
        {
            if (boldOverloadLabels)
            {
                _ = sb.Append("**").Append(i + 1).AppendLine(". Overload**").AppendLine();
            }
            else
            {
                AppendHeadingHashes(sb, overloadSubheadingLevel);
                _ = sb.Append(i + 1).AppendLine(". Overload").AppendLine();
            }

            MemberPageEmitter.AppendOverloadBody(sb, overloads[i], converter, options);
        }
    }

    /// <summary>Renders an overload group inside a Material <c>??? info</c> collapsible details block.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="headingText">Display title for the summary bar.</param>
    /// <param name="slug">Assigned anchor slug.</param>
    /// <param name="overloads">Overloads in the group.</param>
    /// <param name="converter">XML-to-Markdown converter.</param>
    /// <param name="options">Emitter options.</param>
    private static void AppendCollapsibleGroup(
        StringBuilder sb,
        string headingText,
        string slug,
        ApiMember[] overloads,
        XmlDocToMarkdown converter,
        ZensicalEmitterOptions options)
    {
        _ = sb.Append("[](){#").Append(slug).AppendLine("}")
            .Append("??? info \"").Append(EscapeDetailsTitle(headingText)).AppendLine("\"");

        using var bodyRental = PageBuilderPool.Rent(CollapsibleBodyCapacity);
        AppendExpandedOverloads(bodyRental.Builder, overloads, MaxMarkdownHeadingLevel, converter, options, boldOverloadLabels: true);
        AppendIndentedLines(sb, bodyRental.Builder.ToString());
        _ = sb.AppendLine();
    }

    /// <summary>Escapes double quotes in a Material admonition title string.</summary>
    /// <param name="title">Raw title text.</param>
    /// <returns>Escaped title text.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string EscapeDetailsTitle(string title) =>
        title.IndexOf('"') < 0 ? title : title.Replace("\"", "\\\"", StringComparison.Ordinal);

    /// <summary>Appends multi-line Markdown indented by four spaces so it nests inside a Material admonition.</summary>
    /// <param name="sb">Destination Markdown buffer.</param>
    /// <param name="content">Unindented Markdown block.</param>
    private static void AppendIndentedLines(StringBuilder sb, string content)
    {
        var remaining = content.AsSpan().TrimEnd();
        while (!remaining.IsEmpty)
        {
            var newlineIndex = remaining.IndexOf('\n');
            var line = newlineIndex < 0 ? remaining : remaining[..newlineIndex];
            if (!line.IsEmpty && line[^1] == '\r')
            {
                line = line[..^1];
            }

            if (line.IsEmpty)
            {
                _ = sb.AppendLine();
            }
            else
            {
                _ = sb.Append(DetailsBlockIndent).Append(line).AppendLine();
            }

            if (newlineIndex < 0)
            {
                break;
            }

            remaining = remaining[(newlineIndex + 1)..];
        }
    }
}
