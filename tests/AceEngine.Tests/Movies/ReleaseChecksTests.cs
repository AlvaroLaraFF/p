using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Movies;
using Xunit;

namespace AceEngine.Tests.Movies
{
    public class ReleaseChecksTests
    {
        private sealed class Probe : IReleaseProbe
        {
            public Func<MovieRelease, CancellationToken, Task<bool?>> Ask;
            public readonly ConcurrentQueue<string> Asked = new ConcurrentQueue<string>();
            private int _now; public int Peak;
            public async Task<bool?> AnswersAsync(MovieRelease r, CancellationToken ct)
            {
                Asked.Enqueue(r.Source);
                int n = Interlocked.Increment(ref _now); lock (Asked) Peak = Math.Max(Peak, n);
                try { return await Ask(r, ct); } finally { Interlocked.Decrement(ref _now); }
            }
        }

        private static List<MovieRelease> Versions(int n) { return Enumerable.Range(0, n).Select(i => new MovieRelease { Link = "magnet:?xt=urn:btih:" + i.ToString("x40"), Source = i.ToString() }).ToList(); }
        private static async Task Until(Func<bool> done) { for (int i = 0; i < 500 && !done(); i++) await Task.Delay(20); Assert.True(done()); }

        [Fact]
        public async Task TheFirstOnesAreAskedFirstAndNotAllAtOnce()
        {
            var p = new Probe { Ask = async (r, ct) => { await Task.Delay(15, ct); return int.Parse(r.Source) % 2 == 0; } };
            var list = Versions(20);
            int told = 0;
            using (var c = new ReleaseChecks(p, () => Interlocked.Increment(ref told)))
            {
                c.Offer(list);
                await Until(() => !c.Busy && told > 0);
            }
            Assert.InRange(p.Peak, 2, ReleaseChecks.AtOnce);
            Assert.Equal(Enumerable.Range(0, ReleaseChecks.AtOnce).Select(i => i.ToString()).OrderBy(x => x), p.Asked.Take(ReleaseChecks.AtOnce).OrderBy(x => x));
            Assert.Equal(20, p.Asked.Distinct().Count()); Assert.Equal(20, p.Asked.Count);
            Assert.All(list, r => Assert.Equal(int.Parse(r.Source) % 2 == 0 ? ReleaseAnswer.Answers : ReleaseAnswer.Silent, r.Answer));
        }

        [Fact]
        public async Task ItStopsWhenThereAreEnoughToChooseFromAndNeverAsksForAllOfThem()
        {
            var yes = new Probe { Ask = async (r, ct) => { await Task.Delay(5, ct); return true; } };
            var list = Versions(100);
            using (var c = new ReleaseChecks(yes, () => { })) { c.Offer(list); await Until(() => !c.Busy); }
            Assert.InRange(yes.Asked.Count, ReleaseChecks.Enough, ReleaseChecks.Enough + ReleaseChecks.AtOnce);

            var no = new Probe { Ask = (r, ct) => Task.FromResult<bool?>(false) };
            list = Versions(100);
            using (var c = new ReleaseChecks(no, () => { })) { c.Offer(list); await Until(() => !c.Busy); }
            Assert.Equal(ReleaseChecks.Most, no.Asked.Count);
        }

        [Fact]
        public async Task TheOnesOfAWebServerDoNotLeaveTheRestWithoutAsking()
        {
            var p = new Probe { Ask = (r, ct) => Task.FromResult<bool?>(true) };
            var list = Versions(70);
            foreach (var r in list.Take(60)) r.OnTheWeb = true;
            using (var c = new ReleaseChecks(p, () => { })) { c.Offer(list); await Until(() => !c.Busy); }
            Assert.All(list, r => Assert.Equal(ReleaseAnswer.Answers, r.Answer));
        }

        [Fact]
        public async Task TheOnesThatComeLaterAreAskedAndTheOnesBeforeAreNotAskedAgain()
        {
            var p = new Probe { Ask = (r, ct) => Task.FromResult<bool?>(r.Source == "1" ? (bool?)null : true) };
            var list = Versions(5);
            using (var c = new ReleaseChecks(p, () => { }))
            {
                c.Offer(list.Take(2).ToList()); await Until(() => !c.Busy);
                c.Offer(list); await Until(() => !c.Busy);
            }
            Assert.Equal(5, p.Asked.Count);
            Assert.Equal(ReleaseAnswer.Unknown, list[1].Answer);                                     // it could not be told
        }

        [Fact]
        public async Task LeavingStopsItAndWhatWasHalfAskedIsNotKnown()
        {
            var p = new Probe { Ask = async (r, ct) => { await Task.Delay(Timeout.Infinite, ct); return true; } };
            var list = Versions(10); int told = 0;
            var c = new ReleaseChecks(p, () => Interlocked.Increment(ref told));
            c.Offer(list); await Until(() => p.Asked.Count == ReleaseChecks.AtOnce);
            c.Dispose(); await Until(() => !c.Busy);
            c.Offer(list); await Task.Delay(900);
            Assert.Equal(ReleaseChecks.AtOnce, p.Asked.Count); Assert.Equal(0, told);
            Assert.All(list, r => Assert.Equal(ReleaseAnswer.Unknown, r.Answer));
        }

        [Fact]
        public void TheOnesThatAnswerGoFirstAndTheDeadOnesLast()
        {
            Func<string, ReleaseAnswer, MovieRelease> v = (name, a) => new MovieRelease { Source = name, Answer = a, Traits = ReleaseTraits.In("X 1968 " + name) };
            var list = new[]
            {
                v("dead English", ReleaseAnswer.Silent), v("unknown English", ReleaseAnswer.Unknown), v("Italian", ReleaseAnswer.Answers), v("HDCAM English", ReleaseAnswer.Answers),
                v("Castellano", ReleaseAnswer.Answers), v("English", ReleaseAnswer.Answers)
            };
            Assert.Equal("Castellano, English, unknown English, Italian, HDCAM English, dead English", string.Join(", ", MovieText.ByAnswer(list, new OriginalVoice("en")).Select(r => r.Source)));
        }

        [Fact]
        public async Task AWebServerNeedsNobodyAndWhatCannotBeReadIsNotKnown()
        {
            var p = new SwarmProbe(() => { throw new InvalidOperationException("the engine is not needed"); });
            Assert.True(await p.AnswersAsync(new MovieRelease { Link = "magnet:?xt=urn:btih:" + 1.ToString("x40") + "&ws=http%3A%2F%2Fexample.org%2Ff.mp4" }, CancellationToken.None));
            Assert.True(await p.AnswersAsync(new MovieRelease { Link = "https://example.org/a.torrent", OnTheWeb = true }, CancellationToken.None));
            Assert.Null(await p.AnswersAsync(new MovieRelease { Link = "https://example.org/a.torrent" }, CancellationToken.None));
            Assert.Null(await p.AnswersAsync(new MovieRelease { Link = "magnet:?xt=urn:btih:" + 1.ToString("x40") }, CancellationToken.None));       // the engine does not start
        }
    }
}
