using NeeView.EnhanceFilters;
using System.IO;

namespace NeeView.UnitTest
{
    /// <summary>
    /// Compiling effect sources with non-ASCII text.
    /// </summary>
    public class EnhanceFilterCompileTest
    {
        private const string Header = """
            //!NEEVIEW EFFECT
            //!VERSION 1

            //!TEXTURE
            Texture2D INPUT;

            //!TEXTURE
            //!WIDTH INPUT_WIDTH
            //!HEIGHT INPUT_HEIGHT
            Texture2D OUTPUT;

            //!SAMPLER
            //!FILTER POINT
            SamplerState sam;

            """;

        private const string PsPass = """
            //!PASS 1
            //!STYLE PS
            //!IN INPUT
            //!OUT OUTPUT

            float4 Pass1(float2 pos)
            {
                return INPUT.SampleLevel(sam, pos, 0);
            }

            """;


        [Fact]
        public void NonAsciiTextCompilesTest()
        {
            // In UTF-8 this source has more bytes than characters: all of it must reach the compiler.
            CompileAll(Header + PsPass + """
                // 中文註解：這一行會讓 UTF-8 的位元組數多於字元數。
                // 日本語のコメントと記号 ×÷→
                """);
        }


        private static void CompileAll(string text)
        {
            var path = Path.Combine(Path.GetTempPath(), $"NeeView.EnhanceFilterCompileTest.{Guid.NewGuid():N}.hlsl");
            File.WriteAllText(path, text.Replace("\r\n", "\n"));
            try
            {
                var effect = FilterParser.ParseFile(path);
                foreach (var pass in effect.Passes)
                {
                    ShaderCompiler.Compile(FilterPassSource.Build(effect, pass), $"{path} (pass {pass.Number})");
                }
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
