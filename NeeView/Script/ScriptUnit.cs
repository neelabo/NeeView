using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace NeeView
{
    public class ScriptUnit
    {
        // UI thread only.
        private static readonly Queue<Action> _pendingUIThreadScripts = new();
        private static bool _isUIThreadScriptRunning;

        private readonly ScriptUnitPool _pool;

        private readonly CancellationTokenSource _cancellationTokenSource = new();

        public ScriptUnit(ScriptUnitPool pool)
        {
            if (pool is null) throw new ArgumentNullException(nameof(pool));

            _pool = pool;
        }

        public void Execute(object? sender, string path, string? name, List<object>? args, bool isSync)
        {
            if (isSync)
            {
                // @sync: run on the UI thread, so that what the script changes is
                // applied before the next frame is drawn. An event script raised
                // on the UI thread finishes before its event handler returns.
                if (AppDispatcher.UIDispatcher.CheckAccess())
                {
                    RunOnUIThread(() => ExecuteInner(sender, path, name, args));
                }
                else
                {
                    AppDispatcher.BeginInvoke(() => RunOnUIThread(() => ExecuteInner(sender, path, name, args)));
                }
            }
            else
            {
                Task.Run(() => ExecuteInner(sender, path, name, args));
            }
        }

        /// <summary>
        /// Runs @sync scripts one at a time. A @sync script started while another
        /// runs (an OnPageChanged raised by a page move in a @sync command) waits
        /// until that one ends, then runs in the same dispatcher operation, still
        /// before the next frame. Running it nested would register two engines
        /// for the UI thread in JavaScriptEngineMap.
        /// </summary>
        private static void RunOnUIThread(Action action)
        {
            if (_isUIThreadScriptRunning)
            {
                _pendingUIThreadScripts.Enqueue(action);
                return;
            }

            _isUIThreadScriptRunning = true;
            try
            {
                action();
                while (_pendingUIThreadScripts.TryDequeue(out var next))
                {
                    next();
                }
            }
            finally
            {
                _isUIThreadScriptRunning = false;
            }
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "IDE0060:未使用のパラメーターを削除します", Justification = "<保留中>")]
        private void ExecuteInner(object? sender, string path, string? name, List<object>? args)
        {
            var engine = new JavaScriptEngine() { IsToastEnable = true };

            JavaScriptEngineMap.Current.Add(engine);
            try
            {
                ////engine.Log($"Script: {LoosePath.GetFileName(path)} ...");
                engine.SetCommandName(name);
                engine.SetArgs(args ?? []);
                engine.ExecuteFile(path, _cancellationTokenSource.Token);
                ////engine.Log($"Script: {LoosePath.GetFileName(path)} done.");
            }
            catch (Exception ex)
            {
                engine.ExceptionProcess(ex);
                ////engine.Log($"Script: {LoosePath.GetFileName(path)} stopped.");
            }
            finally
            {
                JavaScriptEngineMap.Current.Remove(engine);
                AppDispatcher.BeginInvoke(() => CommandTable.Current.FlushInputGesture());
                _pool.Remove(this);
            }
        }

        public void Cancel()
        {
            _cancellationTokenSource?.Cancel();
        }
    }
}
