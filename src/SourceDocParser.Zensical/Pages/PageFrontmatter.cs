// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;
using System.Text;
using SourceDocParser.Model;
using SourceDocParser.Zensical.Options;
using SourceDocParser.Zensical.Routing;

namespace SourceDocParser.Zensical.Pages;

/// <summary>
/// Builds the YAML frontmatter block that prefixes every emitted
/// page. Tags follow the <c>kind/{label}</c>,
/// <c>namespace/{ns}</c>, <c>assembly/{name}</c>,
/// <c>package/{folder}</c> convention so the Material/Zensical
/// tags plugin renders a usable index without per-site mapping.
/// The package tag is only emitted when it differs from the
/// assembly tag (i.e. a routing rule renamed it).
/// </summary>
internal static class PageFrontmatter
{
    /// <summary>Typical size of a page's frontmatter and primary anchor.</summary>
    private const int InitialCapacity = 192;

    /// <summary>Typical space required for each overload anchor.</summary>
    private const int OverloadAnchorCapacity = 32;

    /// <summary>YAML frontmatter delimiter line.</summary>
    private const string YamlDelimiter = "---";

    /// <summary>YAML tags key line.</summary>
    private const string TagsKeyLine = "tags:";

    /// <summary>YAML kind tag prefix.</summary>
    private const string KindTagPrefix = "  - kind/";

    /// <summary>YAML namespace tag prefix.</summary>
    private const string NamespaceTagPrefix = "  - namespace/";

    /// <summary>YAML package tag prefix.</summary>
    private const string PackageTagPrefix = "  - package/";

    /// <summary>Display label for the unnamed global namespace.</summary>
    private const string GlobalNamespaceLabel = "(global)";

    /// <summary>
    /// Renders the type-page frontmatter block for <paramref name="type"/>,
    /// terminated by the closing <c>---</c>, a hidden mkdocs-autorefs
    /// anchor for the type's UID, and a blank line.
    /// </summary>
    /// <param name="type">The type whose page is about to render.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    /// <returns>The frontmatter block plus the type's UID anchor.</returns>
    internal static string ForType(ApiType type, ZensicalEmitterOptions options)
    {
        var sb = new StringBuilder(capacity: InitialCapacity);
        _ = AppendForType(sb, type, options);
        return sb.ToString();
    }

    /// <summary>Same content as <see cref="ForType(ApiType, ZensicalEmitterOptions)"/> but appended to the caller's <paramref name="sb"/>.</summary>
    /// <param name="sb">Destination builder.</param>
    /// <param name="type">The type whose page is about to render.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    /// <returns>The same <paramref name="sb"/>, for chaining.</returns>
    internal static StringBuilder AppendForType(StringBuilder sb, ApiType type, ZensicalEmitterOptions options)
    {
        ArgumentNullException.ThrowIfNull(sb);
        ArgumentNullException.ThrowIfNull(type);
        var assembly = type.AssemblyName;
        var package = PackageRouter.ResolveFolder(assembly, options.PackageRouting) ?? assembly;
        var kind = KindLabel(type);
        var namespaceLabel = type.Namespace.Length > 0 ? type.Namespace : GlobalNamespaceLabel;

        AppendBlock(sb, kind: kind, namespaceLabel: namespaceLabel, assembly: assembly, package: package, isObsolete: type.IsObsolete, includeInSearch: options.IncludeInSearch);
        AppendUidAnchor(sb, type.Uid);
        AppendMemberUidAnchors(sb, type);
        _ = sb.AppendLine();
        return sb;
    }

    /// <summary>
    /// Renders the member-page frontmatter block, scoping the kind tag
    /// to the member's <see cref="ApiMemberKind"/>. Followed by hidden
    /// mkdocs-autorefs anchors -- one per overload -- so cross-references
    /// to specific overload UIDs resolve to this page.
    /// </summary>
    /// <param name="containingType">The declaring type.</param>
    /// <param name="member">The first overload in the group; supplies kind and obsolete state.</param>
    /// <param name="overloads">All overloads in the group; one anchor per overload UID.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    /// <returns>The frontmatter block plus a UID anchor per overload.</returns>
    internal static string ForMember(ApiType containingType, ApiMember member, ApiMember[] overloads, ZensicalEmitterOptions options)
    {
        ArgumentNullException.ThrowIfNull(overloads);
        var sb = new StringBuilder(capacity: InitialCapacity + (overloads.Length * OverloadAnchorCapacity));
        _ = AppendForMember(sb, containingType, member, overloads, options);
        return sb.ToString();
    }

