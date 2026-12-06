// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SourceDocParser.Merge;
using SourceDocParser.Model;

namespace SourceDocParser;

/// <summary>
/// Default <see cref="IMetadataGrouper"/> that merges per-TFM catalogs, applies package routing and symbol
/// filters, builds the package/namespace/type/member hierarchy, and computes catalog-wide cross-reference indexes.
/// </summary>
[System.Diagnostics.DebuggerDisplay("MetadataGrouper")]
public sealed class MetadataGrouper : IMetadataGrouper
{
    /// <summary>Display label assigned to types declared in the global namespace.</summary>
    private const string GlobalNamespaceDisplay = "(global)";

    /// <summary>Upper bound on distinct <see cref="ApiMemberKind"/> categories bucketed on an object or union type.</summary>
    private const int MemberCategoryCapacity = 6;

    /// <summary>Initial capacity for per-package dependency graph selection.</summary>
    private const int InitialPackageGraphCapacity = 8;

    /// <summary>Estimated average documented UIDs per canonical type used to pre-size the UID set.</summary>
    private const int EstimatedUidsPerType = 4;

    /// <summary>Gets the shared stateless grouper instance.</summary>
    public static MetadataGrouper Instance { get; } = new();

    /// <summary>Gets the ordered member kinds matching conventional .NET documentation ordering.</summary>
    private static ReadOnlySpan<ApiMemberKind> OrderedMemberKinds =>
    [
        ApiMemberKind.Constructor,
        ApiMemberKind.Property,
        ApiMemberKind.Field,
        ApiMemberKind.Method,
        ApiMemberKind.Operator,
        ApiMemberKind.Event,
    ];

    /// <summary>
    /// Resolves the logical package name for <paramref name="assemblyName"/> against <paramref name="rules"/>.
    /// Returns <paramref name="assemblyName"/> when <paramref name="rules"/> is empty, or <see langword="null"/>
    /// when rules are configured and none match.
    /// </summary>
    /// <param name="assemblyName">Assembly identity without file extension.</param>
    /// <param name="rules">Ordered prefix-matching package rules.</param>
    /// <returns>The resolved package name, or <see langword="null"/> when filtered out.</returns>
    public static string? ResolvePackageName(string assemblyName, AssemblyPackageRule[] rules)
    {
        ArgumentNullException.ThrowIfNull(assemblyName);
        ArgumentNullException.ThrowIfNull(rules);

        if (rules.Length == 0)
        {
            return assemblyName;
        }

        for (var i = 0; i < rules.Length; i++)
        {
            var rule = rules[i];
            if (MatchesAssemblyPrefix(assemblyName, rule.AssemblyPrefix))
            {
                return rule.PackageName;
            }
        }

        return null;
    }

