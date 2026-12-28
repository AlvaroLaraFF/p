using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using AceEngine.Bencode;
using AceEngine.P2P;
using AceEngine.Sources;
using AceEngine.Tests.P2P;
using Xunit;

namespace AceEngine.Tests.App
{
    /// <summary>A film from the link to the player: the file of the torrent, seeking, a long pause and a player that fails.</summary>
    public class FilmPlaybackTests : IDisposable
    {
        private const string Hash = "0123456789abcdef0123456789abcdef01234567";
        private readonly List<IDisposable> _own = new List<IDisposable>();
        public void Dispose() { foreach (var d in _own) d.Dispose(); }
        private T Own<T>(T d) where T : IDisposable { _own.Add(d); return d; }

        /// <summary>The reference player, writing down what it is asked for. A seek takes SeekMs.</summary>
        private sealed class Player : IPlayerBackend
        {
            private readonly InMemoryPlayerBackend _p = new InMemoryPlayerBackend { PrepareDelayMs = 10 };
            public string Url;
            public readonly List<long> Seeks = new List<long>();
            public int SeekMs;
            public event Action<PlayerFailure> Failed { add { _p.Failed += value; } remove { _p.Failed -= value; } }
            public event Action Completed { add { _p.Completed += value; } remove { _p.Completed -= value; } }
            public event Action<int> Buffering { add { _p.Buffering += value; } remove { _p.Buffering -= value; } }
            public Task PrepareAndStartAsync(string url, bool isLive, CancellationToken ct) { Url = url; return _p.PrepareAndStartAsync(url, isLive, ct); }
            public long PositionMs { get { return _p.PositionMs; } }
            public long DurationMs { get { return _p.DurationMs; } }
            public string StreamInfo { get { return _p.StreamInfo; } }
            public void Pause() { _p.Pause(); }
            public void Resume() { _p.Resume(); }
            public async Task SeekAsync(long ms, CancellationToken ct) { lock (Seeks) Seeks.Add(ms); await Task.Delay(SeekMs, ct); await _p.SeekAsync(ms, ct); }
            public void Fail(string message) { _p.RaiseFailure(new PlayerFailure(message)); }
            public void Dispose() { _p.Dispose(); }
        }

        private sealed class Players : IPlayerFactory
        {
            public readonly List<Player> All = new List<Player>();
            public int SeekMs;
            public IPlayerBackend Create() { var p = new Player { SeekMs = SeekMs }; lock (All) All.Add(p); return p; }
        }

        private static async Task Until(Func<bool> c, string what)
        {
            var end = DateTime.UtcNow.AddSeconds(15);
            while (!c()) { Assert.True(DateTime.UtcNow < end, what); await Task.Delay(20); }
        }

        private static PlaybackOptions Fast() { return new PlaybackOptions { RetryDelay = TimeSpan.FromMilliseconds(50), StatusInterval = TimeSpan.FromMilliseconds(50), VodSeekSettle = TimeSpan.FromMilliseconds(100) }; }

        /// <summary>A host, and a film of two files whose .torrent and data come from a server on the loopback.</summary>
        private AceEngineHost Host(out LinkEntry film, out byte[] second, TimeSpan? idle = null)
        {
            var files = new List<KeyValuePair<string, byte[]>>();
            foreach (var n in new[] { "extra.mp4", "film.mp4" }) { var b = new byte[600000 + 1000 * files.Count]; new Random(files.Count + 1).NextBytes(b); files.Add(new KeyValuePair<string, byte[]>(n, b)); }
            var t = TestTorrent.Create(0, 32768, "pack", files: files);
            var server = Own(new FileServer());
            foreach (var f in files) server.Files["pack/" + f.Key] = f.Value;
            var root = new BDict();
            root.Add("info", t.Transport.Torrent.Info);
            root.Add("url-list", BValue.List(BValue.Str(server.Url)));
            server.Files["film.torrent"] = BencodeWriter.Encode(root);
            film = LinkEntry.FromTorrent("Film", server.Url + "film.torrent", "film.mp4");
            second = files[1].Value;
            var o = new EngineOptions { EnableListener = false, EnableDht = false, EnableTrackers = false };
            o.Resolver.EnableTsService = false;
            o.TrustedWebSeedHosts.Add("127.0.0.1");
            if (idle.HasValue) o.Http.SessionIdleTimeout = idle.Value;
            var h = Own(new AceEngineHost(o));
            h.Start();
            return h;
        }

