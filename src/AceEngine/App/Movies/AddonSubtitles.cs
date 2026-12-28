using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Tv;
using AceEngine.Util;

namespace AceEngine.App.Movies
{
    /// <summary>
    /// The subtitles of OpenSubtitles through the public add-on of Stremio, with its open protocol: no key and no account. It only knows a title by its IMDb number. It is told that number and the
    /// fingerprint of the video, and nothing else (not the name of the file).
    /// </summary>
    public sealed class AddonSubtitles
    {
        public const string DefaultAddress = "https://opensubtitles-v3.strem.io/";
        private const string Family = ".strem.io";
        private const int MaxJson = 2 * 1024 * 1024, MaxItems = 1000, MaxKept = 20;
        private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(15);
        private static readonly Regex Deaf = new Regex(@"(?<![\p{L}\p{N}])(SDH|HI|CC)(?![\p{L}\p{N}])", RegexOptions.CultureInvariant);
        private static readonly Regex InParts = new Regex(@"(?<![\p{L}\p{N}])(cd|dis[ck])[ ._-]?\d(?![\p{L}\p{N}])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private readonly HttpClient _http;
        private readonly object _gate = new object();
        private readonly Dictionary<string, SubtitleTrack> _kept = new Dictionary<string, SubtitleTrack>();

        public AddonSubtitles(HttpClient http = null) { _http = http ?? RemoteHttp.Shared; }

        /// <param name="imdb">Of the film or of the series.</param>
        /// <param name="hash">MovieHash of the video, or null.</param>
        public async Task<List<SubtitleChoice>> SearchAsync(string imdb, int? season, int? episode, string hash, CancellationToken ct)
        {
            if (!AddonCards.IsImdb(imdb)) throw new ArgumentException("not an IMDb number");
            bool series = season.HasValue && episode.HasValue;
            var path = "subtitles/" + (series ? "series/" + imdb + ":" + season.Value.ToString(CultureInfo.InvariantCulture) + ":" + episode.Value.ToString(CultureInfo.InvariantCulture) : "movie/" + imdb)
                + (hash == null ? "" : "/videoHash=" + Uri.EscapeDataString(hash)) + ".json";
            string text;
            try { text = await RemoteHttp.GetTextAsync(_http, new Uri(DefaultAddress + path), MaxJson, HttpTimeout, 3, "application/json", ct).ConfigureAwait(false); }
            catch (Exception ex) when (OpenSubtitlesClient.IsNetwork(ex, ct)) { AceLog.Warn("movies", "subtitles add-on: " + ex.Message); throw new SubtitleException("OpenSubtitles no responde"); }
            object root;
            var items = MiniJson.TryParse(text, out root) && MiniJson.AsObject(root) != null ? MiniJson.GetArray(MiniJson.AsObject(root), "subtitles") : null;
            if (items == null) throw new SubtitleException("OpenSubtitles ha respondido algo que no se entiende");
            var res = new List<SubtitleChoice>();
            foreach (var o in items.Take(MaxItems).Select(MiniJson.AsObject).Where(o => o != null))
            {
                Uri link; long id;
                if (!Uri.TryCreate(MiniJson.GetString(o, "url") ?? "", UriKind.Absolute, out link) || !IsTheirs(link)) continue;
                if (!long.TryParse(MiniJson.GetString(o, "id"), NumberStyles.None, CultureInfo.InvariantCulture, out id) || id <= 0) continue;
                string file = RemoteResultParser.Clean(MiniJson.GetString(o, "subtitleFileName"), 150), release = RemoteResultParser.Clean(MiniJson.GetString(o, "movieReleaseName"), 150);
                if (InParts.IsMatch(file) || InParts.IsMatch(release)) continue;                      // a film cut in two files does not fit a video in one
                res.Add(new SubtitleChoice
                {
                    FileId = id, Link = link.AbsoluteUri, Language = Languages.Short(RemoteResultParser.Clean(MiniJson.GetString(o, "lang"), 10)), Release = release.Length > 0 ? release : file,
                    Exact = hash != null && MiniJson.GetString(o, "m") == "h", HearingImpaired = Deaf.IsMatch(file) || Deaf.IsMatch(release)
                });
            }
            return res;
        }

        /// <summary>Whatever the add-on says, nothing is downloaded from anywhere else.</summary>
        private static bool IsTheirs(Uri u) { return u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && u.Host.EndsWith(Family, StringComparison.OrdinalIgnoreCase); }

        public async Task<SubtitleTrack> DownloadAsync(string link, CancellationToken ct)
        {
            SubtitleTrack track;
            lock (_gate) if (_kept.TryGetValue(link, out track)) return track;
            try { track = SubtitleTrack.Parse(await RemoteHttp.GetBytesAsync(_http, new Uri(link), SubtitleTrack.MaxBytes, HttpTimeout, 3, "*/*", ct).ConfigureAwait(false)); }
            catch (FormatException) { throw new SubtitleException("El archivo de subtítulos no se entiende"); }
            catch (Exception ex) when (OpenSubtitlesClient.IsNetwork(ex, ct)) { throw new SubtitleException("No se ha podido descargar el subtítulo: " + ex.Message); }
            lock (_gate) { if (_kept.Count >= MaxKept) _kept.Clear(); _kept[link] = track; }
            return track;
        }
    }
}
