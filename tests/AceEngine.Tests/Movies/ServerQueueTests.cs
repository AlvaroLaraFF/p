using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Movies;
using AceEngine.App.Tv;
using Xunit;

namespace AceEngine.Tests.Movies
{
    public class ServerQueueTests
    {
        private static readonly string[] Three = { "a", "b", "c" };

        private static async Task<List<string>> Order(ServerQueue q, Func<string, int> ms, Func<string, bool> ok)
        {
            var seen = new List<string>();
            await q.AskAsync(Three, s => s, async s => { lock (seen) seen.Add(s); await Task.Delay(ms(s)); return s; }, (s, r) => ok(s), CancellationToken.None);
            return seen;
        }

        [Fact]
        public async Task ThreeHundredServersGoAFewAtATimeAndAllAnswer()
        {
            int running = 0, peak = 0;
            var servers = Enumerable.Range(0, 300).ToList();
            var r = await new ServerQueue().AskAsync(servers, s => "s" + s, async s =>
            {
                int now = Interlocked.Increment(ref running);
                lock (servers) peak = Math.Max(peak, now);
                await Task.Delay(5);
                Interlocked.Decrement(ref running);
                return s + 1;
            }, (s, x) => true, CancellationToken.None);
            Assert.Equal(Enumerable.Range(1, 300), r);                                         // each answer in the place of its server
            Assert.InRange(peak, 2, 20);
        }

        [Fact]
        public async Task TheOnesThatWorkBestGoFirstAndTheOnesThatFailLast()
        {
            var q = new ServerQueue { AtOnce = 1 };
            Assert.Equal(new[] { "a", "b", "c" }, await Order(q, s => s == "b" ? 200 : 0, s => s != "a"));
            Assert.Equal(new[] { "c", "b", "a" }, await Order(q, s => s == "b" ? 200 : 0, s => true));
            Assert.Equal("b", (await Order(q, s => 0, s => true))[2]);                          // "a" works again: it recovers its place
        }

        [Fact]
        public async Task WhenTimeRunsOutTheSearchEndsWithWhatThereIs()
        {
            var sources = Enumerable.Range(0, 50).Select(i => (IMovieSource)new Slow { Name = "s" + i }).ToList();
            var search = new MovieSearch(sources);
            search.Queue.AtOnce = 5; search.Queue.Total = TimeSpan.FromMilliseconds(250);
            var r = await search.SearchAsync(new MovieQuery { Title = "sintel" }, CancellationToken.None);
            Assert.Equal(50, r.Sources.Count);
            int answered = r.Sources.Count(s => s.Error == null);
            Assert.InRange(answered, 5, 45);
            Assert.Equal(answered, Assert.Single(r.Titles).Sources.Count());
            var before = r.Sources.Where(s => s.Error == null).Select(s => s.Name).ToList();
            r = await search.SearchAsync(new MovieQuery { Title = "sintel" }, CancellationToken.None);
            Assert.Empty(r.Sources.Where(s => s.Error == null).Select(s => s.Name).Intersect(before));                      // the ones that were left out go now
        }

        [Fact]
        public async Task WhoeverCancelsStopsIt()
        {
            using (var cts = new CancellationTokenSource())
            {
                int asked = 0;
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ServerQueue { AtOnce = 1 }.AskAsync(Three, s => s, s => { asked++; cts.Cancel(); return Task.FromResult(s); }, (s, r) => true, cts.Token));
                Assert.Equal(1, asked);
            }
        }

        private sealed class Slow : IMovieSource
        {
            public string Name { get; set; }
            public async Task<IReadOnlyList<MovieItem>> SearchAsync(MovieQuery q, int max, CancellationToken ct) { await Task.Delay(100, ct); return new[] { new MovieItem { Title = "Sintel", Year = 2010, Releases = new MovieRelease[0] } }; }
            public Task<IReadOnlyList<MovieRelease>> GetReleasesAsync(MovieItem i, CancellationToken ct) { return Task.FromResult(i.Releases); }
        }
    }
}
