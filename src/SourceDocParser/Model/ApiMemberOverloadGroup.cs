// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

namespace SourceDocParser.Model;

/// <summary>Groups all documented overloads on a type that share a member name.</summary>
/// <param name="Name">Shared member name across the overload group.</param>
/// <param name="Kind">Classification of the group's primary member.</param>
/// <param name="Overloads">Overloads in declaration order.</param>
[System.Diagnostics.DebuggerDisplay("ApiMemberOverloadGroup: {Name} ({Overloads.Length})")]
public readonly record struct ApiMemberOverloadGroup(
    string Name,
    ApiMemberKind Kind,
    ApiMember[] Overloads);
