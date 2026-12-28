using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Tv;
using AceEngine.Streaming;
using AceEngine.Util;

namespace AceEngine.App.Movies
{
    /// <summary>One subtitle of the search.</summary>
    public sealed class SubtitleChoice
    {
        public long FileId;
        /// <summary>Where it is downloaded from; empty = it is asked for with the key.</summary>
        public string Link = "";
        public string Language = "", Release = "";
        /// <summary>Somebody made or tried it with this very file: its times are right.</summary>
        public bool Exact;
        public bool HearingImpaired, Machine;
        public long Downloads;
    }

    /// <summary>The subtitles cannot be had, with the reason for the user.</summary>
    public sealed class SubtitleException : Exception { public SubtitleException(string message) : base(message) { } }

    /// <summary>
    /// opensubtitles.com (REST API v1), with the user's own key. Searching is free; each download counts against the day's quota (5 per address without an account), so what has been downloaded is
    /// kept while the app is open.
    /// </summary>
    public sealed class OpenSubtitlesClient
    {
        public const string DefaultApi = "https://api.opensubtitles.com/api/v1/";
        private const int MaxJson = 1024 * 1024, MaxKept = 20;
        private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(15);
        private readonly HttpClient _http;
        private readonly string _key;
        private readonly Uri _api;
        private readonly object _gate = new object();
        private readonly Dictionary<long, SubtitleTrack> _kept = new Dictionary<long, SubtitleTrack>();

        public OpenSubtitlesClient(string key, HttpClient http = null, string api = DefaultApi)
        {
            if (!TmdbClient.IsKey(key)) throw new ArgumentException("the OpenSubtitles key is not valid");
            _key = key; _http = http ?? RemoteHttp.Shared; _api = new Uri(api);
        }

        /// <summary>Parameters in alphabetical order and lower case, which is how the server wants them (otherwise it redirects).</summary>
        public async Task<List<SubtitleChoice>> SearchAsync(IDictionary<string, string> query, CancellationToken ct)
        {
            var q = string.Join("&", query.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + Uri.EscapeDataString(p.Value.ToLowerInvariant())));
            var o = await SendAsync(HttpMethod.Get, "subtitles?" + q, null, ct).ConfigureAwait(false);
            var res = new List<SubtitleChoice>();
            foreach (var item in (MiniJson.GetArray(o, "data") ?? new List<object>()).Take(100))
            {
                var a = MiniJson.GetObject(MiniJson.AsObject(item) ?? new Dictionary<string, object>(), "attributes");
                var files = a == null ? null : MiniJson.GetArray(a, "files");
                // a film cut in two files does not fit a video in one
                var file = files != null && files.Count == 1 ? MiniJson.AsObject(files[0]) : null;
                var id = file == null ? null : MiniJson.GetLong(file, "file_id");
                if (!id.HasValue || id.Value <= 0) continue;
                res.Add(new SubtitleChoice
                {
                    FileId = id.Value, Language = RemoteResultParser.Clean(MiniJson.GetString(a, "language"), 10).ToLowerInvariant(),
                    Release = RemoteResultParser.Clean(MiniJson.GetString(a, "release") ?? MiniJson.GetString(file, "file_name"), 150),
                    Exact = MiniJson.GetBool(a, "moviehash_match") ?? false, HearingImpaired = MiniJson.GetBool(a, "hearing_impaired") ?? false,
                    Machine = (MiniJson.GetBool(a, "ai_translated") ?? false) || (MiniJson.GetBool(a, "machine_translated") ?? false), Downloads = MiniJson.GetLong(a, "download_count") ?? 0
                });
            }
            return res;
        }

