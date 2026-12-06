// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

namespace SourceDocParser.Model;

/// <summary>Groups all overload buckets belonging to a single <see cref="ApiMemberKind"/> on a documented type.</summary>
/// <param name="Kind">Member category (constructor, property, field, method, operator, or event).</param>
/// <param name="OverloadGroups">Overload groups of this kind in declaration order.</param>
[System.Diagnostics.DebuggerDisplay("ApiMemberKindGroup: {Kind} ({OverloadGroups.Length})")]
public readonly record struct ApiMemberKindGroup(
    ApiMemberKind Kind,
    ApiMemberOverloadGroup[] OverloadGroups);
