// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using SourceDocParser.Model;
using SourceDocParser.Zensical.Routing;

namespace SourceDocParser.Zensical.Options;

/// <summary>
/// Represents configuration options for the Zensical Emitter, which is responsible
/// for generating documentation pages based on specific routing and structural rules.
/// </summary>
/// <param name="PackageRouting">Per-package folder-routing rules (assembly prefix to folder name).</param>
/// <param name="MicrosoftLearnBaseUrl">Base URL used to mint Microsoft Learn cross-links for un-walked BCL types.</param>
/// <param name="IncludeInSearch">
/// When <see langword="true"/> (the default), emitted pages participate in
/// Zensical's client-side search index. When <see langword="false"/>, the
/// frontmatter of every type/member page carries a
/// <c>search.exclude: true</c> block so the API tree is omitted from the
/// search index -- useful when API docs are sprawling and would otherwise
/// drown out the hand-written guides.
/// </param>
[System.Diagnostics.DebuggerDisplay("ZensicalEmitterOptions: {Layout}, MaxPages={MaxPages}")]
public sealed record ZensicalEmitterOptions(
    PackageRoutingRule[] PackageRouting,
    string MicrosoftLearnBaseUrl = ZensicalEmitterOptions.MicrosoftLearnApiRoot,
    bool IncludeInSearch = true)
{
    /// <summary>Canonical Microsoft Learn .NET API root used by optional arguments.</summary>
    private const string MicrosoftLearnApiRoot = "https://learn.microsoft.com/dotnet/api/";

    /// <summary>Gets the canonical Microsoft Learn .NET API root.</summary>
    public static string DefaultMicrosoftLearnBaseUrl => MicrosoftLearnApiRoot;

    /// <summary>Gets the legacy default: per-member pages, no per-package routing, no override URLs.</summary>
    public static ZensicalEmitterOptions Default { get; } = new([]);

    /// <summary>Gets the page-splitting layout used to emit API pages. Defaults to <see cref="ZensicalPageLayout.MemberPages"/>.</summary>
    public ZensicalPageLayout Layout { get; init; } = ZensicalPageLayout.MemberPages;

    /// <summary>Gets the presentation style for members rendered inline on type, category, namespace, or package pages.</summary>
    public ZensicalInlineMemberStyle InlineMemberStyle { get; init; } = ZensicalInlineMemberStyle.Expanded;

    /// <summary>
    /// Gets the minimum distinct member-group count required on a type before <see cref="ZensicalPageLayout.MemberPages"/>
    /// or <see cref="ZensicalPageLayout.MemberKindPages"/> splits its members onto separate subpages. Types below this
    /// threshold inline their members on the type page. Defaults to <c>0</c> (always split when members exist).
    /// </summary>
    public int MinimumMembersForSeparatePages { get; init; }

    /// <summary>
    /// Gets an optional upper bound on total emitted pages (for example <c>10000</c>). When set and exceeded by
    /// <see cref="Layout"/>, <see cref="ZensicalPagePlanner"/> steps to the richest layout that fits within the budget.
    /// </summary>
    public int? MaxPages { get; init; }

    /// <summary>Gets a value indicating whether types and members marked <c>[Obsolete]</c> are omitted from output.</summary>
    public bool ExcludeObsolete { get; init; }

    /// <summary>Gets a value indicating whether Mermaid class-hierarchy diagrams are emitted on documented types.</summary>
    public bool IncludeHierarchyDiagrams { get; init; } = true;

    /// <summary>
    /// Gets the cref resolver used by the cross-link router. Defaults
    /// to <see cref="DefaultCrefResolver.Instance"/>; the documentation
    /// emitter swaps in a <see cref="ZensicalCrefResolver"/> bound to
    /// the actual emitted UID set at the start of each emit run, so
    /// references to walked types resolve as autoref links and
    /// references to un-walked content fall through cleanly.
    /// </summary>
    internal ICrefResolver Resolver { get; init; } = DefaultCrefResolver.Instance;

    /// <summary>Projects the emitter's routing and filter settings onto core <see cref="MetadataGroupingOptions"/>.</summary>
    /// <param name="inheritedObjectMemberUids">Baseline <see cref="object"/> member UIDs for catalog index construction.</param>
    /// <returns>The matching core grouping options.</returns>
    internal MetadataGroupingOptions ToGroupingOptions(string[] inheritedObjectMemberUids)
    {
        var rules = PackageRouting;
        AssemblyPackageRule[] coreRules;
        if (rules.Length == 0)
        {
            coreRules = [];
        }
        else
        {
            coreRules = new AssemblyPackageRule[rules.Length];
            for (var i = 0; i < rules.Length; i++)
            {
                coreRules[i] = new(rules[i].FolderName, rules[i].AssemblyPrefix);
            }
        }

        return new(coreRules) { ExcludeObsolete = ExcludeObsolete, InheritedObjectMemberUids = inheritedObjectMemberUids };
    }
}
