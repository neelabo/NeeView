using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace NeeView.EnhanceFilters
{
    /// <summary>
    /// Parses NeeView effect files (format version 1).
    /// </summary>
    public static partial class FilterParser
    {
        public const string Magic = "//!NEEVIEW EFFECT";
        public const int SupportedVersion = 1;

        private static readonly HashSet<string> s_blockKinds = ["NEEVIEW", "PARAMETER", "TEXTURE", "SAMPLER", "COMMON", "PASS"];
        private static readonly string[] s_sizeVariables = ["INPUT_WIDTH", "INPUT_HEIGHT", "TARGET_WIDTH", "TARGET_HEIGHT", "SOURCE_WIDTH", "SOURCE_HEIGHT"];
        private static readonly string[] s_outputVariables = ["OUTPUT_WIDTH", "OUTPUT_HEIGHT"];

        [GeneratedRegex(@"^//!(\w+)(?:\s+(.*?))?\s*$")]
        private static partial Regex DirectiveRegex();

        [GeneratedRegex(@"^[A-Za-z_]\w*$")]
        private static partial Regex IdentifierRegex();

        [GeneratedRegex(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
        private static partial Regex CommentRegex();

        [GeneratedRegex(@"^\s*Texture2D(?:\s*<\s*\w+\s*>)?\s+(\w+)\s*;\s*$")]
        private static partial Regex TextureDeclarationRegex();

        [GeneratedRegex(@"^\s*SamplerState\s+(\w+)\s*;\s*$")]
        private static partial Regex SamplerDeclarationRegex();

        [GeneratedRegex(@"^\s*(float|int)\s+(\w+)\s*;\s*$")]
        private static partial Regex ParameterDeclarationRegex();


        public static FilterEffect ParseFile(string path)
        {
            var fullPath = Path.GetFullPath(path);
            return Parse(File.ReadAllText(fullPath), fullPath);
        }

        /// <summary>
        /// Reads and checks only the file header, up to the first block after it, so that an effect can be
        /// listed without reading its code (which can be very large). <see cref="ParseFile"/> checks the rest.
        /// </summary>
        public static FilterHeader ReadHeader(string path)
        {
            var fullPath = Path.GetFullPath(path);
            var context = new Context(fullPath);
            var lines = new List<string>();
            using (var reader = new StreamReader(fullPath, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    if (lines.Count > 0)
                    {
                        var m = DirectiveRegex().Match(line.TrimEnd());
                        if (m.Success && m.Groups[1].Value != "NEEVIEW" && s_blockKinds.Contains(m.Groups[1].Value)) break;
                    }
                    lines.Add(line);
                }
            }

            var blocks = SplitBlocks(string.Join("\n", lines), context);
            ParseHeader(blocks[0], context, out var description, out _, out _);
            return new FilterHeader(description);
        }

        public static FilterEffect Parse(string text, string path)
        {
            var context = new Context(path);
            var blocks = SplitBlocks(text, context);

            string? description = null;
            bool fp16 = false;
            FilterExpression? when = null;
            var parameters = new List<FilterParameter>();
            var textures = new List<FilterTexture>();
            var samplers = new List<FilterSampler>();
            var commons = new List<FilterCodeBlock>();
            var passes = new List<FilterPass>();

            foreach (var block in blocks)
            {
                switch (block.Kind)
                {
                    case "NEEVIEW":
                        ParseHeader(block, context, out description, out fp16, out when);
                        break;
                    case "PARAMETER":
                        parameters.Add(ParseParameter(block, context));
                        break;
                    case "TEXTURE":
                        textures.Add(ParseTexture(block, context));
                        break;
                    case "SAMPLER":
                        samplers.Add(ParseSampler(block, context));
                        break;
                    case "COMMON":
                        commons.Add(block.Code);
                        break;
                    case "PASS":
                        passes.Add(ParsePass(block, context));
                        break;
                }
            }

            Validate(context, when, parameters, textures, samplers, passes);
            return new FilterEffect(path, description, fp16, when, parameters, textures, samplers, commons, passes);
        }


        private sealed class Context(string path)
        {
            public string Path { get; } = path;

            public FilterException Error(int line, string message)
            {
                return new FilterException($"{System.IO.Path.GetFileName(Path)}({line}): {message}");
            }
        }

        private sealed record class Directive(string Key, string Value, int Line);

        private sealed class Block(string kind, string argument, int line)
        {
            public string Kind { get; } = kind;
            public string Argument { get; } = argument;
            public int Line { get; } = line;
            public List<Directive> Directives { get; } = new();
            public List<string> CodeLines { get; } = new();
            public bool CodeStarted { get; set; }
            public FilterCodeBlock Code => new(string.Join("\n", CodeLines), Line + 1);

            public Directive? Find(string key) => Directives.LastOrDefault(e => e.Key == key);

            /// <summary>Code with comments removed, for declaration matching.</summary>
            public string CodeWithoutComments => CommentRegex().Replace(string.Join("\n", CodeLines), "");
        }


        private static List<Block> SplitBlocks(string text, Context context)
        {
            var lines = text.TrimStart('﻿').Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            if (lines.Length == 0 || lines[0].TrimEnd() != Magic)
            {
                throw context.Error(1, $"the first line must be '{Magic}'");
            }

            var blocks = new List<Block>();
            Block? current = null;
            for (int i = 0; i < lines.Length; i++)
            {
                var lineNumber = i + 1;
                var line = lines[i];
                var m = DirectiveRegex().Match(line.TrimEnd());
                if (m.Success)
                {
                    var key = m.Groups[1].Value;
                    var value = m.Groups[2].Success ? m.Groups[2].Value.Trim() : "";
                    if (s_blockKinds.Contains(key))
                    {
                        if (key == "NEEVIEW" && i != 0)
                        {
                            throw context.Error(lineNumber, $"'{Magic}' is only allowed on the first line");
                        }
                        current = new Block(key, value, lineNumber);
                        blocks.Add(current);
                        continue;
                    }
                    if (current is null)
                    {
                        throw context.Error(lineNumber, "directive outside of a block");
                    }
                    if (current.CodeStarted)
                    {
                        throw context.Error(lineNumber, $"//!{key} must come before the code of its block");
                    }
                    current.Directives.Add(new Directive(key, value, lineNumber));
                    current.CodeLines.Add(""); // keep line numbers aligned for #line
                    continue;
                }

                current?.CodeLines.Add(line);
                var trimmed = line.Trim();
                if (current is not null && trimmed.Length > 0 && !trimmed.StartsWith("//", StringComparison.Ordinal))
                {
                    current.CodeStarted = true;
                }
            }
            return blocks;
        }

        private static void ParseHeader(Block block, Context context, out string? description, out bool fp16, out FilterExpression? when)
        {
            description = null;
            fp16 = false;
            when = null;
            int? version = null;

            foreach (var d in block.Directives)
            {
                switch (d.Key)
                {
                    case "VERSION":
                        if (!int.TryParse(d.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
                        {
                            throw context.Error(d.Line, $"bad version '{d.Value}'");
                        }
                        version = v;
                        break;
                    case "DESC":
                        description = d.Value;
                        break;
                    case "CAPABILITY":
                        foreach (var item in SplitList(d.Value))
                        {
                            if (item != "FP16") throw context.Error(d.Line, $"unknown capability '{item}'");
                            fp16 = true;
                        }
                        break;
                    case "WHEN":
                        when = ParseExpression(d, context);
                        break;
                    case "USE":
                        // Accepted so that ported effects parse unchanged; every helper is always available.
                        break;
                    default:
                        throw context.Error(d.Line, $"unknown directive //!{d.Key} in the file header");
                }
            }

            if (version is null)
            {
                throw context.Error(block.Line, "missing //!VERSION");
            }
            if (version != SupportedVersion)
            {
                throw context.Error(block.Line, $"unsupported format version {version} (supported: {SupportedVersion})");
            }
            if (block.CodeWithoutComments.Trim().Length > 0)
            {
                throw context.Error(block.Line, "the file header may only contain directives and comments");
            }
        }

        private static FilterParameter ParseParameter(Block block, Context context)
        {
            var m = ParameterDeclarationRegex().Match(SingleStatement(block, context, "a 'float name;' or 'int name;' declaration"));
            if (!m.Success)
            {
                throw context.Error(block.Line, "//!PARAMETER needs a 'float name;' or 'int name;' declaration");
            }
            var type = m.Groups[1].Value == "int" ? FilterParameterType.Int : FilterParameterType.Float;
            var name = m.Groups[2].Value;

            string? label = null;
            double? def = null, min = null, max = null, step = null;
            foreach (var d in block.Directives)
            {
                switch (d.Key)
                {
                    case "LABEL": label = d.Value; break;
                    case "DEFAULT": def = ParseNumber(d, context); break;
                    case "MIN": min = ParseNumber(d, context); break;
                    case "MAX": max = ParseNumber(d, context); break;
                    case "STEP": step = ParseNumber(d, context); break;
                    default: throw context.Error(d.Line, $"unknown directive //!{d.Key} in //!PARAMETER");
                }
            }
            if (def is null || min is null || max is null)
            {
                throw context.Error(block.Line, $"parameter '{name}' needs //!DEFAULT, //!MIN and //!MAX");
            }
            if (min > max || def < min || def > max)
            {
                throw context.Error(block.Line, $"parameter '{name}': //!DEFAULT must lie within //!MIN and //!MAX");
            }
            return new FilterParameter(name, type, label ?? name, def.Value, min.Value, max.Value,
                step ?? (type == FilterParameterType.Int ? 1.0 : (max.Value - min.Value) / 100.0));
        }

        private static FilterTexture ParseTexture(Block block, Context context)
        {
            var m = TextureDeclarationRegex().Match(SingleStatement(block, context, "a 'Texture2D name;' declaration"));
            if (!m.Success)
            {
                throw context.Error(block.Line, "//!TEXTURE needs a 'Texture2D name;' declaration");
            }
            var name = m.Groups[1].Value;

            FilterExpression? width = null, height = null;
            string? format = null;
            foreach (var d in block.Directives)
            {
                switch (d.Key)
                {
                    case "WIDTH": width = ParseExpression(d, context); break;
                    case "HEIGHT": height = ParseExpression(d, context); break;
                    case "FORMAT": format = d.Value; break;
                    case "SOURCE": throw context.Error(d.Line, "//!SOURCE (textures loaded from files) is not supported yet");
                    default: throw context.Error(d.Line, $"unknown directive //!{d.Key} in //!TEXTURE");
                }
            }

            if (name == FilterEffect.InputName)
            {
                if (width is not null || height is not null || format is not null)
                {
                    throw context.Error(block.Line, "INPUT is provided by NeeView and takes no //!WIDTH, //!HEIGHT or //!FORMAT");
                }
                return new FilterTexture(name, null, null, FilterFormats.Default, block.Line);
            }

            if (name == FilterEffect.OutputName)
            {
                if (format is not null)
                {
                    throw context.Error(block.Line, "the format of OUTPUT is chosen by NeeView; remove //!FORMAT");
                }
                if ((width is null) != (height is null))
                {
                    throw context.Error(block.Line, "OUTPUT needs both //!WIDTH and //!HEIGHT, or neither (= target size)");
                }
                // No size given: OUTPUT is the target size.
                width ??= FilterExpression.Parse("TARGET_WIDTH");
                height ??= FilterExpression.Parse("TARGET_HEIGHT");
                return new FilterTexture(name, width, height, FilterFormats.Default, block.Line);
            }

            if (width is null || height is null)
            {
                throw context.Error(block.Line, $"texture '{name}' needs //!WIDTH and //!HEIGHT");
            }
            format ??= FilterFormats.Default;
            if (!FilterFormats.IsSupported(format))
            {
                throw context.Error(block.Line, $"texture '{name}': unsupported //!FORMAT '{format}' (supported: {string.Join(", ", FilterFormats.Names)})");
            }
            return new FilterTexture(name, width, height, format, block.Line);
        }

        private static FilterSampler ParseSampler(Block block, Context context)
        {
            var m = SamplerDeclarationRegex().Match(SingleStatement(block, context, "a 'SamplerState name;' declaration"));
            if (!m.Success)
            {
                throw context.Error(block.Line, "//!SAMPLER needs a 'SamplerState name;' declaration");
            }
            var filter = SamplerFilter.Linear;
            var address = SamplerAddress.Clamp;
            foreach (var d in block.Directives)
            {
                switch (d.Key)
                {
                    case "FILTER":
                        filter = d.Value switch
                        {
                            "POINT" => SamplerFilter.Point,
                            "LINEAR" => SamplerFilter.Linear,
                            _ => throw context.Error(d.Line, $"//!FILTER must be POINT or LINEAR, not '{d.Value}'"),
                        };
                        break;
                    case "ADDRESS":
                        address = d.Value switch
                        {
                            "CLAMP" => SamplerAddress.Clamp,
                            "WRAP" => SamplerAddress.Wrap,
                            _ => throw context.Error(d.Line, $"//!ADDRESS must be CLAMP or WRAP, not '{d.Value}'"),
                        };
                        break;
                    default:
                        throw context.Error(d.Line, $"unknown directive //!{d.Key} in //!SAMPLER");
                }
            }
            return new FilterSampler(m.Groups[1].Value, filter, address);
        }

        private static FilterPass ParsePass(Block block, Context context)
        {
            if (!int.TryParse(block.Argument, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            {
                throw context.Error(block.Line, $"//!PASS needs a number, not '{block.Argument}'");
            }

            string? description = null;
            var style = FilterPassStyle.CS;
            var inputs = new List<string>();
            var outputs = new List<string>();
            int[]? blockSize = null;
            int[]? threads = null;
            bool deferred = false;

            foreach (var d in block.Directives)
            {
                switch (d.Key)
                {
                    case "DESC":
                        description = d.Value;
                        break;
                    case "STYLE":
                        style = d.Value switch
                        {
                            "PS" => FilterPassStyle.PS,
                            "CS" => FilterPassStyle.CS,
                            _ => throw context.Error(d.Line, $"//!STYLE must be PS or CS, not '{d.Value}'"),
                        };
                        break;
                    case "IN":
                        inputs.AddRange(SplitList(d.Value));
                        break;
                    case "OUT":
                        outputs.AddRange(SplitList(d.Value));
                        break;
                    case "BLOCK_SIZE":
                        blockSize = ParseIntList(d, context, 1, 2);
                        break;
                    case "NUM_THREADS":
                        threads = ParseIntList(d, context, 1, 3);
                        break;
                    case "DEFERRED":
                        if (d.Value.Length > 0) throw context.Error(d.Line, "//!DEFERRED takes no value");
                        deferred = true;
                        break;
                    default:
                        throw context.Error(d.Line, $"unknown directive //!{d.Key} in //!PASS");
                }
            }

            if (outputs.Count == 0)
            {
                throw context.Error(block.Line, $"pass {number} needs //!OUT");
            }

            int blockWidth = 0, blockHeight = 0, threadsX = 8, threadsY = 8, threadsZ = 1;
            if (style == FilterPassStyle.CS)
            {
                if (blockSize is null || threads is null)
                {
                    throw context.Error(block.Line, $"pass {number} (CS) needs //!BLOCK_SIZE and //!NUM_THREADS");
                }
                blockWidth = blockSize[0];
                blockHeight = blockSize.Length > 1 ? blockSize[1] : blockSize[0];
                threadsX = threads[0];
                threadsY = threads.Length > 1 ? threads[1] : 1;
                threadsZ = threads.Length > 2 ? threads[2] : 1;
            }
            else if (outputs.Count > 8)
            {
                throw context.Error(block.Line, $"pass {number}: a PS pass can have at most 8 outputs");
            }

            return new FilterPass(number, description, style, inputs, outputs, blockWidth, blockHeight, threadsX, threadsY, threadsZ, deferred, block.Code);
        }


        private static void Validate(Context context, FilterExpression? when, List<FilterParameter> parameters, List<FilterTexture> textures, List<FilterSampler> samplers, List<FilterPass> passes)
        {
            // Names: valid identifiers, unique, not reserved.
            var names = new Dictionary<string, string>();
            void AddName(string name, string what, int line)
            {
                if (!IdentifierRegex().IsMatch(name) || name.StartsWith("__", StringComparison.Ordinal))
                {
                    throw context.Error(line, $"invalid {what} name '{name}' (names starting with '__' are reserved)");
                }
                if (!names.TryAdd(name, what))
                {
                    throw context.Error(line, $"'{name}' is declared twice");
                }
            }
            foreach (var p in parameters) AddName(p.Name, "parameter", 1);
            foreach (var t in textures) AddName(t.Name, "texture", t.Line);
            foreach (var s in samplers) AddName(s.Name, "sampler", 1);

            if (!textures.Any(e => e.Name == FilterEffect.InputName))
            {
                throw context.Error(1, "missing '//!TEXTURE Texture2D INPUT;'");
            }
            var output = textures.FirstOrDefault(e => e.Name == FilterEffect.OutputName)
                ?? throw context.Error(1, "missing '//!TEXTURE Texture2D OUTPUT;'");

            // Variables in expressions.
            CheckVariables(context, output.Line, output.Width!, s_sizeVariables);
            CheckVariables(context, output.Line, output.Height!, s_sizeVariables);
            var withOutput = s_sizeVariables.Concat(s_outputVariables).ToArray();
            foreach (var t in textures.Where(e => e.Name != FilterEffect.InputName && e.Name != FilterEffect.OutputName))
            {
                CheckVariables(context, t.Line, t.Width!, withOutput);
                CheckVariables(context, t.Line, t.Height!, withOutput);
            }
            if (when is not null)
            {
                CheckVariables(context, 1, when, withOutput);
            }

            // Passes: numbered 1..n, valid inputs and outputs.
            if (passes.Count == 0)
            {
                throw context.Error(1, "no //!PASS");
            }
            var textureNames = textures.Select(e => e.Name).ToHashSet();
            for (int i = 0; i < passes.Count; i++)
            {
                var pass = passes[i];
                var line = pass.Code.Line - 1;
                if (pass.Number != i + 1)
                {
                    throw context.Error(line, $"passes must be numbered 1, 2, 3, ...; expected {i + 1}, found {pass.Number}");
                }
                foreach (var name in pass.Inputs.Concat(pass.Outputs))
                {
                    if (!textureNames.Contains(name)) throw context.Error(line, $"pass {pass.Number}: unknown texture '{name}'");
                }
                if (pass.Outputs.Contains(FilterEffect.InputName))
                {
                    throw context.Error(line, $"pass {pass.Number}: INPUT cannot be written");
                }
                var both = pass.Inputs.Intersect(pass.Outputs).FirstOrDefault();
                if (both is not null)
                {
                    throw context.Error(line, $"pass {pass.Number}: '{both}' is both read and written");
                }
                if (pass.Outputs.Distinct().Count() != pass.Outputs.Count || pass.Inputs.Distinct().Count() != pass.Inputs.Count)
                {
                    throw context.Error(line, $"pass {pass.Number}: a texture is listed twice");
                }
                if (pass.Deferred && (pass.Outputs.Count != 1 || pass.Outputs[0] != FilterEffect.OutputName))
                {
                    throw context.Error(line, $"pass {pass.Number}: a //!DEFERRED pass must write OUTPUT and nothing else");
                }
                if (pass.Inputs.Count > 64)
                {
                    throw context.Error(line, $"pass {pass.Number}: too many inputs");
                }
            }
        }

        private static void CheckVariables(Context context, int line, FilterExpression expression, string[] allowed)
        {
            foreach (var name in expression.Variables)
            {
                if (!allowed.Contains(name))
                {
                    throw context.Error(line, $"'{name}' cannot be used in '{expression.Text}' (allowed: {string.Join(", ", allowed)})");
                }
            }
        }


        private static string SingleStatement(Block block, Context context, string what)
        {
            var code = block.CodeWithoutComments.Trim();
            if (code.Length == 0)
            {
                throw context.Error(block.Line, $"//!{block.Kind} needs {what}");
            }
            return code;
        }

        private static FilterExpression ParseExpression(Directive d, Context context)
        {
            try
            {
                return FilterExpression.Parse(d.Value);
            }
            catch (FilterException ex)
            {
                throw context.Error(d.Line, ex.Message);
            }
        }

        private static double ParseNumber(Directive d, Context context)
        {
            if (!double.TryParse(d.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                throw context.Error(d.Line, $"//!{d.Key} needs a number, not '{d.Value}'");
            }
            return value;
        }

        private static int[] ParseIntList(Directive d, Context context, int minCount, int maxCount)
        {
            var items = SplitList(d.Value);
            var values = new int[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                if (!int.TryParse(items[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out values[i]) || values[i] <= 0)
                {
                    throw context.Error(d.Line, $"//!{d.Key} needs positive integers, not '{d.Value}'");
                }
            }
            if (values.Length < minCount || values.Length > maxCount)
            {
                throw context.Error(d.Line, $"//!{d.Key} takes {minCount} to {maxCount} values");
            }
            return values;
        }

        private static List<string> SplitList(string value)
        {
            return value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        }
    }
}
