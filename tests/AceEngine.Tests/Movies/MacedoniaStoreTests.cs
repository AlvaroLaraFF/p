using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using AceEngine.Util;
using Xunit;

namespace AceEngine.Tests.Movies
{
    public sealed class MacedoniaStoreTests
    {
        private static string SampleJson(string domain1 = "films.example", string domain2 = "tv.example")
        {
            return MiniJson.Stringify(new Dictionary<string, object>
            {
                { "v", (long)MacedoniaStore.Version }, { "updated_at", "2026-12-27T12:00:00Z" }, { "total", 2L },
                { "domains", new List<object>
                {
                    new Dictionary<string, object>
                    {
                        { "domain", domain1 }, { "ip", new List<object>() }, { "status", "alive" }, { "categories", new List<object> { "torrent" } },
                        { "platform", "p" },
                        { "entry_points", new List<object>
                        {
                            new Dictionary<string, object> { { "type", "search" }, { "method", "GET" }, { "path", "/api/buscar" }, { "params", new List<object> { "q", "limit" } }, { "query_param", "q" } }
                        }}
                    },
                    new Dictionary<string, object>
                    {
                        { "domain", domain2 }, { "ip", new List<object> { "10.0.0.5" } }, { "status", "alive" }, { "categories", new List<object> { "iptv" } },
                        { "platform", "" },
                        { "entry_points", new List<object>
                        {
                            new Dictionary<string, object> { { "type", "search" }, { "method", "GET" }, { "path", "/canales" }, { "params", new List<object> { "texto" } }, { "query_param", "texto" } }
                        }}
                    }
                }}
            });
        }

