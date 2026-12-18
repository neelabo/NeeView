using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace NeeView.EnhanceFilters
{
    /// <summary>
    /// Runs a chain of effect layers on an image.
    /// </summary>
    /// <remarks>
    /// <see cref="Run"/> uses the device and must not be called from two threads at once.
    /// <see cref="Prepare"/> only compiles and may be called from any thread.
    /// </remarks>
    public sealed class FilterRunner : IDisposable
    {
        private const int MaxTextureSize = 16384;

        private const string PackSource = """
            Texture2D<float4> __NV_Color : register(t0);
            Texture2D<float4> __NV_Alpha : register(t1);
            RWTexture2D<unorm float4> __NV_Target : register(u0);
            SamplerState __NV_Linear : register(s0);
            cbuffer __NV_Pack : register(b0) { uint2 __NV_size; float2 __NV_pt; };

            // Final pass: float color -> 8-bit BGRA, alpha taken from the source image.
            [numthreads(8, 8, 1)]
            void __NV_Main(uint3 id : SV_DispatchThreadID)
            {
                if (id.x >= __NV_size.x || id.y >= __NV_size.y) return;
                float2 pos = (float2(id.xy) + 0.5) * __NV_pt;
                float3 c = saturate(__NV_Color.Load(int3(id.xy, 0)).rgb);
                float a = __NV_Alpha.SampleLevel(__NV_Linear, pos, 0).a;
                // R8G8B8A8 storage holding B, G, R, A: the bytes come out in BGRA order.
                __NV_Target[id.xy] = float4(c.b, c.g, c.r, a);
            }
            """;

        private readonly GpuDevice _device;
        private readonly ShaderCompiler _compiler;
        private readonly ID3D11Buffer _constants;
        private readonly ID3D11Buffer _packConstants;

        // Textures are reused across passes and runs instead of being created for every pass: a
        // released Direct3D resource is only destroyed when the context is flushed, so creating a
        // texture per pass made every run hold all of them (gigabytes for a large model).
        private readonly Dictionary<(int, int, Format, bool), Stack<GpuTexture>> _pool = new();
        private readonly Dictionary<(int, int), ID3D11Texture2D> _staging = new();
        private readonly HashSet<(int, int)> _stagingUsed = new();
        private int _run;
        private bool _disposed;


        public FilterRunner(GpuDevice device, ShaderCompiler compiler)
        {
            _device = device;
            _compiler = compiler;
            _constants = device.Device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<Constants>(), BindFlags.ConstantBuffer));
            _packConstants = device.Device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<PackConstants>(), BindFlags.ConstantBuffer));
        }


        public GpuDevice Device => _device;

        /// <summary>Number of passes executed by the last <see cref="Run"/>.</summary>
        public int LastPassCount { get; private set; }

        /// <summary>Number of textures the last <see cref="Run"/> had to create (the others came from the pool).</summary>
        internal int LastCreatedTextureCount { get; private set; }

        /// <summary>Number of textures kept for the next run.</summary>
        internal int PooledTextureCount => _pool.Values.Sum(e => e.Count);


        /// <summary>
        /// Compiles every pass of an effect, or loads it from the cache (see <see cref="ShaderCompiler.CompileEffect"/>).
        /// Thread-safe; does not use the device.
        /// </summary>
        /// <exception cref="FilterException">A pass failed to compile.</exception>
        public byte[][] Prepare(FilterEffect effect) => _compiler.CompileEffect(effect);

        /// <summary>
        /// Runs the layers on an image.
        /// </summary>
        /// <param name="image">Source image (BGRA, straight alpha).</param>
        /// <param name="targetWidth">Final target width (TARGET_WIDTH).</param>
        /// <param name="targetHeight">Final target height (TARGET_HEIGHT).</param>
        /// <returns>The result, or null when no layer ran (every //!WHEN was false).</returns>
        /// <exception cref="FilterException">An effect failed.</exception>
        /// <exception cref="GpuDeviceLostException">The device was removed; the caller must create a new device.</exception>
        public FilterImage? Run(FilterImage image, int targetWidth, int targetHeight, IReadOnlyList<FilterLayer> layers, CancellationToken token = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (targetWidth <= 0 || targetHeight <= 0) throw new ArgumentOutOfRangeException(nameof(targetWidth));

            _run++;
            LastCreatedTextureCount = 0;
            try
            {
                return RunCore(image, targetWidth, targetHeight, layers, token);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (FilterException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw _device.TranslateException(ex);
            }
            finally
            {
                _device.Context.ClearState();
                TrimPool();
                // Released resources are destroyed only when the context is flushed.
                _device.Context.Flush();
            }
        }

        /// <summary>
        /// A texture from the pool, or a new one.
        /// </summary>
        private GpuTexture Rent(int width, int height, Format format, bool unorderedAccess)
        {
            GpuTexture texture;
            if (_pool.TryGetValue((width, height, format, unorderedAccess), out var stack) && stack.Count > 0)
            {
                texture = stack.Pop();
            }
            else
            {
                texture = _device.CreateTexture(width, height, format, unorderedAccess);
                LastCreatedTextureCount++;
            }
            texture.LastRun = _run;
            return texture;
        }

        private void Return(GpuTexture texture)
        {
            if (!_pool.TryGetValue(texture.Key, out var stack))
            {
                stack = new Stack<GpuTexture>();
                _pool.Add(texture.Key, stack);
            }
            stack.Push(texture);
        }

        /// <summary>
        /// Keeps what the last run used (the next page is usually the same size) and destroys the rest.
        /// </summary>
        private void TrimPool()
        {
            foreach (var key in _pool.Keys.ToList())
            {
                var kept = _pool[key].Where(e => e.LastRun == _run).ToList();
                foreach (var texture in _pool[key].Where(e => e.LastRun != _run)) texture.Dispose();
                if (kept.Count == 0)
                {
                    _pool.Remove(key);
                }
                else
                {
                    _pool[key] = new Stack<GpuTexture>(kept);
                }
            }
            foreach (var key in _staging.Keys.Where(e => !_stagingUsed.Contains(e)).ToList())
            {
                _staging[key].Dispose();
                _staging.Remove(key);
            }
            _stagingUsed.Clear();
        }

        private void DisposePool()
        {
            foreach (var texture in _pool.Values.SelectMany(e => e)) texture.Dispose();
            _pool.Clear();
            foreach (var staging in _staging.Values) staging.Dispose();
            _staging.Clear();
        }

        private GpuTexture Upload(FilterImage image)
        {
            var texture = Rent(image.Width, image.Height, Format.B8G8R8A8_UNorm, false);
            unsafe
            {
                fixed (byte* p = image.Pixels)
                {
                    _device.Context.UpdateSubresource(texture.Texture, 0, null, (nint)p, (uint)image.Stride, 0);
                }
            }
            return texture;
        }


        /// <summary>
        /// The layers that <see cref="Run"/> would execute, in order: those whose //!WHEN holds. Needs only
        /// the sizes, so callers can skip decoding, compiling and the GPU when no layer would run.
        /// </summary>
        public static List<FilterLayer> SelectLayers(int sourceWidth, int sourceHeight, int targetWidth, int targetHeight, IEnumerable<FilterLayer> layers)
        {
            return EvaluateLayers(sourceWidth, sourceHeight, targetWidth, targetHeight, layers).Where(e => e.Runs).Select(e => e.Layer).ToList();
        }

        /// <summary>
        /// For every layer, in order: whether <see cref="Run"/> would execute it, and the size of its INPUT
        /// (the size after the layers before it that run). Needs only the sizes.
        /// </summary>
        public static List<FilterLayerEvaluation> EvaluateLayers(int sourceWidth, int sourceHeight, int targetWidth, int targetHeight, IEnumerable<FilterLayer> layers)
        {
            var result = new List<FilterLayerEvaluation>();
            int width = sourceWidth, height = sourceHeight;
            foreach (var layer in layers)
            {
                var effect = layer.Effect;
                var vars = CreateVariables(effect, width, height, targetWidth, targetHeight, sourceWidth, sourceHeight);
                var runs = effect.When is null || effect.When.EvaluateBool(vars);
                result.Add(new FilterLayerEvaluation(layer, runs, width, height));
                if (!runs) continue;

                // The size changes only when a non-deferred pass writes OUTPUT (RunCore asserts that it follows this).
                if (effect.Passes.Any(e => !e.Deferred && e.Outputs.Contains(FilterEffect.OutputName)))
                {
                    width = (int)vars["OUTPUT_WIDTH"];
                    height = (int)vars["OUTPUT_HEIGHT"];
                }
            }
            return result;
        }

        /// <summary>
        /// Expression variables of a layer, including the size of its OUTPUT.
        /// </summary>
        private static Dictionary<string, double> CreateVariables(FilterEffect effect, int inputWidth, int inputHeight, int targetWidth, int targetHeight, int sourceWidth, int sourceHeight)
        {
            var vars = new Dictionary<string, double>
            {
                ["INPUT_WIDTH"] = inputWidth,
                ["INPUT_HEIGHT"] = inputHeight,
                ["TARGET_WIDTH"] = targetWidth,
                ["TARGET_HEIGHT"] = targetHeight,
                ["SOURCE_WIDTH"] = sourceWidth,
                ["SOURCE_HEIGHT"] = sourceHeight,
            };
            var output = effect.GetTexture(FilterEffect.OutputName);
            vars["OUTPUT_WIDTH"] = output.Width!.EvaluateSize(vars);
            vars["OUTPUT_HEIGHT"] = output.Height!.EvaluateSize(vars);
            return vars;
        }

        private sealed class LayerState(FilterLayer layer, ID3D11Buffer? parameters)
        {
            public FilterLayer Layer { get; } = layer;
            public ID3D11Buffer? Parameters { get; private set; } = parameters;
            public Dictionary<string, GpuTexture> Textures { get; } = new();

            public void Release(Action<GpuTexture> release)
            {
                foreach (var texture in Textures.Values) release(texture);
                Textures.Clear();
                Parameters?.Dispose();
                Parameters = null;
            }
        }

        private FilterImage? RunCore(FilterImage image, int targetWidth, int targetHeight, IReadOnlyList<FilterLayer> layers, CancellationToken token)
        {
            LastPassCount = 0;
            var live = new HashSet<GpuTexture>();
            var states = new List<LayerState>();

            GpuTexture Track(GpuTexture texture)
            {
                live.Add(texture);
                return texture;
            }

            // Back to the pool: later passes of this run (and the next run) reuse it.
            void Release(GpuTexture texture)
            {
                if (live.Remove(texture)) Return(texture);
            }

            try
            {
                var input = Track(Upload(image));
                var current = input;
                var deferredWork = new List<(LayerState State, FilterPass Pass)>();
                bool anyLayer = false;

                foreach (var evaluation in EvaluateLayers(image.Width, image.Height, targetWidth, targetHeight, layers))
                {
                    if (!evaluation.Runs) continue;

                    token.ThrowIfCancellationRequested();
                    var layer = evaluation.Layer;
                    var effect = layer.Effect;
                    Debug.Assert(current.Width == evaluation.InputWidth && current.Height == evaluation.InputHeight);
                    var vars = CreateVariables(effect, current.Width, current.Height, targetWidth, targetHeight, image.Width, image.Height);
                    var outputWidth = (int)vars["OUTPUT_WIDTH"];
                    var outputHeight = (int)vars["OUTPUT_HEIGHT"];

                    CheckSize(outputWidth, effect, FilterEffect.OutputName);
                    CheckSize(outputHeight, effect, FilterEffect.OutputName);

                    var bytecodes = Prepare(effect);
                    var state = new LayerState(layer, CreateParameterBuffer(layer));
                    states.Add(state);
                    state.Textures[FilterEffect.InputName] = current;

                    var normal = effect.Passes.Where(e => !e.Deferred).ToList();
                    var deferred = effect.Passes.Where(e => e.Deferred).ToList();
                    var keep = deferred.SelectMany(e => e.Inputs).ToHashSet();
                    var lastRead = new Dictionary<string, int>();
                    for (int i = 0; i < normal.Count; i++)
                    {
                        foreach (var name in normal[i].Inputs) lastRead[name] = i;
                    }

                    bool wroteOutput = false;
                    for (int i = 0; i < normal.Count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var pass = normal[i];
                        foreach (var name in pass.Outputs)
                        {
                            if (!state.Textures.ContainsKey(name))
                            {
                                var desc = effect.GetTexture(name);
                                var isOutput = name == FilterEffect.OutputName;
                                var width = isOutput ? outputWidth : CheckSize(desc.Width!.EvaluateSize(vars), effect, name);
                                var height = isOutput ? outputHeight : CheckSize(desc.Height!.EvaluateSize(vars), effect, name);
                                var format = isOutput ? Format.R16G16B16A16_Float : FilterFormats.ToDxgi(desc.Format);
                                state.Textures[name] = Track(Rent(width, height, format, true));
                            }
                            wroteOutput |= name == FilterEffect.OutputName;
                        }

                        Dispatch(effect, pass, bytecodes[pass.Number - 1], state, current.Width, current.Height, outputWidth, outputHeight, targetWidth, targetHeight, image);

                        foreach (var name in pass.Inputs)
                        {
                            if (name == FilterEffect.InputName || name == FilterEffect.OutputName || keep.Contains(name) || lastRead[name] != i) continue;
                            Release(state.Textures[name]);
                            state.Textures.Remove(name);
                        }
                    }
                    LastPassCount += normal.Count;
                    anyLayer = true;

                    state.Textures.Remove(FilterEffect.InputName);
                    if (wroteOutput)
                    {
                        var result = state.Textures[FilterEffect.OutputName];
                        state.Textures.Remove(FilterEffect.OutputName);
                        if (current != input) Release(current);
                        current = result;
                    }

                    if (deferred.Count > 0)
                    {
                        // Intermediates read by the deferred passes stay alive until the end of the chain.
                        foreach (var name in state.Textures.Keys.Where(e => !keep.Contains(e)).ToList())
                        {
                            Release(state.Textures[name]);
                            state.Textures.Remove(name);
                        }
                        deferredWork.AddRange(deferred.Select(e => (state, e)));
                    }
                    else
                    {
                        state.Release(Release);
                    }
                }

                foreach (var (state, pass) in deferredWork)
                {
                    token.ThrowIfCancellationRequested();
                    var effect = state.Layer.Effect;
                    var bytecodes = Prepare(effect);
                    var result = Track(Rent(current.Width, current.Height, Format.R16G16B16A16_Float, true));
                    state.Textures[FilterEffect.InputName] = current;
                    state.Textures[FilterEffect.OutputName] = result;
                    Dispatch(effect, pass, bytecodes[pass.Number - 1], state, current.Width, current.Height, current.Width, current.Height, targetWidth, targetHeight, image);
                    state.Textures.Remove(FilterEffect.InputName);
                    state.Textures.Remove(FilterEffect.OutputName);
                    if (current != input) Release(current);
                    current = result;
                    LastPassCount++;
                }

                if (!anyLayer)
                {
                    return null;
                }
                return Pack(current, input);
            }
            finally
            {
                foreach (var state in states) state.Release(Release);
                foreach (var texture in live) Return(texture);
                live.Clear();
            }
        }

        private void Dispatch(FilterEffect effect, FilterPass pass, byte[] bytecode, LayerState state,
            int inputWidth, int inputHeight, int outputWidth, int outputHeight, int targetWidth, int targetHeight, FilterImage source)
        {
            var context = _device.Context;
            var first = state.Textures[pass.Outputs[0]];

            var constants = new Constants
            {
                InputWidth = (uint)inputWidth,
                InputHeight = (uint)inputHeight,
                OutputWidth = (uint)outputWidth,
                OutputHeight = (uint)outputHeight,
                TargetWidth = (uint)targetWidth,
                TargetHeight = (uint)targetHeight,
                SourceWidth = (uint)source.Width,
                SourceHeight = (uint)source.Height,
                PassWidth = (uint)first.Width,
                PassHeight = (uint)first.Height,
                InputPtX = 1.0f / inputWidth,
                InputPtY = 1.0f / inputHeight,
                OutputPtX = 1.0f / outputWidth,
                OutputPtY = 1.0f / outputHeight,
                PassPtX = 1.0f / first.Width,
                PassPtY = 1.0f / first.Height,
                ScaleX = (float)outputWidth / inputWidth,
                ScaleY = (float)outputHeight / inputHeight,
            };
            context.UpdateSubresource(in constants, _constants);

            var srvs = new ID3D11ShaderResourceView[pass.Inputs.Count];
            for (int i = 0; i < srvs.Length; i++)
            {
                if (!state.Textures.TryGetValue(pass.Inputs[i], out var texture))
                {
                    throw new FilterException($"{System.IO.Path.GetFileName(effect.Path)}: pass {pass.Number} reads '{pass.Inputs[i]}' before any pass has written it");
                }
                srvs[i] = texture.Srv;
            }
            var uavs = pass.Outputs.Select(e => state.Textures[e].Uav!).ToArray();

            context.CSSetShader(_device.GetComputeShader(bytecode));
            context.CSSetConstantBuffer(0, _constants);
            if (state.Parameters is not null)
            {
                context.CSSetConstantBuffer(1, state.Parameters);
            }
            if (srvs.Length > 0)
            {
                context.CSSetShaderResources(0, srvs);
            }
            context.CSSetUnorderedAccessViews(0, uavs);
            for (int i = 0; i < effect.Samplers.Count; i++)
            {
                context.CSSetSampler((uint)i, _device.GetSampler(effect.Samplers[i].Filter, effect.Samplers[i].Address));
            }

            uint groupsX, groupsY;
            if (pass.Style == FilterPassStyle.PS)
            {
                groupsX = (uint)((first.Width + 7) / 8);
                groupsY = (uint)((first.Height + 7) / 8);
            }
            else
            {
                groupsX = (uint)((first.Width + pass.BlockWidth - 1) / pass.BlockWidth);
                groupsY = (uint)((first.Height + pass.BlockHeight - 1) / pass.BlockHeight);
            }
            context.Dispatch(groupsX, groupsY, 1);

            // Unbind so that the outputs can be read by the next pass.
            if (srvs.Length > 0)
            {
                context.CSSetShaderResources(0, new ID3D11ShaderResourceView[srvs.Length]);
            }
            context.CSSetUnorderedAccessViews(0, new ID3D11UnorderedAccessView[uavs.Length]);
        }

        private FilterImage Pack(GpuTexture color, GpuTexture alphaSource)
        {
            var bytecode = _compiler.GetBytecode(PackSource, "NeeView pack");
            var target = Rent(color.Width, color.Height, Format.R8G8B8A8_UNorm, true);
            try
            {
                return PackCore(color, alphaSource, bytecode, target);
            }
            finally
            {
                Return(target);
            }
        }

        private FilterImage PackCore(GpuTexture color, GpuTexture alphaSource, byte[] bytecode, GpuTexture target)
        {
            var context = _device.Context;

            var constants = new PackConstants
            {
                Width = (uint)color.Width,
                Height = (uint)color.Height,
                PtX = 1.0f / color.Width,
                PtY = 1.0f / color.Height,
            };
            context.UpdateSubresource(in constants, _packConstants);
            context.CSSetShader(_device.GetComputeShader(bytecode));
            context.CSSetConstantBuffer(0, _packConstants);
            context.CSSetShaderResources(0, new[] { color.Srv, alphaSource.Srv });
            context.CSSetUnorderedAccessView(0, target.Uav!);
            context.CSSetSampler(0, _device.GetSampler(SamplerFilter.Linear, SamplerAddress.Clamp));
            context.Dispatch((uint)((color.Width + 7) / 8), (uint)((color.Height + 7) / 8), 1);
            context.CSSetShaderResources(0, new ID3D11ShaderResourceView[2]);
            context.CSSetUnorderedAccessViews(0, new ID3D11UnorderedAccessView[1]);

            var key = (color.Width, color.Height);
            if (!_staging.TryGetValue(key, out var staging))
            {
                var desc = new Texture2DDescription(Format.R8G8B8A8_UNorm, (uint)color.Width, (uint)color.Height, 1, 1,
                    BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read);
                staging = _device.Device.CreateTexture2D(desc);
                _staging.Add(key, staging);
            }
            _stagingUsed.Add(key);
            context.CopyResource(staging, target.Texture);

            var pixels = new byte[color.Width * color.Height * 4];
            var mapped = context.Map(staging, 0, MapMode.Read);
            try
            {
                var rowBytes = color.Width * 4;
                for (int y = 0; y < color.Height; y++)
                {
                    Marshal.Copy(mapped.DataPointer + (nint)(y * (long)mapped.RowPitch), pixels, y * rowBytes, rowBytes);
                }
            }
            finally
            {
                context.Unmap(staging, 0);
            }
            return new FilterImage(color.Width, color.Height, pixels);
        }

        private ID3D11Buffer? CreateParameterBuffer(FilterLayer layer)
        {
            var parameters = layer.Effect.Parameters;
            if (parameters.Count == 0) return null;

            // Scalars of 4 bytes are packed back to back in an HLSL cbuffer.
            var bytes = new byte[(parameters.Count * 4 + 15) / 16 * 16];
            for (int i = 0; i < parameters.Count; i++)
            {
                var p = parameters[i];
                var value = layer.Parameters is not null && layer.Parameters.TryGetValue(p.Name, out var v) ? v : p.Default;
                value = Math.Clamp(value, p.Min, p.Max);
                if (p.Type == FilterParameterType.Int)
                {
                    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4), (int)Math.Round(value));
                }
                else
                {
                    BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), (float)value);
                }
            }
            return _device.Device.CreateBuffer((ReadOnlySpan<byte>)bytes, BindFlags.ConstantBuffer);
        }

        private static int CheckSize(int size, FilterEffect effect, string texture)
        {
            if (size > MaxTextureSize)
            {
                throw new FilterException($"{System.IO.Path.GetFileName(effect.Path)}: texture '{texture}' would be {size} pixels wide or high (limit {MaxTextureSize})");
            }
            return size;
        }


        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            DisposePool();
            _constants.Dispose();
            _packConstants.Dispose();
        }


        /// <summary>Layout of cbuffer __NV_Constants (FilterPassSource prelude).</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct Constants
        {
            public uint InputWidth, InputHeight;
            public uint OutputWidth, OutputHeight;
            public uint TargetWidth, TargetHeight;
            public uint SourceWidth, SourceHeight;
            public uint PassWidth, PassHeight;
            public uint Reserved0, Reserved1;
            public float InputPtX, InputPtY;
            public float OutputPtX, OutputPtY;
            public float PassPtX, PassPtY;
            public float ScaleX, ScaleY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PackConstants
        {
            public uint Width, Height;
            public float PtX, PtY;
        }
    }
}
