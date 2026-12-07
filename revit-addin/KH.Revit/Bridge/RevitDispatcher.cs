using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.UI;

namespace KH.Revit.Bridge
{
    /// <summary>
    /// Revit's API may only be called on Revit's main thread. Requests from the
    /// HTTP bridge are queued here and run through an ExternalEvent, which Revit
    /// raises when it is idle (no dialog open, no command running).
    /// </summary>
    public sealed class RevitDispatcher : IExternalEventHandler
    {
        sealed class WorkItem
        {
            public Func<UIApplication, object> Work;
            public TaskCompletionSource<object> Completion;
            // 0 = queued, 1 = running, 2 = cancelled
            public int State;
        }

        readonly ConcurrentQueue<WorkItem> _queue = new ConcurrentQueue<WorkItem>();
        readonly ExternalEvent _event;

        /// <summary>Must be created in a Revit API context (e.g. OnStartup).</summary>
        public RevitDispatcher()
        {
            _event = ExternalEvent.Create(this);
        }

        /// <summary>
        /// Run work on the main thread. If Revit stays busy longer than timeout,
        /// the work is cancelled and will NOT run later.
        /// </summary>
        public async Task<object> InvokeAsync(Func<UIApplication, object> work, TimeSpan timeout)
        {
            var item = new WorkItem
            {
                Work = work,
                Completion = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously),
            };
            _queue.Enqueue(item);
            _event.Raise();

            var finished = await Task.WhenAny(item.Completion.Task, Task.Delay(timeout)).ConfigureAwait(false);
            if (finished != item.Completion.Task)
            {
                // Still queued: cancel it so it never runs later by surprise.
                // Already running (e.g. a long sync): wait for the real result.
                if (Interlocked.CompareExchange(ref item.State, 2, 0) == 0)
                    throw new TimeoutException("Revit is busy (a dialog or command is open). Close it and try again.");
            }
            return await item.Completion.Task.ConfigureAwait(false);
        }

        public void Execute(UIApplication app)
        {
            while (_queue.TryDequeue(out var item))
            {
                if (Interlocked.CompareExchange(ref item.State, 1, 0) != 0)
                {
                    item.Completion.TrySetCanceled();
                    continue;
                }
                try
                {
                    item.Completion.TrySetResult(item.Work(app));
                }
                catch (Exception e)
                {
                    item.Completion.TrySetException(e);
                }
            }
        }

        public string GetName() => "KH Elec. AI bridge";
    }
}
