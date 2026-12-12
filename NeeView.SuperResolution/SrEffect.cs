using System.Collections.Generic;

namespace NeeView.SuperResolution
{
    /// <summary>
    /// A parsed NeeView effect file (FORMAT.md v1).
    /// </summary>
    public sealed class SrEffect
    {
        public const string InputName = "INPUT";
        public const string OutputName = "OUTPUT";

        public SrEffect(string path, string? description, bool fp16, SrExpression? when,
            IReadOnlyList<SrParameter> parameters, IReadOnlyList<SrTexture> textures, IReadOnlyList<SrSampler> samplers,
            IReadOnlyList<SrCodeBlock> commons, IReadOnlyList<SrPass> passes)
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
        public SrExpression? When { get; }

        public IReadOnlyList<SrParameter> Parameters { get; }

        /// <summary>All textures, INPUT and OUTPUT included, in declaration order.</summary>
        public IReadOnlyList<SrTexture> Textures { get; }

        public IReadOnlyList<SrSampler> Samplers { get; }

        public IReadOnlyList<SrCodeBlock> Commons { get; }

        public IReadOnlyList<SrPass> Passes { get; }

        public SrTexture GetTexture(string name)
        {
            foreach (var texture in Textures)
            {
                if (texture.Name == name) return texture;
            }
            throw new KeyNotFoundException(name);
        }
    }

    public enum SrParameterType
    {
        Float,
        Int,
    }

    public sealed record class SrParameter(string Name, SrParameterType Type, string Label, double Default, double Min, double Max, double Step);

    /// <summary>
    /// A //!TEXTURE. Width and Height are null for INPUT (provided by the host).
    /// </summary>
    public sealed record class SrTexture(string Name, SrExpression? Width, SrExpression? Height, string Format, int Line);

    public enum SrFilter
    {
        Point,
        Linear,
    }

    public enum SrAddress
    {
        Clamp,
        Wrap,
    }

    public sealed record class SrSampler(string Name, SrFilter Filter, SrAddress Address);

    /// <summary>
    /// HLSL code of a block with the 1-based line number of its first line in the source file.
    /// </summary>
    public sealed record class SrCodeBlock(string Code, int Line);

    public enum SrPassStyle
    {
        PS,
        CS,
    }

    public sealed record class SrPass(int Number, string? Description, SrPassStyle Style,
        IReadOnlyList<string> Inputs, IReadOnlyList<string> Outputs,
        int BlockWidth, int BlockHeight, int ThreadsX, int ThreadsY, int ThreadsZ,
        bool Deferred, SrCodeBlock Code);
}
