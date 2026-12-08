using System;
using System.Threading.Tasks;

namespace NeeView
{
    public static class ScriptTools
    {
        /// <summary>
        /// A @sync script runs on the UI thread. Blocking there on work that
        /// is still pending never returns, because that work needs the same
        /// thread, so fail instead of freezing the application.
        /// </summary>
        public static void ThrowIfPendingOnUIThread(Task task, string memberName)
        {
            if (!task.IsCompleted && AppDispatcher.UIDispatcher.CheckAccess())
            {
                throw new InvalidOperationException($"{memberName}() cannot wait in a @sync script.");
            }
        }
    }
}
