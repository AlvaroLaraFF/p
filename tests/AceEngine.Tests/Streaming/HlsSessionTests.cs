using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.Streaming;
using AceEngine.Tests.NetTests;
using Xunit;

namespace AceEngine.Tests.Streaming
{
    /// <summary>A channel of the web, which comes in pieces, joined into one stream. Against a server of this computer.</summary>
    public sealed class HlsSessionTests : IDisposable
    {
        private readonly FakeHttpServer _server = new FakeHttpServer();
        private string Url { get { return "http://127.0.0.1:" + _server.Port; } }
        public void Dispose() { _server.Dispose(); }

        private const int Second = 90000;
        /// <summary>What a piece takes once joined: its twenty packets, and PAT and PMT every half a second.</summary>
        private const int Joined = (20 + 4 * 2) * 188;

        /// <summary>A piece of MPEG-TS of two seconds: PAT, PMT and ten pictures (and sounds) that say which piece they are of. start: time of the first one, in seconds.</summary>
        private static byte[] Ts(int piece, double? start = null, bool video = true, bool audio = true, int videoPid = 0x21, int audioPid = 0x22)
        {
            var o = new MemoryStream(); var cc = new Dictionary<int, int>();
            Action<int, bool, byte[]> put = (pid, first, body) =>
            {
                int c; cc.TryGetValue(pid, out c); cc[pid] = c + 1;
                var p = Enumerable.Repeat((byte)0xff, 188).ToArray();
                p[0] = 0x47; p[1] = (byte)((first ? 0x40 : 0) | pid >> 8); p[2] = (byte)pid; p[3] = (byte)(0x10 | c & 15);
                Array.Copy(body, 0, p, 4, body.Length); o.Write(p, 0, 188);
            };
            Func<byte[], byte[]> section = x => { x[2] = (byte)(x.Length + 1); uint k = AceEngine.Cast.TsCrc.Compute(x, 0, x.Length); return new byte[] { 0 }.Concat(x).Concat(new[] { (byte)(k >> 24), (byte)(k >> 16), (byte)(k >> 8), (byte)k }).ToArray(); };
            put(0, true, section(new byte[] { 0, 0xb0, 0, 0, 1, 0xc1, 0, 0, 0, 7, 0xe0, 0x20 }));
            int clock = video ? videoPid : audioPid;
            var pmt = new List<byte> { 2, 0xb0, 0, 0, 7, 0xc1, 0, 0, (byte)(0xe0 | clock >> 8), (byte)clock, 0xf0, 0 };
            if (video) pmt.AddRange(new byte[] { 0x1b, (byte)(0xe0 | videoPid >> 8), (byte)videoPid, 0xf0, 0 });
            if (audio) pmt.AddRange(new byte[] { 0x0f, (byte)(0xe0 | audioPid >> 8), (byte)audioPid, 0xf0, 0 });
            put(0x20, true, section(pmt.ToArray()));
            for (int i = 0; i < 10; i++)
            {
                long t = (long)(((start ?? piece * 2) + i * 0.2) * Second);
                foreach (int pid in new[] { videoPid, audioPid })
                {
                    if (!(pid == videoPid ? video : audio)) continue;
                    var body = Enumerable.Repeat((byte)piece, 184).ToArray();
                    new byte[] { 0, 0, 1, (byte)(pid == videoPid ? 0xe0 : 0xc0), 0, 0, 0x80, 0x80, 5, (byte)(0x21 | (t >> 30 & 7) << 1), (byte)(t >> 22), (byte)(t >> 14 & 0xfe | 1), (byte)(t >> 7), (byte)(t << 1 & 0xfe | 1) }.CopyTo(body, 0);
                    put(pid, true, body);
                }
            }
            return o.ToArray();
        }

        private sealed class Seen { public int Pid, Piece; public double Time; }

        /// <summary>What a player finds in the stream: pictures (0x100) and sounds (0x110). The counters of every PID have to be right.</summary>
        private static List<Seen> Look(byte[] ts)
        {
            var all = new List<Seen>(); var cc = new Dictionary<int, int>();
            Assert.Equal(0, ts.Length % 188);
            for (int i = 0; i < ts.Length; i += 188)
            {
                Assert.Equal(0x47, ts[i]);
                int pid = (ts[i + 1] & 31) << 8 | ts[i + 2], c = ts[i + 3] & 15, before;
                if (cc.TryGetValue(pid, out before)) Assert.Equal((before + 1) & 15, c);
                cc[pid] = c;
                if (pid < 0x100 || pid >= 0x1000) continue;
                int h = i + 4; long t = (long)(ts[h + 9] >> 1 & 7) << 30 | (long)ts[h + 10] << 22 | (long)(ts[h + 11] >> 1) << 15 | (long)ts[h + 12] << 7 | (long)(ts[h + 13] >> 1);
                all.Add(new Seen { Pid = pid, Piece = ts[h + 100], Time = Math.Round((double)t / Second, 2) });
            }
            Assert.NotNull(TsJoiner.ProgramOf(ts));
            return all;
        }

