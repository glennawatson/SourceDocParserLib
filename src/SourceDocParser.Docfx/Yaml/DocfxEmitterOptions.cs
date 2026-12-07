// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using SourceDocParser.Model;

namespace SourceDocParser.Docfx.Yaml;

/// <summary>Configures scoping, obsoletion filtering, and namespace-page emission for <see cref="DocfxYamlEmitter"/>.</summary>
/// <param name="PackageRules">Ordered assembly-prefix rules scoping which assemblies receive ManagedReference YAML pages.</param>
[System.Diagnostics.DebuggerDisplay("DocfxEmitterOptions: {PackageRules.Length} rule(s), EmitNamespacePages={EmitNamespacePages}")]
public sealed record DocfxEmitterOptions(AssemblyPackageRule[] PackageRules)
{
    /// <summary>Gets the default Docfx emitter options: all walked assemblies included, namespace pages enabled.</summary>
    public static DocfxEmitterOptions Default { get; } = new([]);

    /// <summary>Gets a value indicating whether <c>[Obsolete]</c> types and members are omitted from YAML output.</summary>
    public bool ExcludeObsolete { get; init; }

    /// <summary>Gets a value indicating whether per-namespace <c>Namespace.yml</c> files are emitted alongside type pages.</summary>
    public bool EmitNamespacePages { get; init; } = true;

    /// <summary>Projects the emitter's settings onto core <see cref="MetadataGroupingOptions"/>.</summary>
    /// <param name="inheritedObjectMemberUids">Docfx bare-name <see cref="object"/> member UIDs.</param>
    /// <returns>The matching core grouping options.</returns>
    internal MetadataGroupingOptions ToGroupingOptions(string[] inheritedObjectMemberUids) =>
        new(PackageRules) { ExcludeObsolete = ExcludeObsolete, InheritedObjectMemberUids = inheritedObjectMemberUids };
}
