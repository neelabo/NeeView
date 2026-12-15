//#define LOCAL_DEBUG

using NeeLaboratory.Generators;
using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NeeView
{
    [LocalDebug]
    public partial class ImageViewContentStrategy : IDisposable, IViewContentStrategy, IHasImageSource, IHasScalingMode
    {
        private readonly ViewContent _viewContent;
        private ImageContentControl? _imageControl;
        private bool _disposedValue;
        private CancellationTokenSource? _upscale;
        private BitmapSource? _preview;
        private BitmapScalingMode? _scalingMode;
        private readonly System.Threading.Lock _lock = new();

        public ImageViewContentStrategy(ViewContent viewContent)
        {
            _viewContent = viewContent;
        }


        public ImageSource? ImageSource => _imageControl?.ImageSource;

        public BitmapScalingMode? ScalingMode
        {
            get { return _scalingMode; }
            set
            {
                if (_scalingMode != value)
                {
                    _scalingMode = value;
                    if (_imageControl != null)
                    {
                        _imageControl.ScalingMode = _scalingMode;
                    }
                }
            }
        }


        protected virtual void Dispose(bool disposing)
        {
            if (!_disposedValue)
            {
                if (disposing)
                {
                    StopUpscaling();
                    _imageControl?.Dispose();
                }
                _disposedValue = true;
            }
        }

        public void Dispose()
        {
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }


        public void OnSourceChanged()
        {
            if (_disposedValue) return;

            _viewContent.RequestLoadViewSource(CancellationToken.None);
        }

        public FrameworkElement CreateLoadedContent(object data)
        {
            if (_disposedValue) throw new ObjectDisposedException(this.GetType().FullName);

            var viewData = data as ImageViewData ?? throw new InvalidOperationException();

            LocalDebug.WriteLine($"Create={_viewContent.Page}, {_imageControl is not null}");

            lock (_lock)
            {
                StopUpscaling();
                _imageControl?.Dispose();
                _imageControl = null;

                if (viewData.ImageSource is DrawingImage)
                {
                    _imageControl = new CropImageContentControl(_viewContent.Element, viewData.ImageSource, _viewContent.ViewContentSize, _viewContent.BackgroundSource);
                }
                else
                {
                    _imageControl = CreateBrush(viewData.ImageSource);
                    var filter = Config.Current.ImageResizeFilter;
                    if (filter.IsEnabled && ResizeUpscaleFilter.IsInstalled(filter.Upscaler) && viewData.ImageSource is BitmapSource bitmap)
                    {
                        _preview = bitmap;
                        _viewContent.Activity.PropertyChanged += ActivityChanged;
                        _ = UpdateUpscaleAsync();
                    }
                }
                _imageControl.ScalingMode = ScalingMode;
                return _imageControl;
            }
        }

        private BrushImageContentControl CreateBrush(ImageSource source)
        {
            return new BrushImageContentControl(_viewContent.Element, source, _viewContent.ViewContentSize, _viewContent.BackgroundSource)
            {
                ScalingMode = ScalingMode
            };
        }

        private void StopUpscaling()
        {
            if (_preview == null) return;
            _viewContent.Activity.PropertyChanged -= ActivityChanged;
            _upscale?.Cancel();
            _preview = null;
            var filter = Config.Current.ImageResizeFilter;
            if (!filter.IsEnabled || !ResizeUpscaleFilter.IsInstalled(filter.Upscaler))
                _ = Task.Run(ResizeUpscaleFilter.ReleaseAsync);
        }

        private void ActivityChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(_viewContent.Activity.IsVisible)) _ = UpdateUpscaleAsync();
        }

        // Keep the normal ResizeFilter result visible until a matching background result is ready.
        private async Task UpdateUpscaleAsync()
        {
            _upscale?.Cancel();
            var preview = _preview;
            if (preview == null) return;
            if (!_viewContent.Activity.IsVisible)
            {
                if (ImageSource != preview && _viewContent.Content == _imageControl) ReplaceBrush(preview);
                return;
            }

            var page = _viewContent.Page.Content.PageDataSource;
            var filter = Config.Current.ImageResizeFilter;
            var kind = filter.Upscaler;
            if (!filter.IsEnabled || kind == ResizeUpscaler.None || page.Data is not BitmapPageData data ||
                page.PictureInfo is not { IsLimited: false, BitmapInfo: { FrameCount: 1, HasAlpha: false } info } picture ||
                !ResizeUpscaleFilter.CanUpscale((int)picture.Size.Width, (int)picture.Size.Height, preview.PixelWidth, preview.PixelHeight)) return;

            using var request = _upscale = new CancellationTokenSource();
            var token = request.Token;
            var target = new Size(preview.PixelWidth, preview.PixelHeight);
            var settings = filter.CreateProcessImageSetting();
            try
            {
                var result = await Task.Run(() => ResizeUpscaleFilter.CreateAsync(data.StreamSource, info, kind, target, settings, token), token);
                if (result != null && !token.IsCancellationRequested && _viewContent.Content == _imageControl &&
                    filter.IsEnabled && filter.Upscaler == kind)
                {
                    ReplaceBrush(result);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                    ToastService.Current.Show("ResizeUpscaler", new Toast(ex.Message, kind.ToAliasName(), ToastIcon.Warning));
            }
            finally
            {
                if (_upscale == request) _upscale = null;
            }
        }

        private void ReplaceBrush(BitmapSource source)
        {
            var replacement = CreateBrush(source);
            _imageControl?.Dispose();
            _viewContent.Content = _imageControl = replacement;
        }
    }
}
