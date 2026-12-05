using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace GisAgent.ArcMap
{
    internal sealed partial class AgentPanel
    {
        private readonly int controlThread = Thread.CurrentThread.ManagedThreadId;
        private ControlDispatch SwitchToUi() => new ControlDispatch(this);
        // ArcMap's COM message pump may not install a WinForms synchronization
        // context. Explicitly dispatch continuations before touching native controls.
        private readonly struct ControlDispatch : INotifyCompletion
        {
            private readonly AgentPanel owner;
            internal ControlDispatch(AgentPanel owner) { this.owner = owner; }
            public ControlDispatch GetAwaiter() => this;
            public bool IsCompleted => Thread.CurrentThread.ManagedThreadId == owner.controlThread;
            public void OnCompleted(Action continuation) { if (owner.IsDisposed) throw new ObjectDisposedException(nameof(AgentPanel)); owner.BeginInvoke(continuation); }
            public void GetResult() { if (owner.IsDisposed) throw new ObjectDisposedException(nameof(AgentPanel)); }
        }
    }
}
