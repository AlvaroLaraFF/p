using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.Bencode;
using AceEngine.Links;
using AceEngine.P2P;
using AceEngine.Streaming;
using Xunit;

namespace AceEngine.Tests.P2P
{
    /// <summary>A small file server on the loopback, with ranges.</summary>
    internal sealed class FileServer : IDisposable
    {
        private readonly HttpListener _l = new HttpListener();
        public readonly Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>();
        public readonly ConcurrentQueue<string> Requests = new ConcurrentQueue<string>();
        public int Status;                  // non-zero = always this error
        public string RedirectTo;
        public string Url { get; private set; }

        public FileServer()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Url = "http://127.0.0.1:" + port + "/";
            _l.Prefixes.Add(Url);
            _l.Start();
            Task.Run(async () => { while (true) { HttpListenerContext c; try { c = await _l.GetContextAsync(); } catch { return; } var x = Task.Run(() => Serve(c)); } });
        }

        private void Serve(HttpListenerContext c)
        {
            try
            {
                var path = c.Request.RawUrl.TrimStart('/');
                Requests.Enqueue(path + " " + c.Request.Headers["Range"]);
                byte[] data;
                if (Status != 0) c.Response.StatusCode = Status;
                else if (RedirectTo != null) { c.Response.StatusCode = 302; c.Response.Headers["Location"] = RedirectTo + path; }
                else if (!Files.TryGetValue(path, out data)) c.Response.StatusCode = 404;
                else
                {
                    if (c.Request.Headers["Range"] == null) { c.Response.OutputStream.Write(data, 0, data.Length); c.Response.Close(); return; }
                    var r = c.Request.Headers["Range"].Substring("bytes=".Length).Split('-').Select(int.Parse).ToArray();
                    int to = Math.Min(r[1], data.Length - 1);
                    c.Response.StatusCode = 206;
                    c.Response.Headers["Content-Range"] = "bytes " + r[0] + "-" + to + "/" + data.Length;
                    c.Response.OutputStream.Write(data, r[0], to - r[0] + 1);
                }
                c.Response.Close();
            }
            catch { }
        }

