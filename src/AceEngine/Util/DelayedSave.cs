using System;
using System.Threading;

namespace AceEngine.Util
{
    /// <summary>Writes a file a while after it is asked to, on another thread, so that what changes many times in a row is written only once: on a TV each write wears its flash and takes time.</summary>
    internal sealed class DelayedSave : IDisposable
    {
        private readonly Action _write;
        private readonly TimeSpan _after;
        private readonly Timer _timer;
        private readonly object _writing = new object();
        private int _pending;

        public DelayedSave(Action write, TimeSpan after)
        {
            _write = write; _after = after;
            _timer = new Timer(_ => Flush(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        public void Ask()
        {
            if (Interlocked.Exchange(ref _pending, 1) != 0) return;
            try { _timer.Change(_after, Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { ThreadPool.QueueUserWorkItem(_ => Flush()); }          // not here: whoever asks may be holding a lock that writing needs
        }

        /// <summary>Writes now what is pending.</summary>
        public void Flush()
        {
            lock (_writing)
            {
                if (Interlocked.Exchange(ref _pending, 0) == 0) return;
                try { _write(); } catch (Exception ex) when (!(ex is OutOfMemoryException)) { AceLog.Warn("save", ex.GetType().Name + ": " + ex.Message); }
            }
        }

        public void Dispose() { _timer.Dispose(); Flush(); }
    }
}
