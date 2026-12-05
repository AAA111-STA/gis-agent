using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class ArcMapTools
    {
        internal Task<JObject> DispatchHost(Func<Task<JObject>> action)
        {
            if (hostControl == null) return action();
            var completion = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action start = () => {
                var previous = SynchronizationContext.Current; Task<JObject> pending;
                try { if (previous == null) SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext()); pending = action(); }
                catch (Exception error) { completion.TrySetException(error); return; }
                finally { SynchronizationContext.SetSynchronizationContext(previous); }
                pending.ContinueWith(task => { if (task.IsCanceled) completion.TrySetCanceled(); else if (task.IsFaulted) completion.TrySetException(task.Exception.InnerExceptions); else completion.TrySetResult(task.Result); }, TaskScheduler.Default);
            };
            if (hostControl.IsDisposed || !hostControl.IsHandleCreated) completion.TrySetException(new InvalidOperationException("GIS聊天面板已关闭，未继续修改地图。"));
            else if (hostControl.InvokeRequired) hostControl.BeginInvoke(start); else start();
            return completion.Task;
        }
    }
}
