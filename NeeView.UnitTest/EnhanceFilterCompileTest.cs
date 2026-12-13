using NeeView.EnhanceFilters;
using System.IO;

namespace NeeView.UnitTest
{
    /// <summary>
    /// Compiling effect sources: non-ASCII text, and the predefined macros (MP_*) and types (MF*) that ported effects use.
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
        public void NonAsciiTextCompiles()
        {
            // In UTF-8 this source has more bytes than characters: all of it must reach the compiler.
            CompileAll(Header + PsPass + """
                // 中文註解：這一行會讓 UTF-8 的位元組數多於字元數。
                // 日本語のコメントと記号 ×÷→
                """);
        }

        [Fact]
        public void PredefinedMacrosHaveThePassValues()
        {
            CompileAll(Header + """
                //!PASS 1
                //!IN INPUT
                //!OUT OUTPUT
                //!BLOCK_SIZE 16, 8
                //!NUM_THREADS 64

                #if MP_BLOCK_WIDTH != 16 || MP_BLOCK_HEIGHT != 8 || MP_NUM_THREADS_X != 64 || MP_NUM_THREADS_Y != 1 || MP_NUM_THREADS_Z != 1
                #error wrong predefined macros
                #endif

                void Pass1(uint2 blockStart, uint3 threadId)
                {
                    uint2 gxy = blockStart + Rmp8x8(threadId.x);
                    if (gxy.x >= GetOutputSize().x || gxy.y >= GetOutputSize().y) return;
                    OUTPUT[gxy] = INPUT[gxy];
                }

                """);
        }

        [Fact]
        public void BlockMacrosOnlyInComputePasses()
        {
            CompileAll(Header + """
                //!COMMON
                #ifdef MP_BLOCK_WIDTH
                #error MP_BLOCK_WIDTH is for compute passes only
                #endif

                """ + PsPass);
        }

        [Fact]
        public void Fp16MacroFollowsCapability()
        {
            CompileAll(Header.Replace("//!VERSION 1", "//!VERSION 1\n//!CAPABILITY FP16") + """
                //!COMMON
                #ifndef MP_FP16
                #error MP_FP16 missing
                #endif

                """ + PsPass);

            CompileAll(Header + """
                //!COMMON
                #ifdef MP_FP16
                #error MP_FP16 without the capability
                #endif

                """ + PsPass);
        }

        [Fact]
        public void OneComponentTypesExist()
        {
            CompileAll(Header + """
                //!COMMON
                MF1 Scale(MF1 x) { MF1x1 m = { 2.0 }; return mul(x, m); }

                //!PASS 1
                //!STYLE PS
                //!IN INPUT
                //!OUT OUTPUT

                float4 Pass1(float2 pos)
                {
                    MF4x1 column = { 1, 2, 3, 4 };
                    return INPUT.SampleLevel(sam, pos, 0) * Scale(column[0].x);
                }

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
