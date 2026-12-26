using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Tv;
using AceEngine.Links;
using AceEngine.Util;

namespace AceEngine.App.Movies
{
    /// <summary>
    /// The user's own server, given by its address (IP:port or URL). It speaks P!'s own small protocol, described in README.md ("Movie servers"):
    /// GET {address}/search?title=...&amp;limit=N[&amp;year=][&amp;season=][&amp;episode=] -> {"results":[{"title","year","releases":[{"magnet"|"torrent","file","quality","size"}]}]}
    /// tools/movie_server.py is a reference implementation. The answer is untrusted input: everything is bounded and what is not understood is skipped.
    /// </summary>
    public sealed class ServerMovieSource : IMovieSource
    {
        public const int MaxBytes = 2 * 1024 * 1024, MaxReleases = 50;
        private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(15);

        private readonly HttpClient _http;
        private readonly Uri _base;

        public string Name { get; private set; }

        public ServerMovieSource(string address, string name = null, HttpClient http = null)
        {
            if (!TryParseAddress(address, out _base)) throw new ArgumentException("direccion de servidor no valida: " + address);
            Name = string.IsNullOrWhiteSpace(name) ? _base.Authority : name.Trim();
            _http = http ?? RemoteHttp.Shared;
        }

        /// <summary>"192.168.1.20:8080", "peliculas.example" or "http://host/folder": without a scheme it is http. The result always ends in '/'.</summary>
        public static bool TryParseAddress(string address, out Uri uri)
        {
            uri = null;
            var a = (address ?? "").Trim();
            if (a.Length == 0 || a.Length > 2048) return false;
            if (a.IndexOf("://", StringComparison.Ordinal) < 0) a = "http://" + a;
            Uri u;
            if (!Uri.TryCreate(a, UriKind.Absolute, out u) || !RemoteHttp.IsHttp(u) || u.Host.Length == 0) return false;
            uri = new Uri(u.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/");
            return true;
        }

        public async Task<IReadOnlyList<MovieItem>> SearchAsync(MovieQuery query, int max, CancellationToken ct)
        {
            var q = "search?title=" + Uri.EscapeDataString(query.Title) + "&limit=" + max.ToString(CultureInfo.InvariantCulture)
                + Param("year", query.Year) + Param("season", query.Season) + Param("episode", query.Episode);
            var text = await RemoteHttp.GetTextAsync(_http, new Uri(_base, q), MaxBytes, HttpTimeout, 3, "application/json", ct).ConfigureAwait(false);
            return Parse(text, max);
        }

        /// <summary>The releases already come with the search.</summary>
        public Task<IReadOnlyList<MovieRelease>> GetReleasesAsync(MovieItem item, CancellationToken ct)
        {
            return Task.FromResult(item.Releases ?? new MovieRelease[0]);
        }

        private static string Param(string name, int? value)
        {
            return value.HasValue ? "&" + name + "=" + value.Value.ToString(CultureInfo.InvariantCulture) : "";
        }

        internal IReadOnlyList<MovieItem> Parse(string json, int max)
        {
            object root;
            if (!MiniJson.TryParse(json, out root)) throw new RemoteFetchException("malformed JSON");
            var o = MiniJson.AsObject(root);
            var results = o == null ? null : MiniJson.GetArray(o, "results");
            if (results == null) throw new RemoteFetchException("the JSON has no 'results' list");
            var res = new List<MovieItem>();
            foreach (var r in results)
            {
                if (res.Count >= max) break;
                var d = MiniJson.AsObject(r);
                if (d == null) continue;
                var title = RemoteResultParser.Clean(MiniJson.GetString(d, "title"), 200);
                if (title.Length == 0) continue;
                var releases = new List<MovieRelease>();
                foreach (var x in MiniJson.GetArray(d, "releases") ?? new List<object>())
                {
                    if (releases.Count >= MaxReleases) break;
                    var rel = ParseRelease(MiniJson.AsObject(x));
                    if (rel != null) releases.Add(rel);
                }
                res.Add(new MovieItem
                {
                    Id = RemoteResultParser.Clean(MiniJson.GetString(d, "id"), 200), Title = title,
                    Year = Int(d, "year", 1870, 2100), Season = Int(d, "season", 0, 1000), Episode = Int(d, "episode", 0, 10000),
                    Description = RemoteResultParser.Clean(MiniJson.GetString(d, "description"), 2000), Releases = releases
                });
            }
            return res;
        }

        private MovieRelease ParseRelease(Dictionary<string, object> d)
        {
            if (d == null) return null;
            string link = null;
            var magnet = (MiniJson.GetString(d, "magnet") ?? "").Trim();
            MagnetLink m;
            string error;
            if (magnet.Length > 0 && magnet.Length <= 8192 && MagnetLink.TryParse(magnet, out m, out error)) link = magnet;
            if (link == null)
            {
                Uri u;
                var torrent = (MiniJson.GetString(d, "torrent") ?? "").Trim();
                if (torrent.Length == 0 || torrent.Length > 2048 || !Uri.TryCreate(_base, torrent, out u) || !RemoteHttp.IsHttp(u)) return null;
                link = u.AbsoluteUri;
            }
            var file = MiniJson.GetString(d, "file");
            if (string.IsNullOrWhiteSpace(file) || file.Length > 1024) file = null;
            long? size = MiniJson.GetLong(d, "size");
            return new MovieRelease
            {
                Link = link, FilePath = file, Container = file == null ? "" : MimeTypes.GetExtension(file).ToLowerInvariant(),
                Quality = RemoteResultParser.Clean(MiniJson.GetString(d, "quality"), 16), Language = RemoteResultParser.Clean(MiniJson.GetString(d, "language"), 40),
                SizeBytes = size > 0 ? size : null, Seeds = Int(d, "seeds", 0, int.MaxValue), Source = Name
            };
        }

        private static int? Int(Dictionary<string, object> d, string key, int min, int max)
        {
            var v = MiniJson.GetLong(d, key);
            return v.HasValue && v.Value >= min && v.Value <= max ? (int)v.Value : (int?)null;
        }
    }
}
