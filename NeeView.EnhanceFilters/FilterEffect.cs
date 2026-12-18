using System.Collections.Generic;

namespace NeeView.EnhanceFilters
{
    /// <summary>
    /// A parsed NeeView effect file (format version 1).
    /// </summary>
    public sealed class FilterEffect
    {
        public const string InputName = "INPUT";
        public const string OutputName = "OUTPUT";

        public FilterEffect(string path, string? description, bool fp16, FilterExpression? when,
            IReadOnlyList<FilterParameter> parameters, IReadOnlyList<FilterTexture> textures, IReadOnlyList<FilterSampler> samplers,
            IReadOnlyList<FilterCodeBlock> commons, IReadOnlyList<FilterPass> passes)
        {
            Path = path;
            Description = description;
            Fp16 = fp16;
            When = when;
            Parameters = parameters;
            Textures = textures;
            Samplers = samplers;
            Commons = commons;
            Passes = passes;
        }

        /// <summary>Full path of the effect file.</summary>
        public string Path { get; }

        /// <summary>//!DESC of the file, or null.</summary>
        public string? Description { get; }

        /// <summary>//!CAPABILITY FP16: MF types are min16float.</summary>
        public bool Fp16 { get; }

        /// <summary>//!WHEN, or null when the effect always runs.</summary>
        public FilterExpression? When { get; }

        public IReadOnlyList<FilterParameter> Parameters { get; }

        /// <summary>All textures, INPUT and OUTPUT included, in declaration order.</summary>
        public IReadOnlyList<FilterTexture> Textures { get; }

        public IReadOnlyList<FilterSampler> Samplers { get; }

        public IReadOnlyList<FilterCodeBlock> Commons { get; }

        public IReadOnlyList<FilterPass> Passes { get; }

        public FilterTexture GetTexture(string name)
        {
            foreach (var texture in Textures)
            {
                if (texture.Name == name) return texture;
            }
            throw new KeyNotFoundException(name);
        }
    }

    /// <summary>
    /// What <see cref="FilterParser.ReadHeader"/> reads: the file header only.
    /// </summary>
    /// <param name="Description">//!DESC of the file, or null.</param>
    public sealed record class FilterHeader(string? Description);

    public enum FilterParameterType
    {
        Float,
        Int,
    }

    public sealed record class FilterParameter(string Name, FilterParameterType Type, string Label, double Default, double Min, double Max, double Step);

    /// <summary>
    /// A //!TEXTURE. Width and Height are null for INPUT (provided by the host).
    /// </summary>
    public sealed record class FilterTexture(string Name, FilterExpression? Width, FilterExpression? Height, string Format, int Line);

    public enum SamplerFilter
    {
        Point,
        Linear,
    }

    public enum SamplerAddress
    {
        Clamp,
        Wrap,
    }

    public sealed record class FilterSampler(string Name, SamplerFilter Filter, SamplerAddress Address);

    /// <summary>
    /// HLSL code of a block with the 1-based line number of its first line in the source file.
    /// </summary>
    public sealed record class FilterCodeBlock(string Code, int Line);

    public enum FilterPassStyle
    {
        PS,
        CS,
    }

    public sealed record class FilterPass(int Number, string? Description, FilterPassStyle Style,
        IReadOnlyList<string> Inputs, IReadOnlyList<string> Outputs,
        int BlockWidth, int BlockHeight, int ThreadsX, int ThreadsY, int ThreadsZ,
        bool Deferred, FilterCodeBlock Code);
}
