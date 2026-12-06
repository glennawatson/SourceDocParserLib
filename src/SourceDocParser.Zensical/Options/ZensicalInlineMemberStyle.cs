// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

namespace SourceDocParser.Zensical.Options;

/// <summary>Controls how member details render when placed inline on a type, category, namespace, or package page.</summary>
public enum ZensicalInlineMemberStyle
{
    /// <summary>Renders member signatures, parameter tables, and descriptions directly under Markdown headings.</summary>
    Expanded = 0,

    /// <summary>Wraps each member's detailed signature and documentation inside a collapsible <c>???</c> Material details block.</summary>
    Collapsible = 1,
}
