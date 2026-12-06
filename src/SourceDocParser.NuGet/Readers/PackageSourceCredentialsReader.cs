// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;
using System.Xml;
using SourceDocParser.NuGet.Models;

namespace SourceDocParser.NuGet.Readers;

/// <summary>
/// Reads <c>packageSourceCredentials</c> entries -- one
/// nested element per source whose name is the source key
/// (with spaces escaped as <c>_x0020_</c>). Inside each, the
/// <c>Username</c> + <c>ClearTextPassword</c> + optional
/// <c>ValidAuthenticationTypes</c> children carry the auth info.
/// We honour the cleartext path with <c>%ENV%</c> expansion;
/// encrypted-password blobs (Windows-DPAPI) are skipped. The
/// per-element classification, source-name unescape and env-var
/// expansion live in <see cref="PackageSourceCredentialParser"/>.
/// </summary>
internal static class PackageSourceCredentialsReader
{
    /// <summary>The XML section name for package source credentials.</summary>
    private const string SectionName = "packageSourceCredentials";

    /// <summary>The XML attribute carrying the entry identifier.</summary>
    private const string EntryIdentifierAttribute = "key";

    /// <summary>The XML attribute carrying the entry payload.</summary>
    private const string EntryPayloadAttribute = "value";

    /// <summary>Settings for the XML reader.</summary>
    private static readonly XmlReaderSettings _readerSettings = new() { Async = true, IgnoreComments = true, IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Prohibit, };

    /// <summary>Supported child entry names inside a NuGet package source element.</summary>
    private enum NuGetEntryField
    {
        /// <summary>User identifier element.</summary>
        Username = 0,

        /// <summary>Plain-text credential element.</summary>
        ClearTextPassword = 1,

        /// <summary>Allowed protocol list element.</summary>
        ValidAuthenticationTypes = 2,
    }

    /// <summary>Reads all credential entries from the specified <paramref name="configPath"/>.</summary>
    /// <param name="configPath">The absolute path to a <c>nuget.config</c> file.</param>
    /// <returns>A task that represents the asynchronous read operation. The task result contains a dictionary of credentials keyed by the source name.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Task<Dictionary<string, PackageSourceCredential>> ReadAsync(string configPath) =>
        ReadAsync(configPath, CancellationToken.None);

    /// <summary>Reads all credential entries from the specified <paramref name="configPath"/>.</summary>
    /// <param name="configPath">The absolute path to a <c>nuget.config</c> file.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous read operation. The task result contains a dictionary of credentials keyed by the source name.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="configPath"/> is null or whitespace.</exception>
    /// <remarks>
    /// This method opens the <c>nuget.config</c> file for reading and parses the <c>packageSourceCredentials</c> section.
    /// It handles environment variable expansion in the password and username fields using the <c>%VAR%</c> syntax.
    /// Encrypted passwords are not supported and will be skipped.
    /// </remarks>
    internal static async Task<Dictionary<string, PackageSourceCredential>> ReadAsync(string configPath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        var stream = new FileStream(configPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.SequentialScan | FileOptions.Asynchronous);
        await using (stream.ConfigureAwait(false))
        {
            return await ReadAsync(stream, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Reads all credential entries from the provided <paramref name="configStream"/>.</summary>
    /// <param name="configStream">The open stream containing the <c>nuget.config</c> XML content.</param>
    /// <returns>A task that represents the asynchronous read operation. The task result contains a dictionary of credentials keyed by the source name.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Task<Dictionary<string, PackageSourceCredential>> ReadAsync(Stream configStream) =>
        ReadAsync(configStream, CancellationToken.None);

    /// <summary>Reads all credential entries from the provided <paramref name="configStream"/>.</summary>
    /// <param name="configStream">The open stream containing the <c>nuget.config</c> XML content.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous read operation. The task result contains a dictionary of credentials keyed by the source name.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="configStream"/> is null.</exception>
    /// <remarks>
    /// This overload is primarily intended for testing purposes. It parses the XML content from the stream
    /// and extracts package source credentials. It follows the same logic as <see cref="ReadAsync(string, CancellationToken)"/>
    /// regarding environment variable expansion and skipping encrypted passwords.
    /// </remarks>
    internal static async Task<Dictionary<string, PackageSourceCredential>> ReadAsync(Stream configStream, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configStream);
        var result = new Dictionary<string, PackageSourceCredential>(StringComparer.OrdinalIgnoreCase);

        using var reader = XmlReader.Create(configStream, _readerSettings);
        var insideSection = false;
        string? currentSource = null;
        string? userField = null;
        string? valueField = null;
        string? modesField = null;

        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (reader.NodeType == XmlNodeType.Element && reader.LocalName.Equals(SectionName, StringComparison.OrdinalIgnoreCase))
            {
                insideSection = true;
                continue;
            }

            if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName.Equals(SectionName, StringComparison.OrdinalIgnoreCase))
            {
                FlushCurrent(result, ref currentSource, ref userField, ref valueField, ref modesField);
                insideSection = false;
                continue;
            }

            if (!insideSection)
            {
                continue;
            }

            switch (reader.NodeType)
            {
                case XmlNodeType.Element when PackageSourceCredentialParser.IsCredentialChildElement(reader, currentSource):
                    {
                        if (currentSource is null)
                        {
                            currentSource = PackageSourceCredentialParser.UnescapeSourceName(reader.LocalName);
                            continue;
                        }

                        ApplyAddEntry(reader, ref userField, ref valueField, ref modesField);
                        break;
                    }

                case XmlNodeType.EndElement when currentSource is not null && PackageSourceCredentialParser.IsSourceContainerEnd(reader, currentSource):
                    {
                        FlushCurrent(result, ref currentSource, ref userField, ref valueField, ref modesField);
                        break;
                    }

                default:
                    break;
            }
        }

        return result;
    }

