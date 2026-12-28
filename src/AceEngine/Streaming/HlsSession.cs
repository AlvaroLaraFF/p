using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.Util;

namespace AceEngine.Streaming
{
    /// <summary>
    /// A channel of the web (HLS: a list that is always changing of pieces of a few seconds) joined into one stream, which is what the players of all the platforms can open: not all of them know what
    /// to do with the list. Only the ones in MPEG-TS (TsJoiner); the rest are left to the player.
    /// </summary>
    public sealed class HlsSession : IStreamSession
    {
        private const string Tag = "hls";
        /// <summary>Pieces from the end where it starts: with fewer, any delay is a cut; with more, it is too far behind.</summary>
        private const int FromTheEnd = 3;
        private const int Ahead = 3, Kept = 4, MaxFailures = 6, MaxListBytes = 2 * 1024 * 1024, MaxPieceBytes = 48 * 1024 * 1024, MaxHeight = 1080;
        internal static TimeSpan ListTimeout = TimeSpan.FromSeconds(8), PieceTimeout = TimeSpan.FromSeconds(20), Pause = TimeSpan.FromSeconds(1), SoundWait = TimeSpan.FromSeconds(5), OpenTimeout = TimeSpan.FromSeconds(20);
        /// <summary>Part of its duration that a piece may take to arrive: past it, a lower quality is chosen.</summary>
        private const double Comfortable = 0.7;

        internal sealed class Piece { public long Number; public Uri Address, Key; public double Seconds; public byte[] Iv; public int Part; public bool Sound; }
        internal sealed class Quality { public Uri Address; public long Bandwidth; public int Height; public string Sounds = ""; }
        internal sealed class Sound { public Uri Address; public string Group, Language; public bool Default; }
        internal sealed class PlayList
        {
            public readonly List<Quality> Qualities = new List<Quality>();
            /// <summary>The ones that are in a list of their own.</summary>
            public readonly List<Sound> Sounds = new List<Sound>();
            public readonly List<Piece> Pieces = new List<Piece>();
            public double Target = 6;
            public bool Ended;
            /// <summary>There is something in it that cannot be joined.</summary>
            public bool Strange;
        }

        private readonly HttpClient _http;
        private readonly Uri _address;
        private readonly Action<HlsSession> _closed;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly object _gate = new object();
        private readonly List<KeyValuePair<Piece, Task<byte[]>>> _kept = new List<KeyValuePair<Piece, Task<byte[]>>>();
        private readonly Dictionary<Uri, Task<byte[]>> _keys = new Dictionary<Uri, Task<byte[]>>();
        private volatile SessionState _state = SessionState.Playing;
        private Uri _sound;                                                         // the list of the sound, if it comes apart
        private long _bytes;
        private double _speed;

        private HlsSession(HttpClient http, Uri address, Action<HlsSession> closed) { _http = http; _address = address; _closed = closed; Id = LocalFileSession.NewId(); }

        public string Id { get; private set; }
        public bool IsLive { get { return true; } }
        public long? Length { get { return null; } }
        public string ContentType { get { return "video/mp2t"; } }
        public SessionState State { get { return _state; } }
        public SessionStats Stats { get { return new SessionStats { BufferPercent = 100, DownloadedBytes = Interlocked.Read(ref _bytes), DownloadBytesPerSec = _speed }; } }
        public event EventHandler<SessionState> StateChanged;