    /// <summary>Tests whether <paramref name="assemblyName"/> matches <paramref name="prefix"/> exactly or with a dot boundary.</summary>
    /// <param name="assemblyName">Candidate assembly name.</param>
    /// <param name="prefix">Rule prefix.</param>
    /// <returns><see langword="true"/> on exact or dot-prefixed match; otherwise, <see langword="false"/>.</returns>
    public static bool MatchesAssemblyPrefix(string assemblyName, string prefix)
    {
        ArgumentNullException.ThrowIfNull(assemblyName);
        ArgumentNullException.ThrowIfNull(prefix);

        if (prefix.Length == 0)
        {
            return false;
        }

        if (assemblyName.Equals(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return assemblyName.Length > prefix.Length
            && assemblyName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && assemblyName[prefix.Length] == '.';
    }

    /// <inheritdoc />
    public GroupedApiMetadata Group(MetadataReadResult readResult, MetadataGroupingOptions options)
    {
        ArgumentNullException.ThrowIfNull(readResult);
        ArgumentNullException.ThrowIfNull(options);
        return Group(readResult.Catalogs, readResult.Packages, options);
    }

    /// <inheritdoc />
    public GroupedApiMetadata Group(ApiCatalog[] catalogs, ApiPackageGraph[] packages, MetadataGroupingOptions options)
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(options);

        var merged = TypeMerger.MergeCatalogs(catalogs);
        return GroupInternal(merged, packages, options);
    }

    /// <inheritdoc />
    public GroupedApiMetadata Group(ApiType[] canonicalTypes, ApiPackageGraph[] packages, MetadataGroupingOptions options)
    {
        ArgumentNullException.ThrowIfNull(canonicalTypes);
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(options);

        return GroupInternal(canonicalTypes, packages, options);
    }

    /// <summary>Executes filtering, member bucketing, package/namespace tree assembly, and catalog indexing.</summary>
    /// <param name="canonicalTypes">Merged canonical API types.</param>
    /// <param name="packages">Resolved package dependency graphs.</param>
    /// <param name="options">Grouping and filtering rules.</param>
    /// <returns>The immutable grouped metadata graph.</returns>
    internal static GroupedApiMetadata GroupInternal(
        ApiType[] canonicalTypes,
        ApiPackageGraph[] packages,
        MetadataGroupingOptions options)
    {
        if (canonicalTypes.Length == 0)
        {
            return GroupedApiMetadata.Empty with { PackageGraphs = packages };
        }

        List<ApiType> includedList = [with(canonicalTypes.Length)];
        HashSet<string> documentedUids = [with(canonicalTypes.Length * EstimatedUidsPerType, StringComparer.Ordinal)];
        Dictionary<string, Dictionary<string, List<SortableTypeGroup>>> byPackage = [with(StringComparer.Ordinal)];

        for (var i = 0; i < canonicalTypes.Length; i++)
        {
            var rawType = canonicalTypes[i];
            if (ShouldSkipType(rawType, options, out var packageName))
            {
                continue;
            }

            var preparedType = FilterTypeMembers(rawType, options, out var overloadGroups, out var membersByKind);
            includedList.Add(preparedType);
            RecordDocumentedUids(preparedType, overloadGroups, documentedUids);

            var typeGroup = new ApiTypeGroup(preparedType, packageName!, membersByKind, overloadGroups);
            var namespaceDisplay = preparedType.Namespace.Length > 0 ? preparedType.Namespace : GlobalNamespaceDisplay;

            ref var byNamespace = ref CollectionsMarshal.GetValueRefOrAddDefault(byPackage, packageName!, out _);
            byNamespace ??= [with(StringComparer.Ordinal)];
            ref var typeBucket = ref CollectionsMarshal.GetValueRefOrAddDefault(byNamespace, namespaceDisplay, out _);
            typeBucket ??= [];
            typeBucket.Add(new(FormatDisplaySortKey(preparedType.Name, preparedType.Arity), typeGroup));
        }

        ApiType[] includedTypes = [.. includedList];
        var indexSourceTypes = options.ExcludeObsolete ? FilterNonObsoleteTypes(canonicalTypes) : canonicalTypes;
        var indexes = CatalogIndexes.Build(indexSourceTypes, options.InheritedObjectMemberUids);
        var packageGroups = MaterialisePackages(byPackage, packages, options.PackageRules);

        return new(
            CanonicalTypes: canonicalTypes,
            IncludedTypes: includedTypes,
            Packages: packageGroups,
            PackageGraphs: packages,
            Indexes: indexes,
            DocumentedUids: documentedUids);
    }

    /// <summary>Determines whether <paramref name="type"/> is excluded by routing, compiler-generated, or obsoletion rules.</summary>
    /// <param name="type">Candidate canonical type.</param>
    /// <param name="options">Active grouping options.</param>
    /// <param name="packageName">Resolved logical package name when retained.</param>
    /// <returns><see langword="true"/> when the type should be skipped; otherwise, <see langword="false"/>.</returns>
    internal static bool ShouldSkipType(ApiType type, MetadataGroupingOptions options, out string? packageName)
    {
        packageName = ResolvePackageName(type.AssemblyName, options.PackageRules);
        if (packageName is null)
        {
            return true;
        }

        if (options.ExcludeCompilerGenerated && IsCompilerGeneratedName(type.Name))
        {
            return true;
        }

        return options.ExcludeObsolete && type.IsObsolete;
    }

    /// <summary>Filters a type's members and buckets surviving members by overload name and by <see cref="ApiMemberKind"/>.</summary>
    /// <param name="type">Type whose members to filter and bucket.</param>
    /// <param name="options">Active grouping options.</param>
    /// <param name="overloadGroups">Resulting distinct-name overload groups.</param>
    /// <param name="membersByKind">Resulting kind-grouped overload buckets.</param>
    /// <returns>The original type, or a copy with excluded members stripped when obsoletion filtering removed members.</returns>
    internal static ApiType FilterTypeMembers(
        ApiType type,
        MetadataGroupingOptions options,
        out ApiMemberOverloadGroup[] overloadGroups,
        out ApiMemberKindGroup[] membersByKind)
    {
        var rawMembers = GetDeclarativeMembers(type);
        if (rawMembers is null || rawMembers.Length == 0)
        {
            overloadGroups = [];
            membersByKind = [];
            return type;
        }

        var activeMembers = rawMembers;
        var updatedType = type;
        if (options.ExcludeObsolete)
        {
            updatedType = StripObsoleteFromType(type, rawMembers, out activeMembers);
        }

        overloadGroups = BucketOverloadGroups(activeMembers, options.ExcludeCompilerGenerated);
        membersByKind = BuildMembersByKind(overloadGroups);
        return updatedType;
    }

    /// <summary>Extracts the member array for object or union types, or <see langword="null"/> for enum and delegate types.</summary>
    /// <param name="type">Candidate API type.</param>
    /// <returns>The declared member array when applicable.</returns>
    internal static ApiMember[]? GetDeclarativeMembers(ApiType type) => type switch
    {
        ApiObjectType o => o.Members,
        ApiUnionType u => u.Members,
        _ => null,
    };

    /// <summary>Strips obsolete members from <paramref name="type"/> when present, returning the retained member array.</summary>
    /// <param name="type">Owning object or union type.</param>
    /// <param name="rawMembers">Original member array.</param>
    /// <param name="retainedMembers">Surviving non-obsolete member array.</param>
    /// <returns>Original type if unchanged; otherwise a copy with obsolete members removed.</returns>
    internal static ApiType StripObsoleteFromType(ApiType type, ApiMember[] rawMembers, out ApiMember[] retainedMembers)
    {
        List<ApiMember>? kept = null;
        for (var i = 0; i < rawMembers.Length; i++)
        {
            if (!rawMembers[i].IsObsolete)
            {
                kept?.Add(rawMembers[i]);
                continue;
            }

            if (kept is not null)
            {
                continue;
            }

            kept = [with(rawMembers.Length)];
            for (var j = 0; j < i; j++)
            {
                kept.Add(rawMembers[j]);
            }
        }

        if (kept is null)
        {
            retainedMembers = rawMembers;
            return type;
        }

        retainedMembers = [.. kept];
        return type is ApiObjectType o
            ? o with { Members = retainedMembers }
            : ((ApiUnionType)type) with { Members = retainedMembers };
    }

    /// <summary>Buckets members by shared metadata name in declaration order.</summary>
    /// <param name="members">Members to bucket.</param>
    /// <param name="excludeCompilerGenerated">Whether angle-bracketed member names are excluded.</param>
    /// <returns>Distinct-name overload groups.</returns>
    internal static ApiMemberOverloadGroup[] BucketOverloadGroups(ApiMember[] members, bool excludeCompilerGenerated)
    {
        if (members.Length == 0)
        {
            return [];
        }

        Dictionary<string, int> indexByName = [with(members.Length, StringComparer.Ordinal)];
        List<(string Name, ApiMemberKind Kind, List<ApiMember> Members)> buckets = [with(members.Length)];

        for (var i = 0; i < members.Length; i++)
        {
            var member = members[i];
            if (excludeCompilerGenerated && IsCompilerGeneratedName(member.Name))
            {
                continue;
            }

            if (!indexByName.TryGetValue(member.Name, out var bucketIndex))
            {
                indexByName[member.Name] = buckets.Count;
                buckets.Add((member.Name, member.Kind, [member]));
                continue;
            }

            buckets[bucketIndex].Members.Add(member);
        }

        var groups = new ApiMemberOverloadGroup[buckets.Count];
        for (var i = 0; i < buckets.Count; i++)
        {
            var entry = buckets[i];
            groups[i] = new(entry.Name, entry.Kind, [.. entry.Members]);
        }

        return groups;
    }

    /// <summary>Organizes overload groups into <see cref="ApiMemberKindGroup"/> buckets in conventional .NET order.</summary>
    /// <param name="overloadGroups">Overload groups on a single type.</param>
    /// <returns>Populated kind groups in display order.</returns>
    internal static ApiMemberKindGroup[] BuildMembersByKind(ApiMemberOverloadGroup[] overloadGroups)
    {
        if (overloadGroups.Length == 0)
        {
            return [];
        }

        Dictionary<ApiMemberKind, List<ApiMemberOverloadGroup>> byKind = [with(MemberCategoryCapacity)];
        for (var i = 0; i < overloadGroups.Length; i++)
        {
            var group = overloadGroups[i];
            ref var bucket = ref CollectionsMarshal.GetValueRefOrAddDefault(byKind, group.Kind, out _);
            bucket ??= [];
            bucket.Add(group);
        }

        var orderedKinds = OrderedMemberKinds;
        List<ApiMemberKindGroup> result = [with(byKind.Count)];
        for (var k = 0; k < orderedKinds.Length; k++)
        {
            var kind = orderedKinds[k];
            if (!byKind.TryGetValue(kind, out var list))
            {
                continue;
            }

            result.Add(new(kind, [.. list]));
        }

        return [.. result];
    }

    /// <summary>Records the UIDs of a surviving type and its documented members or enum values.</summary>
    /// <param name="type">Surviving canonical type.</param>
    /// <param name="overloadGroups">Surviving member overload groups on <paramref name="type"/>.</param>
    /// <param name="documentedUids">Accumulator set.</param>
    internal static void RecordDocumentedUids(
        ApiType type,
        ApiMemberOverloadGroup[] overloadGroups,
        HashSet<string> documentedUids)
    {
        if (type.Uid.Length > 0)
        {
            _ = documentedUids.Add(type.Uid);
        }

        for (var g = 0; g < overloadGroups.Length; g++)
        {
            var overloads = overloadGroups[g].Overloads;
            for (var m = 0; m < overloads.Length; m++)
            {
                if (overloads[m].Uid.Length > 0)
                {
                    _ = documentedUids.Add(overloads[m].Uid);
                }
            }
        }

        if (type is not ApiEnumType { Values: var values })
        {
            return;
        }

        for (var v = 0; v < values.Length; v++)
        {
            if (values[v].Uid.Length > 0)
            {
                _ = documentedUids.Add(values[v].Uid);
            }
        }
    }

    /// <summary>Removes obsolete types and obsolete members before building catalog indexes when <c>ExcludeObsolete</c> is active.</summary>
    /// <param name="types">Canonical types.</param>
    /// <returns>Filtered canonical types.</returns>
    internal static ApiType[] FilterNonObsoleteTypes(ApiType[] types)
    {
        List<ApiType> kept = [with(types.Length)];
        for (var i = 0; i < types.Length; i++)
        {
            var type = types[i];
            if (type.IsObsolete)
            {
                continue;
            }

            if (type is ApiObjectType obj)
            {
                kept.Add((ApiObjectType)StripObsoleteFromType(obj, obj.Members, out _));
                continue;
            }

            kept.Add(type);
        }

        return [.. kept];
    }

    /// <summary>Sorts package, namespace, and type buckets into immutable arrays.</summary>
    /// <param name="byPackage">Accumulated package/namespace/type buckets.</param>
    /// <param name="allGraphs">All resolved package dependency graphs.</param>
    /// <param name="rules">Active package routing rules.</param>
    /// <returns>Sorted package groups.</returns>
    internal static ApiPackageGroup[] MaterialisePackages(
        Dictionary<string, Dictionary<string, List<SortableTypeGroup>>> byPackage,
        ApiPackageGraph[] allGraphs,
        AssemblyPackageRule[] rules)
    {
        if (byPackage.Count is 0)
        {
            return [];
        }

        var packageKeys = new string[byPackage.Count];
        byPackage.Keys.CopyTo(packageKeys, 0);
        Array.Sort(packageKeys, StringComparer.Ordinal);

        var packages = new ApiPackageGroup[packageKeys.Length];
        for (var p = 0; p < packageKeys.Length; p++)
        {
            var packageName = packageKeys[p];
            var namespaces = MaterialiseNamespaces(packageName, byPackage[packageName]);
            var graphs = SelectPackageGraphs(packageName, allGraphs, rules);
            packages[p] = new(packageName, namespaces, graphs);
        }

        return packages;
    }

    /// <summary>Sorts namespace buckets and their contained types for a single package.</summary>
    /// <param name="packageName">Owning logical package name.</param>
    /// <param name="byNamespace">Namespace buckets keyed by display name.</param>
    /// <returns>Sorted namespace groups.</returns>
    internal static ApiNamespaceGroup[] MaterialiseNamespaces(
        string packageName,
        Dictionary<string, List<SortableTypeGroup>> byNamespace)
    {
        var namespaceKeys = new string[byNamespace.Count];
        byNamespace.Keys.CopyTo(namespaceKeys, 0);
        Array.Sort(namespaceKeys, StringComparer.Ordinal);

        var namespaces = new ApiNamespaceGroup[namespaceKeys.Length];
        for (var n = 0; n < namespaceKeys.Length; n++)
        {
            var displayKey = namespaceKeys[n];
            var bucket = byNamespace[displayKey];
            bucket.Sort(SortableTypeGroupComparer.DefaultComparer);

            var types = new ApiTypeGroup[bucket.Count];
            for (var t = 0; t < bucket.Count; t++)
            {
                types[t] = bucket[t].Group;
            }

            var rawNamespace = string.Equals(displayKey, GlobalNamespaceDisplay, StringComparison.Ordinal)
                ? string.Empty
                : displayKey;
            namespaces[n] = new(rawNamespace, displayKey, packageName, types);
        }

        return namespaces;
    }

    /// <summary>Selects the <see cref="ApiPackageGraph"/> entries whose assemblies map to <paramref name="packageName"/>.</summary>
    /// <param name="packageName">Logical package name.</param>
    /// <param name="allGraphs">All resolved package dependency graphs.</param>
    /// <param name="rules">Active package routing rules.</param>
    /// <returns>Matching graphs sorted ordinally by target framework.</returns>
    internal static ApiPackageGraph[] SelectPackageGraphs(
        string packageName,
        ApiPackageGraph[] allGraphs,
        AssemblyPackageRule[] rules)
    {
        if (allGraphs.Length == 0)
        {
            return [];
        }

        List<ApiPackageGraph> selected = [with(InitialPackageGraphCapacity)];
        for (var i = 0; i < allGraphs.Length; i++)
        {
            var graph = allGraphs[i];
            if (!BelongsToPackage(packageName, graph, rules))
            {
                continue;
            }

            selected.Add(graph);
        }

        selected.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.TargetFramework, right.TargetFramework));
        return [.. selected];
    }

    /// <summary>Checks whether any assembly in <paramref name="graph"/> resolves to <paramref name="packageName"/>.</summary>
    /// <param name="packageName">Target package name.</param>
    /// <param name="graph">Candidate package dependency graph.</param>
    /// <param name="rules">Active package routing rules.</param>
    /// <returns><see langword="true"/> when the graph belongs to the package; otherwise, <see langword="false"/>.</returns>
    internal static bool BelongsToPackage(string packageName, ApiPackageGraph graph, AssemblyPackageRule[] rules)
    {
        for (var i = 0; i < graph.AssemblyNames.Length; i++)
        {
            if (string.Equals(ResolvePackageName(graph.AssemblyNames[i], rules), packageName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Tests whether a metadata symbol name carries compiler-generated angle brackets.</summary>
    /// <param name="name">Metadata symbol name.</param>
    /// <returns><see langword="true"/> when the name contains angle brackets; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsCompilerGeneratedName(string name) =>
        name.AsSpan().IndexOfAny('<', '>') >= 0;

    /// <summary>Builds the display-style sort key (<c>Name</c>, <c>Name&lt;T&gt;</c>, <c>Name&lt;T1, T2&gt;</c>) for deterministic type ordering.</summary>
    /// <param name="name">Simple type name.</param>
    /// <param name="arity">Generic type parameter arity.</param>
    /// <returns>Formatted sort key.</returns>
    internal static string FormatDisplaySortKey(string name, int arity)
    {
        if (arity <= 0)
        {
            return name;
        }

        if (arity == 1)
        {
            return $"{name}<T>";
        }

        var parts = new string[arity];
        for (var i = 0; i < arity; i++)
        {
            parts[i] = $"T{(i + 1).ToString(CultureInfo.InvariantCulture)}";
        }

        return $"{name}<{string.Join(", ", parts)}>";
    }

    /// <summary>Pairs a type group with its pre-computed ordinal display sort key.</summary>
    /// <param name="SortKey">Formatted display title sort key.</param>
    /// <param name="Group">Wrapped type group.</param>
    internal readonly record struct SortableTypeGroup(string SortKey, ApiTypeGroup Group);

    /// <summary>Ordinal comparer for <see cref="SortableTypeGroup"/> entries.</summary>
    internal sealed class SortableTypeGroupComparer : IComparer<SortableTypeGroup>
    {
        /// <summary>Shared singleton comparer.</summary>
        public static readonly SortableTypeGroupComparer DefaultComparer = new();

        /// <inheritdoc />
        public int Compare(SortableTypeGroup x, SortableTypeGroup y)
        {
            var cmp = string.CompareOrdinal(x.SortKey, y.SortKey);
            return cmp != 0
                ? cmp
                : string.CompareOrdinal(x.Group.Type.Uid, y.Group.Type.Uid);
        }
    }
}
