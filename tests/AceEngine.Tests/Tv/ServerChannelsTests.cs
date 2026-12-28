using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using AceEngine.App.Crawl;
using AceEngine.App.Tv;
using AceEngine.Sources;
using AceEngine.Tests.Tv2;
using AceEngine.Util;
using Xunit;

namespace AceEngine.Tests.Tv
{
    /// <summary>The channels of the IPTV servers: found in the lists that their pages link to, kept on disk and added to the categories.</summary>
    public sealed class ServerChannelsTests
    {
        private static Tv2HttpServer Site(Func<bool> up = null)
        {
            Tv2HttpServer server = null;
            server = new Tv2HttpServer(path =>
            {
                if (up != null && !up()) return new Tv2Response { Status = 503 };
                if (path == "/") return Tv2Response.Text("<a href=\"/precios\">Precios</a>", "text/html");
                if (path.StartsWith("/buscar?texto=spain")) return Tv2Response.Text("<a href='/listas-m3u-gratis'>Listas</a>", "text/html");
                if (path == "/listas-m3u-gratis") return Tv2Response.Text("<a href=\"/tv.m3u\">TV</a> <a href=\"/get.php?username=ana&amp;password=1234&amp;type=m3u\">Otra</a>", "text/html");
                if (path == "/tv.m3u") return Tv2Response.Text("#EXTM3U\n"
                    + "#EXTINF:-1 tvg-country=\"ES\" group-title=\"Lo que sea\",Noticias de Prueba\n" + server.Url + "/uno.m3u8\n"
                    + "#EXTINF:-1 tvg-country=\"ES\" group-title=\"Movies\",Canal Dos\n" + server.Url + "/dos.m3u8\n"
                    + "#EXTINF:-1 tvg-country=\"ES\",Canal Caido\n" + server.Url + "/caido.m3u8\n"
                    + "#EXTINF:-1 tvg-country=\"ES\",Canal Vacio\n" + server.Url + "/vacio.m3u8\n"
                    + "#EXTINF:-1 tvg-country=\"FR\",Chaîne Trois\n" + server.Url + "/tres.m3u8\n"
                    + "#EXTINF:-1 tvg-country=\"ES\",Canal de Alguien\n" + server.Url + "/live/usuario/clave1234/55.m3u8\n", "application/octet-stream");
                if (path == "/uno.m3u8" || path == "/dos.m3u8" || path == "/vacio.m3u8") return Tv2Response.Text("#EXTM3U\n#EXT-X-TARGETDURATION:6\n", "application/vnd.apple.mpegurl");
                return new Tv2Response { Status = 404 };
            });
            return server;
        }

        private static readonly LinkEntry[] None = new LinkEntry[0];

        private static ListFinder Finder() { return new ListFinder { AllowInside = true, Sends = (address, ct) => Task.FromResult(!address.Contains("vacio")) }; }

        private static MacedoniaStore Store(string dir, string address, string made = "2026-12-28T00:00:00Z", bool search = true)
        {
            var entry = new Dictionary<string, object>
            {
                { "domain", address }, { "status", "alive" }, { "categories", new List<object> { "iptv" } },
                { "entry_points", !search ? new List<object>() : new List<object> { new Dictionary<string, object> { { "type", "search" }, { "method", "GET" }, { "path", "/buscar" }, { "query_param", "texto" } } } }
            };
            File.WriteAllText(Path.Combine(dir, "macedonia-cache.json"), MiniJson.Stringify(new Dictionary<string, object> { { "v", (long)MacedoniaStore.Version }, { "updated_at", made }, { "domains", new List<object> { entry } } }), Encoding.UTF8);
            return new MacedoniaStore(dir);
        }

        [Fact]
        public async Task OnlyTheOnesInSpanishThatAnswerAndBelongToNobody()
        {
            string dir = TvTempDir.Create();
            try
            {
                using (var server = Site())
                using (var store = Store(dir, server.Url))
                {
                    store.Load();
                    var found = new ServerChannels(dir, null, Finder());
                    Assert.Empty(found.Channels.Entries);
                    Assert.True(await found.UpdateAsync(store, None, None, CancellationToken.None));
                    var want = new[] { "Noticias: Noticias de Prueba", "Cine: Canal Dos" };
                    Assert.Equal(want, found.Channels.Entries.Select(e => e.Group + ": " + e.Name));
                    lock (server.Requests) Assert.DoesNotContain(server.Requests, r => r.Contains("get.php") || r.Contains("/live/") || r.Contains("tres"));

                    Assert.False(await found.UpdateAsync(store, None, None, CancellationToken.None));                  // the list of servers is the same one
                    var again = new ServerChannels(dir);
                    Assert.Equal(want, again.Channels.Entries.Select(e => e.Group + ": " + e.Name));
                    Assert.All(again.Channels.Entries, e => Assert.Equal("es", e.Language));
                    Assert.False(await again.UpdateAsync(store, None, None, CancellationToken.None));
                }
            }
            finally { TvTempDir.Delete(dir); }
        }