        // ---------------------------------------------------------------- opening
        private static readonly Regex File = new Regex(@"\.(mp4|m4v|mkv|webm|avi|mov|wmv|mpg|mpeg|flv|mp3|m4a|aac|ogg|flac|wav)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>By its name it is a film or a song, and not a channel: the player opens it as it is.</summary>
        public static bool IsFile(string address) { Uri u; return Uri.TryCreate(address, UriKind.Absolute, out u) && File.IsMatch(u.AbsolutePath); }

        /// <summary>null if it is not a list or its pieces cannot be joined: then it is for the player. Throws HttpRequestException or IOException if it does not answer.</summary>
        /// <param name="closed">Called once when it is closed.</param>
        public static async Task<HlsSession> OpenAsync(string address, Action<HlsSession> closed, CancellationToken ct, HttpMessageHandler handler = null)
        {
            var http = new HttpClient(handler ?? new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate }) { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "P/1.0");
            HlsSession session = null; bool served = false;
            var given = ct;
            var clocks = CancellationTokenSource.CreateLinkedTokenSource(ct);
            clocks.CancelAfter(OpenTimeout);
            ct = clocks.Token;
            var tried = new List<HlsSession>();
            try
            {
                var top = await ListAsync(http, new Uri(address), ct).ConfigureAwait(false);
                if (top == null || top.Strange) return null;
                var all = top.Qualities.Count == 0 ? new List<Quality> { new Quality { Address = new Uri(address) } }
                    : top.Qualities.OrderBy(q => q.Height > MaxHeight).ThenByDescending(q => q.Height > MaxHeight ? -q.Bandwidth : q.Bandwidth).ToList();
                bool listed = false;
                foreach (var q in all)
                {
                    var list = top.Qualities.Count == 0 ? top : await ListAsync(http, q.Address, ct).ConfigureAwait(false);
                    if (list == null || list.Strange || list.Pieces.Count == 0) continue;
                    listed = true;
                    var candidate = new HlsSession(http, q.Address, closed);
                    tried.Add(candidate);
                    var piece = list.Pieces[Start(list)];
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var data = await Until(candidate.PieceAsync(piece), ct).ConfigureAwait(false);
                    double took = clock.Elapsed.TotalSeconds;
                    ct.ThrowIfCancellationRequested();
                    if (data == null) continue;
                    var program = TsJoiner.ProgramOf(data);
                    if (program == null) return null;                                                                // only sound, or some other thing
                    var sound = program.AudioStreams.Any() ? null : top.Sounds.Where(x => x.Group == q.Sounds).OrderByDescending(x => x.Language.StartsWith("es", StringComparison.OrdinalIgnoreCase) || x.Language.StartsWith("spa", StringComparison.OrdinalIgnoreCase)).ThenByDescending(x => x.Default).FirstOrDefault();
                    if (sound != null)
                    {
                        var its = await ListAsync(http, sound.Address, ct).ConfigureAwait(false);
                        if (its == null || its.Strange || its.Pieces.Count == 0) return null;
                        var voice = its.Pieces[Start(its)]; voice.Sound = true;
                        var heard = await Until(candidate.PieceAsync(voice), ct).ConfigureAwait(false);
                        ct.ThrowIfCancellationRequested();
                        if (heard == null || TsJoiner.ProgramOf(heard) == null) return null;
                        candidate._sound = sound.Address;
                    }
                    session = candidate;
                    if (took > piece.Seconds * Comfortable && q != all[all.Count - 1]) continue;
                    AceLog.Info(Tag, "joined: " + (q.Height > 0 ? q.Height + "p, " : "") + (q.Bandwidth >> 10) + " kbit/s, pieces of " + piece.Seconds.ToString("0.#", CultureInfo.InvariantCulture) + " s, " + all.Count + " qualities" + (sound != null ? ", sound apart" : ""));
                    break;
                }
                served = session != null;                                                                            // if all of them are slow, the last one, that is the lowest
                if (!served && listed) throw new HttpRequestException("its pieces cannot be downloaded");
                return session;
            }
            catch (OperationCanceledException) when (!given.IsCancellationRequested) { throw new HttpRequestException("it does not answer in time"); }
            finally
            {
                foreach (var t in tried) if (!served || t != session) t._stop.Cancel();                              // what they were downloading
                if (!served) http.Dispose();
                clocks.Dispose();
            }
        }

