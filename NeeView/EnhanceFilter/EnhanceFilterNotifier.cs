using NeeView.Properties;
using System.Linq;

namespace NeeView
{
    /// <summary>
    /// Tells the user about the background compilation of the enhance filters: a notice while a compilation
    /// that is worth waiting for starts and ends, and a toast when a filter fails to compile or the filters fail to run.
    /// </summary>
    public static class EnhanceFilterNotifier
    {
        private static bool _initialized;


        /// <summary>
        /// Starts the notifications. Call once, on the UI thread, after <see cref="MainViewComponent"/> is created.
        /// </summary>
        /// <remarks>
        /// This creates <see cref="EnhanceFilterService.Current"/>, which starts compiling the filters of the settings.
        /// </remarks>
        public static void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            var service = EnhanceFilterService.Current;

            // The service raises these events on a background thread.
            service.CompileStarted += (s, e) => AppDispatcher.BeginInvoke(OnCompileStarted);
            service.CompileCompleted += (s, e) =>
            {
                if (e.HasCompiled)
                {
                    AppDispatcher.BeginInvoke(OnCompileCompleted);
                }
            };
            service.CompileFailed += (s, e) => AppDispatcher.BeginInvoke(() => OnCompileFailed(e));
            service.RunFailed += (s, e) => AppDispatcher.BeginInvoke(() => OnRunFailed(e));
        }

        private static void OnCompileStarted()
        {
            InfoMessage.Current.SetMessage(InfoMessageType.Notify, TextResources.GetString("Notice.EnhanceFilterCompiling"));
        }

        private static void OnCompileCompleted()
        {
            // The pages are about to be made again with the filters: as a picture made now would be.
            var states = EnhanceFilterViewState.Current.GetLayerStates(Config.Current.ImageEnhanceFilter, predict: true);
            var isApplied = states.Any(e => e.Status == EnhanceFilterLayerStatus.Applied);
            var key = isApplied ? "Notice.EnhanceFilterApplied" : "Notice.EnhanceFilterCompiled";
            InfoMessage.Current.SetMessage(InfoMessageType.Notify, TextResources.GetString(key));
        }

        private static void OnCompileFailed(EnhanceFilterCompileFailedEventArgs e)
        {
            var message = TextResources.GetFormatString("Effect.EnhanceFilter.CompileFailed", e.DisplayName);
            ToastService.Current.Show(new Toast(message, TextResources.GetString("Effect.EnhanceFilter"), ToastIcon.Error));
        }

        private static void OnRunFailed(EnhanceFilterRunFailedEventArgs e)
        {
            var message = TextResources.GetFormatString("Effect.EnhanceFilter.RunFailed", e.Message);
            ToastService.Current.Show(new Toast(message, TextResources.GetString("Effect.EnhanceFilter"), ToastIcon.Error));
        }
    }
}