        /// <summary>A store in a new folder, with that list on the disk (null = none) and that one in the app. Nothing can be visited.</summary>
        private static void With(string onDisk, string inTheApp, Action<MacedoniaStore> test)
        {
            var dir = Path.Combine(Path.GetTempPath(), "mtest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                if (onDisk != null) File.WriteAllText(Path.Combine(dir, "macedonia-cache.json"), onDisk, Encoding.UTF8);
                using (var store = new MacedoniaStore(dir) { BuiltIn = inTheApp == null ? (Func<string>)null : () => inTheApp, Configure = c => { throw new InvalidOperationException("no server has to be visited"); } }) { store.Load(); test(store); }
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [Fact]
        public void LoadsFromCacheIfPresent()
        {
            With(SampleJson(), null, store => { Assert.Equal(2, store.Count); Assert.Equal("2026-12-27T12:00:00Z", store.UpdatedAt); });
        }

        [Fact]
        public void TheAppComesWithTheServersAndTheirChannels()
        {
            using (var store = MacedoniaStore.FromConfig(new AppConfig(), Path.Combine(Path.GetTempPath(), "mtest-nothing-" + Guid.NewGuid().ToString("N"))))
            {
                store.Load();
                Assert.InRange(store.SearchEntries("torrent").Count, 100, 5000);
                Assert.InRange(store.Servers("iptv").Count, 20, 5000);
                Assert.Matches(@"^20\d\d-\d\d-\d\dT\d\d:\d\d:\d\dZ$", store.UpdatedAt);
                var channels = new AceEngine.App.Tv.ServerChannels(null, BuiltInMaps.Channels);
                Assert.NotEmpty(channels.Channels.Entries);
                Assert.False(channels.UpdateAsync(store, new AceEngine.Sources.LinkEntry[0], new AceEngine.Sources.LinkEntry[0], CancellationToken.None).Result);      // they are of that list: there is nothing to look for
            }
        }

        [Theory]
        [InlineData("2026-12-28T00:00:00Z", "app.example")]         // the app has been updated since
        [InlineData("2026-12-26T00:00:00Z", "films.example")]       // it was made here after the app
        public void TheNewerOfTheTwoListsIsUsed(string ofTheApp, string first)
        {
            With(SampleJson(), SampleJson("app.example").Replace("2026-12-27T12:00:00Z", ofTheApp), store => Assert.Equal(first, store.Entries[0].Domain));
        }

        [Fact]
        public void HalfAListOrOneOfBeforeOrABrokenOneIsNotUsed()
        {
            var app = SampleJson("app.example").Replace("2026-12-27", "2026-12-01");
            foreach (var bad in new[] { SampleJson().Replace("\"total\":2", "\"complete\":false"), SampleJson().Replace("\"v\":" + MacedoniaStore.Version, "\"v\":1"), "{\"domains\":[" })
            {
                With(bad, app, store => Assert.Equal("app.example", store.Entries[0].Domain));
                With(bad, null, store => { Assert.Equal(0, store.Count); Assert.False(store.HasCache); });
            }
        }

        [Fact]
        public void ParsesRecipesCorrectly()
        {
            var dir = Path.Combine(Path.GetTempPath(), "mtest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "macedonia-cache.json"), SampleJson(), Encoding.UTF8);
                var store = new MacedoniaStore(dir);
                store.Load();

                var torrent = store.SearchEntries("torrent");
                Assert.Single(torrent);
                Assert.Equal("films.example", torrent[0].Domain);
                var r = MacedoniaStore.SearchRecipe(torrent[0]);
                Assert.NotNull(r);
                Assert.Equal("search", r.Type);
                Assert.Equal("/api/buscar", r.Path);
                Assert.Equal("q", r.QueryParam);
                Assert.Contains("limit", r.Params);

                var iptv = store.SearchEntries("iptv");
                Assert.Single(iptv);
                Assert.Equal("texto", MacedoniaStore.SearchRecipe(iptv[0]).QueryParam);
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [Fact]
        public void SearchEntriesWithoutCategoryReturnsAll()
        {
            var dir = Path.Combine(Path.GetTempPath(), "mtest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "macedonia-cache.json"), SampleJson(), Encoding.UTF8);
                var store = new MacedoniaStore(dir);
                store.Load();
                Assert.Equal(2, store.SearchEntries().Count);
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [Fact]
        public void FiltersOutDeadAndNoRecipeEntries()
        {
            var json = MiniJson.Stringify(new Dictionary<string, object>
            {
                { "v", (long)MacedoniaStore.Version }, { "updated_at", "2026-12-27T12:00:00Z" }, { "total", 3L },
                { "domains", new List<object>
                {
                    new Dictionary<string, object>
                    {
                        { "domain", "alive.example" }, { "ip", new List<object>() }, { "status", "alive" }, { "categories", new List<object> { "torrent" } },
                        { "platform", "" },
                        { "entry_points", new List<object>
                        {
                            new Dictionary<string, object> { { "type", "search" }, { "method", "GET" }, { "path", "/search" }, { "params", new List<object> { "q" } }, { "query_param", "q" } }
                        }}
                    },
                    new Dictionary<string, object>
                    {
                        { "domain", "dead.example" }, { "ip", new List<object>() }, { "status", "dead" }, { "categories", new List<object> { "torrent" } },
                        { "platform", "" },
                        { "entry_points", new List<object>
                        {
                            new Dictionary<string, object> { { "type", "search" }, { "method", "GET" }, { "path", "/search" }, { "params", new List<object> { "q" } }, { "query_param", "q" } }
                        }}
                    },
                    new Dictionary<string, object>
                    {
                        { "domain", "norecipe.example" }, { "ip", new List<object>() }, { "status", "alive" }, { "categories", new List<object> { "torrent" } },
                        { "platform", "" },
                        { "entry_points", new List<object>() }
                    },
                }}
            });

            var dir = Path.Combine(Path.GetTempPath(), "mtest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "macedonia-cache.json"), json, Encoding.UTF8);
                var store = new MacedoniaStore(dir);
                store.Load();

                Assert.Equal(3, store.Entries.Count);
                var searchable = store.SearchEntries("torrent");
                Assert.Single(searchable);
                Assert.Equal("alive.example", searchable[0].Domain);
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [Fact]
        public void ComposeSearchUrlWorksWithQueryParam()
        {
            var entry = new MacedoniaEntry { Domain = "example.test:8090" };
            var recipe = new Recipe { Type = "search", Method = "GET", Path = "/api/buscar", QueryParam = "q" };
            var url = MacedoniaStore.ComposeSearchUrl(entry, recipe, "sintel 2010");
            Assert.Contains("/api/buscar?q=sintel%202010", url.AbsoluteUri);
        }

        [Fact]
        public void ComposeSearchUrlWorksWithTemplatePath()
        {
            var entry = new MacedoniaEntry { Domain = "example.test:8090" };
            var recipe = new Recipe { Type = "search", Method = "GET", Path = "/search/{query}/results", QueryParam = "q" };
            var url = MacedoniaStore.ComposeSearchUrl(entry, recipe, "sintel");
            Assert.Contains("/search/sintel/results", url.AbsoluteUri);
            Assert.DoesNotContain("{query}", url.AbsoluteUri);
        }

        [Fact]
        public void ComposeSearchUrlRespectsRecipeHost()
        {
            var entry = new MacedoniaEntry { Domain = "main.test" };
            var recipe = new Recipe { Type = "search", Method = "GET", Path = "/search", QueryParam = "q", Host = "api.test:9000" };
            var url = MacedoniaStore.ComposeSearchUrl(entry, recipe, "test");
            Assert.Contains("api.test:9000", url.Authority);
        }

        [Theory]
        [InlineData("{\"results\": [{\"title\": \"a\"}, {\"title\": \"b\"}]}", "json", 2)]
        [InlineData("[{\"name\": \"a\"}, {\"name\": \"b\"}, {\"name\": \"c\"}]", "json", 3)]
        [InlineData("{\"items\": []}", "json", 0)]
        [InlineData("#EXTM3U\n#EXTINF:-1,Channel 1\nhttp://a\n#EXTINF:-1,Channel 2\nhttp://b\n", "m3u", 2)]
        [InlineData("<html><body><a href=\"file.torrent\">t</a><a href=\"stream.m3u8\">s</a></body></html>", "html", 2)]
        [InlineData("http://a\nhttp://b\nhttp://c\n", "text", 3)]
        [InlineData("", "empty", 0)]
        public void ClassifyResponseDetectsFormats(string text, string expectedFormat, int expectedCount)
        {
            var probe = new SearchProbe();
            MacedoniaStore.ClassifyResponse(text, probe);
            Assert.Equal(expectedFormat, probe.Format);
            Assert.Equal(expectedCount, probe.ResultCount);
        }
    }
}