        /// <summary>The result, without waiting any more if it is cancelled.</summary>
        private static async Task<T> Until<T>(Task<T> task, CancellationToken ct)
        {
            var stopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (ct.Register(() => stopped.TrySetResult(true))) if (await Task.WhenAny(task, stopped.Task).ConfigureAwait(false) != task) throw new OperationCanceledException(ct);
            return await task.ConfigureAwait(false);
        }

        private static int Start(PlayList l) { return l.Ended ? 0 : Math.Max(0, l.Pieces.Count - FromTheEnd); }

        // ---------------------------------------------------------------- the network
        private static async Task<PlayList> ListAsync(HttpClient http, Uri address, CancellationToken ct)
        {
            using (var clock = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                clock.CancelAfter(ListTimeout);
                try
                {
                    using (var res = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, clock.Token).ConfigureAwait(false))
                    {
                        res.EnsureSuccessStatusCode();
                        var from = res.RequestMessage != null && res.RequestMessage.RequestUri != null ? res.RequestMessage.RequestUri : address;              // where it was redirected to
                        using (var body = await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (clock.Token.Register(res.Dispose))
                        {
                            var ms = new MemoryStream(); var buf = new byte[16384];
                            int n;
                            while (ms.Length < MaxListBytes && (n = await body.ReadAsync(buf, 0, buf.Length, clock.Token).ConfigureAwait(false)) > 0)
                            {
                                ms.Write(buf, 0, n);
                                if (ms.Length >= 16 && !IsList(ms.GetBuffer(), (int)ms.Length)) return null;       // a stream by itself, that has no end
                            }
                            return IsList(ms.GetBuffer(), (int)ms.Length) ? Read(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length), from) : null;
                        }
                    }
                }
                catch (Exception ex) when ((ex is OperationCanceledException || ex is ObjectDisposedException) && !ct.IsCancellationRequested) { throw new HttpRequestException("it does not answer"); }
            }
        }

        private static bool IsList(byte[] b, int n)
        {
            int i = n >= 3 && b[0] == 0xef && b[1] == 0xbb && b[2] == 0xbf ? 3 : 0;
            return n - i >= 7 && Encoding.ASCII.GetString(b, i, 7) == "#EXTM3U";
        }

        /// <summary>Downloaded only once, however many ask for it; null if it cannot be.</summary>
        private Task<byte[]> PieceAsync(Piece p)
        {
            lock (_gate)
            {
                foreach (var k in _kept) if (Same(k.Key, p) && !(k.Value.IsCompleted && k.Value.Result == null)) return k.Value;
                _kept.RemoveAll(k => Same(k.Key, p));
                var t = Task.Run(() => DownloadAsync(p));
                _kept.Add(new KeyValuePair<Piece, Task<byte[]>>(p, t));
                if (_kept.Count > (_sound == null ? Kept : 2 * Kept)) _kept.RemoveAt(0);
                return t;
            }
        }

        private static bool Same(Piece a, Piece b) { return a.Number == b.Number && a.Sound == b.Sound; }

        private async Task<byte[]> DownloadAsync(Piece p)
        {
            for (int t = 0; t < 2 && !_stop.IsCancellationRequested; t++)
                try
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var data = await BytesAsync(p.Address, MaxPieceBytes).ConfigureAwait(false);
                    if (data.Length == 0) continue;
                    Interlocked.Add(ref _bytes, data.Length);
                    _speed = data.Length / Math.Max(0.05, clock.Elapsed.TotalSeconds);
                    if (p.Key == null) return data;
                    Task<byte[]> key;
                    lock (_gate) { if (_keys.Count > 64) _keys.Clear(); if (!_keys.TryGetValue(p.Key, out key) || key.IsFaulted || key.IsCanceled) _keys[p.Key] = key = BytesAsync(p.Key, 1024); }
                    using (var aes = Aes.Create())
                    {
                        aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
                        using (var open = aes.CreateDecryptor(await key.ConfigureAwait(false), p.Iv ?? OfNumber(p.Number))) return open.TransformFinalBlock(data, 0, data.Length);
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is OperationCanceledException || ex is ObjectDisposedException || ex is CryptographicException || ex is ArgumentException)
                {
                    if (!_stop.IsCancellationRequested) AceLog.Debug(Tag, "piece " + p.Number + ": " + ex.GetType().Name + ": " + ex.Message);
                }
            return null;
        }

