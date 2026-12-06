// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Diagnostics;
using System.Text;
using SourceDocParser.Model;
using SourceDocParser.TestHelpers;
using SourceDocParser.Zensical;
using SourceDocParser.Zensical.Options;

namespace SourceDocParser.IntegrationTests;

/// <summary>
/// Runs a strict Zensical build of the bundled fixture and emitted page layouts in an isolated temporary directory.
/// Each invocation owns its Python environment and site output so framework test processes can run concurrently.
/// </summary>
public class ZensicalRenderSmokeTests
{
    /// <summary>Path (relative to the test project's <c>zensical/</c> folder) of the bundled mock site.</summary>
    private const string MockSiteRelativePath = "zensical/mock-site";

    /// <summary>Path (relative to the test project's <c>zensical/</c> folder) of the requirements file.</summary>
    private const string RequirementsRelativePath = "zensical/requirements.txt";

    /// <summary>Fixture assembly and namespace name.</summary>
    private const string SmokeCore = "Smoke.Core";

    /// <summary>Modern .NET 10 TFM moniker.</summary>
    private const string Net10 = "net10.0";

    /// <summary>Modern .NET 11 TFM moniker.</summary>
    private const string Net11 = "net11.0";

    /// <summary>Calculator type UID used in the smoke fixture.</summary>
    private const string CalculatorUid = "T:Smoke.Core.Calculator";

    /// <summary>Calculator display name used in the smoke fixture.</summary>
    private const string CalculatorName = "Calculator";

    /// <summary>Strict Zensical configuration exercising all emitted Markdown extensions and directory navigation.</summary>
    private const string SmokeMkdocsYaml = """
        site_name: SourceDocParser Layout Smoke
        theme:
          name: material
        markdown_extensions:
          - admonition
          - attr_list
          - md_in_html
          - footnotes
          - abbr
          - pymdownx.details
          - pymdownx.superfences
          - pymdownx.tabbed
          - pymdownx.highlight
        """;

