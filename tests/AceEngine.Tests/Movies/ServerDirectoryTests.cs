using System;
using System.Collections.Generic;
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
    public class ServerDirectoryTests
    {
        private sealed class Stub : HttpMessageHandler
        {
            public readonly List<string> Seen = new List<string>(), Hosts = new List<string>();
            public Func<Uri, string> Reply;                                 // null = the server is down
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
            {
                lock (Seen) { Seen.Add(r.RequestUri.AbsoluteUri); if (r.Headers.Host != null) Hosts.Add(r.Headers.Host); }
                var body = Reply(r.RequestUri);
                if (body == null) throw new HttpRequestException("down");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
            }
        }

        private static string Row(string domain, string category, string path = "/search", string param = "title", string platform = "\"p\"", string status = "alive", string type = "search", string method = "GET", params string[] ips)
        {
            return "{\"domain\":\"" + domain + "\",\"ip\":[" + string.Join(",", ips.Select(i => "\"" + i + "\"")) + "],\"status\":\"" + status + "\",\"seen_at\":null,\"categories\":[\"" + category + "\"],\"platform\":" + platform
                + ",\"entry_points\":[{\"type\":\"" + type + "\",\"method\":\"" + method + "\",\"path\":\"" + path + "\",\"params\":[\"" + param + "\"],\"query_param\":\"" + param + "\"}],\"proxy\":null}";
        }

        private static string List(params string[] rows) { return "{\"updated_at\":null,\"total\":" + rows.Length + ",\"domains\":[" + string.Join(",", rows) + "]}"; }

        private static AppConfig Cfg(string more = "") { return AppConfig.Parse("{\"serverDirectory\":\"192.0.2.1:8090\",\"movieArchive\":false" + more + "}"); }

        private static async Task<ServerDirectory> Load(AppConfig cfg, params string[] rows)
        {
            var d = new ServerDirectory(cfg, new HttpClient(new Stub { Reply = u => List(rows) }));
            await d.EnsureAsync(CancellationToken.None);
            Assert.Null(d.Error);
            return d;
        }

        [Fact]
        public async Task AFilmSearchIsComposedWithWhatTheDirectorySays()
        {
            var stub = new Stub
            {
                Reply = u => u.AbsolutePath == "/v1/list" ? List(Row("192.0.2.7:8090", "torrent", "/api/films", "q"), Row("https://films.example", "torrent"))
                    : "{\"results\":[{\"title\":\"Sintel\",\"year\":2010,\"releases\":[{\"torrent\":\"/t/" + u.Host + ".torrent\"}]}]}"
            };
            var cfg = Cfg();
            var search = MovieSearch.FromConfig(cfg, new ServerDirectory(cfg, new HttpClient(stub)));
            var r = await search.SearchAsync(new MovieQuery { Title = "sintel & más", Year = 2010 }, CancellationToken.None);
            Assert.Equal("http://192.0.2.1:8090/v1/list?category=torrent,iptv&entry_point=search", stub.Seen[0]);
            Assert.Equal(new[] { "http://192.0.2.7:8090/api/films?q=sintel%20%26%20m%C3%A1s&limit=40&year=2010", "https://films.example/search?title=sintel%20%26%20m%C3%A1s&limit=40&year=2010" },
                stub.Seen.Skip(1).OrderBy(x => x));
            var t = Assert.Single(r.Titles);
            Assert.Equal(new[] { "192.0.2.7:8090", "films.example" }, t.Sources);
            Assert.Equal(2, (await search.GetReleasesAsync(t, CancellationToken.None)).Count);
            Assert.True(search.Directory.IsServer("192.0.2.7"));
            Assert.False(search.Directory.IsServer("192.0.2.1"));

            await search.SearchAsync(new MovieQuery { Title = "sintel" }, CancellationToken.None);
            Assert.Single(stub.Seen, x => x.Contains("/v1/list"));                            // the list is kept
        }

        [Fact]
        public async Task AChannelSearchIsComposedWithWhatTheDirectorySays()
        {
            var cfg = Cfg();
            var f = new SearchProviderFactory(cfg, new UserSettings { AceSearchEnabled = false }) { Directory = await Load(cfg, Row("192.0.2.7", "iptv", "/channels", "query"), Row("192.0.2.8", "torrent")) };
            var p = Assert.IsType<HttpSearchProvider>(Assert.Single(f.GetProviders()));
            Assert.Equal("192.0.2.7", p.Name);
            Assert.Equal("http://192.0.2.7/channels?query=la%20uno", p.BuildUrl("la uno", null, 25));
        }

        private static string[] Seven { get { return new[] { "192.0.2.1", "192.0.2.2", "192.0.2.3", "2001:db8::1", "192.0.2.4/24", "evil.example", "192.0.2.1" }; } }

        [Fact]
        public async Task AFilmIsSearchedInEveryIpOfEveryServer()
        {
            var stub = new Stub
            {
                Reply = u =>
                {
                    if (u.AbsolutePath == "/v1/list") return List(Row("films.example:81", "torrent", ips: Seven), Row("more.example", "torrent", ips: "198.51.100.1"), Row("https://tls.example", "torrent", ips: "198.51.100.2"));
                    if (u.Host == "192.0.2.3") return null;                                                                 // one is down
                    var own = u.Host == "192.0.2.2" ? ",{\"title\":\"Only here\",\"releases\":[]}" : "";
                    return "{\"results\":[{\"title\":\"Sintel\",\"year\":2010,\"releases\":[{\"torrent\":\"/t/a.torrent\"},{\"torrent\":\"/t/" + u.Host.Trim('[', ']').Replace(":", "") + ".torrent\"}]}" + own + "]}";
                }
            };
            var cfg = Cfg();
            var search = MovieSearch.FromConfig(cfg, new ServerDirectory(cfg, new HttpClient(stub)));
            var r = await search.SearchAsync(new MovieQuery { Title = "sintel" }, CancellationToken.None);
            var q = "/search?title=sintel&limit=40";
            Assert.Equal(new[] { "http://192.0.2.1:81" + q, "http://192.0.2.2:81" + q, "http://192.0.2.3:81" + q, "http://198.51.100.1" + q, "http://[2001:db8::1]:81" + q, "https://tls.example" + q },
                stub.Seen.Skip(1).OrderBy(x => x, StringComparer.Ordinal));
            Assert.Equal(4, stub.Hosts.Count(h => h == "films.example:81"));
            Assert.Equal(1, stub.Hosts.Count(h => h == "more.example"));
            Assert.All(r.Sources, s => Assert.Null(s.Error));
            Assert.Equal(new[] { "Sintel", "Only here" }, r.Titles.Select(t => t.Title));
            Assert.Equal(3, r.Titles[0].Sources.Count());
            var links = (await search.GetReleasesAsync(r.Titles[0], CancellationToken.None)).Select(x => x.Link).Where(x => x.Contains("films.example")).ToList();
            Assert.Equal(4, links.Count);                                                      // the one they all have, once, and one of each IP that answers
            Assert.True(search.Directory.IsServer("192.0.2.2"));
        }

        [Fact]
        public async Task AServerOnlyFailsIfAllItsIpsDo()
        {
            var stub = new Stub { Reply = u => u.AbsolutePath == "/v1/list" ? List(Row("films.example", "torrent", ips: new[] { "192.0.2.1", "192.0.2.2" })) : u.Host == "192.0.2.1" ? null : "<html>" };
            var cfg = Cfg();
            var r = await MovieSearch.FromConfig(cfg, new ServerDirectory(cfg, new HttpClient(stub))).SearchAsync(new MovieQuery { Title = "sintel" }, CancellationToken.None);
            Assert.NotNull(Assert.Single(r.Sources).Error);
        }

        [Fact]
        public async Task AChannelIsSearchedInEveryIp()
        {
            var stub = new Stub { Reply = u => u.Host == "192.0.2.3" ? null : "{\"results\":[{\"name\":\"Uno\",\"url\":\"http://live.example/1.m3u8\"},{\"name\":\"Otro\",\"url\":\"http://" + u.Host + "/2.m3u8\"}]}" };
            var found = (await Load(Cfg(), Row("tv.example", "iptv", "/channels", "query", ips: new[] { "192.0.2.1", "192.0.2.2", "192.0.2.3" }))).ChannelServers;
            var p = new HttpSearchProvider(Assert.Single(found), null, new HttpClient(stub));
            Assert.Equal(new[] { "http://192.0.2.1/2.m3u8", "http://192.0.2.2/2.m3u8", "http://live.example/1.m3u8" }, (await p.SearchAsync("uno", CancellationToken.None)).Select(x => x.Url).OrderBy(x => x));
            Assert.Null(p.LastError);
            Assert.Equal(3, stub.Hosts.Count(h => h == "tv.example"));
        }

        [Fact]
        public async Task OnlyTheServersThatSpeakTheProtocolAreAsked()
        {
            var d = await Load(Cfg(),
                Row("other.example", "torrent", platform: "null"), Row("blog.example", "torrent", platform: "\"wordpress\""), Row("down.example", "torrent", status: "unreachable"),
                Row("login.example", "torrent", type: "login"), Row("post.example", "torrent", method: "POST"), Row("ftp://x.example", "torrent"), Row("", "torrent"),
                Row("a.example", "torrent", "//evil.example/search"), Row("b.example", "torrent", "/s?x={query}"), Row("c.example", "torrent", param: "a&b"), Row("d.example", "other"),
                "{\"domain\":\"e.example\",\"platform\":\"p\"}", "7", "null", Row("good.example", "torrent"), Row("good.example", "torrent"));
            Assert.Equal("good.example", Assert.Single(d.FilmServers).Name);
            Assert.Empty(d.ChannelServers);
        }

        [Fact]
        public async Task AllTheServersAreUsedAndTheConfiguredOnesAreNotRepeated()
        {
            var rows = Enumerable.Range(1, 300).SelectMany(i => new[] { Row("s" + i + ".example", "torrent"), Row("s" + i + ".example", "iptv", "/channels", "query") }).ToArray();
            var cfg = Cfg(",\"movieServers\":[\"s1.example\",\"203.0.113.1\"]");
            var d = await Load(cfg, rows);
            Assert.Equal(300, d.ChannelServers.Count);
            Assert.Equal(300, new SearchProviderFactory(cfg, new UserSettings { AceSearchEnabled = false }) { Directory = d }.GetProviders().Count);
            var names = MovieSearch.FromConfig(cfg, d).Sources.Select(s => s.Name).ToList();
            Assert.Equal(301, names.Count);
            Assert.Equal(names.Count, names.Distinct().Count());
        }

        [Theory]
        [InlineData(null)]
        [InlineData("<html>")]
        [InlineData("{\"domains\":7}")]
        public async Task WithTheDirectoryDownTheRestIsStillSearchedAndItSaysSo(string answer)
        {
            var stub = new Stub { Reply = u => answer };
            var cfg = Cfg();
            var service = new MovieService(MovieSearch.FromConfig(cfg, new ServerDirectory(cfg, new HttpClient(stub))), null);
            Assert.Equal(new[] { "directorio 192.0.2.1:8090" }, service.SourceNames);
            var r = await service.SearchAsync("sintel", CancellationToken.None);
            Assert.Empty(r.Titles);
            var s = Assert.Single(r.Sources);
            Assert.Equal("directorio 192.0.2.1:8090", s.Name);
            Assert.NotNull(s.Error);
            await service.SearchAsync("sintel", CancellationToken.None);
            Assert.Single(stub.Seen);                                                         // it is not asked again straight away
        }

        [Fact]
        public async Task AnOldListIsUsedWhileItIsRenewedAndKeptIfItCannotBe()
        {
            var body = List(Row("a.example", "torrent"));
            var stub = new Stub { Reply = u => Volatile.Read(ref body) };
            var d = new ServerDirectory(Cfg(), new HttpClient(stub)) { Every = TimeSpan.Zero, AfterFailure = TimeSpan.Zero };
            await d.EnsureAsync(CancellationToken.None);
            Assert.Equal("a.example", d.FilmServers.Single().Name);
            Volatile.Write(ref body, List(Row("b.example", "torrent")));
            Assert.True(d.EnsureAsync(CancellationToken.None).IsCompleted);
            Assert.True(SpinWait.SpinUntil(() => d.FilmServers.Single().Name == "b.example", 5000));
            Volatile.Write(ref body, null);
            Assert.True(SpinWait.SpinUntil(() => { d.EnsureAsync(CancellationToken.None); return d.Error != null; }, 5000));
            Assert.Equal("b.example", d.FilmServers.Single().Name);
        }

        [Fact]
        public async Task WhoeverCancelsDoesNotWaitForTheDirectory()
        {
            var gate = new ManualResetEventSlim();
            var d = new ServerDirectory(Cfg(), new HttpClient(new Stub { Reply = u => { gate.Wait(5000); return List(); } }));
            using (var cts = new CancellationTokenSource(50)) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => d.EnsureAsync(cts.Token));
            gate.Set();
        }

        [Fact]
        public void Configuration()
        {
            Assert.Equal("192.0.2.1:8090", AppConfig.Parse(Cfg().ToJson()).ServerDirectory);
            Assert.Equal("", AppConfig.Parse("{\"serverDirectory\":\"ftp://x\"}").ServerDirectory);
            Assert.Null(ServerDirectory.FromConfig(new AppConfig()));
        }
    }
}