    /// <summary>Same content as <see cref="ForMember(ApiType, ApiMember, ApiMember[], ZensicalEmitterOptions)"/> but appended to the caller's <paramref name="sb"/>.</summary>
    /// <param name="sb">Destination builder.</param>
    /// <param name="containingType">The declaring type.</param>
    /// <param name="member">The first overload in the group; supplies kind and obsolete state.</param>
    /// <param name="overloads">All overloads in the group; one anchor per overload UID.</param>
    /// <param name="options">Routing + cross-link tunables.</param>
    /// <returns>The same <paramref name="sb"/>, for chaining.</returns>
    internal static StringBuilder AppendForMember(StringBuilder sb, ApiType containingType, ApiMember member, ApiMember[] overloads, ZensicalEmitterOptions options)
    {
        ArgumentNullException.ThrowIfNull(sb);
        ArgumentNullException.ThrowIfNull(containingType);
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(overloads);
        var assembly = containingType.AssemblyName;
        var package = PackageRouter.ResolveFolder(assembly, options.PackageRouting) ?? assembly;
        var kind = MemberKindLabel(member.Kind);
        var namespaceLabel = containingType.Namespace.Length > 0 ? containingType.Namespace : GlobalNamespaceLabel;

        AppendBlock(sb, kind: kind, namespaceLabel: namespaceLabel, assembly: assembly, package: package, isObsolete: member.IsObsolete, includeInSearch: options.IncludeInSearch);
        for (var i = 0; i < overloads.Length; i++)
        {
            AppendUidAnchor(sb, overloads[i].Uid);
        }

        _ = sb.AppendLine();
        return sb;
    }

    /// <summary>Appends frontmatter for a member-category page (for example <c>Methods.md</c>) without top-of-page member anchors.</summary>
    /// <param name="sb">Destination builder.</param>
    /// <param name="containingType">Declaring type.</param>
    /// <param name="kind">Member category rendered on the page.</param>
    /// <param name="options">Emitter options.</param>
    /// <returns>The same <paramref name="sb"/>, for chaining.</returns>
    internal static StringBuilder AppendForMemberKind(StringBuilder sb, ApiType containingType, ApiMemberKind kind, ZensicalEmitterOptions options)
    {
        ArgumentNullException.ThrowIfNull(sb);
        ArgumentNullException.ThrowIfNull(containingType);
        ArgumentNullException.ThrowIfNull(options);
        var assembly = containingType.AssemblyName;
        var package = PackageRouter.ResolveFolder(assembly, options.PackageRouting) ?? assembly;
        var kindLabel = MemberKindLabel(kind);
        var namespaceLabel = containingType.Namespace.Length > 0 ? containingType.Namespace : GlobalNamespaceLabel;

        AppendBlock(sb, kind: kindLabel, namespaceLabel: namespaceLabel, assembly: assembly, package: package, isObsolete: containingType.IsObsolete, includeInSearch: options.IncludeInSearch);
        _ = sb.AppendLine();
        return sb;
    }

    /// <summary>Appends frontmatter for a consolidated namespace page.</summary>
    /// <param name="sb">Destination builder.</param>
    /// <param name="packageName">Logical package name.</param>
    /// <param name="namespaceDisplayName">Display namespace name.</param>
    /// <param name="options">Emitter options.</param>
    /// <returns>The same <paramref name="sb"/>, for chaining.</returns>
    internal static StringBuilder AppendForNamespace(StringBuilder sb, string packageName, string namespaceDisplayName, ZensicalEmitterOptions options)
    {
        ArgumentNullException.ThrowIfNull(sb);
        ArgumentNullException.ThrowIfNull(packageName);
        ArgumentNullException.ThrowIfNull(namespaceDisplayName);
        ArgumentNullException.ThrowIfNull(options);

        _ = sb.AppendLine(YamlDelimiter)
            .AppendLine(TagsKeyLine)
            .Append(KindTagPrefix).AppendLine("namespace")
            .Append(NamespaceTagPrefix).AppendLine(namespaceDisplayName)
            .Append(PackageTagPrefix).AppendLine(packageName);

        AppendSearchExclusionIfNeeded(sb, options.IncludeInSearch);
        _ = sb.AppendLine(YamlDelimiter).AppendLine();
        return sb;
    }

    /// <summary>Appends frontmatter for a consolidated single-page package reference.</summary>
    /// <param name="sb">Destination builder.</param>
    /// <param name="packageName">Logical package name.</param>
    /// <param name="options">Emitter options.</param>
    /// <returns>The same <paramref name="sb"/>, for chaining.</returns>
    internal static StringBuilder AppendForPackage(StringBuilder sb, string packageName, ZensicalEmitterOptions options)
    {
        ArgumentNullException.ThrowIfNull(sb);
        ArgumentNullException.ThrowIfNull(packageName);
        ArgumentNullException.ThrowIfNull(options);

        _ = sb.AppendLine(YamlDelimiter)
            .AppendLine(TagsKeyLine)
            .Append(KindTagPrefix).AppendLine("package")
            .Append(PackageTagPrefix).AppendLine(packageName);

        AppendSearchExclusionIfNeeded(sb, options.IncludeInSearch);
        _ = sb.AppendLine(YamlDelimiter).AppendLine();
        return sb;
    }

