using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Tv;
using AceEngine.Util;

namespace AceEngine.App.Movies
{
    /// <summary>Who knows which films and series exist: the rows of the catalogue, the search among all of them and the card of each one.</summary>
    public interface ICardSource
    {
        /// <summary>Whose data they are, as their owners ask to be said in the interface.</summary>
        string Notice { get; }
        Task<IReadOnlyList<CatalogRow>> RowsAsync(CancellationToken ct);
        /// <summary>A page of a row (the first is 1). Empty = there are no more. Throws if it cannot be had, like the rest.</summary>
        Task<IReadOnlyList<MovieInfo>> PageAsync(CatalogRow row, int page, CancellationToken ct);
        Task<IReadOnlyList<MovieInfo>> SearchAsync(string title, int? year, bool series, CancellationToken ct);
        /// <summary>The card that is surely this title, or null: a missing poster is better than somebody else's.</summary>
        Task<MovieInfo> FindAsync(string title, int? year, bool series, CancellationToken ct);
        /// <summary>The other name that the servers may keep it under, or empty.</summary>
        Task<string> OriginalTitleAsync(MovieInfo info, CancellationToken ct);
        /// <summary>The language it was made in ("en"), or empty.</summary>
        Task<string> OriginalLanguageAsync(MovieInfo info, CancellationToken ct);
        /// <summary>Its names in the languages of other servers (Latin American Spanish, Portuguese, English): the ones that are known.</summary>
        Task<IReadOnlyList<string>> OtherTitlesAsync(MovieInfo info, CancellationToken ct);
        /// <summary>The same card with the running time, the genres, the platforms and, in a series, its seasons.</summary>
        Task<MovieInfo> GetDetailsAsync(MovieInfo info, CancellationToken ct);
        Task<IReadOnlyList<EpisodeInfo>> GetEpisodesAsync(MovieInfo series, int season, CancellationToken ct);
        Task<byte[]> GetImageAsync(string path, MovieImage kind, CancellationToken ct);
    }

    /// <summary>The card of a film or series, in Spanish.</summary>
    public sealed class MovieInfo
    {
        /// <summary>TMDB's number; 0 = it is not known.</summary>
        public long Id;
        /// <summary>"tt0111161", or empty if it is not known.</summary>
        public string ImdbId = "";
        public bool IsSeries;
        public string Title = "", OriginalTitle = "", Overview = "";
        /// <summary>The language it was made in ("en"), or empty if it is not known.</summary>
        public string OriginalLanguage = "";
        public int? Year;
        /// <summary>0..10; 0 = nobody has voted.</summary>
        public double Rating;
        /// <summary>Paths of the pictures for IMovieService.GetImageAsync; empty if there is none.</summary>
        public string PosterPath = "", BackdropPath = "";
        /// <summary>Only after GetDetailsAsync.</summary>
        public int RuntimeMinutes;
        public string[] Genres = new string[0];
        /// <summary>The platforms that have it in their subscription, according to JustWatch.</summary>
        public string[] Platforms = new string[0];
        /// <summary>Of a series: the number of each season and how many episodes it has.</summary>
        public KeyValuePair<int, int>[] Seasons = new KeyValuePair<int, int>[0];

        internal MovieInfo Copy() { return (MovieInfo)MemberwiseClone(); }
    }

    public sealed class EpisodeInfo
    {
        public int Season, Number, RuntimeMinutes;
        public string Title = "", Overview = "";
    }

    /// <summary>
    /// Posters, synopses and ratings straight from The Movie Database, for whoever has a key and prefers it to AddonCards. This product uses the TMDB API but is not endorsed or certified by TMDB (that notice is shown in the
    /// interface, as their terms ask). The key goes only to api.themoviedb.org, never to the image server nor to the log.
    /// </summary>
    public sealed class TmdbClient : ICardSource
    {
        public const string Notice = "Este producto usa la API de TMDB, pero no está avalado ni certificado por TMDB.";
        public const string PlatformsNotice = "Los datos de las plataformas son de JustWatch.";
        public const string DefaultApi = "https://api.themoviedb.org/3/", DefaultImages = "https://image.tmdb.org/t/p/";
        private const string Language = "es-ES";
        private const int MaxJson = 1024 * 1024, MaxCached = 200;
        public const int MaxImage = 2 * 1024 * 1024;
        private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(10), ListAge = TimeSpan.FromHours(1);

