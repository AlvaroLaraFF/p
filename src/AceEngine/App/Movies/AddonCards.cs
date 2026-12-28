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
    /// The cards without any key or account: public add-ons of Stremio, which publish their catalogues for whatever program speaks its open protocol (catalog/TYPE/ID/EXTRA.json and
    /// meta/TYPE/ID.json). Only catalogues and cards are asked for, never streams:
    ///   - "The Movie Database Addon" (github.com/mrcanelas/tmdb-addon): all of TMDB in Spanish. Several people keep a copy of it running: if one is slow or down, the next one is asked.
    ///   - "TMDB Streaming ES": what each platform has in Spain.
    ///   - Cinemeta, Stremio's own: IMDb's titles, in English. The name of a film for the servers that keep it under that one, and the last resort for the rest.
    /// </summary>
    public sealed class AddonCards : ICardSource
    {
        private const string InSpanish = "/%7B%22language%22%3A%22es-ES%22%7D/", InSpain = "/%7B%22language%22%3A%22es-ES%22%2C%22strictRegionFilter%22%3A%22true%22%7D/";
        private static readonly string[] Copies = { "https://tmdb.elfhosted.com", "https://tmdb.watcher6.de5.net", "https://tmdb-stable.creepso.com" };
        private const string Platforms = "https://tmdb-streaming-services.orkestr.run/api/stremio/", Cinemeta = "https://v3-cinemeta.strem.io/";
        private const string TmdbImages = "https://image.tmdb.org/t/p/", CinemetaImages = "https://images.metahub.space/";
        /// <summary>A picture path that is Cinemeta's: it goes before the IMDb number.</summary>
        private const string CinemetaPicture = "imdb:";
        private const int MaxJson = 4 * 1024 * 1024, MaxCached = 200, MaxEpisodes = 5000;
        private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(12), Age = TimeSpan.FromHours(3);
        private static readonly Regex Time = new Regex(@"^\s*(?:([0-9]{1,2})\s*h)?\s*(?:([0-9]{1,4})\s*min)?", RegexOptions.CultureInvariant);

        private enum From { Tmdb, TmdbInSpain, Platforms, Cinemeta }

        /// <summary>A catalogue of one of the add-ons.</summary>
        private struct Place { public From From; public string Id, Extra; }

        private sealed class Row { public string Id, Title; public Place[] Films, Series; }

        private static Place Tmdb(string id, string extra = "") { return new Place { From = From.Tmdb, Id = id, Extra = extra }; }
        private static Place Spain(string id) { return new Place { From = From.Platforms, Id = id, Extra = "" }; }
        private static Place World(string extra = "") { return new Place { From = From.Cinemeta, Id = "top", Extra = extra }; }

        private static Row Platform(string title, string id, string tmdb = null)
        {
            Func<string, Place[]> places = kind => tmdb == null ? new[] { Spain(id + kind) } : new[] { Spain(id + kind), new Place { From = From.TmdbInSpain, Id = "streaming." + tmdb, Extra = "" } };
            return new Row { Id = "platform:" + id, Title = title, Films = places("-movies"), Series = places("-series") };
        }

        private static Row Genre(string title, string spanish, string english)
        {
            return new Row { Id = "genre:" + english, Title = title, Films = new[] { Tmdb("tmdb.top", "genre=" + Uri.EscapeDataString(spanish)), World("genre=" + english) } };
        }

        /// <summary>Where each row comes from: the first place, and the ones asked if it does not answer.</summary>
        private static readonly Row[] Rows =
        {
            new Row { Id = "trending", Title = "Lo más visitado de la semana", Films = new[] { Tmdb("tmdb.trending", "genre=Week"), World() }, Series = new[] { Tmdb("tmdb.trending", "genre=Week"), World() } },
            new Row { Id = "films", Title = "Películas populares", Films = new[] { Tmdb("tmdb.top"), Spain("popular-es"), World() } },
            new Row { Id = "series", Title = "Series populares", Series = new[] { Spain("popular-es"), World() } },
            new Row { Id = "new", Title = "Estrenos del último mes", Films = new[] { Tmdb("tmdb.latest") } },
            Platform("Netflix", "netflix", "nfx"), Platform("Prime Video", "prime"), Platform("Disney+", "disney", "dnp"), Platform("HBO Max", "max", "hbm"), Platform("Apple TV", "appletv", "atp"),
            Platform("Movistar Plus+", "movistar"), Platform("SkyShowtime", "skyshowtime", "sst"), Platform("Filmin", "filmin"), Platform("RTVE Play", "rtve"), Platform("FlixOlé", "flixole"),
            new Row { Id = "spanish", Title = "Cine en español", Films = new[] { Spain("peliculas-es") } },
            Genre("Acción", "Acción", "Action"), Genre("Comedia", "Comedia", "Comedy"), Genre("Suspense", "Suspense", "Thriller"), Genre("Ciencia ficción", "Ciencia ficción", "Sci-Fi"),
            Genre("Terror", "Terror", "Horror"), Genre("Drama", "Drama", "Drama"), Genre("Animación", "Animación", "Animation"), Genre("Documentales", "Documental", "Documentary")
        };

        private readonly HttpClient _http;
        private readonly TimeSpan _patience;
        private readonly SemaphoreSlim _slots = new SemaphoreSlim(6), _imageSlots = new SemaphoreSlim(6);
        /// <summary>The copy that answered last: it is the first one asked.</summary>
        private volatile int _copy;

        /// <param name="patience">How long an add-on is waited for before asking the next one too.</param>
        public AddonCards(HttpClient http = null, TimeSpan? patience = null) { _http = http ?? RemoteHttp.Shared; _patience = patience ?? TimeSpan.FromSeconds(3); }

        public string Notice { get { return "Fichas e imágenes de TMDB, sin su aval ni certificación, a través de complementos abiertos de Stremio. Los datos de las plataformas son de JustWatch."; } }

        // ---------------------------------------------------------------- the catalogue
        public Task<IReadOnlyList<CatalogRow>> RowsAsync(CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyList<CatalogRow>>(Rows.Select(r => new CatalogRow { Id = r.Id, Title = r.Title }).ToList());
        }

        public async Task<IReadOnlyList<MovieInfo>> PageAsync(CatalogRow row, int page, CancellationToken ct)
        {
            var def = Rows.First(r => r.Id == row.Id);
            var list = await MovieCatalog.AlternateAsync(def.Films == null ? null : ListAsync(def.Films, false, page, ct), def.Series == null ? null : ListAsync(def.Series, true, page, ct)).ConfigureAwait(false);
            if (def.Id.StartsWith("platform:", StringComparison.Ordinal)) list = list.Select(m => { m = m.Copy(); m.Platforms = new[] { def.Title }; return m; }).ToList();
            return list;
        }

        private Task<IReadOnlyList<MovieInfo>> ListAsync(Place[] places, bool series, int page, CancellationToken ct)
        {
            return TitlesAsync(places.SelectMany(p =>
            {
                int skip = (page - 1) * (p.From == From.Cinemeta ? 50 : 20);                       // what each one gives at a time
                var extra = string.Join("&", new[] { p.Extra, skip > 0 ? "skip=" + skip.ToString(CultureInfo.InvariantCulture) : "" }.Where(x => x.Length > 0));
                return Addresses(p.From, "catalog/" + Type(series) + "/" + p.Id + (extra.Length > 0 ? "/" + extra : "") + ".json");
            }).ToList(), series, true, ct);
        }

        private static string Type(bool series) { return series ? "series" : "movie"; }

        private IEnumerable<string> Addresses(From from, string path)
        {
            if (from == From.Platforms) return new[] { Platforms + path };
            if (from == From.Cinemeta) return new[] { Cinemeta + path };
            int first = _copy;
            return Enumerable.Range(0, Copies.Length).Select(i => Copies[(first + i) % Copies.Length] + (from == From.Tmdb ? InSpanish : InSpain) + path);
        }

        // ---------------------------------------------------------------- the search
        public Task<IReadOnlyList<MovieInfo>> SearchAsync(string title, int? year, bool series, CancellationToken ct)
        {
            int ignored;
            var text = MovieText.SplitYear(title ?? "", out ignored).Trim();
            if (MovieText.Key(text).Length == 0) return Task.FromResult<IReadOnlyList<MovieInfo>>(new MovieInfo[0]);
            var search = "/search=" + Uri.EscapeDataString(text) + ".json";
            return TitlesAsync(Addresses(From.Tmdb, "catalog/" + Type(series) + "/tmdb.search" + search).Concat(Addresses(From.Cinemeta, "catalog/" + Type(series) + "/top" + search)).ToList(), series, false, ct);
        }

        public async Task<MovieInfo> FindAsync(string title, int? year, bool series, CancellationToken ct)
        {
            var list = await SearchAsync(title, year, series, ct).ConfigureAwait(false);
            var found = TmdbClient.Match(list, title, year);
            if (found != null) return found;
            // the add-on answers with the Spanish names: the first ones may be this title, written in English
            foreach (var m in list.Where(m => !year.HasValue || series || m.Year.HasValue && Math.Abs(m.Year.Value - year.Value) <= 1).Take(2))
            {
                var named = m.Copy();
                named.OriginalTitle = await OriginalTitleAsync(m, ct).ConfigureAwait(false);
                if (TmdbClient.Match(new[] { named }, title, year) != null) return named;
            }
            return null;
        }

        /// <summary>The name of a title in English, which is Cinemeta's, or empty.</summary>
        public async Task<string> OriginalTitleAsync(MovieInfo info, CancellationToken ct)
        {
            if (info.OriginalTitle.Length > 0) return info.OriginalTitle;
            var imdb = info.ImdbId.Length > 0 || info.Id <= 0 ? info.ImdbId : (await CardAsync(info, ct).ConfigureAwait(false)).Info.ImdbId;
            if (imdb.Length == 0) return "";
            return (await CardAsync(new MovieInfo { ImdbId = imdb, IsSeries = info.IsSeries }, ct, true).ConfigureAwait(false)).Info.Title;
        }

        /// <summary>By the country it was made in, which Cinemeta says.</summary>
        public async Task<string> OriginalLanguageAsync(MovieInfo info, CancellationToken ct)
        {
            if (info.OriginalLanguage.Length > 0) return info.OriginalLanguage;
            var card = (await CardAsync(info, ct).ConfigureAwait(false)).Info;
            if (card.OriginalLanguage.Length > 0 || card.ImdbId.Length == 0) return card.OriginalLanguage;
            return (await CardAsync(new MovieInfo { ImdbId = card.ImdbId, IsSeries = info.IsSeries }, ct, true).ConfigureAwait(false)).Info.OriginalLanguage;
        }

        public async Task<IReadOnlyList<string>> OtherTitlesAsync(MovieInfo info, CancellationToken ct)
        {
            if (info.Id <= 0) return new string[0];
            return (await Task.WhenAll(MovieCatalog.OtherLanguages.Select(l => NameInAsync(info, l, ct))).ConfigureAwait(false)).Where(n => n.Length > 0).ToList();
        }

        private async Task<string> NameInAsync(MovieInfo info, string language, CancellationToken ct)
        {
            var path = "meta/" + Type(info.IsSeries) + "/tmdb:" + info.Id.ToString(CultureInfo.InvariantCulture) + ".json";
            int first = _copy;
            var urls = Enumerable.Range(0, Copies.Length).Select(i => Copies[(first + i) % Copies.Length] + InSpanish.Replace("es-ES", language) + path).ToList();
            try
            {
                return (await CachedAsync(_cards, language + ":" + path, () => FirstAsync(urls, o =>
                {
                    var d = MiniJson.GetObject(o, "meta");
                    var named = d == null ? null : Parse(d, info.IsSeries);
                    if (named == null) throw new RemoteFetchException("no card");
                    return new Card { Info = named, Episodes = new List<EpisodeInfo>() };
                }, ct)).ConfigureAwait(false)).Info.Title;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && (ex is HttpRequestException || ex is RemoteFetchException || ex is OperationCanceledException || ex is System.IO.IOException))
            {
                AceLog.Info("movies", "the name in " + language + ": " + ex.Message);                      // one less to ask for
                return "";
            }
        }

        // ---------------------------------------------------------------- the card
        private sealed class Card { public MovieInfo Info; public List<EpisodeInfo> Episodes; }

        public async Task<MovieInfo> GetDetailsAsync(MovieInfo info, CancellationToken ct)
        {
            var full = (await CardAsync(info, ct).ConfigureAwait(false)).Info.Copy();
            if (full.Id <= 0)                                                                     // Cinemeta's, in English: what was already known is better
            {
                full.Id = info.Id;
                if (info.Title.Length > 0) full.Title = info.Title;
                if (info.Overview.Length > 0) full.Overview = info.Overview;
                if (info.PosterPath.Length > 0) full.PosterPath = info.PosterPath;
            }
            if (!MovieText.IsReadable(full.Title) && info.Title.Length > 0) full.Title = info.Title;
            if (full.ImdbId.Length == 0) full.ImdbId = info.ImdbId;
            if (full.PosterPath.Length == 0) full.PosterPath = info.PosterPath;
            if (full.BackdropPath.Length == 0) full.BackdropPath = info.BackdropPath;
            full.OriginalTitle = info.OriginalTitle;
            if (full.OriginalLanguage.Length == 0) full.OriginalLanguage = info.OriginalLanguage;
            full.Platforms = info.Platforms;
            return full;
        }

        public async Task<IReadOnlyList<EpisodeInfo>> GetEpisodesAsync(MovieInfo series, int season, CancellationToken ct)
        {
            return (await CardAsync(series, ct).ConfigureAwait(false)).Episodes.Where(e => e.Season == season).ToList();
        }

        private async Task<Card> CardAsync(MovieInfo info, CancellationToken ct, bool english = false)
        {
            var path = "meta/" + Type(info.IsSeries) + "/";
            var urls = new List<string>();
            if (!english) urls.AddRange(Addresses(From.Tmdb, path + (info.Id > 0 ? "tmdb:" + info.Id.ToString(CultureInfo.InvariantCulture) : info.ImdbId) + ".json"));
            if (info.ImdbId.Length > 0) urls.AddRange(Addresses(From.Cinemeta, path + info.ImdbId + ".json"));
            if (info.Id <= 0 && info.ImdbId.Length == 0) throw new RemoteFetchException("a title without a number");
            return await CachedAsync(_cards, path + (english ? "en:" : "") + info.Id + ":" + info.ImdbId, () => FirstAsync(urls, o =>
            {
                var d = MiniJson.GetObject(o, "meta");
                var card = d == null ? null : new Card { Info = Parse(d, info.IsSeries), Episodes = Episodes(d) };
                if (card == null || card.Info == null) throw new RemoteFetchException("no card");
                card.Info.RuntimeMinutes = Minutes(MiniJson.GetString(d, "runtime"));
                card.Info.Genres = (MiniJson.GetArray(d, "genres") ?? MiniJson.GetArray(d, "genre") ?? new List<object>()).Select(g => MovieCatalog.GenreName(RemoteResultParser.Clean(g as string, 40))).Where(g => g.Length > 0).Take(4).ToArray();
                card.Info.Seasons = card.Episodes.GroupBy(e => e.Season).OrderBy(g => g.Key).Select(g => new KeyValuePair<int, int>(g.Key, g.Count())).Take(100).ToArray();
                return card;
            }, ct)).ConfigureAwait(false);
        }

        /// <summary>The episodes that have been broadcast; the extras (season 0) are left out.</summary>
        private static List<EpisodeInfo> Episodes(Dictionary<string, object> meta)
        {
            var limit = DateTime.UtcNow.AddDays(1);
            return (MiniJson.GetArray(meta, "videos") ?? new List<object>()).Take(MaxEpisodes).Select(MiniJson.AsObject).Where(v => v != null).Where(v =>
            {
                DateTime date;
                return !DateTime.TryParse(MiniJson.GetString(v, "released") ?? "", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out date) || date <= limit;
            }).Select(v => new EpisodeInfo
            {
                Season = Number(v, "season"), Number = Math.Max(Number(v, "episode"), Number(v, "number")), RuntimeMinutes = Minutes(MiniJson.GetString(v, "runtime")),
                Title = Text(MiniJson.GetString(v, "name") ?? MiniJson.GetString(v, "title"), 200), Overview = Text(MiniJson.GetString(v, "overview"), 2000)
            }).Where(e => e.Season > 0 && e.Number > 0).GroupBy(e => e.Season * 10000L + e.Number).Select(g => g.First()).OrderBy(e => e.Season).ThenBy(e => e.Number).ToList();
        }

        private static int Number(Dictionary<string, object> d, string key) { var n = MiniJson.GetLong(d, key) ?? 0; return n > 0 && n < 6000 ? (int)n : 0; }

        /// <summary>"2h23min", "120 min": in minutes, or 0.</summary>
        private static int Minutes(string s)
        {
            var m = Time.Match(s ?? "");
            Func<int, int> part = i => m.Groups[i].Success ? int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture) : 0;
            return part(1) * 60 + part(2);
        }

        private static string Text(string s, int max) { return MovieText.Plain(RemoteResultParser.Clean(s, max)); }

        private static MovieInfo Parse(Dictionary<string, object> d, bool series)
        {
            string id = MiniJson.GetString(d, "id") ?? "", imdb = MiniJson.GetString(d, "imdb_id") ?? "";
            var m = new MovieInfo
            {
                IsSeries = series, Title = Text(MiniJson.GetString(d, "name"), 200), Overview = Text(MiniJson.GetString(d, "description"), 2000),
                PosterPath = Picture(MiniJson.GetString(d, "poster")), BackdropPath = Picture(MiniJson.GetString(d, "background")), ImdbId = IsImdb(imdb) ? imdb : IsImdb(id) ? id : "",
                OriginalLanguage = OriginalVoice.OfCountries(MiniJson.GetString(d, "country"))
            };
            long number;
            if (id.StartsWith("tmdb:", StringComparison.Ordinal) && long.TryParse(id.Substring(5), NumberStyles.None, CultureInfo.InvariantCulture, out number)) m.Id = number;
            if (m.Title.Length == 0 || m.Id <= 0 && m.ImdbId.Length == 0) return null;             // "tmdb:no-content" too
            var date = MiniJson.GetString(d, "releaseInfo") ?? MiniJson.GetString(d, "year") ?? "";
            int year;
            if (date.Length >= 4 && int.TryParse(date.Substring(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out year) && year > 1800) m.Year = year;
            double vote;
            if (double.TryParse(MiniJson.GetString(d, "imdbRating") ?? "", NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out vote)) m.Rating = Math.Max(0, Math.Min(10, vote));
            return m;
        }

        internal static bool IsImdb(string s) { return s != null && s.Length > 4 && s.Length <= 12 && s.StartsWith("tt", StringComparison.Ordinal) && s.Skip(2).All(c => c >= '0' && c <= '9'); }

        // ---------------------------------------------------------------- the pictures
        /// <summary>What identifies a picture of TMDB or of Cinemeta; empty for any other address: nothing else is downloaded because an add-on says so.</summary>
        private static string Picture(string address)
        {
            Uri u;
            if (!Uri.TryCreate(address ?? "", UriKind.Absolute, out u)) return "";
            var parts = u.AbsolutePath.Split('/');
            if (u.Host == "image.tmdb.org") return TmdbClient.IsImagePath("/" + parts[parts.Length - 1]) ? "/" + parts[parts.Length - 1] : "";
            return u.Host == "images.metahub.space" && parts.Length == 5 && IsImdb(parts[3]) ? CinemetaPicture + parts[3] : "";
        }

        public async Task<byte[]> GetImageAsync(string path, MovieImage kind, CancellationToken ct)
        {
            string url;
            var imdb = path.StartsWith(CinemetaPicture, StringComparison.Ordinal) ? path.Substring(CinemetaPicture.Length) : null;
            if (IsImdb(imdb)) url = CinemetaImages + (kind == MovieImage.Poster ? "poster" : "background") + "/medium/" + imdb + "/img";
            else if (TmdbClient.IsImagePath(path)) url = TmdbImages + (kind == MovieImage.Poster ? "w342" : "w1280") + path;
            else throw new ArgumentException("the picture path is not valid");
            await _imageSlots.WaitAsync(ct).ConfigureAwait(false);
            try { return await RemoteHttp.GetBytesAsync(_http, new Uri(url), TmdbClient.MaxImage, HttpTimeout, 2, "image/*", ct).ConfigureAwait(false); }
            finally { _imageSlots.Release(); }
        }

        // ---------------------------------------------------------------- the network
        private readonly object _gate = new object();
        private readonly Dictionary<string, KeyValuePair<DateTime, IReadOnlyList<MovieInfo>>> _lists = new Dictionary<string, KeyValuePair<DateTime, IReadOnlyList<MovieInfo>>>(StringComparer.Ordinal);
        private readonly Dictionary<string, KeyValuePair<DateTime, Card>> _cards = new Dictionary<string, KeyValuePair<DateTime, Card>>(StringComparer.Ordinal);

        private async Task<T> CachedAsync<T>(Dictionary<string, KeyValuePair<DateTime, T>> cache, string key, Func<Task<T>> ask)
        {
            KeyValuePair<DateTime, T> kept;
            lock (_gate) if (cache.TryGetValue(key, out kept) && DateTime.UtcNow - kept.Key < Age) return kept.Value;
            var value = await ask().ConfigureAwait(false);
            lock (_gate) { if (cache.Count >= MaxCached) cache.Clear(); cache[key] = new KeyValuePair<DateTime, T>(DateTime.UtcNow, value); }
            return value;
        }

        private Task<IReadOnlyList<MovieInfo>> TitlesAsync(List<string> urls, bool series, bool withPoster, CancellationToken ct)
        {
            var key = string.Join("|", urls.Select(u => u.Substring(u.IndexOf("catalog/", StringComparison.Ordinal))).Distinct());                     // what is asked, not to whom: the copies change places
            return CachedAsync(_lists, key, async () => await ReadableAsync(await FirstAsync(urls, o =>
            {
                var metas = MiniJson.GetArray(o, "metas");
                if (metas == null) throw new RemoteFetchException("no titles");
                var all = metas.Select(MiniJson.AsObject).Where(d => d != null).ToList();
                if (all.Any(d => MiniJson.GetString(d, "name") == "Error Loading Content")) throw new RemoteFetchException("the add-on could not ask TMDB");
                return all.Select(d => Parse(d, series)).Where(m => m != null && (!withPoster || m.PosterPath.Length > 0)).Take(50).ToList();
            }, ct).ConfigureAwait(false), ct).ConfigureAwait(false));
        }

        /// <summary>A title that nobody has translated comes in its own alphabet, which the app cannot draw: its English name, or nothing.</summary>
        private async Task<IReadOnlyList<MovieInfo>> ReadableAsync(List<MovieInfo> list, CancellationToken ct)
        {
            await Task.WhenAll(list.Where(m => !MovieText.IsReadable(m.Title)).Take(5).Select(async m =>
            {
                try { m.Title = await OriginalTitleAsync(m, ct).ConfigureAwait(false); }
                catch (RemoteFetchException) { }                                                  // it is left out
            })).ConfigureAwait(false);
            return list.Where(m => MovieText.IsReadable(m.Title)).ToList();
        }

        /// <summary>The first good answer. They are asked in order: the next one, when the previous one fails or takes too long (which can still win).</summary>
        private async Task<T> FirstAsync<T>(IReadOnlyList<string> urls, Func<Dictionary<string, object>, T> parse, CancellationToken ct)
        {
            Exception error = null;
            var asked = new Dictionary<Task<T>, string>();
            await _slots.WaitAsync(ct).ConfigureAwait(false);
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                try
                {
                    for (int next = 0; next < urls.Count || asked.Count > 0;)
                    {
                        if (next < urls.Count) { asked.Add(GetAsync(urls[next], parse, cts.Token), urls[next]); next++; }
                        var enough = next < urls.Count ? Task.Delay(_patience, cts.Token) : null;
                        while (asked.Count > 0)
                        {
                            var done = await Task.WhenAny(enough == null ? asked.Keys.Cast<Task>() : asked.Keys.Cast<Task>().Concat(new[] { enough })).ConfigureAwait(false);
                            ct.ThrowIfCancellationRequested();
                            if (done == enough) break;
                            var answer = (Task<T>)done; var url = asked[answer];
                            asked.Remove(answer);
                            try
                            {
                                var value = await answer.ConfigureAwait(false);
                                int copy = Array.FindIndex(Copies, c => url.StartsWith(c + "/", StringComparison.Ordinal));
                                if (copy >= 0) _copy = copy;
                                return value;
                            }
                            catch (Exception ex) when (ex is HttpRequestException || ex is RemoteFetchException || ex is OperationCanceledException || ex is System.IO.IOException)
                            {
                                error = ex;
                                AceLog.Info("movies", new Uri(url).Host + ": " + ex.Message);
                                if (enough != null) break;
                            }
                        }
                    }
                }
                finally
                {
                    _slots.Release();
                    cts.Cancel();
                    foreach (var t in asked.Keys) { var ignored = t.ContinueWith(x => x.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default); }
                }
            }
            throw new RemoteFetchException(error == null ? "nobody to ask" : error.Message);
        }

        private async Task<T> GetAsync<T>(string url, Func<Dictionary<string, object>, T> parse, CancellationToken ct)
        {
            var text = await RemoteHttp.GetTextAsync(_http, new Uri(url), MaxJson, HttpTimeout, 2, "application/json", ct).ConfigureAwait(false);
            object root;
            var o = MiniJson.TryParse(text, out root) ? MiniJson.AsObject(root) : null;
            if (o == null) throw new RemoteFetchException("malformed JSON");
            return parse(o);
        }
    }
}