        [Fact]
        public async Task PlaysTheChosenFileAndGoesOnWhereItWasAfterALongPause()
        {
            LinkEntry film; byte[] data;
            var host = Host(out film, out data, TimeSpan.FromMilliseconds(200));
            var players = new Players();
            using (var pb = new PlaybackSession(host, players, Fast()))
            using (var http = new HttpClient())
            {
                var run = pb.RunAsync(film, film.Name, CancellationToken.None);
                await Until(() => pb.Status.Phase == PlayPhase.Playing, "it does not play: " + pb.Status);
                Assert.Equal(90 * 60 * 1000, pb.Status.DurationMs);
                Assert.Equal(data, await http.GetByteArrayAsync(players.All[0].Url));
                ulong sum = (ulong)data.Length;
                unchecked { for (int i = 0; i < 65536; i += 8) sum += BitConverter.ToUInt64(data, i) + BitConverter.ToUInt64(data, data.Length - 65536 + i); }
                Assert.Equal(sum.ToString("x16"), await pb.Fingerprint);

                await pb.SeekToAsync(40 * 60 * 1000);
                await Until(() => pb.Status.PositionMs >= 40 * 60 * 1000, "it does not seek");
                pb.TogglePause();
                await Task.Delay(1500);                                                    // without connections, for much longer than SessionIdleTimeout
                Assert.Single(host.Server.Sessions);
                players.All[0].Fail("connection lost");
                await Task.Delay(300);
                Assert.Equal(PlayPhase.Paused, pb.Status.Phase);                           // it does not start by itself
                Assert.Single(players.All);

                pb.TogglePause();
                await Until(() => players.All.Count == 2 && pb.Status.Phase == PlayPhase.Playing, "it does not resume: " + pb.Status);
                Assert.InRange(players.All[1].Seeks.Single(), 40 * 60 * 1000, 41 * 60 * 1000);
                Assert.Equal(data, await http.GetByteArrayAsync(players.All[1].Url));
                pb.Stop();
                await run;
                Assert.Empty(host.Server.Sessions);
            }
        }

        [Fact]
        public async Task AFailureInTheMiddleOfAFilmGoesOnFromThere()
        {
            LinkEntry film; byte[] data;
            var host = Host(out film, out data);
            var players = new Players();
            var opt = Fast();
            opt.HealthyTime = TimeSpan.FromMilliseconds(300);
            using (var pb = new PlaybackSession(host, players, opt))
            {
                var run = pb.RunAsync(film, film.Name, CancellationToken.None);
                for (int i = 0; i < 4; i++)                                                // more times than MaxVodRetries: each one has played in between
                {
                    await Until(() => players.All.Count == i + 1 && pb.Status.Phase == PlayPhase.Playing, "attempt " + i + ": " + pb.Status);
                    if (i == 0) await pb.SeekToAsync(1000000);
                    else Assert.InRange(players.All[i].Seeks.Single(), 1000000, 1100000);
                    await Task.Delay(500);
                    players.All[i].Fail("hiccup");
                }
                await Until(() => players.All.Count == 5 && pb.Status.Phase == PlayPhase.Playing, "last attempt: " + pb.Status);
                pb.Stop();
                await run;
            }
        }

        [Fact]
        public async Task SeeksInARowAddUp()
        {
            var players = new Players { SeekMs = 200 };
            var film = LinkEntry.FromUrl("Film", "http://192.0.2.1/film.mp4");
            using (var pb = new PlaybackSession((AceEngine.P2P.AceEngineHost)null, players, Fast()))
            {
                var run = pb.RunAsync(film, film.Name, CancellationToken.None);
                await Until(() => pb.Status.Phase == PlayPhase.Playing && pb.Status.PositionMs >= 0, "it does not play");
                for (int i = 0; i < 6; i++) { var ignored = pb.SeekRelativeAsync(10000); }
                Assert.InRange(pb.Status.PositionMs, 60000, 63000);                        // what is shown is already where it is going
                await Until(() => players.All[0].Seeks.Count == 1, "it does not seek");
                var last = pb.SeekRelativeAsync(-30000);                                   // while the player is still on its way
                Assert.InRange(pb.Status.PositionMs, 30000, 33000);
                await Until(() => players.All[0].PositionMs >= 30000 && players.All[0].Seeks.Count == 2, "it does not get to the second one");
                Assert.InRange(players.All[0].Seeks[0], 60000, 63000);
                Assert.InRange(players.All[0].Seeks[1], 30000, 33000);

                await pb.SeekToAsync(long.MaxValue);
                Assert.Equal(90 * 60 * 1000 - 1000, players.All[0].Seeks.Last());          // never past the end
                await pb.SeekRelativeAsync(long.MinValue / 2);
                Assert.Equal(0, players.All[0].Seeks.Last());
                pb.Stop();
                await run;
                await pb.SeekToAsync(1000);                                                // nothing to seek any more
                Assert.Equal(4, players.All[0].Seeks.Count);
            }
        }

        [Theory]
        [InlineData("magnet:?xt=urn:btih:" + Hash, "a/b.mkv", LinkKind.Torrent, "ih:" + Hash + "|a/b.mkv")]
        [InlineData("http://192.0.2.1/x.torrent", null, LinkKind.Torrent, "http://192.0.2.1/x.torrent")]
        [InlineData("/etc/passwd", null, LinkKind.Unsupported, "/etc/passwd")]
        [InlineData("file:///etc/passwd", null, LinkKind.Unsupported, "file:///etc/passwd")]
        [InlineData("", null, LinkKind.Unsupported, "")]
        [InlineData(null, null, LinkKind.Unsupported, "")]
        public void FilmLinks(string link, string file, LinkKind kind, string key)
        {
            var e = LinkEntry.FromTorrent("x", link, file);
            Assert.Equal(kind, e.Kind);
            Assert.Equal(key, e.Key);
            Assert.Equal(file, e.FilePath);
            Assert.Equal(kind == LinkKind.Torrent, e.Link != null);
            Assert.False(e.IsProbeable);
        }
    }
}
