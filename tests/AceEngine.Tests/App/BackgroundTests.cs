using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using AceEngine.P2P;
using AceEngine.Util;
using Xunit;

namespace AceEngine.Tests.App
{
    /// <summary>What must not go on, or start again, with the app in the background.</summary>
    public class BackgroundTests
    {
        private static EngineService Service(Action<AceEngineHost> started = null) { return new EngineService(() => new EngineOptions { EnableListener = false, EnableDht = false, EnableTrackers = false }, started); }

        [Fact]
        public void SuspendedNobodyStartsAnotherEngineAndOnResumeThereIsANewOne()
        {
            int starts = 0;
            using (var s = Service(h => starts++))
            {
                var first = s.Host;
                s.Suspend();
                Assert.False(s.IsRunning);
                Assert.Throws<InvalidOperationException>(() => s.Host);
                Assert.Equal(1, starts);
                s.Resume();
                Assert.False(s.IsRunning);                                // only when somebody needs it
                Assert.NotSame(first, s.Host);
                Assert.Equal(2, starts);
            }
        }

        [Fact]
        public void SuspendDoesNotWaitForTheEngineToClose()
        {
            using (var s = Service())
            {
                var h = s.Host;
                var sw = Stopwatch.StartNew();
                s.Suspend();
                Assert.True(sw.ElapsedMilliseconds < 200, "it took " + sw.ElapsedMilliseconds + " ms");
            }
        }

        // ---------------------------------------------------------------- the files that are written a while later

        [Fact]
        public async Task ManyChangesInARowAreWrittenOnce()
        {
            int writes = 0;
            using (var d = new DelayedSave(() => Interlocked.Increment(ref writes), TimeSpan.FromMilliseconds(200)))
            {
                for (int i = 0; i < 100; i++) d.Ask();
                Assert.Equal(0, Volatile.Read(ref writes));
                await Task.Delay(1000);
                Assert.Equal(1, Volatile.Read(ref writes));
                d.Ask();
                await Task.Delay(1000);
                Assert.Equal(2, Volatile.Read(ref writes));               // what comes afterwards is not lost
            }
            Assert.Equal(2, writes);
        }

        [Fact]
        public void OnClosingWhatWasPendingIsWrittenAndNothingIfThereWasNothing()
        {
            int writes = 0;
            var d = new DelayedSave(() => Interlocked.Increment(ref writes), TimeSpan.FromHours(1));
            d.Ask();
            d.Dispose();
            Assert.Equal(1, writes);
            new DelayedSave(() => Interlocked.Increment(ref writes), TimeSpan.FromHours(1)).Dispose();
            Assert.Equal(1, writes);
        }

        [Fact]
        public void AFileThatCannotBeWrittenBreaksNothing()
        {
            using (var d = new DelayedSave(() => { throw new System.IO.IOException("full"); }, TimeSpan.FromHours(1))) { d.Ask(); d.Flush(); }
        }
    }
}
