using System;

namespace NeeView.SuperResolution
{
    /// <summary>
    /// Error in an effect file, its compilation or its execution.
    /// </summary>
    public class SrException : Exception
    {
        public SrException(string message) : base(message)
        {
        }

        public SrException(string message, Exception innerException) : base(message, innerException)
        {
        }
    }

    /// <summary>
    /// The D3D11 device was removed or reset (driver crash, GPU timeout). The device must be recreated.
    /// </summary>
    public class SrDeviceLostException : SrException
    {
        public SrDeviceLostException(string message, Exception innerException) : base(message, innerException)
        {
        }
    }
}
