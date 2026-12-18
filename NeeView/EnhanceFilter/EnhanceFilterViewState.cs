using NeeLaboratory.Generators;
using NeeView.PageFrames;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace NeeView
{
    /// <summary>
    /// The main page on screen, to show what the enhance filters do on it (effect panel, notices).
    /// </summary>
    /// <remarks>
    /// The main page is the image page with the lowest index, as in the file information panel. Its sizes
    /// are read when asked, so that they follow zooming.
    /// </remarks>
    public partial class EnhanceFilterViewState
    {
        private static readonly Lazy<EnhanceFilterViewState> _current = new(() => new EnhanceFilterViewState());

        private ViewContent? _viewContent;


        private EnhanceFilterViewState()
        {
            var presenter = MainViewComponent.Current.PageFrameBoxPresenter;
            presenter.ViewContentChanged += Presenter_ViewContentChanged;
            presenter.SelectedContentSizeChanged += (s, e) => AppDispatcher.BeginInvoke(RaiseChanged);
        }


        public static EnhanceFilterViewState Current => _current.Value;

        /// <summary>
        /// Raised on the UI thread when the main page or its size changed.
        /// </summary>
        [Subscribable]
        public event EventHandler? Changed;


        /// <summary>
        /// The sizes of the main page: the requested picture size and the image size. False when there is no image page.
        /// </summary>
        public bool TryGetSizes(out Size pictureSize, out Size sourceSize)
        {
            pictureSize = Size.Empty;
            sourceSize = Size.Empty;
            if (_viewContent?.ViewContentSize is not BitmapViewContentSize contentSize) return false;

            sourceSize = contentSize.SourceSize;
            if (sourceSize.IsEmpty || sourceSize.Width <= 0 || sourceSize.Height <= 0) return false;
            // On the UI thread: a filter not read yet is shown as compiling anyway.
            using (EnhanceFilterService.SkipUnreadFilters())
            {
                pictureSize = contentSize.GetPictureSize();
            }
            return true;
        }

        /// <summary>
        /// What each layer of the settings does on the main page, in the order of the layers.
        /// </summary>
        /// <param name="predict">False: as the picture on screen was made (a layer is applied only when the picture
        /// was made with it). True: as a picture made now would be, e.g. when a compilation just ended and the
        /// pages are about to be made again.</param>
        public IReadOnlyList<EnhanceFilterLayerState> GetLayerStates(ImageEnhanceFilterConfig config, bool predict = false)
        {
            var service = EnhanceFilterService.Current;
            if (!TryGetSizes(out var pictureSize, out var sourceSize))
            {
                return service.GetLayerStates(config, Size.Empty, Size.Empty);
            }
            if (predict)
            {
                return service.GetLayerStates(config, pictureSize, sourceSize);
            }
            var picture = _viewContent?.ImageSource;
            return service.GetLayerStates(config, pictureSize, sourceSize, service.GetAppliedEffects(picture), service.GetRunError(picture));
        }

        private void Presenter_ViewContentChanged(object? sender, FrameViewContentChangedEventArgs e)
        {
            if (e.Action < ViewContentChangedAction.ContentLoading) return;

            var main = e.ViewContents
                .Where(x => !x.Element.IsDummy)
                .OrderBy(x => x.Page.Index)
                .FirstOrDefault();
            AppDispatcher.BeginInvoke(() =>
            {
                _viewContent = main;
                RaiseChanged();
            });
        }

        private void RaiseChanged()
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
