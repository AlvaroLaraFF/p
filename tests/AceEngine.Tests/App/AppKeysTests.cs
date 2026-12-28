using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using AceEngine.App.Tv;
using Xunit;

namespace AceEngine.Tests.App
{
    public class AppKeysTests : IDisposable
    {
        private const string Url = "https://keys.example/raw/p-keys.json", Tmdb = "00000000000000000000000000000001", Tmdb2 = "00000000000000000000000000000002", Subs = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "p-keys-" + Guid.NewGuid().ToString("N"))).FullName;
        public void Dispose() { Directory.Delete(_dir, true); }

        private sealed class Server : HttpMessageHandler
        {
            public int Asked;
            public Func<int, HttpResponseMessage> Reply;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) { Assert.Equal(Url, r.RequestUri.AbsoluteUri); return Task.FromResult(Reply(Interlocked.Increment(ref Asked))); }
        }

        private static HttpResponseMessage Ok(string text) { return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) }; }
        private static string Json(string tmdb, string subs) { return "{\"tmdbKey\":\"" + tmdb + "\",\"openSubtitlesKey\":\"" + subs + "\"}"; }
        private static AppConfig Config(string more = "") { return AppConfig.Parse("{\"keysUrl\":\"" + Url + "\"" + more + "}"); }

        private AppKeys Keys(AppConfig cfg, Server s, Action changed = null)
        {
            return new AppKeys(cfg, _dir, changed ?? (() => { }), new HttpClient(s)) { Retries = new[] { TimeSpan.FromMilliseconds(5) } };
        }

        [Fact]
        public async Task AFreshInstallationGetsTheKeysByItselfAndKeepsThem()
        {
            // the network takes a while, and the first answer is the page of a hotel
            var s = new Server { Reply = n => n == 1 ? throw new HttpRequestException("no network") : n == 2 ? Ok("<html>log in</html>") : n == 3 ? new HttpResponseMessage(HttpStatusCode.NotFound) : Ok(Json(Tmdb, Subs)) };
            var cfg = Config(); int changes = 0;
            using (var k = Keys(cfg, s, () => changes++))
            {
                k.LoadSaved();
                await k.RefreshAsync(CancellationToken.None);
                Assert.Equal(new[] { Tmdb, Subs }, new[] { cfg.TmdbKey, cfg.OpenSubtitlesKey });
                Assert.Equal(1, changes); Assert.Equal(4, s.Asked);
                k.Refresh();                                                               // a moment ago: not again
                await Task.Delay(100);
                Assert.Equal(4, s.Asked);
            }
            var next = Config();                                                           // the next time, even without network
            using (var k = Keys(next, s)) k.LoadSaved();
            Assert.Equal(new[] { Tmdb, Subs }, new[] { next.TmdbKey, next.OpenSubtitlesKey });
        }

        [Fact]
        public async Task ANewKeyReplacesTheInstalledOneAndNothingElseIsTakenFromThere()
        {
            var cfg = Config(",\"tmdbKey\":\"" + Tmdb + "\",\"openSubtitlesKey\":\"" + Subs + "\"");
            int changes = 0;
            var s = new Server { Reply = n => Ok("{\"tmdbKey\":\"" + Tmdb2 + "\",\"openSubtitlesKey\":\"not a key\",\"keysUrl\":\"https://other.example/\",\"movieServers\":[\"192.0.2.1:80\"]}") };
            using (var k = Keys(cfg, s, () => changes++)) { await k.RefreshAsync(CancellationToken.None); await k.RefreshAsync(CancellationToken.None); }
            Assert.Equal(new[] { Tmdb2, Subs, Url }, new[] { cfg.TmdbKey, cfg.OpenSubtitlesKey, cfg.KeysUrl });
            Assert.Empty(cfg.MovieServers);
            Assert.Equal(1, changes);                                                      // the second time there is nothing new
        }

        [Fact]
        public void WithoutAnAddressItDoesNothing()
        {
            File.WriteAllText(Path.Combine(_dir, AppKeys.FileName), Json(Tmdb, Subs));
            var s = new Server(); var cfg = new AppConfig();
            using (var k = Keys(cfg, s)) { k.LoadSaved(); k.Refresh(); }
            Assert.Equal("", cfg.TmdbKey); Assert.Equal(0, s.Asked);
        }

        [Theory]
        [InlineData("http://keys.example/x")]
        [InlineData("file:///etc/passwd")]
        [InlineData("x")]
        public void TheAddressHasToBeHttps(string url) { Assert.Equal("", AppConfig.Parse("{\"keysUrl\":\"" + url + "\"}").KeysUrl); }

        [Fact]
        public void TheAddressIsNotShown() { Assert.DoesNotContain("keys.example", Config().ToJson()); }

        [Fact]
        public void TheServicesStartWithTheSavedKeys()
        {
            File.WriteAllText(Path.Combine(_dir, AppKeys.FileName), Json(Tmdb, Subs));
            UserSettingsStore.InDirectory(_dir).Save(new UserSettings { UpnpEnabled = false, AceSearchEnabled = false });
            var cfg = AppConfig.Parse("{\"keysUrl\":\"https://127.0.0.1:1/x\"}");              // nobody answers there
            cfg.EnableListener = false; cfg.DiagnosticsNetwork = false; cfg.Macedonia = false;
            using (var rt = TvServicesFactory.Create(cfg, _dir, new PlatformHooks(), null)) { Assert.True(rt.Services.Movies.HasInfo); Assert.NotNull(rt.Services.Subtitles); }
        }
    }
}
