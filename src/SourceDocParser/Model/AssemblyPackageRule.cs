// Copyright (c) Glenn Watson and Contributors. All rights reserved.
// Glenn Watson and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

namespace SourceDocParser.Model;

/// <summary>Maps assemblies matching an identifier prefix onto a logical package name during metadata grouping.</summary>
/// <param name="PackageName">Target logical package or folder name.</param>
/// <param name="AssemblyPrefix">Assembly name prefix matched with exact or dot-delimited semantics.</param>
[System.Diagnostics.DebuggerDisplay("AssemblyPackageRule: {AssemblyPrefix} -> {PackageName}")]
public readonly record struct AssemblyPackageRule(string PackageName, string AssemblyPrefix);