        private static FakeHttpResponse Bytes(byte[] b) { return new FakeHttpResponse { Body = b }; }
        private static FakeHttpResponse Text(string s) { return Bytes(Encoding.UTF8.GetBytes(s)); }
        private static string List(int first, int count, bool ended, string before = "", double seconds = 2)
        {
            return "#EXTM3U\n#EXT-X-TARGETDURATION:1\n#EXT-X-MEDIA-SEQUENCE:" + first + "\n" + before + string.Concat(Enumerable.Range(first, count).Select(i => "#EXTINF:" + seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\nseg" + i + ".ts\n")) + (ended ? "#EXT-X-ENDLIST\n" : "");
        }

        private static int PieceOf(string path) { return int.Parse(Path.GetFileNameWithoutExtension(path).Substring(3)); }

        private static async Task<byte[]> ReadAsync(IStreamReader r, int bytes)
        {
            var all = new MemoryStream(); var buf = new byte[1000]; int n;
            using (var late = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                while (all.Length < bytes && (n = await r.ReadAsync(buf, 0, (int)Math.Min(buf.Length, bytes - all.Length), late.Token)) > 0) all.Write(buf, 0, n);
            return all.ToArray();
        }

        private static string Pieces(byte[] ts, int pid = 0x100) { var p = new List<int>(); foreach (var x in Look(ts)) if (x.Pid == pid && (p.Count == 0 || p[p.Count - 1] != x.Piece)) p.Add(x.Piece); return string.Join(",", p); }

        [Fact]
        public async Task ItStartsNearTheEndAndFollowsTheChannelWithoutLosingAPiece()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            _server.Handler = r => r.Path.EndsWith(".m3u8") ? Text(List(10 + (int)clock.Elapsed.TotalSeconds, 6, false)) : Bytes(Ts(PieceOf(r.Path)));
            using (var s = await HlsSession.OpenAsync(Url + "/live/x.m3u8", null, CancellationToken.None))
            {
                Assert.True(s.IsLive); Assert.Null(s.Length); Assert.Equal("video/mp2t", s.ContentType); Assert.Equal(SessionState.Playing, s.State);
                using (var reader = await s.OpenReaderAsync(0, CancellationToken.None))
                    Assert.Equal("13,14,15,16,17,18", Pieces(await ReadAsync(reader, 6 * Joined)));
            }
            var asked = _server.Requests.Where(r => r.Path.EndsWith(".ts")).Select(r => r.Path).ToList();
            Assert.Equal(asked.Count, asked.Distinct().Count());                                   // the one that was tried on opening is not downloaded again
        }

        [Fact]
        public async Task TheBestQualityThatArrivesInTimeIsChosen()
        {
            _server.Handler = r =>
            {
                if (r.Path == "/x.m3u8") return Text("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=900000,RESOLUTION=640x360\nlow/x.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=9000000,RESOLUTION=3840x2160\nuhd/x.m3u8\n" +
                    "#EXT-X-STREAM-INF:BANDWIDTH=5000000,CODECS=\"a,b\",RESOLUTION=1920x1080\nhigh/x.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=2500000,RESOLUTION=1280x720\n/mid/x.m3u8\n");
                if (r.Path.EndsWith(".m3u8")) return Text(List(0, 3, true, "", 0.5));
                if (r.Path.StartsWith("/high")) Thread.Sleep(600);                                 // more than it lasts
                return Bytes(Ts(r.Path.StartsWith("/mid") ? 100 + PieceOf(r.Path) : PieceOf(r.Path)));
            };
            using (var s = await HlsSession.OpenAsync(Url + "/x.m3u8", null, CancellationToken.None))
            using (var reader = await s.OpenReaderAsync(0, CancellationToken.None))
                Assert.Equal("100,101,102", Pieces(await ReadAsync(reader, int.MaxValue)));        // and it ends with the list
            Assert.DoesNotContain(_server.Requests, r => r.Path.StartsWith("/uhd") || r.Path.StartsWith("/low"));
        }

        [Fact]
        public async Task TheEncryptedOnesAreOpenedWithTheirKey()
        {
            var key = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
            Func<int, byte[]> closed = i => { using (var aes = Aes.Create()) { var iv = new byte[16]; iv[15] = (byte)i; using (var c = aes.CreateEncryptor(key, iv)) return c.TransformFinalBlock(Ts(i), 0, Ts(i).Length); } };
            _server.Handler = r => r.Path.EndsWith(".m3u8") ? Text(List(5, 3, true, "#EXT-X-KEY:METHOD=AES-128,URI=\"/the.key\"\n")) : r.Path == "/the.key" ? Bytes(key) : Bytes(closed(PieceOf(r.Path)));
            using (var s = await HlsSession.OpenAsync(Url + "/x.m3u8", null, CancellationToken.None))
            using (var reader = await s.OpenReaderAsync(0, CancellationToken.None))
                Assert.Equal("5,6,7", Pieces(await ReadAsync(reader, int.MaxValue)));
            Assert.Single(_server.Requests, r => r.Path == "/the.key");
        }

        [Fact]
        public async Task APieceThatIsMissingIsAJumpAndAChannelThatGoesAwayIsTheEnd()
        {
            _server.Handler = r => r.Path.EndsWith(".m3u8") ? Text(List(0, 5, true)) : r.Path.Contains("seg2") ? new FakeHttpResponse { Status = 404 } : Bytes(Ts(PieceOf(r.Path)));
            using (var s = await HlsSession.OpenAsync(Url + "/x.m3u8", null, CancellationToken.None))
            using (var reader = await s.OpenReaderAsync(0, CancellationToken.None))
            {
                Assert.Equal("0,1,3,4", Pieces(await ReadAsync(reader, int.MaxValue)));
                Assert.Equal(0, await reader.ReadAsync(new byte[10], 0, 10, CancellationToken.None));
            }
        }

        [Theory]
        [InlineData("#EXTM3U\n#EXT-X-TARGETDURATION:4\n#EXT-X-MAP:URI=\"i.mp4\"\n#EXTINF:4,\na.m4s\n")]
        [InlineData("#EXTM3U\n#EXT-X-TARGETDURATION:4\n#EXT-X-KEY:METHOD=SAMPLE-AES,URI=\"k\"\n#EXTINF:4,\na.ts\n")]
        [InlineData("<html>it is not a list</html>")]
        public async Task WhatCannotBeJoinedIsLeftToThePlayer(string text)
        {
            _server.Handler = r => Text(text);
            Assert.Null(await HlsSession.OpenAsync(Url + "/x.m3u8", null, CancellationToken.None));
        }

        [Theory, InlineData("http://x/a/Film.MP4?t=1", true), InlineData("http://x/a.mkv", true), InlineData("http://x/a.m3u8", false), InlineData("http://x/live/1", false), InlineData("http://x/a.ts", false), InlineData("http://x/a.mp4/playlist.m3u8", false), InlineData("no", false)]
        public void AFilmIsNotAChannel(string address, bool film) { Assert.Equal(film, HlsSession.IsFile(address)); }

        [Fact]
        public async Task AStreamWithoutEndIsNotReadAsIfItWereAList()
        {
            _server.Handler = r => new FakeHttpResponse
            {
                Custom = async (s, ct) =>
                {
                    var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: video/mp2t\r\nConnection: close\r\n\r\n");
                    await s.WriteAsync(head, 0, head.Length, ct);
                    while (true) await s.WriteAsync(Ts(1), 0, 188, ct);
                }
            };
            Assert.Null(await HlsSession.OpenAsync(Url + "/x.ts", null, CancellationToken.None));
        }

        [Fact]
        public async Task AServerThatDoesNotHaveItIsSaid()
        {
            await Assert.ThrowsAsync<System.Net.Http.HttpRequestException>(() => HlsSession.OpenAsync(Url + "/x.m3u8", null, CancellationToken.None));
            _server.Handler = r => r.Path.EndsWith(".m3u8") ? Text(List(0, 3, false)) : new FakeHttpResponse { Status = 403 };
            await Assert.ThrowsAsync<System.Net.Http.HttpRequestException>(() => HlsSession.OpenAsync(Url + "/x.m3u8", null, CancellationToken.None));
        }

        private const string Apart = "#EXTM3U\n#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"a\",LANGUAGE=\"en\",DEFAULT=YES,URI=\"en/x.m3u8\"\n#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"a\",LANGUAGE=\"spa\",URI=\"es/x.m3u8\"\n#EXT-X-STREAM-INF:BANDWIDTH=1,AUDIO=\"a\"\nv/x.m3u8\n";

        [Fact]
        public async Task TheSoundThatComesApartIsPutInItsPlaceInSpanish()
        {
            // the pieces of sound do not start where the ones of picture do, and use the same PID
            _server.Handler = r => r.Path == "/x.m3u8" ? Text(Apart) : r.Path.EndsWith(".m3u8") ? Text(List(0, 4, true)) : r.Path.StartsWith("/v/") ? Bytes(Ts(PieceOf(r.Path), PieceOf(r.Path) * 2 + 10, true, false)) : Bytes(Ts(50 + PieceOf(r.Path), PieceOf(r.Path) * 2 + 9.5, false, true, 0x22, 0x21));
            using (var s = await HlsSession.OpenAsync(Url + "/x.m3u8", null, CancellationToken.None))
            using (var reader = await s.OpenReaderAsync(0, CancellationToken.None))
            {
                var all = Look(await ReadAsync(reader, int.MaxValue));
                Assert.Equal(40, all.Count(x => x.Pid == 0x100)); Assert.Equal(new[] { 50, 51, 52, 53 }, all.Where(x => x.Pid == 0x110).Select(x => x.Piece).Distinct());
                Assert.True(all.Count(x => x.Pid == 0x110) >= 36);
                double picture = 10;
                foreach (var x in all) if (x.Pid == 0x100) picture = x.Time; else Assert.InRange(x.Time - picture, -0.6, 0.41);
            }
            Assert.DoesNotContain(_server.Requests, r => r.Path.StartsWith("/en/"));
        }

        [Fact]
        public async Task ASoundThatDoesNotArriveDoesNotStopThePicture()
        {
            HlsSession.SoundWait = TimeSpan.FromSeconds(0.3);
            try
            {
                _server.Handler = r => r.Path == "/x.m3u8" ? Text(Apart) : r.Path == "/v/x.m3u8" ? Text(List(0, 4, true)) : r.Path.EndsWith(".m3u8") ? Text(List(0, 1, false)) : r.Path.StartsWith("/v/") ? Bytes(Ts(PieceOf(r.Path), null, true, false)) : Bytes(Ts(50, 0, false, true));
                using (var s = await HlsSession.OpenAsync(Url + "/x.m3u8", null, CancellationToken.None))
                using (var reader = await s.OpenReaderAsync(0, CancellationToken.None))
                    Assert.Equal("0,1,2,3", Pieces(await ReadAsync(reader, int.MaxValue)));
            }
            finally { HlsSession.SoundWait = TimeSpan.FromSeconds(5); }
        }

        [Theory, InlineData(false), InlineData(true)]
        public async Task TheTimesGoOnThroughTheAdvertisements(bool apart)
        {
            // 0, 1 | 2, 3 (an advertisement: other PIDs, and it counts from 1000 s) | 4, 5 (it goes back to where the programme was)
            Func<int, double> start = i => i == 2 || i == 3 ? 1000 + i * 2 : i > 3 ? (i - 2) * 2 : i * 2;
            string list = "#EXTM3U\n#EXT-X-TARGETDURATION:1\n#EXT-X-DISCONTINUITY-SEQUENCE:8\n" + string.Concat(Enumerable.Range(0, 6).Select(i => (i == 2 || i == 4 ? "#EXT-X-DISCONTINUITY\n" : "") + "#EXTINF:2,\nseg" + i + ".ts\n")) + "#EXT-X-ENDLIST\n";
            _server.Handler = r =>
            {
                if (r.Path == "/x.m3u8" && apart) return Text(Apart);
                if (r.Path.EndsWith(".m3u8")) return Text(list);
                int i = PieceOf(r.Path), other = i == 2 || i == 3 ? 0x40 : 0;
                return Bytes(Ts(i, start(i), !r.Path.StartsWith("/es/"), !r.Path.StartsWith("/v/"), 0x21 + other, 0x22 + other));
            };
            using (var s = await HlsSession.OpenAsync(Url + "/x.m3u8", null, CancellationToken.None))
            using (var reader = await s.OpenReaderAsync(0, CancellationToken.None))
            {
                var all = Look(await ReadAsync(reader, int.MaxValue));
                foreach (int pid in new[] { 0x100, 0x110 })
                {
                    var x = all.Where(y => y.Pid == pid).ToList();
                    Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, x.Select(y => y.Piece).Distinct());
                    Assert.True(x.Count >= 57, x.Count + " of " + pid);
                    for (int i = 1; i < x.Count; i++) Assert.InRange(x[i].Time - x[i - 1].Time, 0.01, 0.45);
                }
            }
        }

        [Fact]
        public async Task ClosingItEndsWhoWasReading()
        {
            _server.Handler = r => r.Path.EndsWith(".m3u8") ? Text(List(0, 1, false)) : Bytes(Ts(PieceOf(r.Path)));
            int closed = 0;
            var s = await HlsSession.OpenAsync(Url + "/x.m3u8", x => closed++, CancellationToken.None);
            var reader = await s.OpenReaderAsync(0, CancellationToken.None);
            var all = ReadAsync(reader, int.MaxValue);
            await Task.Delay(300);
            Assert.False(all.IsCompleted);
            s.Dispose(); s.Dispose();
            Assert.Equal("0", Pieces(await all)); Assert.Equal(1, closed); Assert.Equal(SessionState.Stopped, s.State);
        }
    }
}
