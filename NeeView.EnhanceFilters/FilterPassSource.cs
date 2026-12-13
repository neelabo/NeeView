using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NeeView.EnhanceFilters
{
    /// <summary>
    /// Builds the complete HLSL source that is compiled for one pass (FORMAT.md §1, §8).
    /// </summary>
    /// <remarks>
    /// Order: prelude, parameter cbuffer, texture and sampler declarations, //!COMMON blocks,
    /// the pass block, generated entry point. User code is preceded by #line so that compiler
    /// messages point at the effect file. #include "..." is expanded here (relative to the
    /// including file) so that the cache key covers included files too.
    /// </remarks>
    public static partial class FilterPassSource
    {
        public const string EntryPoint = "__NV_Main";
        public const string Profile = "cs_5_0";

        [GeneratedRegex(@"^\s*#\s*include\s*([""<])([^"">]+)[\"">]\s*$")]
        private static partial Regex IncludeRegex();

        [GeneratedRegex(@"^\s*#\s*pragma\s+once\s*$")]
        private static partial Regex PragmaOnceRegex();


        public static string Build(FilterEffect effect, FilterPass pass)
        {
            var sb = new StringBuilder();
            sb.Append(Prelude(effect, pass));

            if (effect.Parameters.Count > 0)
            {
                sb.AppendLine("cbuffer __NV_Parameters : register(b1)");
                sb.AppendLine("{");
                foreach (var p in effect.Parameters)
                {
                    sb.AppendLine($"    {(p.Type == FilterParameterType.Int ? "int" : "float")} {p.Name};");
                }
                sb.AppendLine("};");
            }

            // Inputs first (t0..), then the remaining textures so that //!COMMON code may name them.
            int slot = 0;
            foreach (var name in pass.Inputs)
            {
                sb.AppendLine($"Texture2D<float4> {name} : register(t{slot++});");
            }
            foreach (var texture in effect.Textures)
            {
                if (pass.Inputs.Contains(texture.Name) || pass.Outputs.Contains(texture.Name)) continue;
                sb.AppendLine($"Texture2D<float4> {texture.Name} : register(t{slot++});");
            }
            for (int i = 0; i < pass.Outputs.Count; i++)
            {
                var type = HlslType(OutputComponents(effect, pass.Outputs[i]));
                var name = pass.Style == FilterPassStyle.CS ? pass.Outputs[i] : $"__NV_Out{i}";
                sb.AppendLine($"RWTexture2D<{type}> {name} : register(u{i});");
            }
            for (int i = 0; i < effect.Samplers.Count; i++)
            {
                sb.AppendLine($"SamplerState {effect.Samplers[i].Name} : register(s{i});");
            }

            var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var common in effect.Commons)
            {
                AppendCode(sb, common, effect.Path, included);
            }
            AppendCode(sb, pass.Code, effect.Path, included);

            sb.AppendLine("#line 1 \"NeeView entry point\"");
            sb.Append(EntryPointCode(effect, pass));
            return sb.ToString();
        }

        /// <summary>
        /// Number of components of an output texture (decides float / float2 / float3 / float4).
        /// </summary>
        public static int OutputComponents(FilterEffect effect, string name)
        {
            return name == FilterEffect.OutputName ? 4 : FilterFormats.Components(effect.GetTexture(name).Format);
        }

        private static string HlslType(int components) => components == 1 ? "float" : $"float{components}";

        private static string Swizzle(int components) => components switch
        {
            1 => ".x",
            2 => ".xy",
            3 => ".xyz",
            _ => "",
        };


        private static string Prelude(FilterEffect effect, FilterPass pass)
        {
            var scalar = effect.Fp16 ? "min16float" : "float";
            var sb = new StringBuilder();
            sb.AppendLine("#line 1 \"NeeView prelude\"");

            // Macros Magpie predefines (FORMAT.md §8), so that ported effects compile unchanged.
            if (effect.Fp16)
            {
                sb.AppendLine("#define MP_FP16");
            }
            if (pass.Style == FilterPassStyle.CS)
            {
                sb.AppendLine($"#define MP_BLOCK_WIDTH {pass.BlockWidth}");
                sb.AppendLine($"#define MP_BLOCK_HEIGHT {pass.BlockHeight}");
                sb.AppendLine($"#define MP_NUM_THREADS_X {pass.ThreadsX}");
                sb.AppendLine($"#define MP_NUM_THREADS_Y {pass.ThreadsY}");
                sb.AppendLine($"#define MP_NUM_THREADS_Z {pass.ThreadsZ}");
            }

            sb.AppendLine($"#define MF {scalar}");
            for (int n = 1; n <= 4; n++)
            {
                sb.AppendLine($"#define MF{n} {scalar}{n}");
            }
            for (int n = 1; n <= 4; n++)
            {
                for (int m = 1; m <= 4; m++)
                {
                    sb.AppendLine($"#define MF{n}x{m} {scalar}{n}x{m}");
                }
            }
            sb.Append("""
                cbuffer __NV_Constants : register(b0)
                {
                    uint2 __NV_inputSize;
                    uint2 __NV_outputSize;
                    uint2 __NV_targetSize;
                    uint2 __NV_sourceSize;
                    uint2 __NV_passSize;
                    uint2 __NV_reserved;
                    float2 __NV_inputPt;
                    float2 __NV_outputPt;
                    float2 __NV_passPt;
                    float2 __NV_scale;
                };

                uint2 GetInputSize() { return __NV_inputSize; }
                float2 GetInputPt() { return __NV_inputPt; }
                uint2 GetOutputSize() { return __NV_outputSize; }
                float2 GetOutputPt() { return __NV_outputPt; }
                float2 GetScale() { return __NV_scale; }
                uint2 GetTargetSize() { return __NV_targetSize; }
                uint2 GetSourceSize() { return __NV_sourceSize; }

                uint __NV_Bfe(uint src, uint off, uint bits) { uint mask = (1u << bits) - 1u; return (src >> off) & mask; }
                uint __NV_BfiM(uint src, uint ins, uint bits) { uint mask = (1u << bits) - 1u; return (ins & mask) | (src & (~mask)); }
                // Remaps a linear thread index 0..63 onto an 8x8 tile.
                uint2 Rmp8x8(uint a) { return uint2(__NV_Bfe(a, 1u, 3u), __NV_BfiM(__NV_Bfe(a, 3u, 3u), a, 1u)); }

                """);
            for (int n = 2; n <= 4; n++)
            {
                for (int m = 2; m <= 4; m++)
                {
                    sb.AppendLine($"MF{m} MulAdd(MF{n} x, MF{n}x{m} y, MF{m} a) {{ return mul(x, y) + a; }}");
                }
            }
            return sb.ToString();
        }

        private static string EntryPointCode(FilterEffect effect, FilterPass pass)
        {
            var sb = new StringBuilder();
            if (pass.Style == FilterPassStyle.CS)
            {
                sb.AppendLine($"[numthreads({pass.ThreadsX}, {pass.ThreadsY}, {pass.ThreadsZ})]");
                sb.AppendLine($"void {EntryPoint}(uint3 __NV_tid : SV_GroupThreadID, uint3 __NV_gid : SV_GroupID)");
                sb.AppendLine("{");
                sb.AppendLine($"    Pass{pass.Number}(__NV_gid.xy * uint2({pass.BlockWidth}, {pass.BlockHeight}), __NV_tid);");
                sb.AppendLine("}");
                return sb.ToString();
            }

            sb.AppendLine("[numthreads(8, 8, 1)]");
            sb.AppendLine($"void {EntryPoint}(uint3 __NV_id : SV_DispatchThreadID)");
            sb.AppendLine("{");
            sb.AppendLine("    if (__NV_id.x >= __NV_passSize.x || __NV_id.y >= __NV_passSize.y) return;");
            sb.AppendLine("    float2 __NV_pos = (float2(__NV_id.xy) + 0.5) * __NV_passPt;");
            if (pass.Outputs.Count == 1)
            {
                sb.AppendLine($"    float4 __NV_r0 = Pass{pass.Number}(__NV_pos);");
            }
            else
            {
                var results = string.Join(", ", Enumerable.Range(0, pass.Outputs.Count).Select(i => $"__NV_r{i}"));
                sb.AppendLine($"    float4 {results};");
                sb.AppendLine($"    Pass{pass.Number}(__NV_pos, {results});");
            }
            for (int i = 0; i < pass.Outputs.Count; i++)
            {
                sb.AppendLine($"    __NV_Out{i}[__NV_id.xy] = __NV_r{i}{Swizzle(OutputComponents(effect, pass.Outputs[i]))};");
            }
            sb.AppendLine("}");
            return sb.ToString();
        }


        private static void AppendCode(StringBuilder sb, FilterCodeBlock block, string path, HashSet<string> included)
        {
            AppendCode(sb, block.Code, block.Line, path, included, 0);
        }

        private static void AppendCode(StringBuilder sb, string code, int firstLine, string path, HashSet<string> included, int depth)
        {
            if (depth > 16)
            {
                throw new FilterException($"{Path.GetFileName(path)}: #include nesting is too deep");
            }

            sb.AppendLine($"#line {firstLine} \"{LinePath(path)}\"");
            var lines = code.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var m = IncludeRegex().Match(line);
                if (m.Success)
                {
                    if (m.Groups[1].Value == "<")
                    {
                        throw new FilterException($"{Path.GetFileName(path)}({firstLine + i}): only #include \"file\" is supported");
                    }
                    var target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path) ?? ".", m.Groups[2].Value));
                    if (!File.Exists(target))
                    {
                        throw new FilterException($"{Path.GetFileName(path)}({firstLine + i}): cannot open include file '{m.Groups[2].Value}'");
                    }
                    var text = File.ReadAllText(target).TrimStart('﻿').Replace("\r\n", "\n").Replace('\r', '\n');
                    var once = text.Split('\n').Any(e => PragmaOnceRegex().IsMatch(e));
                    if (!once || included.Add(target))
                    {
                        var body = string.Join("\n", text.Split('\n').Select(e => PragmaOnceRegex().IsMatch(e) ? "" : e));
                        AppendCode(sb, body, 1, target, included, depth + 1);
                    }
                    sb.AppendLine($"#line {firstLine + i + 1} \"{LinePath(path)}\"");
                    continue;
                }
                sb.AppendLine(line);
            }
        }

        private static string LinePath(string path) => path.Replace('\\', '/').Replace("\"", "");
    }
}
