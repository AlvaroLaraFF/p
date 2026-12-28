using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.Net;
using AceEngine.Transport;
using AceEngine.Util;

namespace AceEngine.P2P
{
    /// <summary>
    /// Web seeds (BEP 19, "GetRight style"): HTTP servers that hold the files of the torrent. They come from 'url-list' of the .torrent and from 'ws' of the magnet.
    /// They complement the swarm: while the peers keep up they only fetch what playback needs next, and with few or no peers they fill the whole window.
    /// What arrives is verified with SHA-1 like any other piece, so a web seed can never put wrong data in the player.
    /// </summary>
    internal sealed partial class Swarm
    {
        private sealed class WebSeed
        {
            public string BaseUrl;
            public int Failures;            // consecutive
            public int BadPieces;
            public long RetryAtMs;
            public bool Dead;
            /// <summary>Size of its next request: starts small and grows while the server answers fast (see AdjustWebRunLocked).</summary>
            public long RunBytes = FirstWebRunBytes;
            /// <summary>Where each file ended up after the redirects (index in info['files'] -> URL): saves a round trip on every request.</summary>
            public readonly Dictionary<int, Uri> Resolved = new Dictionary<int, Uri>();
        }

        /// <summary>A piece reserved by a web seed request. Mine[i] = the live request of block i counted in ReqCount belongs to this request.</summary>
        private sealed class WebClaim
        {
            public ActivePiece Piece;
            public bool[] Mine;
        }

        /// <summary>The request no longer makes sense (seek or stop): it is not a failure of the server.</summary>
        private sealed class WebRunAbandonedException : Exception { }

        private const int MaxWebSeeds = 8, MaxWebSeedFailures = 5, MaxWebRedirects = 5;
        private const int WebSeedIdleMs = 250;
        private const long FirstWebRunBytes = 256 * 1024;

