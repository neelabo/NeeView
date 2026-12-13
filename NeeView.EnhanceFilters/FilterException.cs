using System;

namespace NeeView.EnhanceFilters
{
    /// <summary>
    /// Error in an effect file, its compilation or its execution.
    /// </summary>
    public class FilterException : Exception
    {
        public FilterException(string message) : base(message)
        {
        }

        public FilterException(string message, Exception innerException) : base(message, innerException)
        {
        }
    }

    /// <summary>
    /// The D3D11 device was removed or reset (driver crash, GPU timeout). The device must be recreated.
    /// </summary>
    public class GpuDeviceLostException : FilterException
    {
        public GpuDeviceLostException(string message, Exception innerException) : base(message, innerException)
        {
        }
    }
}
