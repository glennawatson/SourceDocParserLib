// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

namespace SourceDocParser.Model;

/// <summary>Groups all documented types sharing a CLR namespace within a single logical package.</summary>
/// <param name="Name">Raw CLR namespace string, or empty for the global namespace.</param>
/// <param name="DisplayName">Human-readable namespace label (<c>(global)</c> when <paramref name="Name"/> is empty).</param>
/// <param name="PackageName">Owning logical package name.</param>
/// <param name="Types">Types in this namespace sorted ordinally by display name.</param>
[System.Diagnostics.DebuggerDisplay("ApiNamespaceGroup: {PackageName}/{DisplayName} ({Types.Length} type(s))")]
public sealed record ApiNamespaceGroup(
    string Name,
    string DisplayName,
    string PackageName,
    ApiTypeGroup[] Types);
