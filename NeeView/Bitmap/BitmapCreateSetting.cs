using PhotoSauce.MagicScaler;
using System.Windows;

namespace NeeView
{
    /// <summary>
    /// Bitmap生成パラメータ
    /// </summary>
    public class BitmapCreateSetting
    {
        /// <summary>
        /// Bitmap生成モード
        /// </summary>
        public BitmapCreateMode Mode { get; set; }

        /// <summary>
        /// アスペクト比を維持
        /// </summary>
        public bool IsKeepAspectRatio { get; set; }

        /// <summary>
        /// リサイズパラメータ
        /// </summary>
        public ProcessImageSettings ProcessImageSettings { get; set; } = ProcessImageSettings.Default;

        /// <summary>
        /// Enhance filters. Not used when null
        /// </summary>
        public ImageEnhanceFilterConfig? ImageEnhanceFilter { get; set; }

        /// <summary>
        /// The size the image is limited to by the maximum image size, or empty when it is not limited.
        /// The enhance filters read the image at this size (they decode it themselves)
        /// </summary>
        public Size LimitedSize { get; set; } = Size.Empty;
    }
}
