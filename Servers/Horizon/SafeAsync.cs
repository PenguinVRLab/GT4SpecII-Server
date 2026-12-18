using CustomLogger;

namespace Horizon
{
    /// <summary>
    /// Runs an async handler from a synchronous event (an Action such as OnChannelMessage or OnChannelInactive) without
    /// "async void". An exception thrown by an async void method is rethrown on the thread pool, where nothing can catch it,
    /// and it ends the whole process: one malformed message from one client would take the server down for everyone.
    /// Here the exception is logged and that one handler run is dropped. Horizon keeps no async void method outside its
    /// startup and shutdown methods.
    /// </summary>
    internal static class SafeAsync
    {
        public static void Fire(Func<Task> work, string where)
        {
            _ = RunAsync(work, where);
        }

        private static async Task RunAsync(Func<Task> work, string where)
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                LoggerAccessor.LogError($"[{where}] - the handler threw; this run is dropped. (Exception:{e})");
            }
        }
    }
}
