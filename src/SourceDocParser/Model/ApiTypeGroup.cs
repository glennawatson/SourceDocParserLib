// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

namespace SourceDocParser.Model;

/// <summary>Wraps a canonical <see cref="ApiType"/> together with its resolved logical package and pre-bucketed member groups.</summary>
/// <param name="Type">Canonical merged API type.</param>
/// <param name="PackageName">Logical package folder or assembly group the type belongs to.</param>
/// <param name="MembersByKind">Populated member categories in conventional .NET documentation order.</param>
/// <param name="OverloadGroups">Distinct member-name overload groups in declaration order.</param>
[System.Diagnostics.DebuggerDisplay("ApiTypeGroup: {Type.FullName} ({OverloadGroups.Length} member group(s))")]
public sealed record ApiTypeGroup(
    ApiType Type,
    string PackageName,
    ApiMemberKindGroup[] MembersByKind,
    ApiMemberOverloadGroup[] OverloadGroups);