    /// <summary>Reads one inner add element and updates the matching entry accumulator.</summary>
    /// <param name="reader">The XML reader positioned on the add element.</param>
    /// <param name="userField">A reference to the user identifier accumulator.</param>
    /// <param name="valueField">A reference to the credential payload accumulator.</param>
    /// <param name="modesField">A reference to the allowed protocols accumulator.</param>
    private static void ApplyAddEntry(XmlReader reader, ref string? userField, ref string? valueField, ref string? modesField)
    {
        var entryName = reader.GetAttribute(EntryIdentifierAttribute);
        var rawPayload = reader.GetAttribute(EntryPayloadAttribute);
        if (entryName is null || rawPayload is null)
        {
            return;
        }

        if (entryName.Equals(nameof(NuGetEntryField.Username), StringComparison.OrdinalIgnoreCase))
        {
            userField = PackageSourceCredentialParser.ExpandEnvironmentVariables(rawPayload);
            return;
        }

        if (entryName.Equals(nameof(NuGetEntryField.ClearTextPassword), StringComparison.OrdinalIgnoreCase))
        {
            valueField = PackageSourceCredentialParser.ExpandEnvironmentVariables(rawPayload);
            return;
        }

        if (!entryName.Equals(nameof(NuGetEntryField.ValidAuthenticationTypes), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        modesField = PackageSourceCredentialParser.ExpandEnvironmentVariables(rawPayload);
    }

    /// <summary>Persists the accumulated per-source entry into the result dictionary and resets the accumulators.</summary>
    /// <param name="sink">The destination dictionary.</param>
    /// <param name="currentSource">The source name being closed. Reset to null.</param>
    /// <param name="userField">The user identifier accumulator. Reset to null.</param>
    /// <param name="valueField">The payload accumulator. Reset to null.</param>
    /// <param name="modesField">The allowed-protocols accumulator. Reset to null.</param>
    private static void FlushCurrent(
        Dictionary<string, PackageSourceCredential> sink,
        ref string? currentSource,
        ref string? userField,
        ref string? valueField,
        ref string? modesField)
    {
        if (currentSource is not null && userField is not null && valueField is not null)
        {
            sink[currentSource] = new(currentSource, userField, valueField, modesField);
        }

        currentSource = null;
        userField = null;
        valueField = null;
        modesField = null;
    }
}
