// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Program.OpenCLOptions.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime.OpenCL;
using ILGPUC.Backends;
using ILGPUC.Backends.OpenCL;
using System.Collections.Generic;
using System.CommandLine;

namespace ILGPUC;

sealed partial class Program
{
    /// <summary>
    /// Represents options for the OpenCL backend.
    /// </summary>
    sealed class OpenCLOptions : BackendOptions
    {
        /// <summary>
        /// OpenCL C language version string (e.g. <c>2.0</c>, <c>1.2</c>).
        /// </summary>
        readonly Option<string> _openclVersionOption = new("--opencl-version")
        {
            Description = "OpenCL C version to use (e.g. 2.0, 1.2)",
            DefaultValueFactory = _ => "2.0"
        };

        /// <summary>
        /// OpenCL compilation targets (<c>intel</c>, <c>amd</c>, <c>amd32</c>, or
        /// <c>source</c>): one backend is generated per target, and any other name
        /// is rejected.
        /// </summary>
        readonly Option<string[]> _openclTargetOption = new("--opencl-target")
        {
            Description =
                "OpenCL compilation target: intel (sub-groups of 16), " +
                "amd (wavefronts of 64: GCN, CDNA), " +
                "amd32 (wavefronts of 32: RDNA), " +
                "source (the driver picks; default: source)",
            DefaultValueFactory = _ => ["source"],
            AllowMultipleArgumentsPerToken = true,
        };

        /// <summary>
        /// Registers all options to control OpenCL compilation properties
        /// with the command.
        /// </summary>
        /// <param name="command">The command to attach options to.</param>
        public OpenCLOptions(Command command) : base(BackendType.OpenCL)
        {
            _openclTargetOption.Validators.Add(result =>
            {
                foreach (var target in result.GetValueOrDefault<string[]>() ?? [])
                {
                    if (OpenCLTargets.IsKnown(target))
                        continue;
                    result.AddError(
                        $"Unknown OpenCL target '{target}'. Valid targets are: " +
                        string.Join(", ", OpenCLTargets.Names) + ".");
                }
            });
            command.Add(_openclVersionOption);
            command.Add(_openclTargetOption);
        }

        /// <summary>
        /// Creates OpenCL backend instances with desired configurations.
        /// </summary>
        public override IEnumerable<Backend> CreateBackends(
            CompilationProperties properties,
            ParseResult parseResult)
        {
            var versionStr = parseResult.GetRequiredValue(_openclVersionOption);
            if (!CLCVersion.TryParse(versionStr, out var version))
                version = CLCVersion.CL20;

            var targets = parseResult.GetRequiredValue(_openclTargetOption);
            foreach (var target in targets)
            {
                yield return OpenCLTargets.CreateBackend(
                    target,
                    version.Major,
                    version.Minor);
            }
        }
    }
}