        private readonly List<string> _extraWebSeeds = new List<string>();
        private readonly List<WebSeed> _webSeeds = new List<WebSeed>();
        private readonly RateMeter _webMeter = new RateMeter(5);
        private static readonly HttpClient WebSeedHttp = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.None
        }) { Timeout = Timeout.InfiniteTimeSpan };

        /// <summary>Bytes received from web seeds (also counted in the download total).</summary>
        internal long WebSeedBytes { get { return _webMeter.Total; } }

        private void StartWebSeeds()
        {
            for (int i = 0; i < Math.Max(1, _opt.WebSeedConnections); i++) Task.Run(() => WebSeedWorkerAsync());
        }

        private void LoadWebSeedsLocked()
        {
            if (_webSeeds.Count > 0) return;
            foreach (var u in _meta.GetUrlList().Concat(_extraWebSeeds).Distinct())
            {
                Uri uri;
                if (_webSeeds.Count >= MaxWebSeeds) break;
                if (u.Length > 2048 || !Uri.TryCreate(u, UriKind.Absolute, out uri)) continue;
                if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) continue;
                _webSeeds.Add(new WebSeed { BaseUrl = u });
            }
            if (_webSeeds.Count > 0) AceLog.Info(Tag, _webSeeds.Count + " web seeds");
        }

        private async Task WebSeedWorkerAsync()
        {
            var ct = _cts.Token;
            try
            {
                await _metaReady.Task.ConfigureAwait(false);
                while (!ct.IsCancellationRequested)
                {
                    WebSeed seed;
                    List<WebClaim> run = null;
                    lock (_sync)
                    {
                        if (_disposed) return;
                        LoadWebSeedsLocked();
                        if (_webSeeds.All(s => s.Dead)) return;
                        long now = PeerConnection.NowMs();
                        seed = _webSeeds.Where(s => !s.Dead && s.RetryAtMs <= now).OrderBy(s => s.Failures).FirstOrDefault();
                        if (seed != null) run = ClaimWebRunLocked(seed, now);
                    }
                    if (run == null)
                    {
                        await Task.Delay(WebSeedIdleMs, ct).ConfigureAwait(false);
                        continue;
                    }
                    try
                    {
                        long started = PeerConnection.NowMs();
                        await DownloadWebRunAsync(seed, run, ct).ConfigureAwait(false);
                        lock (_sync)
                        {
                            seed.Failures = 0;
                            AdjustWebRunLocked(seed, run, PeerConnection.NowMs() - started);
                        }
                    }
                    catch (WebRunAbandonedException) { }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                    catch (Exception ex) { WebSeedFailed(seed, ex); }
                    finally { ReleaseWebRun(run); }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { AceLog.Warn(Tag, "web seeds stopped: " + ex.Message); }
        }

        /// <summary>
        /// A request reserves its pieces until it ends, so a long one on a slow server would keep the peers away from what the player needs right now. The same rule as the
        /// queue of a peer: no more than about BacklogSeconds of data.
        /// </summary>
        private void AdjustWebRunLocked(WebSeed seed, List<WebClaim> run, long elapsedMs)
        {
            double target = _opt.BacklogSeconds * 1000;
            long size = run.Sum(c => (long)c.Piece.Length);
            if (elapsedMs < target && size >= seed.RunBytes) seed.RunBytes = Math.Min(_opt.WebSeedRunBytes, seed.RunBytes * 2);
            else if (elapsedMs > 2 * target) seed.RunBytes = Math.Max(FirstWebRunBytes, seed.RunBytes / 2);
        }

        private void WebSeedFailed(WebSeed seed, Exception ex)
        {
            lock (_sync)
            {
                seed.Failures++;
                seed.Resolved.Clear();
                seed.RetryAtMs = PeerConnection.NowMs() + Math.Min(60000, 1000L << Math.Min(6, seed.Failures));
                if (seed.Failures >= MaxWebSeedFailures) seed.Dead = true;
                AceLog.Info(Tag, "web seed " + seed.BaseUrl + " failed (" + ex.Message + ")" + (seed.Dead ? ": discarded" : ""));
            }
        }

        // ---------- What to request ----------

        /// <summary>The peers alone download faster than playback consumes: the web seeds are left only for the pieces that are needed next.</summary>
        private bool PeersKeepUpLocked()
        {
            return _downMeter.Rate - _webMeter.Rate >= 1.5 * _bitrate;
        }

        private bool WebClaimableLocked(int piece)
        {
            if (_have[piece]) return false;
            ActivePiece ap;
            if (!_active.TryGetValue(piece, out ap)) return RoomForNewPieceLocked(piece);
            if (ap.Verifying || ap.WebSeed != null) return false;
            if (ap.Free == ap.BlockCount) return true;
            // a piece the player needs right now and that some peer has halfway: it is requested too, the first to arrive wins
            return piece >= _win.PlaybackPiece && piece < _win.PlaybackPiece + _urgentLen;
        }

        /// <summary>Reserves consecutive pieces for a single HTTP request, or null if there is nothing to request.</summary>
        private List<WebClaim> ClaimWebRunLocked(WebSeed seed, long now)
        {
            int end = Math.Min(_lastPiece + 1, PeersKeepUpLocked() ? _win.HighEnd : _win.WindowEnd);
            int first = -1;
            if (!_prebufDone) foreach (var p in _win.PrebufNeeded) if (WebClaimableLocked(p)) { first = p; break; }
            for (int p = _win.PlaybackPiece; first < 0 && p < end; p++) if (WebClaimableLocked(p)) first = p;
            if (first < 0) return null;

            var run = new List<WebClaim>();
            long bytes = 0, limit = Math.Min(seed.RunBytes, _opt.WebSeedRunBytes);
            for (int p = first; p == first || p < end; p++)
            {
                if (p != first && (bytes + _meta.GetPieceLength(p) > limit || !WebClaimableLocked(p))) break;
                ActivePiece ap;
                if (!_active.TryGetValue(p, out ap)) ap = StartPieceLocked(p);
                ap.WebSeed = this;
                var claim = new WebClaim { Piece = ap, Mine = new bool[ap.BlockCount] };
                for (int b = 0; b < ap.BlockCount; b++)
                {
                    if (ap.State[b] == 2) continue;
                    if (ap.State[b] == 0) { ap.State[b] = 1; ap.Free--; ap.ReqAtMs[b] = now; }
                    ap.ReqCount[b]++;
                    claim.Mine[b] = true;
                }
                run.Add(claim);
                bytes += ap.Length;
            }
            return run;
        }

        private void ReleaseWebRun(List<WebClaim> run)
        {
            lock (_sync)
            {
                foreach (var c in run)
                {
                    var ap = c.Piece;
                    if (!ap.Verifying) ap.WebSeed = null;
                    for (int b = 0; b < c.Mine.Length; b++)
                    {
                        if (!c.Mine[b]) continue;
                        c.Mine[b] = false;
                        if (ap.ReqCount[b] > 0) ap.ReqCount[b]--;
                        if (ap.State[b] == 1 && ap.ReqCount[b] == 0) { ap.State[b] = 0; ap.Free++; }
                    }
                }
            }
        }

        // ---------- Download ----------

        /// <summary>Splits the bytes received, in order, into the blocks of the reserved pieces.</summary>
        private sealed class WebRunSink
        {
            private readonly Swarm _swarm;
            private readonly WebSeed _seed;
            private readonly List<WebClaim> _run;
            private readonly byte[] _block;
            private int _claim, _index, _filled;

            public WebRunSink(Swarm swarm, WebSeed seed, List<WebClaim> run)
            {
                _swarm = swarm; _seed = seed; _run = run;
                _block = new byte[swarm._opt.BlockSize];
            }

            public void Write(byte[] data, int count)
            {
                int off = 0;
                while (off < count)
                {
                    var ap = _run[_claim].Piece;
                    int blockLen = Math.Min(_block.Length, ap.Length - _index * _block.Length);
                    int n = Math.Min(blockLen - _filled, count - off);
                    if (data != null) Buffer.BlockCopy(data, off, _block, _filled, n);
                    else Array.Clear(_block, _filled, n);              // padding file: zeros
                    off += n; _filled += n;
                    if (_filled < blockLen) return;
                    _swarm.AcceptWebBlock(_seed, _run[_claim], _index, _block, blockLen);
                    _filled = 0;
                    if (++_index == ap.BlockCount) { _index = 0; _claim++; }
                }
            }
        }

        private void AcceptWebBlock(WebSeed seed, WebClaim claim, int blk, byte[] data, int len)
        {
            lock (_sync)
            {
                if (_disposed) throw new WebRunAbandonedException();
                var ap = claim.Piece;
                _webMeter.Add(len);
                _downMeter.Add(len);
                ActivePiece current;
                if (!_active.TryGetValue(ap.Index, out current) || current != ap || ap.Verifying) return;    // the peers finished it first
                if (!InWindow(ap.Index) && !_win.PrebufNeeded.Contains(ap.Index)) throw new WebRunAbandonedException();
                if (claim.Mine[blk])
                {
                    claim.Mine[blk] = false;
                    if (ap.ReqCount[blk] > 0) ap.ReqCount[blk]--;
                }
                if (ap.State[blk] == 2) return;
                Buffer.BlockCopy(data, 0, ap.Data, blk * _opt.BlockSize, len);
                ap.WebSource = seed;
                BlockReceivedLocked(ap, blk, null);
            }
        }

        private async Task DownloadWebRunAsync(WebSeed seed, List<WebClaim> run, CancellationToken ct)
        {
            TorrentMeta meta = _meta;
            long pos = (long)run[0].Piece.Index * _pieceLen;
            long end = pos + run.Sum(c => (long)c.Piece.Length);
            var sink = new WebRunSink(this, seed, run);
            foreach (var f in meta.Files)
            {
                if (pos >= end) break;
                if (f.Length == 0 || f.Offset + f.Length <= pos) continue;
                long from = pos - f.Offset;
                long count = Math.Min(end, f.Offset + f.Length) - pos;
                if (f.IsPadding)              // the servers do not have it
                {
                    for (long left = count; left > 0;) { int n = (int)Math.Min(left, 1 << 20); sink.Write(null, n); left -= n; }
                }
                else await DownloadWebRangeAsync(seed, f, from, count, sink, ct).ConfigureAwait(false);
                pos += count;
            }
        }

        /// <summary>URL of a file: with several files, base + torrent name + path; with one, the base itself unless it is a folder.</summary>
        internal static Uri WebSeedUrl(string baseUrl, TorrentMeta meta, TorrentFileEntry file)
        {
            if (!meta.IsMultiFile) return new Uri(baseUrl.EndsWith("/", StringComparison.Ordinal) ? baseUrl + Uri.EscapeDataString(meta.Name) : baseUrl);
            var path = string.Join("/", file.Path.Split('/').Select(Uri.EscapeDataString));
            return new Uri(baseUrl.TrimEnd('/') + "/" + Uri.EscapeDataString(meta.Name) + "/" + path);
        }

        private async Task DownloadWebRangeAsync(WebSeed seed, TorrentFileEntry file, long from, long count, WebRunSink sink, CancellationToken ct)
        {
            Uri url;
            lock (_sync) if (!seed.Resolved.TryGetValue(file.Index, out url)) url = null;
            if (url == null) url = WebSeedUrl(seed.BaseUrl, _meta, file);

            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var stall = _opt.WebSeedStallTimeout;
                try
                {
                    for (int hop = 0; ; hop++)
                    {
                        cts.CancelAfter(stall);
                        await CheckWebSeedTargetAsync(url).ConfigureAwait(false);
                        using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                        {
                            req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(from, from + count - 1);
                            using (var resp = await WebSeedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                            {
                                int code = (int)resp.StatusCode;
                                if (code >= 300 && code < 400 && resp.Headers.Location != null)
                                {
                                    if (hop >= MaxWebRedirects) throw new IOException("too many redirects");
                                    var loc = resp.Headers.Location;
                                    url = loc.IsAbsoluteUri ? loc : new Uri(url, loc);
                                    continue;
                                }
                                var cr = resp.Content.Headers.ContentRange;
                                bool partial = code == 206 && cr != null && cr.From == from;
                                bool whole = code == 200 && from == 0;                     // a server without ranges is only good for the start of the file
                                if (!partial && !whole) throw new IOException("HTTP " + code + (code == 200 ? " without ranges" : ""));
                                lock (_sync) seed.Resolved[file.Index] = url;
                                using (var body = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                {
                                    var buf = new byte[32 * 1024];
                                    for (long left = count; left > 0;)
                                    {
                                        cts.CancelAfter(stall);
                                        int n = await body.ReadAsync(buf, 0, (int)Math.Min(buf.Length, left), cts.Token).ConfigureAwait(false);
                                        if (n <= 0) throw new IOException("the server closed the connection early");
                                        sink.Write(buf, n);
                                        left -= n;
                                    }
                                }
                                return;
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("no data in " + stall.TotalSeconds + " s"); }
            }
        }

        /// <summary>
        /// The addresses come from the torrent, which is untrusted input: without this check a malicious torrent could make the TV send requests to the router or to other
        /// devices of the home network. Only the hosts the user has configured (TrustedWebSeedHosts) may be local.
        /// </summary>
        private async Task CheckWebSeedTargetAsync(Uri url)
        {
            if (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps) throw new IOException("scheme not allowed: " + url.Scheme);
            if (_opt.TrustedWebSeedHosts.Contains(url.Host) || _opt.IsTrustedWebSeedHost != null && _opt.IsTrustedWebSeedHost(url.Host)) return;
            IPAddress ip;
            var ips = IPAddress.TryParse(url.Host.Trim('[', ']'), out ip) ? new[] { ip } : await Dns.GetHostAddressesAsync(url.Host).ConfigureAwait(false);
            foreach (var a in ips)
            {
                var v4 = a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;
                bool local = IPAddress.IsLoopback(v4) || IpClass.IsLanLike(v4) || IpClass.IsUnspecified(v4) || v4.IsIPv6LinkLocal || v4.IsIPv6SiteLocal
                    || v4.Equals(IPAddress.IPv6Any) || (v4.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && (v4.GetAddressBytes()[0] & 0xfe) == 0xfc);
                if (local) throw new IOException("web seed on the local network not allowed: " + url.Host);
            }
        }
    }
}
