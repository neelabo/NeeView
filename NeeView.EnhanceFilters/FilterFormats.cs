using System.Collections.Generic;
using Vortice.DXGI;

namespace NeeView.EnhanceFilters
{
    /// <summary>
    /// Texture formats allowed in //!FORMAT (all support typed UAV stores on feature level 11_0).
    /// </summary>
    public static class FilterFormats
    {
        public const string Default = "R16G16B16A16_FLOAT";

        private static readonly Dictionary<string, (Format Format, int Components)> s_formats = new()
        {
            ["R8_UNORM"] = (Format.R8_UNorm, 1),
            ["R8G8_UNORM"] = (Format.R8G8_UNorm, 2),
            ["R8G8B8A8_UNORM"] = (Format.R8G8B8A8_UNorm, 4),
            ["R10G10B10A2_UNORM"] = (Format.R10G10B10A2_UNorm, 4),
            ["R11G11B10_FLOAT"] = (Format.R11G11B10_Float, 3),
            ["R16_UNORM"] = (Format.R16_UNorm, 1),
            ["R16G16_UNORM"] = (Format.R16G16_UNorm, 2),
            ["R16G16B16A16_UNORM"] = (Format.R16G16B16A16_UNorm, 4),
            ["R16_FLOAT"] = (Format.R16_Float, 1),
            ["R16G16_FLOAT"] = (Format.R16G16_Float, 2),
            ["R16G16B16A16_FLOAT"] = (Format.R16G16B16A16_Float, 4),
            ["R32_FLOAT"] = (Format.R32_Float, 1),
            ["R32G32_FLOAT"] = (Format.R32G32_Float, 2),
            ["R32G32B32A32_FLOAT"] = (Format.R32G32B32A32_Float, 4),
        };

        public static bool IsSupported(string name) => s_formats.ContainsKey(name);

        public static Format ToDxgi(string name) => s_formats[name].Format;

        /// <summary>Number of components, which decides the HLSL type of RWTexture2D (float, float2, ...).</summary>
        public static int Components(string name) => s_formats[name].Components;

        public static IEnumerable<string> Names => s_formats.Keys;
    }
}
