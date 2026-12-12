using SharpGen.Runtime;
using System;
using System.Collections.Generic;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace NeeView.SuperResolution
{
    /// <summary>
    /// A headless D3D11 device (feature level 11_0) with sampler and compute shader caches.
    /// </summary>
    /// <remarks>
    /// Not thread-safe: the immediate context must be used by one thread at a time.
    /// </remarks>
    public sealed class SrDevice : IDisposable
    {
        private readonly Dictionary<(SrFilter, SrAddress), ID3D11SamplerState> _samplers = new();
        private readonly Dictionary<byte[], ID3D11ComputeShader> _shaders = new(ReferenceEqualityComparer.Instance);
        private bool _disposed;

        private SrDevice(ID3D11Device device, ID3D11DeviceContext context, bool isWarp, string adapterName)
        {
            Device = device;
            Context = context;
            IsWarp = isWarp;
            AdapterName = adapterName;
        }

        public ID3D11Device Device { get; }
        public ID3D11DeviceContext Context { get; }

        /// <summary>True when running on the WARP software rasterizer.</summary>
        public bool IsWarp { get; }

        public string AdapterName { get; }


        /// <summary>
        /// Creates a hardware device, falling back to WARP when no hardware device is available.
        /// </summary>
        /// <param name="forceWarp">Use WARP even when a GPU is available.</param>
        public static SrDevice Create(bool forceWarp = false)
        {
            var levels = new[] { FeatureLevel.Level_11_0 };
            if (!forceWarp)
            {
                var hr = D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Hardware, DeviceCreationFlags.None, levels, out var device, out var context);
                if (hr.Success && device is not null && context is not null)
                {
                    return new SrDevice(device, context, false, GetAdapterName(device));
                }
            }

            var warp = D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Warp, DeviceCreationFlags.None, levels, out var warpDevice, out var warpContext);
            if (warp.Failure || warpDevice is null || warpContext is null)
            {
                throw new SrException($"Cannot create a Direct3D 11 device ({warp}).");
            }
            return new SrDevice(warpDevice, warpContext, true, "WARP");
        }

        private static string GetAdapterName(ID3D11Device device)
        {
            try
            {
                using var dxgiDevice = device.QueryInterface<IDXGIDevice>();
                using var adapter = dxgiDevice.GetAdapter();
                return adapter.Description.Description;
            }
            catch (SharpGenException)
            {
                return "unknown";
            }
        }


        internal ID3D11SamplerState GetSampler(SrFilter filter, SrAddress address)
        {
            if (!_samplers.TryGetValue((filter, address), out var sampler))
            {
                var desc = (filter, address) switch
                {
                    (SrFilter.Point, SrAddress.Clamp) => SamplerDescription.PointClamp,
                    (SrFilter.Point, SrAddress.Wrap) => SamplerDescription.PointWrap,
                    (SrFilter.Linear, SrAddress.Wrap) => SamplerDescription.LinearWrap,
                    _ => SamplerDescription.LinearClamp,
                };
                sampler = Device.CreateSamplerState(desc);
                _samplers.Add((filter, address), sampler);
            }
            return sampler;
        }

        /// <summary>
        /// Returns the compute shader for a bytecode array (cached by array identity; the compiler
        /// returns the same array for the same source).
        /// </summary>
        internal ID3D11ComputeShader GetComputeShader(byte[] bytecode)
        {
            if (!_shaders.TryGetValue(bytecode, out var shader))
            {
                shader = Device.CreateComputeShader(bytecode);
                _shaders.Add(bytecode, shader);
            }
            return shader;
        }

        internal SrGpuTexture CreateTexture(int width, int height, Format format, bool unorderedAccess)
        {
            var bind = BindFlags.ShaderResource | (unorderedAccess ? BindFlags.UnorderedAccess : BindFlags.None);
            var desc = new Texture2DDescription(format, (uint)width, (uint)height, 1, 1, bind);
            var texture = Device.CreateTexture2D(desc);
            return new SrGpuTexture(this, texture, width, height, unorderedAccess);
        }

        internal unsafe SrGpuTexture CreateTexture(SrImage image)
        {
            var desc = new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)image.Width, (uint)image.Height, 1, 1, BindFlags.ShaderResource, ResourceUsage.Immutable);
            fixed (byte* p = image.Pixels)
            {
                var texture = Device.CreateTexture2D(desc, new SubresourceData(p, (uint)image.Stride));
                return new SrGpuTexture(this, texture, image.Width, image.Height, false);
            }
        }

        /// <summary>
        /// Converts a failure into <see cref="SrDeviceLostException"/> when the device was removed.
        /// </summary>
        internal Exception TranslateException(Exception ex)
        {
            if (ex is SrException) return ex;
            var reason = Device.DeviceRemovedReason;
            if (reason.Failure)
            {
                return new SrDeviceLostException($"The Direct3D device was removed ({reason}).", ex);
            }
            return new SrException(ex.Message, ex);
        }


        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var shader in _shaders.Values) shader.Dispose();
            foreach (var sampler in _samplers.Values) sampler.Dispose();
            _shaders.Clear();
            _samplers.Clear();
            Context.ClearState();
            Context.Dispose();
            Device.Dispose();
        }
    }

    /// <summary>
    /// A texture with its shader resource view and (optionally) unordered access view.
    /// </summary>
    internal sealed class SrGpuTexture : IDisposable
    {
        public SrGpuTexture(SrDevice device, ID3D11Texture2D texture, int width, int height, bool unorderedAccess)
        {
            Texture = texture;
            Width = width;
            Height = height;
            Srv = device.Device.CreateShaderResourceView(texture);
            Uav = unorderedAccess ? device.Device.CreateUnorderedAccessView(texture) : null;
        }

        public ID3D11Texture2D Texture { get; }
        public ID3D11ShaderResourceView Srv { get; }
        public ID3D11UnorderedAccessView? Uav { get; }
        public int Width { get; }
        public int Height { get; }

        public void Dispose()
        {
            Uav?.Dispose();
            Srv.Dispose();
            Texture.Dispose();
        }
    }
}