        private async Task<byte[]> BytesAsync(Uri address, int max)
        {
            using (var clock = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
            {
                clock.CancelAfter(PieceTimeout);
                using (var res = await _http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, clock.Token).ConfigureAwait(false))
                {
                    res.EnsureSuccessStatusCode();
                    using (clock.Token.Register(res.Dispose)) return await HttpLimits.ReadBodyAsync(res.Content, max, clock.Token).ConfigureAwait(false);
                }
            }
        }

        private static byte[] OfNumber(long n) { var iv = new byte[16]; for (int i = 15; i >= 8; i--) { iv[i] = (byte)n; n >>= 8; } return iv; }

        // ---------------------------------------------------------------- the list
        private static readonly Regex Attributes = new Regex("([A-Z0-9-]+)=(\"[^\"]*\"|[^,]*)");

        internal static PlayList Read(string text, Uri from)
        {
            var l = new PlayList();
            Quality quality = null; double seconds = -1; long number = 0; int part = 0; Uri key = null; byte[] iv = null;
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                int colon = line.IndexOf(':');
                string name = line[0] != '#' ? "" : colon < 0 ? line : line.Substring(0, colon), rest = colon < 0 ? "" : line.Substring(colon + 1);
                Uri u;
                switch (name)
                {
                    case "":
                        if (!Uri.TryCreate(from, line, out u) || u.Scheme != "http" && u.Scheme != "https") { if (seconds >= 0) number++; }
                        else if (quality != null) { quality.Address = u; l.Qualities.Add(quality); }
                        else if (seconds >= 0) l.Pieces.Add(new Piece { Number = number++, Address = u, Seconds = seconds, Key = key, Iv = iv, Part = part });
                        quality = null; seconds = -1;
                        break;
                    case "#EXTINF": seconds = Math.Max(0, Number(rest.Split(',')[0])); break;
                    case "#EXT-X-MEDIA-SEQUENCE": number = (long)Number(rest); break;
                    case "#EXT-X-DISCONTINUITY-SEQUENCE": part = (int)Math.Min(int.MaxValue / 2, Number(rest)); break;
                    case "#EXT-X-DISCONTINUITY": part++; break;
                    case "#EXT-X-TARGETDURATION": l.Target = Math.Max(1, Math.Min(60, Number(rest))); break;
                    case "#EXT-X-ENDLIST": l.Ended = true; break;
                    case "#EXT-X-MAP": case "#EXT-X-BYTERANGE": l.Strange = true; break;
                    case "#EXT-X-KEY":
                        {
                            var a = Of(rest); string method = Get(a, "METHOD");
                            key = null; iv = null;
                            if (method == "NONE") break;
                            if (method != "AES-128" || !Uri.TryCreate(from, Get(a, "URI"), out key) || key.Scheme != "http" && key.Scheme != "https") { l.Strange = true; break; }
                            string hex = Get(a, "IV");
                            if (hex.Length == 34 && Regex.IsMatch(hex, "^0[xX][0-9a-fA-F]{32}$")) iv = Hex.Parse(hex.Substring(2));
                            break;
                        }
                    case "#EXT-X-MEDIA":
                        {
                            var a = Of(rest);
                            if (Get(a, "TYPE") == "AUDIO" && Get(a, "URI").Length > 0 && Uri.TryCreate(from, Get(a, "URI"), out u) && (u.Scheme == "http" || u.Scheme == "https"))
                                l.Sounds.Add(new Sound { Address = u, Group = Get(a, "GROUP-ID"), Language = Get(a, "LANGUAGE"), Default = Get(a, "DEFAULT") == "YES" });
                            break;
                        }
                    case "#EXT-X-STREAM-INF":
                        {
                            var a = Of(rest); var size = Get(a, "RESOLUTION").Split('x');
                            quality = new Quality { Bandwidth = (long)Number(Get(a, "BANDWIDTH")), Height = size.Length == 2 ? (int)Number(size[1]) : 0, Sounds = Get(a, "AUDIO") };
                            break;
                        }
                }
            }
            return l;
        }

        private static Dictionary<string, string> Of(string attributes)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match m in Attributes.Matches(attributes)) d[m.Groups[1].Value] = m.Groups[2].Value.Trim('"');
            return d;
        }

        private static string Get(Dictionary<string, string> a, string name) { string v; return a.TryGetValue(name, out v) ? v : ""; }
        private static double Number(string s) { double d; return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d) && d >= 0 && d < 1e15 ? d : 0; }

        // ---------------------------------------------------------------- reading
        public Task<IStreamReader> OpenReaderAsync(long offset, CancellationToken ct)
        {
            if (_state == SessionState.Stopped) throw new ObjectDisposedException("HlsSession");
            return Task.FromResult<IStreamReader>(new Reader(this));
        }

        public void Dispose()
        {
            lock (_gate) { if (_state == SessionState.Stopped) return; _state = SessionState.Stopped; }
            _stop.Cancel();
            _http.Dispose();
            if (_closed != null) _closed(this);
            var h = StateChanged;
            if (h != null) h(this, SessionState.Stopped);
        }

        /// <summary>Goes after the list a few pieces ahead of who reads. If nobody reads for a while, it goes on from what is being broadcast then.</summary>
        private sealed class Reader : IStreamReader
        {
            private readonly HlsSession _s;
            private readonly CancellationTokenSource _stop;
            private readonly Queue<byte[]> _ready = new Queue<byte[]>();
            private readonly SemaphoreSlim _room = new SemaphoreSlim(Ahead), _some = new SemaphoreSlim(0);
            private byte[] _data = new byte[0];
            private int _at;

            public Reader(HlsSession s)
            {
                _s = s; _stop = CancellationTokenSource.CreateLinkedTokenSource(s._stop.Token);
                Task.Run(JoinAsync).Observed();
            }

            public long Position { get; private set; }

            public async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
            {
                while (_at == _data.Length)
                {
                    await _some.WaitAsync(ct).ConfigureAwait(false);
                    lock (_ready) _data = _ready.Dequeue();
                    _at = 0;
                    if (_data == null) { _data = new byte[0]; _some.Release(); lock (_ready) _ready.Enqueue(null); return 0; }           // the end, however many times it is asked
                    _room.Release();
                }
                int n = Math.Min(count, _data.Length - _at);
                Buffer.BlockCopy(_data, _at, buffer, offset, n);
                _at += n; Position += n;
                return n;
            }

            private void Give(byte[] data) { lock (_ready) _ready.Enqueue(data); _some.Release(); }

            private async Task JoinAsync()
            {
                var joiner = new TsJoiner(); var ct = _stop.Token; bool apart = _s._sound != null, silent = false;
                var sounds = new Queue<KeyValuePair<Piece, byte[]>>(); var soundRoom = new SemaphoreSlim(Ahead + 1); var soundSome = new SemaphoreSlim(0);
                try
                {
                    if (apart)
                        Task.Run(async () =>
                        {
                            try { await FollowAsync(_s._sound, true, soundRoom, (p, data) => { lock (sounds) sounds.Enqueue(new KeyValuePair<Piece, byte[]>(p, data)); soundSome.Release(); }).ConfigureAwait(false); }
                            finally { lock (sounds) sounds.Enqueue(new KeyValuePair<Piece, byte[]>(null, null)); soundSome.Release(); }
                        }).Observed();
                    var pictures = new Queue<KeyValuePair<Piece, byte[]>>(); var some = new SemaphoreSlim(0);
                    Task.Run(async () =>
                    {
                        try { await FollowAsync(_s._address, false, _room, (p, data) => { lock (pictures) pictures.Enqueue(new KeyValuePair<Piece, byte[]>(p, data)); some.Release(); }).ConfigureAwait(false); }
                        finally { lock (pictures) pictures.Enqueue(new KeyValuePair<Piece, byte[]>(null, null)); some.Release(); }
                    }).Observed();
                    while (true)
                    {
                        await some.WaitAsync(ct).ConfigureAwait(false);
                        KeyValuePair<Piece, byte[]> picture;
                        lock (pictures) picture = pictures.Dequeue();
                        if (picture.Key == null) return;
                        while (apart && !silent && !joiner.HasSoundFor(picture.Value, picture.Key.Part))
                        {
                            if (!await soundSome.WaitAsync(SoundWait, ct).ConfigureAwait(false)) break;                  // better without sound for a moment than stopped
                            KeyValuePair<Piece, byte[]> sound;
                            lock (sounds) sound = sounds.Dequeue();
                            if (sound.Key == null) { silent = true; break; }
                            joiner.AddSound(sound.Value, sound.Key.Part);
                            soundRoom.Release();
                        }
                        var data = joiner.Join(picture.Value, picture.Key.Part, apart);
                        if (data.Length > 0) Give(data); else _room.Release();
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException || ex is ObjectDisposedException) { }
                finally { _stop.Cancel(); Give(null); }
            }

            /// <summary>Gives the pieces of a list as they appear, until it ends or stops answering.</summary>
            private async Task FollowAsync(Uri address, bool sound, SemaphoreSlim room, Action<Piece, byte[]> give)
            {
                long next = -1; int failures = 0; var ct = _stop.Token;
                try
                {
                    while (failures < MaxFailures)
                    {
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        PlayList l;
                        try { l = await ListAsync(_s._http, address, ct).ConfigureAwait(false); }
                        catch (Exception ex) when (ex is HttpRequestException || ex is IOException) { l = null; }
                        if (l == null || l.Pieces.Count == 0) { failures++; await Task.Delay(Pause, ct).ConfigureAwait(false); continue; }
                        long first = l.Pieces[0].Number, last = l.Pieces[l.Pieces.Count - 1].Number;
                        if (next < first || next > last + 1) next = l.Pieces[Start(l)].Number;                          // the beginning, a long pause, or the channel started counting again
                        bool any = false;
                        foreach (var p in l.Pieces.Where(x => x.Number >= next).ToList())
                        {
                            p.Sound = sound;
                            await room.WaitAsync(ct).ConfigureAwait(false);
                            var data = await Until(_s.PieceAsync(p), ct).ConfigureAwait(false);
                            ct.ThrowIfCancellationRequested();
                            next = p.Number + 1;
                            if (data == null) { room.Release(); if (++failures >= MaxFailures) break; continue; }               // one that is missing is a jump, not the end
                            any = true; failures = 0;
                            give(p, data);
                            if (clock.Elapsed.TotalSeconds > l.Target * 2 && !l.Ended) break;                         // who reads goes slowly: with the list of now
                        }
                        if (l.Ended && next > last) return;
                        double wait = (any ? l.Target : l.Target / 2) - clock.Elapsed.TotalSeconds;
                        if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait), ct).ConfigureAwait(false);
                    }
                    AceLog.Warn(Tag, "the channel stopped answering");
                }
                catch (Exception ex) when (ex is OperationCanceledException || ex is ObjectDisposedException) { }
            }

            public void Dispose() { _stop.Cancel(); }
        }
    }
}