        [Fact]
        public async Task TheOnesThatCannotBeSearchedAreReadTooAndANameIsEnoughToKnowTheLanguage()
        {
            string dir = TvTempDir.Create();
            try
            {
                Tv2HttpServer server = null;
                using (server = new Tv2HttpServer(path =>
                {
                    if (path == "/") return Tv2Response.Text("<a href='/dentro'>x</a>", "text/html");
                    if (path == "/dentro") return Tv2Response.Text("<a href='/mas-dentro'>x</a>", "text/html");
                    if (path == "/mas-dentro") return Tv2Response.Text(string.Join(" ", Enumerable.Range(0, 30).Select(i => "<a href='/l" + i + ".m3u'>x</a>")), "text/html");
                    if (path == "/l29.m3u") return Tv2Response.Text("#EXTM3U\n" + string.Concat(new[] { "Tele Prueba HD", "Tele Prueba (ES)", "Canal Sano", "Quien Sabe", "Canal 5", "KABC TV3", "Solo Aqui (MX)", "Tele Prueba FR" }
                        .Select((n, i) => "#EXTINF:-1," + n + "\n" + server.Url + "/c" + i + ".m3u8\n")), "text/plain");
                    return path.EndsWith(".m3u8") ? Tv2Response.Text("#EXTM3U\n", "application/vnd.apple.mpegurl") : new Tv2Response { Status = 404 };
                }))
                using (var store = Store(dir, server.Url, search: false))
                {
                    store.Load();
                    Assert.Empty(store.SearchEntries("iptv"));                                              // the magnifier does not ask it
                    Func<string, string, LinkEntry> of = (name, address) => new LinkEntry { Name = name, Url = server.Url + address, Kind = LinkKind.HttpStream, Group = "Cine", Language = "es" };
                    var known = new[] { of("Tele Prueba 1080p", "/vacio.m3u8"), of("Canal Sano", "/sano.m3u8"), of("Canal 5", "/vacio5.m3u8"), of("Solo Dos", "/vacio2.m3u8") };
                    var spare = new[] { of("Canal Sano", "/otro-sano.m3u8"), of("Solo Dos", "/otro.m3u8") };
                    var found = new ServerChannels(dir, null, Finder());
                    Assert.True(await found.UpdateAsync(store, known, spare, CancellationToken.None));
                    // one for the one that is not sending, of its category; none for the one that is; and the one that is only there
                    Assert.Equal(new[] { "Cine: Tele Prueba (ES)", "Cine: Solo Dos", "Otros: Solo Aqui (MX)" }, found.Channels.Entries.Select(e => e.Group + ": " + e.Name));
                    Assert.Equal(new[] { known[0].Url, known[3].Url }, found.Channels.Silent.OrderBy(u => u.Length));
                    Assert.Equal(found.Channels.Silent, new ServerChannels(dir).Channels.Silent);
                }
            }
            finally { TvTempDir.Delete(dir); }
        }

        [Theory]
        [InlineData("Uno", "Spain", true)]
        [InlineData("Uno", "México", true)]
        [InlineData("Uno en Español", "", true)]
        [InlineData("Uno (ES)", "", true)]
        [InlineData("Conocido HD", "", true)]
        [InlineData("Conocido (FR)", "", false)]
        [InlineData("Uno (PL)", "Spain", false)]
        [InlineData("KABC TV3", "", false)]
        [InlineData("Uno", "New Mexico News", false)]
        [InlineData("Uno", "", false)]
        public void OnlyWhatIsKnownToBeInSpanish(string name, string group, bool yes)
        {
            var known = new Dictionary<string, List<LinkEntry>> { { "conocido", new List<LinkEntry>() } };
            Assert.Equal(yes, ListFinder.IsSpanish(LinkEntry.FromUrl(name, "http://tv.test/a.m3u8", group), known));
        }

        [Theory]
        [InlineData("La 1 (ES) Geo", "la 1")]
        [InlineData("LA 1 1080p", "la 1")]
        [InlineData("La 1 [HD] alt", "la 1")]
        [InlineData("24 Horas FHD", "24 horas")]
        [InlineData("Nat Geo", "nat geo")]
        public void TwoVersionsOfAChannelHaveTheSameKey(string name, string key) { Assert.Equal(key, ChannelNames.Key(name)); }

