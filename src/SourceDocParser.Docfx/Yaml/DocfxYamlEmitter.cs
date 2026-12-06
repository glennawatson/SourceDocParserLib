// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;
using System.Text;
using SourceDocParser.Common;
using SourceDocParser.Docfx.Common;
using SourceDocParser.Model;
using SourceDocParser.XmlDoc;

namespace SourceDocParser.Docfx.Yaml;

/// <summary>
/// <see cref="IDocumentationEmitter"/> implementation that renders the
/// merged catalog as docfx ManagedReference YAML -- one <c>.yml</c> file
/// per type, holding the full PageViewModel shape (the type plus its
/// members in <c>items:</c>, plus referenced types in <c>references:</c>).
/// Output matches what docfx's own metadata extractor produces, so the
/// generated tree drops straight into a docfx <c>build.content</c>
/// section as a replacement for <c>dotnet docfx metadata</c>.
/// </summary>
/// <remarks>
/// Hand-rolled writer over <see cref="StringBuilder"/>: scalars are
/// appended directly with an inline escape probe, indentation is fixed
/// at two spaces per level, and builder helpers return the same builder
/// so emit sequences read top-to-bottom as fluent chains.
/// </remarks>
[System.Diagnostics.DebuggerDisplay("DocfxYamlEmitter: {_options}")]
public sealed class DocfxYamlEmitter : IGroupedDocumentationEmitter
{
    /// <summary>
    /// Initial StringBuilder capacity per page. ~4 KB matches a typical
    /// type page once members are folded in and saves the first couple
    /// of buffer doublings.
    /// </summary>
    private const int InitialPageCapacity = 4096;

    /// <summary>Capacity reserved for base and member references on a type.</summary>
    private const int InitialReferenceCapacity = 8;

    /// <summary>Capacity reserved for each interface and its related types.</summary>
    private const int ReferencesPerInterface = 2;

    /// <summary>Empty UID set used by the legacy <see cref="Render(ApiType)"/> overload.</summary>
    private static readonly HashSet<string> _emptyUidSet = [with(StringComparer.Ordinal)];

    /// <summary>Default converter shared by the converter-less overloads.</summary>
    private static readonly XmlDocToMarkdown _defaultConverter = new(DocfxCrefResolver.Instance);

    /// <summary>Emitter configuration options.</summary>
    private readonly DocfxEmitterOptions _options;

