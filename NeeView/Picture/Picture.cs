using CommunityToolkit.Mvvm.ComponentModel;
using PhotoSauce.MagicScaler;
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NeeView
{
    /// <summary>
    /// エントリに対応する表示画像
    /// </summary>
    public class Picture : ObservableObject
    {
        private readonly IPictureSource _pictureSource;

        /// <summary>
        /// リサイズパラメータのハッシュ。
        /// リサイズが必要かの判定に使用される
        /// </summary>
        private PictureSizeSource _sizeSource;

        /// <summary>
        /// ロックオブジェクト
        /// </summary>
        private readonly System.Threading.Lock _lock = new();


        public Picture(IPictureSource source)
        {
            _pictureSource = source;
            _sizeSource = new PictureSizeSource();
        }



        /// <summary>
        /// 画像情報
        /// </summary>
        public PictureInfo? PictureInfo => _pictureSource.PictureInfo;

        /// <summary>
        /// 表示する画像
        /// </summary>
        private ImageSource? _imageSource;
        public ImageSource? ImageSource
        {
            get { return _imageSource; }
            set { SetProperty(ref _imageSource, value); }
        }

        /// <summary>
        /// 画像生成サイズ情報
        /// </summary>
        public PictureSizeSource SizeSource => _sizeSource;


        public long GetMemorySize()
        {
            if (_imageSource == null) return 0L;

            if (_imageSource is BitmapSource bitmapSource)
            {
                return (long)bitmapSource.Format.BitsPerPixel * bitmapSource.PixelWidth * bitmapSource.PixelHeight / 8;
            }
            else
            {
                return 1024 * 1024;
            }
        }

        // 画像生成に影響する設定のハッシュ値取得
        private static int GetEnvironmentHashCode(EnhanceFilterSnapshot enhanceFilter)
        {
            var enhanceFilterHash = enhanceFilter.IsActive
                ? HashCode.Combine(enhanceFilter.GetEnvironmentHashCode(), EnhanceFilterService.Current.Version, Config.Current.EnhanceFilterSetting.MaxInputPixels)
                : 0;
            return HashCode.Combine(Config.Current.ImageResizeFilter.GetEnvironmentHashCode(), Config.Current.ImageCustomSize.GetEnvironmentHashCode(), enhanceFilterHash);
        }

        /// <summary>
        /// 生成済チェック
        /// </summary>
        /// <param name="size"></param>
        /// <returns></returns>
        public bool IsCreated(Size size)
        {
            return this.ImageSource is not null && _sizeSource == CreateSizeSource(size);
        }

        /// <summary>

        /// <summary>
        /// サイズ情報生成
        /// </summary>
        /// <param name="size"></param>
        /// <returns></returns>
        public PictureSizeSource? CreateSizeSource(Size size)
        {
            return CreateSizeSource(size, Config.Current.ImageEnhanceFilter.Snapshot);
        }

        private PictureSizeSource? CreateSizeSource(Size size, EnhanceFilterSnapshot enhanceFilter)
        {
            if (this.PictureInfo is null) return null;

            size = size.IsEmpty ? this.PictureInfo.Size : size;
            size = _pictureSource.FixedSize(size);

            // 規定サイズ判定
            if (!this.PictureInfo.IsLimited && size.IsEqualMaybe(this.PictureInfo.Size))
            {
                size = Size.Empty;
            }

            int filterHashCode = GetEnvironmentHashCode(enhanceFilter); // PDFやSVGには関係ないけどまあいっか？

            return new PictureSizeSource(size, filterHashCode, false);
        }


        /// <summary>
        /// ImageSource生成。
        /// サイズを指定し、必要であれば作り直す。不要であればなにもしない。
        /// </summary>
        /// TODO: 名前は UpdateImageSource のほうがふさわしい
        public async Task<bool> CreateImageSourceAsync(object data, Size size, CancellationToken token)
        {
            // Read once: the picture is made with the enhance filters its size source says.
            var enhanceFilter = Config.Current.ImageEnhanceFilter.Snapshot;
            var sizeSource = CreateSizeSource(size, enhanceFilter);
            if (sizeSource is null) return false;

            if (this.ImageSource is not null && _sizeSource == sizeSource)
            {
                //Debug.WriteLine($"Equals SizeSource");
                return false;
            }

            // Debug.WriteLine($"## PDF: {_sizeSource.Size:f2}");

            // NOTE: 開発用パラメータ出力
#if false
            Debug.WriteLine($"Resize: {this.PictureSource.ArchiveEntry.EntryLastName}");
            var nowSize = new Size(this.PictureInfo.BitmapInfo.PixelWidth, this.PictureInfo.BitmapInfo.PixelHeight);
            Debug.WriteLine($"Resize: {isDirtyResizeParameter}: {nowSize.Truncate()} -> {size.Truncate()}");
            Debug.WriteLine($"BMP: {this.PictureSource.ArchiveEntry.EntryName}: {this.PictureInfo.Size} -> {size}");
#endif

            var image = await CreateImageSourceAsync(data, sizeSource.Size, sizeSource.IsKeepAspectRatio, enhanceFilter, token);
            if (image == null)
            {
                return false;
            }

            lock (_lock)
            {
                _sizeSource = sizeSource;
                this.ImageSource = image;
            }

            return true;
        }

        public void ClearImageSource()
        {
            lock (_lock)
            {
                _sizeSource = new PictureSizeSource();
                this.ImageSource = null;
            }
        }

        private async Task<ImageSource> CreateImageSourceAsync(object data, Size size, bool keepAspectRatio, EnhanceFilterSnapshot enhanceFilter, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();

            var setting = new BitmapCreateSetting();

            if (!size.IsEmpty)
            {
                setting.IsKeepAspectRatio = keepAspectRatio;
                if (Config.Current.ImageResizeFilter.IsEnabled)
                {
                    setting.Mode = BitmapCreateMode.HighQuality;
                    setting.ProcessImageSettings = Config.Current.ImageResizeFilter.CreateProcessImageSetting();
                    setting.ProcessImageSettings.OrientationMode = this.PictureInfo?.Metadata?.IsOrientationEnabled == true ? OrientationMode.Normalize : OrientationMode.Ignore;
                }
            }

            // At any size, also the image's own size (an empty size): each filter decides by its own conditions.
            if (enhanceFilter.IsActive)
            {
                setting.ImageEnhanceFilter = enhanceFilter;
                setting.LimitedSize = this.PictureInfo is { IsLimited: true } info ? info.Size : Size.Empty;
            }

            return await MemoryControl.Current.RetryFuncWithMemoryCleanupAsync(_pictureSource.CreateImageSourceAsync(data, size, setting, token));
        }
    }

}