        [Fact]
        public async Task WithoutNetworkTheOnesThatThereWereAreKept()
        {
            string dir = TvTempDir.Create();
            try
            {
                var server = Site();
                using (var store = Store(dir, server.Url))
                {
                    store.Load();
                    Assert.True(await new ServerChannels(dir, null, Finder()).UpdateAsync(store, None, None, CancellationToken.None));
                }
                server.Dispose();
                using (var store = Store(dir, server.Url, "2027-01-04T00:00:00Z"))
                {
                    store.Load();
                    var found = new ServerChannels(dir, null, Finder());
                    Assert.False(await found.UpdateAsync(store, None, None, CancellationToken.None));
                    Assert.Equal(2, found.Channels.Entries.Count);
                }
            }
            finally { TvTempDir.Delete(dir); }
        }

        [Fact]
        public async Task TheAppNeverGoesIntoTheNetworkOfTheHouseForThem()
        {
            string dir = TvTempDir.Create();
            try
            {
                using (var server = Site())
                using (var store = Store(dir, server.Url))
                {
                    store.Load();
                    Assert.False(await new ServerChannels(dir).UpdateAsync(store, None, None, CancellationToken.None));
                    Assert.Equal(0, server.Count);
                }
            }
            finally { TvTempDir.Delete(dir); }
        }

        [Fact]
        public void TheNewerOfThoseOfTheAppAndThoseFoundHereAreUsed()
        {
            string dir = TvTempDir.Create();
            try
            {
                Func<string, string, string> json = (of, name) => "{\"v\":3,\"of\":\"" + of + "\",\"channels\":[[\"" + name + "\",\"http://tv.example/" + name + ".m3u8\",\"Noticias\"]]}";
                Func<string> app = () => json("2026-12-28T00:00:00Z", "app");
                Assert.Equal("app", new ServerChannels(dir, app).Channels.Entries.Single().Name);
                File.WriteAllText(Path.Combine(dir, "server-channels.json"), json("2026-12-27T00:00:00Z", "old"));
                Assert.Equal("app", new ServerChannels(dir, app).Channels.Entries.Single().Name);
                File.WriteAllText(Path.Combine(dir, "server-channels.json"), json("2026-12-29T00:00:00Z", "here"));
                Assert.Equal("here", new ServerChannels(dir, app).Channels.Entries.Single().Name);
            }
            finally { TvTempDir.Delete(dir); }
        }

        private static FoundChannels Found(params LinkEntry[] entries) { return new FoundChannels { Entries = entries.ToList() }; }

        [Fact]
        public async Task TheCatalogAddsThemAfterTheListsWithoutRepeatingNames()
        {
            var loader = new TvFakeListLoader();
            var cfg = new AppConfig(); cfg.Lists.Add(new ListSource("http://lists.test/a.m3u"));
            var hold = new TaskCompletionSource<List<LinkEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
            loader.Script["http://lists.test/a.m3u"] = t => hold.Task;
            Func<string, string, LinkEntry> of = (name, group) => LinkEntry.FromUrl(name, "http://tv.test/" + Uri.EscapeDataString(name + group) + ".m3u8", group);
            Func<CatalogService, string> all = c => string.Join("; ", c.Categories.Select(k => k.Name + ": " + string.Join(", ", k.Channels.Select(x => x.Name))));
            using (var catalog = new CatalogService(cfg, loader))
            {
                catalog.Found = Found(of("Canal Cero", "Cine"));                                        // before anything has been loaded
                Assert.Empty(catalog.Channels);
                catalog.Start();
                catalog.Found = Found(of("Canal Uno (ES)", "Cine"), of("Canal Dos", "Noticias"), of("Canal Tres", "Música"));       // while it loads
                hold.SetResult(new List<LinkEntry> { of("Canal Uno", "Noticias") });
                await catalog.LoadTask;
                Assert.Equal("Noticias: Canal Uno, Canal Dos; Música: Canal Tres", all(catalog));
                int changes = 0; catalog.Changed += () => changes++;
                catalog.Found = Found(of("Canal Cuatro", "Noticias"));                                  // later
                await catalog.LoadTask;
                Assert.Equal("Noticias: Canal Uno, Canal Cuatro", all(catalog)); Assert.Equal(1, changes); Assert.Equal(1, loader.CallCount);
                var better = Found(of("Canal Uno (ES)", "Noticias")); better.Silent.Add(of("Canal Uno", "Noticias").Url);
                catalog.Found = better;                                                                    // instead of the one of the list, that is not sending
                await catalog.LoadTask;
                Assert.Equal("Noticias: Canal Uno (ES)", all(catalog)); Assert.Equal(1, loader.CallCount);
            }
        }
    }
}