    /// <summary>Initializes a new instance of the <see cref="DocfxYamlEmitter"/> class with default options.</summary>
    public DocfxYamlEmitter()
        : this(DocfxEmitterOptions.Default)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="DocfxYamlEmitter"/> class.</summary>
    /// <param name="options">Scoping, obsoletion, and namespace-page options.</param>
    public DocfxYamlEmitter(DocfxEmitterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    /// <summary>Gets docfx's YamlMime header for ManagedReference pages.</summary>
    public static string YamlMimeHeader { get; } = "### YamlMime:ManagedReference";

    /// <summary>Gets the file extension docfx expects for ManagedReference pages.</summary>
    public static string FileExtension { get; } = ".yml";

    /// <inheritdoc />
    public MetadataGroupingOptions GroupingOptions =>
        _options.ToGroupingOptions(DocfxCatalogIndexes.ObjectInheritedUids);

    /// <summary>
    /// Renders a single docfx ManagedReference page as a YAML string --
    /// header, items list (the type and its members), and references
    /// list pointing at types the page mentions.
    /// </summary>
    /// <param name="type">Type whose page to render.</param>
    /// <returns>The full YAML page text.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string Render(ApiType type) => Render(type, _emptyUidSet, DocfxCatalogIndexes.Empty);

    /// <summary>
    /// Renders a single docfx ManagedReference page using
    /// <paramref name="internalUids"/> to classify references in the
    /// <c>references:</c> block -- internal types get a local
    /// <c>href</c>, external (BCL) types route to Microsoft Learn.
    /// </summary>
    /// <param name="type">Type whose page to render.</param>
    /// <param name="internalUids">UIDs of every type emitted by the current run.</param>
    /// <returns>The full YAML page text.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string Render(ApiType type, HashSet<string> internalUids) =>
        Render(type, internalUids, DocfxCatalogIndexes.Empty);

    /// <summary>
    /// Catalog-aware render: in addition to the reference enrichment
    /// performed by the two-arg overload, populates the type item with
    /// the <c>derivedClasses</c>, <c>inheritedMembers</c>, and
    /// <c>extensionMethods</c> rollups pre-computed by
    /// <see cref="DocfxCatalogIndexes.Build"/>.
    /// </summary>
    /// <param name="type">Type whose page to render.</param>
    /// <param name="internalUids">UIDs of every type emitted by the current run.</param>
    /// <param name="indexes">Catalog rollups; pass <see cref="DocfxCatalogIndexes.Empty"/> to skip them.</param>
    /// <returns>The full YAML page text.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string Render(ApiType type, HashSet<string> internalUids, DocfxCatalogIndexes indexes) =>
        Render(type, internalUids, indexes, _defaultConverter);

    /// <summary>
    /// Converter overload of <see cref="Render(ApiType, HashSet{string}, DocfxCatalogIndexes)"/>.
    /// Threads <paramref name="converter"/> into the YAML builders so
    /// each raw XML doc fragment is converted at the field write site.
    /// </summary>
    /// <param name="type">Type whose page to render.</param>
    /// <param name="internalUids">UIDs of every type emitted by the current run.</param>
    /// <param name="indexes">Pre-built catalog rollups; pass <see cref="DocfxCatalogIndexes.Empty"/> to skip them.</param>
    /// <param name="converter">XML to Markdown converter wired with the docfx cref resolver.</param>
    /// <returns>The full YAML page text.</returns>
    public static string Render(ApiType type, HashSet<string> internalUids, DocfxCatalogIndexes indexes, XmlDocToMarkdown converter)
    {
        using var rental = PageBuilderPool.Rent(InitialPageCapacity);
        BuildPage(rental.Builder, type, internalUids, indexes, converter);
        return rental.Builder.ToString();
    }

    /// <summary>
    /// Returns the relative path for the type's <c>.yml</c> file. Docfx's
    /// own emitter uses one file per type with the file stem matching
    /// the type's UID, so we follow that convention to keep the output
    /// drop-in compatible.
    /// </summary>
    /// <param name="type">Type whose page path to compute.</param>
    /// <returns>The path relative to the output root.</returns>
    public static string PathFor(ApiType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var stem = type.Uid.Length > 0 ? CommentIdPrefix.Strip(type.Uid) : type.FullName;
        return DocfxInternalHelpers.SanitiseFileStem(stem) + FileExtension;
    }

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task<int> EmitAsync(ApiType[] types, IPageSink sink) =>
        EmitAsync(types, sink, CancellationToken.None);

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task<int> EmitAsync(ApiType[] types, IPageSink sink, CancellationToken cancellationToken) =>
        EmitAsync(types, [], sink, cancellationToken);

    /// <inheritdoc />
    public Task<int> EmitAsync(ApiType[] types, ApiPackageGraph[] packages, IPageSink sink, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(sink);

        var grouped = MetadataGrouper.Instance.Group(types, packages, GroupingOptions);
        return EmitGroupedAsync(grouped, sink, cancellationToken);
    }

    /// <inheritdoc />
    public Task<int> EmitGroupedAsync(GroupedApiMetadata metadata, IPageSink sink, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(sink);

        return EmitGroupedInternalAsync(metadata, _options.EmitNamespacePages, sink, cancellationToken);
    }

    /// <summary>
    /// Builds the deduplicated reference list a page needs -- base type,
    /// declared interfaces, parameter and return types of every member,
    /// plus enum underlying type / delegate signature types / union
    /// case types as appropriate to the derivation.
    /// </summary>
    /// <param name="type">Type whose references to collect.</param>
    /// <returns>Distinct references in declaration order.</returns>
    internal static ApiTypeReference[] CollectReferences(ApiType type)
    {
        List<ApiTypeReference> references = [with(capacity: InitialReferenceCapacity + (type.Interfaces.Length * ReferencesPerInterface))];
        HashSet<string> seen = [with(StringComparer.Ordinal)];

        if (type.BaseType is { } baseRef)
        {
            AddReference(references, seen, baseRef);
        }
        else if (DocfxWellKnownBases.For(type) is { } implicitBase)
        {
            // Walker filters System.Object / ValueType / Enum /
            // docfx itself emits them as references and as the
            // inheritance: line, so synthesise here.
            AddReference(references, seen, implicitBase);
        }

        for (var i = 0; i < type.Interfaces.Length; i++)
        {
            AddReference(references, seen, type.Interfaces[i]);
        }

        var members = MembersOf(type);
        if (members is { Length: > 0 })
        {
            for (var i = 0; i < members.Length; i++)
            {
                if (CompilerGeneratedNames.IsCompilerGenerated(members[i].Name))
                {
                    continue;
                }

                CollectMemberReferences(members[i], references, seen);
            }
        }

        CollectKindSpecificReferences(type, references, seen);
        return [.. references];
    }

    /// <summary>
    /// Returns the docfx <c>type</c> field value for a top-level type
    /// (Class / Struct / Interface / Enum / Delegate / Class for unions).
    /// </summary>
    /// <param name="type">Type to map.</param>
    /// <returns>The docfx-style type label.</returns>
    internal static string MemberTypeForType(ApiType type) => type switch
    {
        ApiEnumType => "Enum",
        ApiDelegateType => "Delegate",
        ApiObjectType { Kind: ApiObjectKind.Struct or ApiObjectKind.RecordStruct } => "Struct",
        ApiObjectType { Kind: ApiObjectKind.Interface } => "Interface",
        _ => "Class",
    };

    /// <summary>
    /// Builds the set of UIDs the current emit pass will produce a
    /// page for. Used by <see cref="DocfxReferenceEnricher"/> to
    /// classify references as internal (link to local page) vs
    /// external (BCL -> MS Learn / unknown -> no href).
    /// </summary>
    /// <param name="types">All types about to be rendered.</param>
    /// <returns>The lookup set, keyed on the type's UID.</returns>
    internal static HashSet<string> BuildInternalUidSet(ApiType[] types)
    {
        HashSet<string> set = [with(types.Length, StringComparer.Ordinal)];
        for (var i = 0; i < types.Length; i++)
        {
            var type = types[i];
            if (CompilerGeneratedNames.IsCompilerGenerated(type.Name))
            {
                continue;
            }

            if (type.Uid.Length > 0)
            {
                _ = set.Add(type.Uid);
            }
        }

        return set;
    }

    /// <summary>Returns the docfx <c>type</c> field value for a member kind. Mirrors the strings docfx's own metadata extractor produces.</summary>
    /// <param name="kind">Member kind.</param>
    /// <returns>The docfx-style member-type label.</returns>
    internal static string MemberTypeForKind(ApiMemberKind kind) => kind switch
    {
        ApiMemberKind.Constructor => "Constructor",
        ApiMemberKind.Property => "Property",
        ApiMemberKind.Field or ApiMemberKind.EnumValue => "Field",
        ApiMemberKind.Method => "Method",
        ApiMemberKind.Operator => "Operator",
        ApiMemberKind.Event => "Event",
        _ => "Member",
    };

    /// <summary>Returns the member list a type carries, or <see langword="null"/> for kinds without a flat member surface (enums and delegates).</summary>
    /// <param name="type">Type to inspect.</param>
    /// <returns>The member list, or <see langword="null"/>.</returns>
    private static ApiMember[]? MembersOf(ApiType type) => type switch
    {
        ApiObjectType o => o.Members,
        ApiUnionType u => u.Members,
        _ => null,
    };

    /// <summary>Adds the return type and every parameter type of <paramref name="member"/> to the page-level reference list.</summary>
    /// <param name="member">Member whose referenced types to collect.</param>
    /// <param name="references">Accumulator to append into.</param>
    /// <param name="seen">Dedup set keyed on UID / display name.</param>
    private static void CollectMemberReferences(ApiMember member, List<ApiTypeReference> references, HashSet<string> seen)
    {
        if (member.ReturnType is { } ret)
        {
            AddReference(references, seen, ret);
        }

        for (var p = 0; p < member.Parameters.Length; p++)
        {
            AddReference(references, seen, member.Parameters[p].Type);
        }
    }

    /// <summary>
    /// Routes <paramref name="type"/> through the kind-specific
    /// reference-collector for its derived type -- enums add their
    /// underlying type, delegates add Invoke signature types, unions add
    /// each case type.
    /// </summary>
    /// <param name="type">Type to inspect.</param>
    /// <param name="references">Accumulator to append into.</param>
    /// <param name="seen">Dedup set keyed on UID / display name.</param>
    private static void CollectKindSpecificReferences(ApiType type, List<ApiTypeReference> references, HashSet<string> seen)
    {
        switch (type)
        {
            case ApiEnumType e:
            {
                AddReference(references, seen, e.UnderlyingType);
                break;
            }

            case ApiDelegateType d:
            {
                CollectDelegateReferences(d, references, seen);
                break;
            }

            case ApiUnionType u:
            {
                CollectUnionReferences(u, references, seen);
                break;
            }
        }
    }

    /// <summary>Adds the return type and parameter types of a delegate's Invoke signature.</summary>
    /// <param name="type">Delegate type.</param>
    /// <param name="references">Accumulator to append into.</param>
    /// <param name="seen">Dedup set keyed on UID / display name.</param>
    private static void CollectDelegateReferences(ApiDelegateType type, List<ApiTypeReference> references, HashSet<string> seen)
    {
        if (type.Invoke.ReturnType is { } ret)
        {
            AddReference(references, seen, ret);
        }

        for (var p = 0; p < type.Invoke.Parameters.Length; p++)
        {
            AddReference(references, seen, type.Invoke.Parameters[p].Type);
        }
    }

    /// <summary>Adds each case type from a union's <see cref="ApiUnionType.Cases"/> list.</summary>
    /// <param name="type">Union type.</param>
    /// <param name="references">Accumulator to append into.</param>
    /// <param name="seen">Dedup set keyed on UID / display name.</param>
    private static void CollectUnionReferences(ApiUnionType type, List<ApiTypeReference> references, HashSet<string> seen)
    {
        for (var c = 0; c < type.Cases.Length; c++)
        {
            AddReference(references, seen, type.Cases[c]);
        }
    }

    /// <summary>
    /// Adds <paramref name="reference"/> only the first time we've seen
    /// the keying string (UID if present, display name otherwise) --
    /// keeps the page-level list distinct without sorting it.
    /// </summary>
    /// <param name="references">Accumulator to append into.</param>
    /// <param name="seen">Dedup set keyed on UID / display name.</param>
    /// <param name="reference">Candidate to add.</param>
    private static void AddReference(List<ApiTypeReference> references, HashSet<string> seen, ApiTypeReference reference)
    {
        var key = reference.Uid.Length > 0 ? reference.Uid : reference.DisplayName;
        if (!seen.Add(key))
        {
            return;
        }

        references.Add(reference);
    }

    /// <summary>Composes a docfx ManagedReference page into <paramref name="sb"/>.</summary>
    /// <param name="sb">Destination builder; appended to in place.</param>
    /// <param name="type">Type whose page to render.</param>
    /// <param name="internalUids">UIDs of every type emitted by the current run.</param>
    /// <param name="indexes">Pre-built catalog rollups.</param>
    /// <param name="converter">XML to Markdown converter wired with the docfx cref resolver.</param>
    private static void BuildPage(StringBuilder sb, ApiType type, HashSet<string> internalUids, DocfxCatalogIndexes indexes, XmlDocToMarkdown converter)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(internalUids);
        ArgumentNullException.ThrowIfNull(indexes);
        ArgumentNullException.ThrowIfNull(converter);

        _ = sb.AppendLine(YamlMimeHeader)
            .Append("items:\n")
            .AppendTypeItem(type, indexes, converter)
            .AppendMemberItems(type, converter)
            .AppendPageReferences(CollectReferences(type), internalUids);
    }

