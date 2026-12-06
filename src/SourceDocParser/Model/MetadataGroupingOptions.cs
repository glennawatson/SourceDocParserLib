// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

namespace SourceDocParser.Model;

/// <summary>Controls how an <see cref="IMetadataGrouper"/> filters, scopes, and indexes canonical API metadata.</summary>
/// <param name="PackageRules">
/// Ordered assembly-to-package rules. When empty, every assembly maps to a package group of the same name;
/// when populated, types from non-matching assemblies are excluded from the grouped output.
/// </param>
[System.Diagnostics.DebuggerDisplay("MetadataGroupingOptions: {PackageRules.Length} rule(s)")]
public sealed record MetadataGroupingOptions(AssemblyPackageRule[] PackageRules)
{
    /// <summary>Gets the default grouping configuration: no package filtering, compiler artefacts excluded, obsolete APIs retained.</summary>
    public static MetadataGroupingOptions Default { get; } = new([]);

    /// <summary>Gets a value indicating whether compiler-generated types and members are excluded.</summary>
    public bool ExcludeCompilerGenerated { get; init; } = true;

    /// <summary>Gets a value indicating whether symbols marked <c>[Obsolete]</c> are excluded from grouped output.</summary>
    public bool ExcludeObsolete { get; init; }

    /// <summary>Gets the emitter-specific baseline <see cref="object"/> member UIDs folded into inherited-member indexes.</summary>
    public string[] InheritedObjectMemberUids { get; init; } = [];
}
