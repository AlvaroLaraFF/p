using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Movies;
using AceEngine.Probe;
using Xunit;

namespace AceEngine.Tests.Movies
{
    public class ReleaseInfoTests
    {
        private sealed class Trackers : IScrapeTransport
        {
            public Func<string, string, ScrapeResult> Answer;
            public int Requests, Fit = 50;
            public int FitCount(string trackerUrl, IList<byte[]> infoHashes) { return Math.Min(Fit, infoHashes.Count); }
            public async Task<IList<ScrapeResult>> ScrapeAsync(string trackerUrl, IList<byte[]> infoHashes, CancellationToken ct)
            {
                Interlocked.Increment(ref Requests);
                if (trackerUrl.Contains("hung")) await Task.Delay(Timeout.Infinite, ct);
                if (trackerUrl.Contains("broken")) throw new InvalidOperationException("x");
                return infoHashes.Select(h => Answer(trackerUrl, h[19].ToString())).ToList();
            }
        }

        private static ScrapeResult Ok(int seeds) { return new ScrapeResult { Status = ScrapeStatus.Ok, Seeders = seeds }; }

        private static MovieRelease Magnet(int n, string quality, int? seeds, params string[] trackers)
        {
            return new MovieRelease { Link = "magnet:?xt=urn:btih:" + n.ToString("x40") + string.Concat(trackers.Select(t => "&tr=" + Uri.EscapeDataString("udp://" + t + ":80"))), Quality = quality, Container = "mkv", Seeds = seeds };
        }

        [Theory]
        [InlineData("Sintel.2010.1080p.BluRay.x264.mkv", "1080p")]
        [InlineData("films/Sintel [720P].mp4", "720p")]
        [InlineData("Sintel 1920x1080.mkv", "1080p")]
        [InlineData("Sintel.4K.HDR.mkv", "2160p")]
        [InlineData("Sintel UHD.mkv", "2160p")]
        [InlineData("Sintel.576p.avi", "480p")]
        [InlineData("1080 grados.mkv", "")]
        [InlineData("Blade.Runner.2049.mkv", "")]
        [InlineData("", "")]
        [InlineData(null, "")]
        public void TheQualityIsReadFromTheName(string name, string expected) { Assert.Equal(expected, MovieText.QualityFromName(name)); }

        [Fact]
        public async Task TheTrackersSayTheSeedsAndTheMostOneOfThemSeesIsKept()
        {
            var a = Magnet(1, "1080p", null, "one.example", "two.example"); var b = Magnet(2, "1080p", 900, "one.example"); var c = Magnet(3, "1080p", 7, "two.example"); var d = Magnet(4, "1080p", 5);
            var t = new Trackers { Answer = (url, h) => h == "3" ? new ScrapeResult { Status = ScrapeStatus.Invalid } : Ok(h == "1" ? (url.Contains("one") ? 3 : 40) : 0) };
            await new SeedCounter(t).FillAsync(new[] { a, b, c, d }, CancellationToken.None);
            Assert.Equal(new int?[] { 40, 0, 7, 5 }, new[] { a.Seeds, b.Seeds, c.Seeds, d.Seeds });
            Assert.Equal(2, t.Requests);                                                       // one per tracker, not one per version
        }

        [Fact]
        public async Task ATrackerThatHangsOrBreaksDoesNotStopTheRest()
        {
            var a = Magnet(1, "1080p", null, "hung.example", "broken.example", "one.example");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await new SeedCounter(new Trackers { Answer = (u, h) => Ok(12) }) { Deadline = TimeSpan.FromMilliseconds(300) }.FillAsync(new[] { a }, CancellationToken.None);
            Assert.Equal(12, a.Seeds);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3));
        }

        [Fact]
        public async Task ManyVersionsGoInSeveralRequests()
        {
            var many = Enumerable.Range(1, 7).Select(i => Magnet(i, "720p", null, "one.example")).ToList();
            var t = new Trackers { Answer = (u, h) => Ok(int.Parse(h)), Fit = 3 };
            await new SeedCounter(t).FillAsync(many, CancellationToken.None);
            Assert.Equal(Enumerable.Range(1, 7), many.Select(m => m.Seeds.Value));
            Assert.Equal(3, t.Requests);
        }

        [Fact]
        public void TheOneWithMoreSeedsGoesFirstAndTheDeadOnesLast()
        {
            var dead = Magnet(1, "2160p", 0); var few = Magnet(2, "1080p", 3); var most = Magnet(3, "1080p", 80); var small = Magnet(4, "720p", 500); var web = Magnet(5, "480p", 0);
            few.Container = "mp4";
            web.Link += "&ws=http%3A%2F%2Ffilms.example%2F";                                     // without peers, but it can be played from its server
            Assert.Equal(new[] { small, most, few, web, dead }, MovieText.Sort(new[] { dead, web, few, small, most }));
        }
    }
}
