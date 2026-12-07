// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using SourceDocParser.XmlDoc;
using SourceDocParser.Zensical.Options;

namespace SourceDocParser.Zensical.Pages;

/// <summary>Bundles the page-level slug allocator, converter, options, and catalog indexes used when rendering inline API sections.</summary>
/// <param name="SlugBuilder">Page-scoped anchor slug allocator.</param>
/// <param name="Converter">XML-to-Markdown converter wired with the run's cref resolver.</param>
/// <param name="Options">Emitter options.</param>
/// <param name="Indexes">Catalog-wide derived/inherited/extension lookups.</param>
[System.Diagnostics.DebuggerDisplay("InlineRenderScope: {Options.Layout}")]
internal readonly record struct InlineRenderScope(
    AnchorSlugBuilder SlugBuilder,
    XmlDocToMarkdown Converter,
    ZensicalEmitterOptions Options,
    ZensicalCatalogIndexes Indexes);