    /// <summary>Streams ManagedReference YAML type pages and optional namespace pages for <paramref name="metadata"/>.</summary>
    /// <param name="metadata">Pre-grouped API metadata.</param>
    /// <param name="emitNamespacePages">Whether to emit <c>Namespace.yml</c> files.</param>
    /// <param name="sink">Destination sink.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Total YAML pages written.</returns>
    private static async Task<int> EmitGroupedInternalAsync(
        GroupedApiMetadata metadata,
        bool emitNamespacePages,
        IPageSink sink,
        CancellationToken cancellationToken)
    {
        var includedTypes = metadata.IncludedTypes;
        var internalUids = BuildInternalUidSet(includedTypes);
        var indexes = DocfxCatalogIndexes.Wrap(metadata.Indexes);
        var converter = new XmlDocToMarkdown(DocfxCrefResolver.Instance);
        var pages = 0;

        for (var i = 0; i < includedTypes.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var type = includedTypes[i];
            using var rental = PageBuilderPool.Rent(InitialPageCapacity);
            BuildPage(rental.Builder, type, internalUids, indexes, converter);
            await sink.WritePageAsync(PathFor(type), rental.Builder, cancellationToken).ConfigureAwait(false);
            pages++;
        }

        if (!emitNamespacePages)
        {
            return pages;
        }

        var namespacePages = DocfxNamespacePages.BuildNamespacePages(includedTypes);
        for (var i = 0; i < namespacePages.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = namespacePages[i];
            using var namespaceRental = PageBuilderPool.Rent(DocfxNamespacePages.InitialPageCapacity);
            DocfxNamespacePages.BuildPage(namespaceRental.Builder, in page);
            await sink.WritePageAsync(DocfxNamespacePages.PathFor(page.Namespace), namespaceRental.Builder, cancellationToken).ConfigureAwait(false);
            pages++;
        }

        return pages;
    }
}