        private readonly HttpClient _http;
        private readonly string _key;
        private readonly Uri _api, _images;
        private readonly SemaphoreSlim _slots = new SemaphoreSlim(4);                     // TMDB limits the rate: a screen of results does not fire all its requests at once
        private readonly object _gate = new object();
        private readonly Dictionary<string, List<MovieInfo>> _cache = new Dictionary<string, List<MovieInfo>>(StringComparer.Ordinal);
        private readonly Dictionary<string, KeyValuePair<DateTime, IReadOnlyList<MovieInfo>>> _lists = new Dictionary<string, KeyValuePair<DateTime, IReadOnlyList<MovieInfo>>>(StringComparer.Ordinal);

        public TmdbClient(string key, HttpClient http = null, string api = DefaultApi, string images = DefaultImages)
        {
            if (!IsKey(key)) throw new ArgumentException("the TMDB key is not valid");
            _key = key; _http = http ?? RemoteHttp.Shared; _api = new Uri(api); _images = new Uri(images);
        }

        /// <summary>An API key (32 hex) or a read access token (a long JWT).</summary>
        public static bool IsKey(string s)
        {
            return s != null && s.Length >= 16 && s.Length <= 1024 && s.All(c => c < 128 && (char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_'));
        }

        /// <summary>null if the configuration has no key.</summary>
        public static TmdbClient FromConfig(AppConfig cfg) { return cfg.TmdbKey.Length == 0 ? null : new TmdbClient(cfg.TmdbKey); }

        public async Task<IReadOnlyList<MovieInfo>> SearchAsync(string title, int? year, bool series, CancellationToken ct)
        {
            var key = MovieText.Key(title);
            if (key.Length == 0) return new MovieInfo[0];
            key += "|" + year + "|" + series;
            List<MovieInfo> list;
            lock (_gate) if (_cache.TryGetValue(key, out list)) return list;
            int ignored;
            var q = (series ? "search/tv" : "search/movie") + "?include_adult=false&query=" + Uri.EscapeDataString(MovieText.SplitYear(title, out ignored));
            if (year.HasValue && !series) q += "&year=" + year.Value.ToString(CultureInfo.InvariantCulture);
            var o = await GetAsync(q, ct).ConfigureAwait(false);
            list = (MiniJson.GetArray(o, "results") ?? new List<object>()).Take(20).Select(r => Parse(MiniJson.AsObject(r), series)).Where(m => m != null).ToList();
            lock (_gate) { if (_cache.Count >= MaxCached) _cache.Clear(); _cache[key] = list; }
            return list;
        }

        string ICardSource.Notice { get { return Notice + " " + PlatformsNotice; } }

        private List<KeyValuePair<string, long>> _platforms;

        public async Task<IReadOnlyList<CatalogRow>> RowsAsync(CancellationToken ct)
        {
            try { if (_platforms == null) _platforms = await PlatformsAsync(MovieCatalog.Region, ct).ConfigureAwait(false); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { AceLog.Info("movies", "TMDB, platforms: " + ex.Message); }                     // the other rows do not need them
            return MovieCatalog.Rows(_platforms ?? new List<KeyValuePair<string, long>>());
        }

        public Task<IReadOnlyList<MovieInfo>> PageAsync(CatalogRow row, int page, CancellationToken ct)
        {
            if (row.Both != null) return ListAsync(row.Both, null, page, ct);
            return MovieCatalog.AlternateAsync(row.Films == null ? null : ListAsync(row.Films, false, page, ct), row.Series == null ? null : ListAsync(row.Series, true, page, ct));
        }

        public Task<string> OriginalTitleAsync(MovieInfo info, CancellationToken ct) { return Task.FromResult(info.OriginalTitle); }
        public Task<string> OriginalLanguageAsync(MovieInfo info, CancellationToken ct) { return Task.FromResult(info.OriginalLanguage); }

        public async Task<IReadOnlyList<string>> OtherTitlesAsync(MovieInfo info, CancellationToken ct)
        {
            if (info.Id <= 0) return new string[0];
            var o = await GetAsync((info.IsSeries ? "tv/" : "movie/") + info.Id.ToString(CultureInfo.InvariantCulture) + "/translations?", ct).ConfigureAwait(false);
            var names = (MiniJson.GetArray(o, "translations") ?? new List<object>()).Select(MiniJson.AsObject).Where(d => d != null).ToLookup(d => MiniJson.GetString(d, "iso_639_1") + "-" + MiniJson.GetString(d, "iso_3166_1"), d =>
            {
                var data = MiniJson.GetObject(d, "data");
                return data == null ? "" : MovieText.Plain(RemoteResultParser.Clean(MiniJson.GetString(data, info.IsSeries ? "name" : "title"), 200));      // empty when it is the original one
            });
            return MovieCatalog.OtherLanguages.SelectMany(l => names[l].Take(1)).Where(n => n.Length > 0).ToList();
        }

        Task<byte[]> ICardSource.GetImageAsync(string path, MovieImage kind, CancellationToken ct) { return GetImageAsync(path, kind == MovieImage.Poster ? "w342" : "w1280", ct); }

        public async Task<MovieInfo> FindAsync(string title, int? year, bool series, CancellationToken ct)
        {
            var found = Match(await SearchAsync(title, year, series, ct).ConfigureAwait(false), title, year);
            // the year of a file is often that of another release: without it, but only accepting the next or the previous one
            if (found == null && year.HasValue && !series) found = Match(await SearchAsync(title, null, false, ct).ConfigureAwait(false), title, year);
            return found;
        }

        internal static MovieInfo Match(IEnumerable<MovieInfo> list, string title, int? year)
        {
            var wanted = MovieText.Key(title);
            var near = list.Where(m => !year.HasValue || m.IsSeries || m.Year.HasValue && Math.Abs(m.Year.Value - year.Value) <= 1).ToList();
            return near.FirstOrDefault(m => MovieText.Key(m.Title) == wanted || MovieText.Key(m.OriginalTitle) == wanted)
                // "Nosferatu: A Symphony of Horror" is "Nosferatu" of the same year
                ?? near.FirstOrDefault(m => year.HasValue && m.Year == year && (Starts(wanted, MovieText.Key(m.Title)) || Starts(wanted, MovieText.Key(m.OriginalTitle))));
        }

        private static bool Starts(string a, string b)
        {
            return b.Length > 0 && (a.StartsWith(b + " ", StringComparison.Ordinal) || b.StartsWith(a + " ", StringComparison.Ordinal));
        }

        /// <summary>A page of a list of TMDB, without the titles that have no poster. pathAndQuery ends in '?' or in a parameter; series = null when the list mixes films and series.</summary>
        internal async Task<IReadOnlyList<MovieInfo>> ListAsync(string pathAndQuery, bool? series, int page, CancellationToken ct)
        {
            var q = pathAndQuery + (pathAndQuery.EndsWith("?", StringComparison.Ordinal) ? "" : "&") + "page=" + page.ToString(CultureInfo.InvariantCulture);
            KeyValuePair<DateTime, IReadOnlyList<MovieInfo>> kept;
            lock (_gate) if (_lists.TryGetValue(q, out kept) && DateTime.UtcNow - kept.Key < ListAge) return kept.Value;
            var o = await GetAsync(q, ct).ConfigureAwait(false);
            var list = new List<MovieInfo>();
            foreach (var d in (MiniJson.GetArray(o, "results") ?? new List<object>()).Take(40).Select(MiniJson.AsObject))
            {
                if (d == null) continue;
                var type = MiniJson.GetString(d, "media_type");
                if (series == null && type != "movie" && type != "tv") continue;                      // people, too
                var m = Parse(d, series ?? type == "tv");
                if (m != null && m.PosterPath.Length > 0) list.Add(m);
            }
            lock (_gate) { if (_lists.Count >= MaxCached) _lists.Clear(); _lists[q] = new KeyValuePair<DateTime, IReadOnlyList<MovieInfo>>(DateTime.UtcNow, list); }
            return list;
        }

        /// <summary>The platforms with films in a country: name and id. The same name may be there once for each country ("Amazon Prime Video" is 9 in some and 119 in others): only that one's.</summary>
        internal async Task<List<KeyValuePair<string, long>>> PlatformsAsync(string region, CancellationToken ct)
        {
            var o = await GetAsync("watch/providers/movie?watch_region=" + region, ct).ConfigureAwait(false);
            return (MiniJson.GetArray(o, "results") ?? new List<object>()).Select(MiniJson.AsObject).Where(d => d != null)
                .Where(d => { var countries = MiniJson.GetObject(d, "display_priorities"); return countries == null || countries.Count == 0 || countries.ContainsKey(region); })
                .Select(d => new KeyValuePair<string, long>(MiniJson.GetString(d, "provider_name") ?? "", MiniJson.GetLong(d, "provider_id") ?? 0)).Where(p => p.Key.Length > 0 && p.Value > 0).ToList();
        }

        public async Task<IReadOnlyList<EpisodeInfo>> GetEpisodesAsync(MovieInfo series, int season, CancellationToken ct)
        {
            var o = await GetAsync("tv/" + series.Id.ToString(CultureInfo.InvariantCulture) + "/season/" + season.ToString(CultureInfo.InvariantCulture) + "?", ct).ConfigureAwait(false);
            return (MiniJson.GetArray(o, "episodes") ?? new List<object>()).Select(MiniJson.AsObject).Where(d => d != null).Select(d => new EpisodeInfo
            {
                Season = season, Number = Small(d, "episode_number"), RuntimeMinutes = Small(d, "runtime"),
                Title = MovieText.Plain(RemoteResultParser.Clean(MiniJson.GetString(d, "name"), 200)), Overview = MovieText.Plain(RemoteResultParser.Clean(MiniJson.GetString(d, "overview"), 2000))
            }).Where(e => e.Number > 0).Take(1000).ToList();
        }

        /// <summary>A number that is reasonable for minutes and episodes, or 0.</summary>
        private static int Small(Dictionary<string, object> d, string key) { var n = MiniJson.GetLong(d, key) ?? 0; return n > 0 && n < 6000 ? (int)n : 0; }

        public async Task<MovieInfo> GetDetailsAsync(MovieInfo info, CancellationToken ct)
        {
            var o = await GetAsync((info.IsSeries ? "tv/" : "movie/") + info.Id.ToString(CultureInfo.InvariantCulture) + "?append_to_response=watch/providers", ct).ConfigureAwait(false);
            var full = Parse(o, info.IsSeries);
            if (full == null) return info;
            full.RuntimeMinutes = Small(o, "runtime");
            var where = MiniJson.GetObject(o, "watch/providers");
            where = where == null ? null : MiniJson.GetObject(where, "results");
            where = where == null ? null : MiniJson.GetObject(where, MovieCatalog.Region);
            if (where != null) full.Platforms = Names(MiniJson.GetArray(where, "flatrate"), "provider_name", 6);
            // season 0 are the extras
            full.Seasons = (MiniJson.GetArray(o, "seasons") ?? new List<object>()).Select(MiniJson.AsObject).Where(s => s != null)
                .Select(s => new KeyValuePair<int, int>(Small(s, "season_number"), Small(s, "episode_count"))).Where(s => s.Key > 0 && s.Value > 0).Take(100).ToArray();
            full.Genres = Names(MiniJson.GetArray(o, "genres"), "name", 4).Select(MovieCatalog.GenreName).ToArray();
            return full;
        }

        private static string[] Names(List<object> list, string key, int max)
        {
            return (list ?? new List<object>()).Select(MiniJson.AsObject).Where(g => g != null).Select(g => RemoteResultParser.Clean(MiniJson.GetString(g, key), 40)).Where(g => g.Length > 0).Take(max).ToArray();
        }

        /// <summary>A picture: path as it came in a card, size "w342", "w780"...</summary>
        public async Task<byte[]> GetImageAsync(string path, string size, CancellationToken ct)
        {
            if (!IsImagePath(path)) throw new ArgumentException("the picture path is not valid");
            await _slots.WaitAsync(ct).ConfigureAwait(false);
            try { return await RemoteHttp.GetBytesAsync(_http, new Uri(_images, size + path), MaxImage, HttpTimeout, 1, "image/*", ct).ConfigureAwait(false); }
            finally { _slots.Release(); }
        }

        private async Task<Dictionary<string, object>> GetAsync(string pathAndQuery, CancellationToken ct)
        {
            bool token = _key.IndexOf('.') >= 0;                                          // a read access token goes in the header; an API key, in the address
            var uri = new Uri(_api, pathAndQuery + (pathAndQuery.EndsWith("?", StringComparison.Ordinal) ? "" : "&") + "language=" + Language + (token ? "" : "&api_key=" + _key));
            await _slots.WaitAsync(ct).ConfigureAwait(false);
            string text;
            try { text = await RemoteHttp.GetTextAsync(_http, uri, MaxJson, HttpTimeout, 0, "application/json", ct, token ? _key : null).ConfigureAwait(false); }
            finally { _slots.Release(); }
            object root;
            var o = MiniJson.TryParse(text, out root) ? MiniJson.AsObject(root) : null;
            if (o == null) throw new RemoteFetchException("malformed JSON");
            return o;
        }

        private static MovieInfo Parse(Dictionary<string, object> d, bool series)
        {
            if (d == null) return null;
            long id = MiniJson.GetLong(d, "id") ?? 0;
            var m = new MovieInfo
            {
                Id = id, IsSeries = series,
                Title = MovieText.Plain(RemoteResultParser.Clean(MiniJson.GetString(d, series ? "name" : "title"), 200)),
                OriginalTitle = RemoteResultParser.Clean(MiniJson.GetString(d, series ? "original_name" : "original_title"), 200),
                Overview = MovieText.Plain(RemoteResultParser.Clean(MiniJson.GetString(d, "overview"), 2000)), OriginalLanguage = LanguageOf(MiniJson.GetString(d, "original_language")),
                PosterPath = ImagePath(d, "poster_path"), BackdropPath = ImagePath(d, "backdrop_path")
            };
            if (id <= 0 || m.Title.Length == 0) return null;
            var date = MiniJson.GetString(d, series ? "first_air_date" : "release_date") ?? "";
            int year;
            if (date.Length >= 4 && int.TryParse(date.Substring(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out year) && year > 1800) m.Year = year;
            object vote;
            if (d.TryGetValue("vote_average", out vote) && (vote is double || vote is long)) m.Rating = Math.Max(0, Math.Min(10, Convert.ToDouble(vote, CultureInfo.InvariantCulture)));
            return m;
        }

        /// <summary>TMDB calls Chinese "cn" when it is Cantonese.</summary>
        private static string LanguageOf(string code) { code = Languages.Short(code); return code == "cn" ? "zh" : code == "xx" || code.Length != 2 ? "" : code; }

        private static string ImagePath(Dictionary<string, object> d, string key) { var p = MiniJson.GetString(d, key); return IsImagePath(p) ? p : ""; }

        /// <summary>"/abc123.jpg": one name, nothing that could lead anywhere else.</summary>
        internal static bool IsImagePath(string p)
        {
            return p != null && p.Length > 1 && p.Length <= 128 && p[0] == '/' && p.IndexOf("..", StringComparison.Ordinal) < 0
                && p.Skip(1).All(c => c < 128 && (char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_'));
        }
    }
}
