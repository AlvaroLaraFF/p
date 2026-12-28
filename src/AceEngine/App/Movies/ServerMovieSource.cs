using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
        private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(15), IpTimeout = TimeSpan.FromSeconds(6);

        private readonly HttpClient _http;
        private readonly Uri _base;
        private readonly string _param;
        private readonly IReadOnlyList<string> _ips;

        public string Name { get; private set; }
        /// <summary>Where it is searched, without the query.</summary>
        public Uri Address { get; private set; }

        /// <param name="path">Where the server has its search, and param the name of its title: a directory can say others (ServerDirectory).</param>
        /// <param name="ips">IPs of the server: it is searched in all of them and what they have is put together. null = by its address.</param>
        public ServerMovieSource(string address, string name = null, HttpClient http = null, string path = "search", string param = "title", IReadOnlyList<string> ips = null)
        {
            if (!TryParseAddress(address, out _base)) throw new ArgumentException("direccion de servidor no valida: " + address);
            Name = string.IsNullOrWhiteSpace(name) ? _base.Authority : name.Trim();
            Address = new Uri(_base, path);
            _param = param;
            _ips = ips ?? new string[0];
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
            var q = "?" + _param + "=" + Uri.EscapeDataString(query.Title) + "&limit=" + max.ToString(CultureInfo.InvariantCulture)
                + Param("year", query.Year) + Param("season", query.Season) + Param("episode", query.Episode);
            // with several IPs, one that hangs has to give up before the deadline of the search (8 s), which would lose what the others said
            var answers = await RemoteHttp.GetFromEachAsync(_http, new Uri(Address, q), _ips, t => Parse(t, max), MaxBytes, _ips.Count > 0 ? IpTimeout : HttpTimeout, 3, "application/json", ct).ConfigureAwait(false);
            return answers.Count == 1 ? answers[0] : Merge(answers.SelectMany(a => a));
        }

        /// <summary>The same title in several IPs is one, with the releases of all of them.</summary>
        private static IReadOnlyList<MovieItem> Merge(IEnumerable<MovieItem> items)
        {
            return items.GroupBy(i => MovieText.Key(i.Title) + "|" + i.Year + "|" + i.Season + "|" + i.Episode).Select(g =>
            {
                var first = g.First();
                first.Releases = g.SelectMany(i => i.Releases).GroupBy(r => r.Link + "|" + r.FilePath).Select(r => r.First()).ToList();
                return first;
            }).ToList();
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
            string link = null, name = null;
            var magnet = (MiniJson.GetString(d, "magnet") ?? "").Trim();
            MagnetLink m;
            string error;
            if (magnet.Length > 0 && magnet.Length <= 8192 && MagnetLink.TryParse(magnet, out m, out error)) { link = magnet; name = m.DisplayName; }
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
            var quality = RemoteResultParser.Clean(MiniJson.GetString(d, "quality"), 16);
            if (quality.Length == 0) quality = MovieText.QualityFromName(file);
            if (quality.Length == 0) quality = MovieText.QualityFromName(name ?? link);
            return new MovieRelease
            {
                Link = link, FilePath = file, Container = file == null ? "" : MimeTypes.GetExtension(file).ToLowerInvariant(),
                Quality = quality, Language = RemoteResultParser.Clean(MiniJson.GetString(d, "language"), 40),
                SizeBytes = size > 0 ? size : null, Seeds = Int(d, "seeds", 0, int.MaxValue), Source = Name, Traits = ReleaseTraits.In(file == null ? null : file.Substring(file.LastIndexOf('/') + 1), name)
            };
        }

        private static int? Int(Dictionary<string, object> d, string key, int min, int max)
        {
            var v = MiniJson.GetLong(d, key);
            return v.HasValue && v.Value >= min && v.Value <= max ? (int)v.Value : (int?)null;
        }
    }
}