        public void Dispose() { _l.Close(); }
    }

    /// <summary>Web seeds (BEP 19) end to end on the loopback: the whole engine against a small file server.</summary>
    public class WebSeedTests : IDisposable
    {
        private readonly List<IDisposable> _disposables = new List<IDisposable>();
        private readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        public void Dispose()
        {
            _http.Dispose();
            foreach (var d in _disposables) try { d.Dispose(); } catch { }
        }

        private T Own<T>(T d) where T : IDisposable { _disposables.Add(d); return d; }

        private AceEngineHost Host(Action<EngineOptions> tweak = null, bool trustLoopback = true)
        {
            var o = new EngineOptions { EnableListener = false, EnableDht = false, EnableTrackers = false, WebSeedStallTimeout = TimeSpan.FromSeconds(3) };
            o.Resolver.EnableTsService = false;
            if (trustLoopback) o.TrustedWebSeedHosts.Add("127.0.0.1");
            if (tweak != null) tweak(o);
            var h = Own(new AceEngineHost(o));
            h.Start();
            return h;
        }

        private static async Task<OpenedStream> Open(AceEngineHost host, TestTorrent t, OpenOptions options, params string[] webSeeds)
        {
            var root = new BDict();
            root.Add("info", t.Transport.Torrent.Info);
            root.Add("url-list", BValue.List(webSeeds.Select(u => (BValue)BValue.Str(u)).ToArray()));
            var path = Path.Combine(Path.GetTempPath(), "p-" + Guid.NewGuid().ToString("N") + ".torrent");
            File.WriteAllBytes(path, BencodeWriter.Encode(root));
            try { return await host.OpenStreamAsync(AceLink.Parse(path), options ?? new OpenOptions(), CancellationToken.None); }
            finally { File.Delete(path); }
        }

        private async Task<byte[]> Get(string url, long? from = null, long? to = null)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (from.HasValue) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(from, to);
            using (var r = await _http.SendAsync(req)) { r.EnsureSuccessStatusCode(); return await r.Content.ReadAsByteArrayAsync(); }
        }

        [Fact]
        public async Task PlaysWithoutAnyPeer()
        {
            var t = TestTorrent.Create(40 * 32768 + 777, 32768);
            var web = Own(new FileServer());
            web.Files["films/test.mp4"] = t.Content;
            var opened = await Open(Host(), t, null, web.Url + "films/");         // a folder: the name of the torrent is added
            Assert.Equal(TestUtil.Sha1Hex(t.Content), TestUtil.Sha1Hex(await Get(opened.Url)));
        }

        [Fact]
        public async Task ASeekIsServedFromTheWebSeed()
        {
            var t = TestTorrent.Create(400 * 32768, 32768, seed: 2);
            var web = Own(new FileServer());
            web.Files["f.mp4"] = t.Content;
            var opened = await Open(Host(o => { o.MaxBufferBytes = 4 << 20; o.KeepBehindBytes = 256 << 10; o.BufferSlackBytes = 256 << 10; }), t, null, web.Url + "f.mp4");
            Assert.Equal(t.Content.Take(1000), await Get(opened.Url, 0, 999));
            Assert.Equal(t.Content.Skip(11000000).Take(70000), await Get(opened.Url, 11000000, 11069999));
            Assert.Equal(t.Content.Skip(5000000).Take(70000), await Get(opened.Url, 5000000, 5069999));
        }

        [Fact]
        public async Task SeveralFilesUseTheTorrentLayoutAndPaddingIsNotRequested()
        {
            var rnd = new Random(3);
            var a = new byte[50000]; rnd.NextBytes(a);
            var b = new byte[200000]; rnd.NextBytes(b);
            var t = TestTorrent.Create(0, 32768, "Una película", files: new List<KeyValuePair<string, byte[]>>
            {
                new KeyValuePair<string, byte[]>("extras/a #1.txt", a), new KeyValuePair<string, byte[]>(".pad/15536", new byte[15536]), new KeyValuePair<string, byte[]>("film.mp4", b)
            });
            ((BDict)((BList)t.Transport.Torrent.Info.Get("files"))[1]).Add("attr", BValue.Str("p"));
            var web = Own(new FileServer());
            web.Files["Una%20pel%C3%ADcula/extras/a%20%231.txt"] = a;
            web.Files["Una%20pel%C3%ADcula/film.mp4"] = b;

            var host = Host();
            var film = await Open(host, t, new OpenOptions { FilePath = "film.mp4" }, web.Url);
            Assert.Equal(b, await Get(film.Url));
            film.Session.Dispose();
            var text = await Open(host, t, new OpenOptions { FilePath = "extras/a #1.txt" }, web.Url.TrimEnd('/'));      // its last piece also holds the padding
            Assert.Equal(a, await Get(text.Url));
            Assert.DoesNotContain(web.Requests, r => r.Contains(".pad"));
        }

        [Fact]
        public async Task AFileThatIsNotInTheTorrentIsAnError()
        {
            var t = TestTorrent.Create(32768, 32768);
            await Assert.ThrowsAsync<ArgumentException>(() => Open(Host(), t, new OpenOptions { FilePath = "other.mp4" }));
        }

        [Fact]
        public async Task RedirectsAreFollowedOnceAndABrokenSeedIsReplacedByAnother()
        {
            var t = TestTorrent.Create(30 * 32768, 32768, seed: 4);
            var broken = Own(new FileServer { Status = 503 });
            var files = Own(new FileServer());
            files.Files["test.mp4"] = t.Content;
            var front = Own(new FileServer { RedirectTo = files.Url });
            var opened = await Open(Host(o => o.WebSeedRunBytes = 32768), t, null, broken.Url, front.Url);
            Assert.Equal(TestUtil.Sha1Hex(t.Content), TestUtil.Sha1Hex(await Get(opened.Url)));
            Assert.True(front.Requests.Count <= 4, "the final address was not remembered: " + front.Requests.Count + " redirects");
        }

        [Fact]
        public async Task WrongDataFromAWebSeedNeverReachesThePlayer()
        {
            var t = TestTorrent.Create(20 * 32768, 32768, seed: 5);
            var web = Own(new FileServer());
            web.Files["test.mp4"] = new byte[t.Content.Length];
            var seeder = Own(new FakeSeeder(t));
            var opened = await Open(Host(o => o.StaticPeers.Add(seeder.EndPoint.ToString())), t, null, web.Url);
            Assert.Equal(TestUtil.Sha1Hex(t.Content), TestUtil.Sha1Hex(await Get(opened.Url)));
        }

        [Fact]
        public async Task ATorrentCannotMakeTheEngineVisitTheLocalNetwork()
        {
            var t = TestTorrent.Create(4 * 32768, 32768, seed: 6);
            var web = Own(new FileServer());
            web.Files["test.mp4"] = t.Content;
            var opened = await Open(Host(trustLoopback: false), t, null, web.Url, web.Url.Replace("127.0.0.1", "localhost"));
            await Task.Delay(1500);
            Assert.Empty(web.Requests);
            Assert.Equal(0, opened.Session.Stats.DownloadedBytes);
        }

        [Fact]
        public async Task TheWebSeedOfAMagnetIsUsed()
        {
            var t = TestTorrent.Create(12 * 32768, 32768, seed: 7);
            var web = Own(new FileServer());
            web.Files["test.mp4"] = t.Content;
            var peer = Own(new FakeSeeder(t) { Missing = new HashSet<int>(Enumerable.Range(0, t.PieceCount)) });       // it only gives the metadata
            var magnet = MagnetLink.Build(t.InfoHash) + "&x.pe=" + peer.EndPoint + "&ws=" + Uri.EscapeDataString(web.Url);
            var opened = await Host().OpenStreamAsync(AceLink.Parse(magnet), new OpenOptions(), CancellationToken.None);
            Assert.Equal(TestUtil.Sha1Hex(t.Content), TestUtil.Sha1Hex(await Get(opened.Url)));
        }
    }
}