    /// <summary>Appends a hidden mkdocs-autorefs anchor line for <paramref name="uid"/> when non-empty.</summary>
    /// <param name="sb">Destination builder.</param>
    /// <param name="uid">Symbol UID to register.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void AppendUidAnchorLine(StringBuilder sb, string? uid) => AppendUidAnchor(sb, uid);

    /// <summary>Appends the frontmatter YAML for the supplied tag values to <paramref name="sb"/>.</summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="kind">Short kind label (e.g. class, struct, method).</param>
    /// <param name="namespaceLabel">Namespace (or "(global)").</param>
    /// <param name="assembly">Assembly name.</param>
    /// <param name="package">Package folder name.</param>
    /// <param name="isObsolete">Whether to emit the <c>obsolete</c> tag.</param>
    /// <param name="includeInSearch">When <see langword="false"/>, append a <c>search.exclude: true</c> block.</param>
    private static void AppendBlock(StringBuilder sb, string kind, string namespaceLabel, string assembly, string package, bool isObsolete, bool includeInSearch)
    {
        _ = sb.AppendLine(YamlDelimiter)
            .AppendLine(TagsKeyLine)
            .Append(KindTagPrefix).AppendLine(kind)
            .Append(NamespaceTagPrefix).AppendLine(namespaceLabel)
            .Append("  - assembly/").AppendLine(assembly);

        if (!string.Equals(package, assembly, StringComparison.Ordinal))
        {
            _ = sb.Append(PackageTagPrefix).AppendLine(package);
        }

        if (isObsolete)
        {
            _ = sb.AppendLine("  - obsolete");
        }

        AppendSearchExclusionIfNeeded(sb, includeInSearch);
        _ = sb.AppendLine(YamlDelimiter);
    }

    /// <summary>Appends the <c>search.exclude: true</c> frontmatter block when search indexing is disabled.</summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="includeInSearch">Whether search indexing is enabled.</param>
    private static void AppendSearchExclusionIfNeeded(StringBuilder sb, bool includeInSearch)
    {
        if (includeInSearch)
        {
            return;
        }

        _ = sb.AppendLine("search:")
            .AppendLine("  exclude: true");
    }

    /// <summary>Appends a hidden mkdocs-autorefs anchor for <paramref name="uid"/>.</summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="uid">The UID to register as an anchor.</param>
    private static void AppendUidAnchor(StringBuilder sb, string? uid)
    {
        if (uid is not { Length: > 0 })
        {
            return;
        }

        _ = sb.Append("[](){#").Append(UidNormaliser.ToAutorefId(uid)).AppendLine("}");
    }

    /// <summary>Appends hidden anchors for enum values whose owning enum page displays them inline.</summary>
    /// <param name="sb">Destination buffer.</param>
    /// <param name="type">The owning type.</param>
    private static void AppendMemberUidAnchors(StringBuilder sb, ApiType type)
    {
        if (type is not ApiEnumType { Values: var values })
        {
            return;
        }

        for (var i = 0; i < values.Length; i++)
        {
            AppendUidAnchor(sb, values[i].Uid);
        }
    }

    /// <summary>Maps an <see cref="ApiType"/> to its short kind label.</summary>
    /// <param name="type">The type to label.</param>
    /// <returns>The short kind label.</returns>
    private static string KindLabel(ApiType type) => type switch
    {
        ApiObjectType { Kind: ApiObjectKind.Struct } => "struct",
        ApiObjectType { Kind: ApiObjectKind.Interface } => "interface",
        ApiObjectType { Kind: ApiObjectKind.Record } => "record",
        ApiObjectType { Kind: ApiObjectKind.RecordStruct } => "record-struct",
        ApiObjectType => "class",
        ApiEnumType => "enum",
        ApiDelegateType => "delegate",
        _ => "union",
    };

    /// <summary>Maps an <see cref="ApiMemberKind"/> to its short tag label.</summary>
    /// <param name="kind">The member kind.</param>
    /// <returns>The short kind label.</returns>
    private static string MemberKindLabel(ApiMemberKind kind) => kind switch
    {
        ApiMemberKind.Constructor => "constructor",
        ApiMemberKind.Property => "property",
        ApiMemberKind.Field => "field",
        ApiMemberKind.Method => "method",
        ApiMemberKind.Operator => "operator",
        ApiMemberKind.Event => "event",
        ApiMemberKind.EnumValue => "enum-value",
        _ => "member",
    };
}
