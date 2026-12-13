using PhotoSauce.MagicScaler;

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
        /// 画質向上フィルター。null の場合は使用しない
        /// </summary>
        public ImageEnhanceFilterConfig? ImageEnhanceFilter { get; set; }
    }
}
