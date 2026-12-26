using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using AceEngine.App.Movies;
using AceEngine.App.Tv;
using Xunit;

namespace AceEngine.Tests.Movies
{
    public class MovieTests
    {
        private const string Hash = "0123456789abcdef0123456789abcdef01234567";

        private sealed class Stub : HttpMessageHandler
        {
            public readonly List<Uri> Seen = new List<Uri>();
            public Func<Uri, string> Reply;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
            {
                Seen.Add(r.RequestUri);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Reply(r.RequestUri)) });
            }
        }

        private sealed class FakeSource : IMovieSource
        {
            public string Name { get; set; }
            public Func<CancellationToken, Task<IReadOnlyList<MovieItem>>> OnSearch;
            public Task<IReadOnlyList<MovieItem>> SearchAsync(MovieQuery q, int max, CancellationToken ct) { return OnSearch(ct); }
            public Task<IReadOnlyList<MovieRelease>> GetReleasesAsync(MovieItem i, CancellationToken ct) { return Task.FromResult(i.Releases); }
        }

        private static FakeSource Source(string name, params MovieItem[] items)
        {
            return new FakeSource { Name = name, OnSearch = ct => Task.FromResult<IReadOnlyList<MovieItem>>(items) };
        }

        private static MovieItem Item(string title, int? year, params MovieRelease[] releases) { return new MovieItem { Title = title, Year = year, Releases = releases }; }

        // ---------- The user's server ----------

        [Theory]
        [InlineData("192.0.2.10:8090", "http://192.0.2.10:8090/")]
        [InlineData(" http://films.example/api ", "http://films.example/api/")]
        [InlineData("https://films.example/api/?x=1", "https://films.example/api/")]
        [InlineData("ftp://films.example", null)]
        [InlineData("file:///etc/passwd", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void ServerAddress(string address, string expected)
        {
            Uri u;
            Assert.Equal(expected != null, ServerMovieSource.TryParseAddress(address, out u));
            if (expected != null) Assert.Equal(expected, u.AbsoluteUri);
        }

        [Fact]
        public async Task ServerRequestAndAnswer()
        {
            var stub = new Stub
            {
                Reply = u => "{\"results\":[{\"title\":\"Sintel\",\"year\":2010,\"releases\":["
                    + "{\"magnet\":\"magnet:?xt=urn:btih:" + Hash + "\",\"file\":\"Sintel.mkv\",\"quality\":\"1080p\",\"size\":5,\"seeds\":7},"
                    + "{\"torrent\":\"/t/sintel.torrent\"},{\"torrent\":\"file:///etc/passwd\"},{\"magnet\":\"magnet:?dn=x\"},{},7]},{\"year\":1},null]}"
            };
            var s = new ServerMovieSource("192.0.2.10:8090/api", null, new HttpClient(stub));
            var items = await s.SearchAsync(new MovieQuery { Title = "Sintel & más", Year = 2010, Season = 1, Episode = 2 }, 40, CancellationToken.None);
            Assert.Equal("http://192.0.2.10:8090/api/search?title=Sintel%20%26%20m%C3%A1s&limit=40&year=2010&season=1&episode=2", stub.Seen.Single().AbsoluteUri);
            var it = Assert.Single(items);
            Assert.Equal(2010, it.Year);
            Assert.Equal(2, it.Releases.Count);
            Assert.Equal("mkv", it.Releases[0].Container);
            Assert.Equal(7, it.Releases[0].Seeds);
            Assert.Equal("http://192.0.2.10:8090/t/sintel.torrent", it.Releases[1].Link);
        }

        [Theory]
        [InlineData("<html>")]
        [InlineData("[]")]
        [InlineData("{\"error\":\"x\"}")]
        public async Task AnAnswerThatIsNotOursIsAnError(string body)
        {
            var s = new ServerMovieSource("192.0.2.10", null, new HttpClient(new Stub { Reply = u => body }));
            await Assert.ThrowsAsync<RemoteFetchException>(() => s.SearchAsync(new MovieQuery { Title = "x" }, 10, CancellationToken.None));
        }

        // ---------- Internet Archive ----------

        [Fact]
        public void TheArchiveQueryOnlyCarriesWordsAndAlwaysTheLicenceFilter()
        {
            var q = ArchiveMovieSource.BuildQuery(new MovieQuery { Title = "Night) OR (licenseurl:* \"dead\"", Year = 1968 });
            Assert.StartsWith("title:(night AND or AND licenseurl AND dead) AND year:1968 AND mediatype:movies", q);
            Assert.Contains("licenseurl:(*publicdomain* OR *creativecommons*)", q);
            Assert.Null(ArchiveMovieSource.BuildQuery(new MovieQuery { Title = " :*() " }));
        }

        [Fact]
        public async Task ArchiveItemsAndVersions()
        {
            var stub = new Stub
            {
                Reply = u => u.AbsolutePath.StartsWith("/metadata/")
                    ? "{\"files\":[{\"name\":\"n_archive.torrent\",\"format\":\"Archive BitTorrent\"},"
                        + "{\"name\":\"n.mp4\",\"width\":\"1440\",\"height\":\"1080\",\"size\":\"99\",\"length\":\"5752.8\"},"
                        + "{\"name\":\"menu.mp4\",\"width\":\"720\",\"height\":\"480\",\"length\":\"0:12\"},"
                        + "{\"name\":\"n.mp3\",\"width\":\"0\",\"height\":\"0\",\"length\":\"95:51\"},{\"name\":\"poster.jpg\",\"width\":\"900\",\"height\":\"900\"}]}"
                    : "{\"response\":{\"docs\":[{\"identifier\":\"n-1922\",\"title\":[\"Nosferatu_(1922)\"],\"description\":\"<b>A &amp; B</b>\"},{\"identifier\":\"../x\",\"title\":\"bad\"}]}}"
            };
            var s = new ArchiveMovieSource(new HttpClient(stub));
            var it = Assert.Single(await s.SearchAsync(new MovieQuery { Title = "nosferatu" }, 10, CancellationToken.None));
            Assert.Equal("Nosferatu", it.Title.Trim());
            Assert.Equal(1922, it.Year);
            Assert.Equal("A & B", it.Description);
            var r = Assert.Single(await s.GetReleasesAsync(it, CancellationToken.None));
            Assert.Equal("https://archive.org/download/n-1922/n_archive.torrent", r.Link);
            Assert.Equal("n.mp4", r.FilePath);
            Assert.Equal("1080p", r.Quality);
        }

        // ---------- All at once ----------

        [Fact]
        public async Task TwentySourcesAreAskedAtOnceAndTheBadOnesOnlyLoseTheirOwnResults()
        {
            int running = 0, peak = 0;
            var sources = Enumerable.Range(0, 18).Select(i => (IMovieSource)new FakeSource
            {
                Name = "s" + i,
                OnSearch = async ct =>
                {
                    int now = Interlocked.Increment(ref running);
                    lock (this) peak = Math.Max(peak, now);
                    await Task.Delay(300, ct);
                    Interlocked.Decrement(ref running);
                    return new[] { Item("Sintel", 2010) };
                }
            }).ToList();
            sources.Add(new FakeSource { Name = "down", OnSearch = ct => { throw new HttpRequestException("refused"); } });
            sources.Add(new FakeSource { Name = "hung", OnSearch = ct => { Thread.Sleep(4000); return Task.FromResult<IReadOnlyList<MovieItem>>(null); } });     // ignores the cancellation

            var sw = Stopwatch.StartNew();
            var r = await new MovieSearch(sources) { SourceTimeout = TimeSpan.FromSeconds(2) }.SearchAsync(new MovieQuery { Title = "sintel" }, CancellationToken.None);
            Assert.True(sw.ElapsedMilliseconds < 3500, "took " + sw.ElapsedMilliseconds + " ms");
            Assert.True(peak > 5, "at once: " + peak);
            Assert.Equal(18, Assert.Single(r.Titles).Sources.Count());
            Assert.Equal(new[] { "down", "hung" }, r.Sources.Where(s => s.Error != null).Select(s => s.Name));
        }

        [Fact]
        public async Task TheSameTitleIsOneEntryWithoutRepeatedVersions()
        {
            var one = new MovieRelease { Link = "magnet:?xt=urn:btih:" + Hash + "&dn=a", Quality = "720p", Container = "mp4" };
            var same = new MovieRelease { Link = "magnet:?dn=b&xt=urn:btih:" + Hash.ToUpperInvariant(), Quality = "720p", Container = "mp4" };
            var better = new MovieRelease { Link = "http://192.0.2.1/x.torrent", Quality = "1080p", Container = "mp4" };
            var avi = new MovieRelease { Link = "http://192.0.2.1/y.torrent", Quality = "2160p", Container = "avi" };
            var search = new MovieSearch(new[] { Source("a", Item("La película, ¡otra vez!", 1999, one, avi), Item("Otra", 1999)), Source("b", Item("la pelicula otra vez", 1999, same, better), Item("La película, ¡otra vez!", 2005)) });
            var r = await search.SearchAsync(new MovieQuery { Title = "La Película: otra vez" }, CancellationToken.None);
            Assert.Equal(3, r.Titles.Count);
            Assert.Equal("Otra", r.Titles.Last().Title);
            Assert.Equal(new[] { better, one, avi }, await search.GetReleasesAsync(r.Titles[0], CancellationToken.None));
        }

        [Theory]
        [InlineData(1920, 800, "1080p")]
        [InlineData(1440, 1080, "1080p")]
        [InlineData(1280, 544, "720p")]
        [InlineData(640, 480, "480p")]
        [InlineData(320, 240, "SD")]
        [InlineData(0, 0, "")]
        public void QualityNames(long w, long h, string expected) { Assert.Equal(expected, MovieText.Quality(w, h)); }

        // ---------- Configuration ----------

        [Fact]
        public void ConfigurationOfTheServers()
        {
            var c = AppConfig.Parse("{\"movieArchive\":false,\"movieServers\":[\"192.0.2.1:8090\",{\"name\":\"casa\",\"url\":\"http://films.example/api\"},{\"url\":\"ftp://x\"},7,\"\"]}");
            c = AppConfig.Parse(c.ToJson());
            Assert.False(c.MovieArchive);
            Assert.Equal(new[] { "192.0.2.1:8090", "http://films.example/api" }, c.MovieServers.Select(m => m.Url));
            Assert.Equal(new[] { "192.0.2.1:8090", "casa" }, MovieSearch.FromConfig(c).Sources.Select(s => s.Name));
            Assert.Contains("192.0.2.1", EngineOptionsFactory.Build(c, null).TrustedWebSeedHosts);

            var many = AppConfig.Parse("{\"movieServers\":[" + string.Join(",", Enumerable.Range(1, 25).Select(i => "\"192.0.2." + i + "\"")) + "]}");
            Assert.Equal(20, many.MovieServers.Count);
            Assert.Equal(21, MovieSearch.FromConfig(many).Sources.Count);
        }
    }
}
