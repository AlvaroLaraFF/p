using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using AceEngine.App.Crawl;
using AceEngine.App.Tv;
using AceEngine.Tests.NetTests;
using AceEngine.Util;
using Xunit;

namespace AceEngine.Tests.Movies
{
    /// <summary>The app finds out by itself how the sites are searched. Everything against servers of this computer and invented pages.</summary>
    public sealed class CrawlTests : IDisposable
    {
        private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "crawl-" + Guid.NewGuid().ToString("N"))).FullName;
        private readonly List<FakeHttpServer> _servers = new List<FakeHttpServer>();
        public void Dispose() { foreach (var s in _servers) s.Dispose(); Directory.Delete(_dir, true); }

        private static FakeHttpResponse Html(string body, int status = 200)
        {
            var r = new FakeHttpResponse { Status = status, Body = Encoding.UTF8.GetBytes(body) };
            r.Headers["Content-Type"] = "text/html; charset=utf-8";
            return r;
        }

        private string Site(Func<FakeHttpRequest, FakeHttpResponse> answer) { var s = new FakeHttpServer { Handler = answer }; _servers.Add(s); return "127.0.0.1:" + s.Port; }
        private string Site(string html, int status = 200) { return Site(r => Html(html, status)); }

        private const string Torrents = "<title>Free films by torrent</title><form action='/search'><input type=search name=q></form>";
        private const string Channels = "<title>IPTV lists</title><form action='/find.php'><input name='s'><input type=hidden name=in value=all></form>";

        private MacedoniaStore Store(Action<SiteCrawler> also, params string[] names)
        {
            return new MacedoniaStore(_dir) { Configure = c => { c.Names = ct => Task.FromResult(names.ToList()); c.AllowInside = true; c.Scheme = "http"; if (also != null) also(c); } };
        }

        // ---------------------------------------------------------------- a page
        private static List<Recipe> Recipes(string html, string page = "https://films.example/") { string platform; return PageReader.SearchRecipes(html, WebAddress.Parse(page), out platform); }

        [Fact]
        public void AFormSaysHowTheSiteIsSearched()
        {
            var r = Assert.Single(Recipes("<form class=x action=\"/buscar?lang=es\" method=get><input type='hidden' name='cat' value='0'><input type=\"search\" name=\"texto\"></form>"));
            Assert.Equal("GET", r.Method); Assert.Equal("/buscar", r.Path); Assert.Equal("texto", r.QueryParam); Assert.Null(r.Host); Assert.False(r.Inferred);
            Assert.Equal(new[] { "lang", "cat", "texto" }, r.Params);
        }

        [Fact]
        public void AFormWithoutAnActionIsThePageItselfAndTheOneToSignInIsNotASearch()
        {
            var r = Assert.Single(Recipes("<form><input name=q></form><form action=/login><input name=s><input type=password name=p></form><form action='/subscribe'><input name=email></form>", "https://films.example/es/"));
            Assert.Equal("/es/", r.Path); Assert.Equal("q", r.QueryParam);
        }

        [Fact]
        public void TheAddressTemplatesAndTheSearchLinksCountToo()
        {
            var all = Recipes("<script type='application/ld+json'>{\"@type\":\"SearchAction\",\"target\":\"https:\\/\\/films.example\\/search\\/{search_term_string}\"}</script><a href='/buscar/algo?q=dune&amp;page=2'>x</a><a href='https://other.example/search?q=a'>y</a>");
            Assert.Equal(new[] { "/search/{query}|", "/buscar/algo|q" }, all.Select(r => r.Path + "|" + r.QueryParam));
        }

        [Fact]
        public void SomePlatformsAreSearchedInTheSameWayEvenIfThePageDoesNotSayIt()
        {
            string platform;
            var r = Assert.Single(PageReader.SearchRecipes("<link href='/wp-content/themes/a.css'>", WebAddress.Parse("https://films.example/"), out platform));
            Assert.Equal("wordpress", platform); Assert.Equal("s", r.QueryParam); Assert.True(r.Inferred);
            r = Assert.Single(PageReader.SearchRecipes("<script>var dle_root='/';</script>", WebAddress.Parse("https://films.example/"), out platform));
            Assert.Equal("dle", platform); Assert.Equal("story", r.QueryParam); Assert.Equal("/index.php", r.Path);
        }

        [Theory]
        [InlineData("<title>Torrents of free films</title>", "torrent")]
        [InlineData("<a href=\"magnet:?xt=urn:btih:00\">x</a>", "torrent")]
        [InlineData("<meta name=description content='Listas IPTV'>", "iptv")]
        [InlineData("<a href='/lists/es.m3u'>x</a>", "iptv")]
        [InlineData("<a href='/live/es.m3u8'>x</a>", "")]
        [InlineData("<title>Recipes</title><p>torrent</p>", "")]
        public void ThePageSaysWhatItIsFor(string html, string what) { Assert.Equal(what, string.Join(",", PageReader.CategoriesOfPage(html))); }

        [Fact]
        public void APageThatIsMadeToKeepTheProgramBusyDoesNot()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try { Recipes(string.Concat(Enumerable.Repeat("<form ", 40000)) + new string('a', 60000)); } catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { }
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), clock.Elapsed.ToString());
        }

        // ---------------------------------------------------------------- an address
        [Theory]
        [InlineData("HTTPS://User:pa ss@Films.Example:443/a/../b/./c?x=1 2#y", "https://User:pa%20ss@films.example/b/c?x=1%202#y")]
        [InlineData("//cdn.example\\x", "https://cdn.example/x")]
        [InlineData("?q=ñ", "https://films.example/dir/page?q=%C3%B1")]
        [InlineData("../up", "https://films.example/up")]
        [InlineData("http:8080", "http://0.0.31.144/")]
        [InlineData("https://münchen.example/", "https://xn--mnchen-3ya.example/")]
        [InlineData("http://[2001:DB8:0:0:0:0:0:1]:8080/", "http://[2001:db8::1]:8080/")]
        [InlineData("magnet:?xt=urn:btih:00", "magnet:?xt=urn:btih:00")]
        public void AnAddressIsReadAsABrowserDoes(string text, string expected) { Assert.Equal(expected, WebAddress.Parse(text, WebAddress.Parse("https://films.example/dir/page")).Text); }

        [Theory]
        [InlineData("https://")]
        [InlineData("http://a b/")]
        [InlineData("http://films.example:99999/")]
        [InlineData("http://300.1.1.1/")]
        public void WhatIsNotAnAddressIsNothing(string text) { Assert.Null(WebAddress.Parse(text)); }

        [Theory]
        [InlineData("/film/12345", "/film/{n}")]
        [InlineData("/film/the-name-of-it.html", "/film/{titulo}.html")]
        [InlineData("/t/tt0063350/", "/t/{imdb}/")]
        [InlineData("/d/0123456789abcdef0123", "/d/{id}")]
        public void WhatChangesInAnAddressIsLeftOut(string path, string expected) { Assert.Equal(expected, PathShape.PathOf(WebAddress.Parse("https://films.example" + path))); }

        // ---------------------------------------------------------------- the lists of names
        [Fact]
        public void TheListsHaveOneNamePerLineInTwoFormats()
        {
            var names = SiteCrawler.NamesIn(new[] { "# a list\n! more\nwww.One.example\n0.0.0.0 two.example\r\n  three.example   # note\n1.2.3.4\nnothing\n\n" });
            names.ExceptWith(SiteSources.Extra);
            Assert.Equal(new[] { "one.example", "three.example", "two.example" }, names.OrderBy(n => n, StringComparer.Ordinal));
        }

        // ---------------------------------------------------------------- the DNS
        private static byte[] Answer(byte[] question, int code, bool cut, params string[] ips)
        {
            var a = new List<byte>(question);
            a[2] = (byte)(0x81 | (cut ? 2 : 0)); a[3] = (byte)(0x80 | code); a[7] = (byte)ips.Length;
            foreach (var ip in ips.Select(IPAddress.Parse))
            {
                var b = ip.GetAddressBytes();
                a.AddRange(new byte[] { 0xc0, 12, 0, (byte)(b.Length == 4 ? 1 : 28), 0, 1, 0, 0, 0, 60, 0, (byte)b.Length }); a.AddRange(b);
            }
            return a.ToArray();
        }

        /// <summary>A DNS server of this computer; the function gives the answers to each question, by its number.</summary>
        private static async Task WithDns(Func<int, byte[], IEnumerable<byte[]>> answers, Func<IPEndPoint, Task> use)
        {
            using (var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                var ignored = Task.Run(async () =>
                {
                    try { for (int n = 0; ; n++) { var q = await udp.ReceiveAsync(); foreach (var a in answers(n, q.Buffer)) await udp.SendAsync(a, a.Length, q.RemoteEndPoint); } }
                    catch (ObjectDisposedException) { } catch (SocketException) { }
                });
                await use((IPEndPoint)udp.Client.LocalEndPoint);
            }
        }

        [Fact]
        public Task TheDnsIsAskedAndItsAnswersRead()
        {
            return WithDns((n, q) => new[] { Answer(q, 0, false, "192.0.2.1", "192.0.2.2") },
                async dns => Assert.Equal(new[] { "192.0.2.1", "192.0.2.2" }, (await HostLookup.FindAsync("films.example", new[] { dns })).Select(i => i.ToString())));
        }

        [Fact]
        public Task ANameThatDoesNotExistIsNotTheSameAsNoAnswer()
        {
            return WithDns((n, q) => new[] { Answer(q, 3, false) }, async dns =>
            {
                Assert.Empty(await HostLookup.FindAsync("films.example", new[] { dns }));
                Assert.Empty(await HostLookup.FindAsync("not a..name", new[] { dns }));
            });
        }

        [Fact]
        public Task ALostQuestionIsAskedAgainAndTheAnswersToOthersDoNotCount()
        {
            return WithDns((n, q) =>
            {
                if (n == 0) return new byte[0][];                                                 // lost
                var other = (byte[])q.Clone(); other[1] ^= 1;
                var another = HostLookup.Question("evil.example", 1); another[0] = q[0]; another[1] = q[1];
                return new[] { new byte[] { 1 }, Answer(other, 0, false, "198.51.100.1"), Answer(another, 0, false, "198.51.100.2"), Answer(q, 0, false, "192.0.2.9") };
            }, async dns => Assert.Equal("192.0.2.9", (await HostLookup.FindAsync("films.example", new[] { dns })).Single().ToString()));
        }

        [Fact]
        public Task WithoutAnIpv4AddressTheIpv6OneIsAskedFor()
        {
            return WithDns((n, q) => new[] { q[q.Length - 3] == 28 ? Answer(q, 0, false, "2001:db8::7") : Answer(q, 0, false) },
                async dns => Assert.Equal("2001:db8::7", (await HostLookup.FindAsync("films.example", new[] { dns })).Single().ToString()));
        }

        [Fact]
        public void TheServersOfTheNetworkAreReadFromItsFile()
        {
            Assert.Equal(new[] { "192.0.2.53", "2001:db8::53" }, HostLookup.InFile("# comment\nnameserver 192.0.2.53\nsearch example\nnameserver\t2001:db8::53\nnameserver nothing\n").Select(i => i.ToString()));
        }

        [Theory]
        [InlineData("192.168.1.1", true)] [InlineData("127.0.0.1", true)] [InlineData("::1", true)] [InlineData("fe80::1", true)] [InlineData("fd00::1", true)] [InlineData("::ffff:10.0.0.1", true)] [InlineData("0.0.0.0", true)]
        [InlineData("192.0.2.1", false)] [InlineData("2001:db8::1", false)]
        public void WhatIsInTheHouseIsTold(string ip, bool inside) { Assert.Equal(inside, HostLookup.IsInside(IPAddress.Parse(ip))); }

        // ---------------------------------------------------------------- the whole thing
        private sealed class Progress : IMacedoniaProgress
        {
            public readonly List<string> Said = new List<string>();
            public void OnProgress(string phase, double fraction, string detail) { lock (Said) Said.Add(phase); }
        }

        [Fact]
        public async Task TheListIsMadeWhenItIsAskedForAndKept()
        {
            string films = Site(Torrents), tv = Site(Channels), dead = Site("gone", 404), wall = Site("<title>Just a moment...</title>" + Torrents), nothing = Site("<title>torrent</title>");
            var store = Store(null, films, tv, dead, wall, nothing);
            store.Load();
            Assert.Equal(0, store.Count); Assert.Equal(0, _servers.Sum(s => s.Requests.Count));      // on its own it does not visit anybody
            var progress = new Progress(); int after = 0;
            store.After = ct => { after++; return Task.CompletedTask; };
            Assert.True(await store.RefreshAsync(progress, CancellationToken.None));
            Assert.Null(store.Error); Assert.Equal(1, after); Assert.Equal("visiting", progress.Said.First()); Assert.Equal("channels", progress.Said.Last());
            var film = Assert.Single(store.SearchEntries("torrent"));
            Assert.Equal(films, film.Domain); Assert.Equal("/search", MacedoniaStore.SearchRecipe(film).Path);
            Assert.Equal("s", MacedoniaStore.SearchRecipe(Assert.Single(store.SearchEntries("iptv"))).QueryParam);

            int asked = _servers.Sum(s => s.Requests.Count);
            var again = Store(null, films, tv);
            again.Load();                                                                         // the next time it is there
            Assert.Equal(2, again.Count); Assert.Equal(asked, _servers.Sum(s => s.Requests.Count));
            await Task.Delay(1100);                                                               // the visits are written with their seconds
            Assert.True(await again.RefreshAsync(null, CancellationToken.None));                  // and all of them are visited again if it is asked for
            Assert.Equal(asked + 2, _servers.Sum(s => s.Requests.Count)); Assert.Equal(2, again.Count);
        }

        [Fact]
        public async Task WhoeverLeavesStopsItAndTheNextTimeItGoesOnWhereItWasLeft()
        {
            string films = Site(Torrents), slow = Site(r => new FakeHttpResponse { Hang = true });
            var store = Store(c => c.AtOnce = 1, films, slow);
            store.BuiltIn = () => "{\"v\":" + MacedoniaStore.Version + ",\"updated_at\":\"2026-12-01T00:00:00Z\",\"domains\":[{\"domain\":\"before.example\"}]}";
            store.Load();
            using (var leave = new CancellationTokenSource())
            {
                var update = store.RefreshAsync(null, leave.Token);
                for (int i = 0; i < 100 && _servers[1].Requests.IsEmpty; i++) await Task.Delay(50);
                leave.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => update);
            }
            Assert.Equal("before.example", Assert.Single(store.Entries).Domain);                   // the list that there was stays
            _servers[1].Handler = r => Html(Channels);
            var later = Store(c => c.AtOnce = 1, films, slow);                                     // even if the app has been closed
            Assert.True(await later.RefreshAsync(null, CancellationToken.None));
            Assert.Equal(new[] { films, slow }.OrderBy(d => d, StringComparer.Ordinal), later.Entries.Select(e => e.Domain));
            Assert.Single(_servers[0].Requests);
        }

        [Theory]
        [InlineData(1, true)]                   // left an hour ago: what was visited since is good
        [InlineData(48, false)]                 // two days ago: from the beginning
        public async Task HalfAnUpdateIsFinishedIfItWasNotLongAgo(int hours, bool goesOn)
        {
            string films = Site(Torrents), tv = Site(Channels);
            var began = DateTime.UtcNow.AddHours(-hours);
            File.WriteAllText(Path.Combine(_dir, "macedonia-started.txt"), began.ToString("o"));
            File.WriteAllText(Path.Combine(_dir, "macedonia-visits.ndjson"), MiniJson.Stringify(new SiteVisit
            {
                Domain = films, Status = "alive", SeenAt = began.AddMinutes(5), Categories = new[] { "torrent" }, Recipes = { new Recipe { Type = "search", Path = "/kept", QueryParam = "q" } }
            }.ToJson()) + "\n{\"domain\":\"cut");
            var store = Store(null, films, tv);
            Assert.True(await store.RefreshAsync(null, CancellationToken.None));
            Assert.Equal(goesOn ? "/kept" : "/search", MacedoniaStore.SearchRecipe(store.SearchEntries("torrent").Single()).Path);
            Assert.Single(store.SearchEntries("iptv"));
            Assert.Equal(goesOn ? 0 : 1, _servers[0].Requests.Count);
        }

        [Fact]
        public async Task ASiteThatIsDownForAWhileIsNotForgotten()
        {
            string films = Site(Torrents), own = Site(r => new FakeHttpResponse { CloseSilently = true });
            var store = Store(null, films, own);
            store.BuiltIn = () => "{\"v\":" + MacedoniaStore.Version + ",\"updated_at\":\"" + DateTime.UtcNow.AddDays(-3).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'") + "\",\"domains\":[{\"domain\":\"" + own
                + "\",\"categories\":[\"iptv\"],\"status\":\"alive\"}]}";                            // one of those the app comes with
            store.Load();
            Assert.True(await store.RefreshAsync(null, CancellationToken.None));
            Assert.Equal(2, store.Count);
            _servers[0].Handler = r => new FakeHttpResponse { CloseSilently = true };
            int asked = _servers[0].Requests.Count;
            await Task.Delay(1100);
            Assert.True(await store.RefreshAsync(null, CancellationToken.None));
            Assert.True(_servers[0].Requests.Count > asked);
            Assert.Single(store.SearchEntries("torrent")); Assert.Equal(2, store.Count);
        }

        [Fact]
        public async Task IfItCannotBeDoneTheListThatThereWasStays()
        {
            string films = Site(Torrents);
            var store = Store(null, films);
            Assert.True(await store.RefreshAsync(null, CancellationToken.None));
            store.Configure = c => c.Names = ct => { throw new InvalidOperationException("no network"); };
            Assert.False(await store.RefreshAsync(null, CancellationToken.None));
            Assert.Equal("no network", store.Error); Assert.Equal(1, store.Count);
        }

        [Fact]
        public async Task ItNeverGoesIntoTheNetworkOfTheHouse()
        {
            string films = Site(Torrents);
            var store = Store(c => c.AllowInside = false, films);
            await store.RefreshAsync(null, CancellationToken.None);
            Assert.Empty(store.Entries); Assert.Empty(_servers[0].Requests);
        }

        [Fact]
        public async Task TheRedirectsAreFollowedButNotForEver()
        {
            string films = Site(Torrents);
            Func<string, FakeHttpResponse> to = where => { var r = new FakeHttpResponse { Status = 302, Reason = "Found" }; r.Headers["Location"] = where; return r; };
            string moved = Site(r => to("http://" + films + "/home")), loop = Site(r => to("/again"));
            using (var fetcher = new PageFetcher(new IPEndPoint[0], true))
            {
                var page = await fetcher.GetAsync("http://" + moved + "/", CancellationToken.None);
                Assert.Equal("http://" + films + "/home", page.Address.Text);
                await Assert.ThrowsAsync<PageFetchException>(() => fetcher.GetAsync("http://" + loop + "/", CancellationToken.None));
                Assert.Equal(5, _servers[2].Requests.Count);
                await Assert.ThrowsAsync<PageFetchException>(() => fetcher.GetAsync("file:///etc/hosts", CancellationToken.None));
            }
        }

        [Fact]
        public async Task OnlyTheBeginningOfAnEndlessPageIsRead()
        {
            var endless = Site(r => new FakeHttpResponse
            {
                Custom = async (s, ct) =>
                {
                    var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nConnection: close\r\n\r\n" + Torrents);
                    await s.WriteAsync(head, 0, head.Length, ct);
                    var more = Encoding.ASCII.GetBytes(new string('x', 65536));
                    while (true) await s.WriteAsync(more, 0, more.Length, ct);
                }
            });
            using (var fetcher = new PageFetcher(new IPEndPoint[0], true))
                Assert.InRange((await fetcher.GetAsync("http://" + endless + "/", CancellationToken.None)).Html.Length, 1000, 500000);
        }

        [Fact]
        public void TheConfigurationCanTurnItOff()
        {
            Assert.NotNull(MacedoniaStore.FromConfig(new AppConfig(), _dir));
            var off = AppConfig.Parse("{\"macedonia\": false}");
            Assert.Null(MacedoniaStore.FromConfig(off, _dir));
            Assert.Contains("\"macedonia\": false", off.ToJson());
        }
    }
}