    /// <summary>
    /// Runs <c>zensical build --strict</c> against the mock-site fixture and every emitted <see cref="ZensicalPageLayout"/>
    /// and asserts a zero exit code (no warnings or unresolved refs).
    /// </summary>
    /// <returns>A task representing the test execution.</returns>
    [Test]
    public async Task ZensicalStrictBuildSucceeds()
    {
        if (!IsOnPath("python3"))
        {
            return; // Python not installed; treat as skipped.
        }

        var projectRoot = LocateProjectRoot();
        var requirements = Path.Combine(projectRoot, RequirementsRelativePath);
        var docsRoot = Path.Combine(projectRoot, MockSiteRelativePath);

        if (!File.Exists(requirements) || !Directory.Exists(docsRoot))
        {
            return; // Fixture incomplete; treat as skipped.
        }

        var workspace = Directory.CreateTempSubdirectory("sourcedocparser-zensical-");
        try
        {
            var venvDir = Path.Combine(workspace.FullName, ".venv");
            await EnsureVenvAsync(venvDir, requirements);
            var zensical = ResolveVenvBinary(venvDir, "zensical");

            var mockSiteDir = Directory.CreateDirectory(Path.Combine(workspace.FullName, "mock")).FullName;
            CopyMockSite(docsRoot, mockSiteDir);
            var (exitCode, stdout, stderr) = await RunAsync(zensical, ["build", "--strict"], mockSiteDir);
            await Assert.That(exitCode)
                .IsEqualTo(0)
                .Because($"zensical mock-site failed:\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");

            await VerifyEmittedLayoutsStrictAsync(zensical, workspace.FullName);
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    /// <summary>Emits every <see cref="ZensicalPageLayout"/> and verifies each site builds cleanly under <c>zensical build --strict</c>.</summary>
    /// <param name="zensicalBinary">Path to the bootstrapped zensical CLI executable.</param>
    /// <param name="workspaceRoot">Temporary workspace root.</param>
    /// <returns>A task representing the strict layout builds.</returns>
    private static async Task VerifyEmittedLayoutsStrictAsync(string zensicalBinary, string workspaceRoot)
    {
        var grouped = BuildSmokeGroupedMetadata();
        var baseOptions = ZensicalEmitterOptions.Default with { IncludeInSearch = false };
        (string Name, ZensicalEmitterOptions Options)[] configurations =
        [
            ("member-pages", baseOptions with { Layout = ZensicalPageLayout.MemberPages }),
            ("kind-pages-expanded", baseOptions with { Layout = ZensicalPageLayout.MemberKindPages, InlineMemberStyle = ZensicalInlineMemberStyle.Expanded }),
            ("type-pages-collapsible", baseOptions with { Layout = ZensicalPageLayout.TypePages, InlineMemberStyle = ZensicalInlineMemberStyle.Collapsible }),
            ("namespace-pages-expanded", baseOptions with { Layout = ZensicalPageLayout.NamespacePages, InlineMemberStyle = ZensicalInlineMemberStyle.Expanded }),
            ("package-pages-collapsible", baseOptions with { Layout = ZensicalPageLayout.PackagePages, InlineMemberStyle = ZensicalInlineMemberStyle.Collapsible }),
        ];

        for (var i = 0; i < configurations.Length; i++)
        {
            var (name, options) = configurations[i];
            var siteRoot = Directory.CreateDirectory(Path.Combine(workspaceRoot, name)).FullName;
            var apiDocsDir = Directory.CreateDirectory(Path.Combine(siteRoot, "docs", "api")).FullName;
            await File.WriteAllTextAsync(Path.Combine(siteRoot, "docs", "index.md"), "# Home\n\nSmoke site root.\n", Encoding.UTF8);
            await File.WriteAllTextAsync(Path.Combine(siteRoot, "mkdocs.yml"), SmokeMkdocsYaml, Encoding.UTF8);

            var emitter = new ZensicalDocumentationEmitter(options);
            _ = await emitter.EmitGroupedAsync(grouped, new FilePageSink(apiDocsDir), CancellationToken.None);

            var (exit, stdout, stderr) = await RunAsync(zensicalBinary, ["build", "--strict"], siteRoot);
            await Assert.That(exit)
                .IsEqualTo(0)
                .Because($"zensical layout '{name}' failed:\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");
        }
    }

    /// <summary>Builds grouped metadata containing classes, enums, methods, and properties for strict Zensical verification.</summary>
    /// <returns>Grouped API metadata.</returns>
    private static GroupedApiMetadata BuildSmokeGroupedMetadata()
    {
        var intRef = new ApiTypeReference("int", "T:System.Int32");
        var baseMember = CreateSmokeMember(".ctor", "M:Smoke.Core.Calculator.#ctor", ApiMemberKind.Constructor, "public Calculator()", null, "Initializes a calculator.");
        var label = CreateSmokeMember("Label", "P:Smoke.Core.Calculator.Label", ApiMemberKind.Property, "public string Label { get; }", new("string", "T:System.String"), "Gets the label.");
        var add = baseMember with
        {
            Name = "Add",
            Uid = "M:Smoke.Core.Calculator.Add(System.Int32,System.Int32)",
            Kind = ApiMemberKind.Method,
            Signature = "public int Add(int left, int right)",
            Parameters = [new("left", intRef, false, false, false, false, false, null), new("right", intRef, false, false, false, false, false, null)],
            ReturnType = intRef,
            Documentation = ApiDocumentation.Empty with { Summary = "Adds two integers.", Returns = "The sum." },
        };

        var calculator = TestData.ObjectType(CalculatorUid, SmokeCore) with
        {
            Name = CalculatorName,
            FullName = "Smoke.Core.Calculator",
            Namespace = SmokeCore,
            IsSealed = true,
            AppliesTo = [Net10, Net11],
            BaseType = new("object", "T:System.Object"),
            Documentation = ApiDocumentation.Empty with { Summary = "Performs arithmetic operations." },
            Members = [baseMember, label, add],
        };
        var modeEnum = TestData.EnumType("T:Smoke.Core.CalculationMode", SmokeCore) with
        {
            Name = "CalculationMode",
            FullName = "Smoke.Core.CalculationMode",
            Namespace = SmokeCore,
            AppliesTo = [Net10, Net11],
            Documentation = ApiDocumentation.Empty with { Summary = "Selects rounding behavior." },
            Values =
            [
                new("Standard", "F:Smoke.Core.CalculationMode.Standard", "0", ApiDocumentation.Empty with { Summary = "Default mode." }, null),
                new("Checked", "F:Smoke.Core.CalculationMode.Checked", "1", ApiDocumentation.Empty with { Summary = "Checked mode." }, null),
            ],
        };

        return MetadataGrouper.Instance.Group([calculator, modeEnum], [], MetadataGroupingOptions.Default);
    }

    /// <summary>Creates a basic <see cref="ApiMember"/> on <c>Smoke.Core.Calculator</c> for smoke verification.</summary>
    /// <param name="name">Member display name.</param>
    /// <param name="uid">Documentation UID.</param>
    /// <param name="kind">Member kind.</param>
    /// <param name="signature">Formatted C# signature.</param>
    /// <param name="returnType">Optional return type reference.</param>
    /// <param name="summary">Summary sentence.</param>
    /// <returns>Constructed <see cref="ApiMember"/>.</returns>
    private static ApiMember CreateSmokeMember(string name, string uid, ApiMemberKind kind, string signature, ApiTypeReference? returnType, string summary) =>
        new(
            Name: name,
            Uid: uid,
            Kind: kind,
            IsStatic: false,
            IsExtension: false,
            IsRequired: false,
            IsVirtual: false,
            IsOverride: false,
            IsAbstract: false,
            IsSealed: false,
            Signature: signature,
            Parameters: [],
            TypeParameters: [],
            ReturnType: returnType,
            ContainingTypeUid: CalculatorUid,
            ContainingTypeName: CalculatorName,
            SourceUrl: null,
            Documentation: ApiDocumentation.Empty with { Summary = summary },
            IsObsolete: false,
            ObsoleteMessage: null,
            Attributes: []);

    /// <summary>Copies fixture inputs without sharing generated site or cache files between test processes.</summary>
    /// <param name="source">Bundled mock-site directory.</param>
    /// <param name="destination">Isolated test workspace.</param>
    private static void CopyMockSite(string source, string destination)
    {
        const string ConfigName = "mkdocs.yml";
        File.Copy(Path.Combine(source, ConfigName), Path.Combine(destination, ConfigName));
        foreach (var file in Directory.EnumerateFiles(Path.Combine(source, "docs"), "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            _ = Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    /// <summary>
    /// Returns true when <paramref name="tool"/> resolves on the system
    /// PATH. Uses <c>which</c> on Unix and <c>where</c> on Windows so
    /// the lookup matches the host shell.
    /// </summary>
    /// <param name="tool">Executable name to look up.</param>
    /// <returns>True when the tool resolves.</returns>
    private static bool IsOnPath(string tool)
    {
        var locator = OperatingSystem.IsWindows() ? "where" : "which";
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = locator,
                Arguments = tool,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });

            if (process is null)
            {
                return false;
            }

#if NET11_0_OR_GREATER
            return process.WaitForExitStatus() is { Signal: null, ExitCode: 0 };
#else
            process.WaitForExit();
            return process.ExitCode == 0;
#endif
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Returns the absolute path of the test project root (the
    /// directory containing <c>SourceDocParser.IntegrationTests.csproj</c>).
    /// Walks up from <see cref="AppContext.BaseDirectory"/> so the
    /// path resolves regardless of the test binary's nested bin path.
    /// </summary>
    /// <returns>Absolute path to the test project root.</returns>
    /// <exception cref="DirectoryNotFoundException">When no parent contains the marker csproj.</exception>
    private static string LocateProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SourceDocParser.IntegrationTests.csproj")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate SourceDocParser.IntegrationTests project root.");
    }

    /// <summary>
    /// Returns the absolute path of <paramref name="toolName"/> as it
    /// lives inside the venv layout for the current OS -- <c>bin/</c>
    /// on Unix, <c>Scripts/</c> on Windows, with a <c>.exe</c> suffix
    /// on Windows.
    /// </summary>
    /// <param name="venvDir">Absolute path to the venv root.</param>
    /// <param name="toolName">Tool basename (no extension).</param>
    /// <returns>Absolute path to the venv-local executable.</returns>
    private static string ResolveVenvBinary(string venvDir, string toolName)
    {
        var subdir = OperatingSystem.IsWindows() ? "Scripts" : "bin";
        var ext = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
        return Path.Combine(venvDir, subdir, toolName + ext);
    }

    /// <summary>Creates an isolated Python environment and installs the fixture requirements.</summary>
    /// <param name="venvDir">Absolute path to the venv root.</param>
    /// <param name="requirements">Absolute path to the pip requirements file.</param>
    /// <returns>A task representing the asynchronous bootstrap.</returns>
    /// <exception cref="InvalidOperationException">Thrown when <c>exit != 0</c>.</exception>
    private static async Task EnsureVenvAsync(string venvDir, string requirements)
    {
        var (exit, stdout, stderr) = await RunAsync("python3", ["-m", "venv", venvDir], workingDirectory: null);
        if (exit != 0)
        {
            throw new InvalidOperationException(
                $"Failed to create venv at '{venvDir}'.\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");
        }

        var pip = ResolveVenvBinary(venvDir, "pip");
        var (pipExit, pipStdout, pipStderr) = await RunAsync(pip, ["install", "-r", requirements], workingDirectory: null);
        if (pipExit != 0)
        {
            throw new InvalidOperationException(
                $"pip install failed.\nSTDOUT:\n{pipStdout}\nSTDERR:\n{pipStderr}");
        }
    }

    /// <summary>Spawns <paramref name="tool"/> with <paramref name="args"/> in <paramref name="workingDirectory"/> and captures stdout / stderr for any failure message.</summary>
    /// <param name="tool">Executable.</param>
    /// <param name="args">Arguments.</param>
    /// <param name="workingDirectory">Working directory; <see langword="null"/> inherits the current process directory.</param>
    /// <returns>The exit code plus captured streams.</returns>
    /// <exception cref="InvalidOperationException">Thrown when <c>Process.Start(startInfo)</c> is <see langword="null"/>.</exception>
    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(string tool, string[] args, string? workingDirectory)
    {
        var startInfo = new ProcessStartInfo { FileName = tool, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, };

        if (workingDirectory is not null)
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start {tool}");

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
#if NET11_0_OR_GREATER
        var status = await process.WaitForExitStatusAsync();
        var exitCode = status.Signal is null ? status.ExitCode : -1;
#else
        await process.WaitForExitAsync();
        var exitCode = process.ExitCode;
#endif
        return (exitCode, await stdoutTask, await stderrTask);
    }
}
