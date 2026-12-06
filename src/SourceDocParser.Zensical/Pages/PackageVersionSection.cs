// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Net;
using System.Text;
using SourceDocParser.Model;

namespace SourceDocParser.Zensical.Pages;

/// <summary>Shows package versions and expandable dependency tables on package landing pages.</summary>
internal static class PackageVersionSection
{
    /// <summary>Writes the documented package identity without repeating it for every framework.</summary>
    /// <param name="builder">Destination Markdown.</param>
    /// <param name="packages">Graphs belonging to this package page.</param>
    internal static void AppendIdentity(StringBuilder builder, ApiPackageGraph[] packages)
    {
        var identities = new HashSet<(string Id, string Version)>(packages.Length);
        for (var i = 0; i < packages.Length; i++)
        {
            var package = packages[i];
            if (!identities.Add((package.Id, package.Version)))
            {
                continue;
            }

            _ = builder.Append("**Package:** `").Append(package.Id).AppendLine("`  ");
            _ = builder.Append("**Version:** `").Append(package.Version).AppendLine("`").AppendLine();
        }
    }

    /// <summary>Writes dependency versions as plain metadata, grouped by documentation target.</summary>
    /// <param name="builder">Destination Markdown.</param>
    /// <param name="packages">Graphs belonging to this package page.</param>
    internal static void AppendDependencies(StringBuilder builder, ApiPackageGraph[] packages)
    {
        if (packages.Length == 0)
        {
            return;
        }

        _ = builder.AppendLine().AppendLine("## Dependencies").AppendLine();
        for (var i = 0; i < packages.Length; i++)
        {
            var package = packages[i];
            _ = builder.AppendLine("<details>").Append("<summary>").Append(WebUtility.HtmlEncode(package.TargetFramework));
            if (!string.IsNullOrEmpty(package.RuntimeIdentifier))
            {
                _ = builder.Append(" / ").Append(WebUtility.HtmlEncode(package.RuntimeIdentifier));
            }

            _ = builder.AppendLine("</summary>");
            if (package.Dependencies.Length == 0)
            {
                _ = builder.AppendLine("<p>No package dependencies.</p>").AppendLine("</details>").AppendLine();
                continue;
            }

            _ = builder.AppendLine("<table><thead><tr><th>Package</th><th>Resolved version</th></tr></thead><tbody>");
            for (var d = 0; d < package.Dependencies.Length; d++)
            {
                var dependency = package.Dependencies[d];
                _ = builder.Append("<tr><td><code>").Append(WebUtility.HtmlEncode(dependency.Id))
                    .Append("</code></td><td><code>").Append(WebUtility.HtmlEncode(dependency.Version))
                    .AppendLine("</code></td></tr>");
            }

            _ = builder.AppendLine("</tbody></table>").AppendLine("</details>").AppendLine();
        }
    }
}
