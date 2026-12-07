// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

namespace SourceDocParser.Zensical.Options;

/// <summary>Controls the page-splitting granularity used when rendering Zensical / MkDocs Material API documentation.</summary>
public enum ZensicalPageLayout
{
    /// <summary>
    /// Emits package and namespace landing pages, one overview page per type, and one page per distinct member
    /// overload group (Microsoft Learn style). Produces the highest page count.
    /// </summary>
    MemberPages = 0,

    /// <summary>
    /// Emits package and namespace landing pages, one overview page per type, and up to one page per populated
    /// member category such as Methods or Properties (Sandcastle / classic MSDN style).
    /// </summary>
    MemberKindPages = 1,

    /// <summary>
    /// Emits package and namespace landing pages plus one page per type with all members rendered inline
    /// on their declaring type page (Docfx same-page, Rustdoc, and TypeDoc style).
    /// </summary>
    TypePages = 2,

    /// <summary>
    /// Emits one package landing page per package and one consolidated page per namespace containing all
    /// types and members inline (mkdocstrings and Go pkg.go.dev style).
    /// </summary>
    NamespacePages = 3,

    /// <summary>
    /// Emits a single consolidated Markdown reference page per logical package containing all namespaces,
    /// types, and members inline. Produces the lowest possible page count.
    /// </summary>
    PackagePages = 4,
}
