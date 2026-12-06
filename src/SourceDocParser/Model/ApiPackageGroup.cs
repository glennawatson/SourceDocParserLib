// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

namespace SourceDocParser.Model;

/// <summary>Represents a top-level logical package containing sorted namespaces and its associated NuGet dependency graphs.</summary>
/// <param name="Name">Logical package or assembly group name.</param>
/// <param name="Namespaces">Namespaces within this package sorted ordinally by display name.</param>
/// <param name="PackageGraphs">Resolved per-TFM package dependency graphs mapped to this package.</param>
[System.Diagnostics.DebuggerDisplay("ApiPackageGroup: {Name} ({Namespaces.Length} namespace(s))")]
public sealed record ApiPackageGroup(
    string Name,
    ApiNamespaceGroup[] Namespaces,
    ApiPackageGraph[] PackageGraphs);