        public async Task<SubtitleTrack> DownloadAsync(long fileId, CancellationToken ct)
        {
            SubtitleTrack track;
            lock (_gate) if (_kept.TryGetValue(fileId, out track)) return track;
            var o = await SendAsync(HttpMethod.Post, "download", MiniJson.Stringify(new Dictionary<string, object> { { "file_id", fileId }, { "sub_format", "srt" } }), ct).ConfigureAwait(false);
            Uri link;
            if (!Uri.TryCreate(MiniJson.GetString(o, "link") ?? "", UriKind.Absolute, out link) || !RemoteHttp.IsHttp(link)) throw new SubtitleException("OpenSubtitles no ha dado el archivo");
            AceLog.Info("movies", "subtitle downloaded, " + (MiniJson.GetLong(o, "remaining") ?? -1) + " left today");
            // the link is another server: the key does not go there
            try { track = SubtitleTrack.Parse(await RemoteHttp.GetBytesAsync(_http, link, SubtitleTrack.MaxBytes, HttpTimeout, 3, "*/*", ct).ConfigureAwait(false)); }
            catch (FormatException) { throw new SubtitleException("El archivo de subtítulos no se entiende"); }
            catch (Exception ex) when (IsNetwork(ex, ct)) { throw new SubtitleException("No se ha podido descargar el subtítulo: " + ex.Message); }
            lock (_gate) { if (_kept.Count >= MaxKept) _kept.Clear(); _kept[fileId] = track; }
            return track;
        }

        internal static bool IsNetwork(Exception ex, CancellationToken ct) { return ex is RemoteFetchException || ex is HttpRequestException || ex is System.IO.IOException || ex is OperationCanceledException && !ct.IsCancellationRequested; }

        private async Task<Dictionary<string, object>> SendAsync(HttpMethod method, string path, string body, CancellationToken ct)
        {
            string text;
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            using (var req = new HttpRequestMessage(method, new Uri(_api, path)))
            {
                cts.CancelAfter(HttpTimeout);
                req.Headers.TryAddWithoutValidation("Api-Key", _key);
                req.Headers.TryAddWithoutValidation("User-Agent", RemoteHttp.UserAgent);
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                try
                {
                    using (var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                    {
                        int code = (int)resp.StatusCode;
                        if (code == 401 || code == 403) throw new SubtitleException("OpenSubtitles no acepta la clave (openSubtitlesKey)");
                        if (code == 406 || code == 429) throw new SubtitleException(body != null ? "Se han agotado las descargas de subtítulos de hoy" : "OpenSubtitles pide esperar un poco");
                        if (!resp.IsSuccessStatusCode) throw new SubtitleException("OpenSubtitles responde con un error (" + code + ")");
                        text = Encoding.UTF8.GetString(await HttpLimits.ReadBodyAsync(resp.Content, MaxJson, cts.Token).ConfigureAwait(false));
                    }
                }
                catch (Exception ex) when (IsNetwork(ex, ct)) { AceLog.Warn("movies", "OpenSubtitles: " + ex.Message); throw new SubtitleException("OpenSubtitles no responde"); }
            }
            object root;
            var o = MiniJson.TryParse(text, out root) ? MiniJson.AsObject(root) : null;
            if (o == null) throw new SubtitleException("OpenSubtitles ha respondido algo que no se entiende");
            return o;
        }
    }

    /// <summary>
    /// The fingerprint OpenSubtitles knows video files by: the size plus the sum, as 64-bit little-endian numbers, of the first and the last 64 KiB. Not the hash of the torrent.
    /// </summary>
    public static class MovieHash
    {
        private const int Chunk = 64 * 1024;

        /// <summary>
        /// null if the file is too small. Started together with the film, it takes both ends as they arrive for the player (the engine downloads them first) and does not ask for anything itself;
        /// if they never come it does not end until it is cancelled.
        /// </summary>
        public static async Task<string> ComputeAsync(IStreamSession video, CancellationToken ct)
        {
            var ready = video as ISessionReadiness;
            if (ready != null) await ready.WaitUntilReadyAsync(ct).ConfigureAwait(false);
            long size = video.Length ?? 0;
            if (size < 2 * Chunk) return null;
            ulong sum = (ulong)size;
            foreach (long at in new[] { 0, size - Chunk })
            {
                var buf = new byte[Chunk];
                var quiet = video as IQuietReads;
                using (var reader = quiet != null ? quiet.OpenQuietReader(at) : await video.OpenReaderAsync(at, ct).ConfigureAwait(false))
                    for (int n = 0; n < Chunk; )
                    {
                        int got = await reader.ReadAsync(buf, n, Chunk - n, ct).ConfigureAwait(false);
                        if (got <= 0) return null;
                        n += got;
                    }
                unchecked { for (int i = 0; i < Chunk; i += 8) for (int b = 0; b < 8; b++) sum += (ulong)buf[i + b] << (8 * b); }
            }
            return sum.ToString("x16", CultureInfo.InvariantCulture);
        }
    }
}
