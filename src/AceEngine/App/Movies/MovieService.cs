using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Tv;
using AceEngine.Util;

namespace AceEngine.App.Movies
{
    public enum MovieImage { Poster, Backdrop }

    /// <summary>What the interface needs from the films: the search in all the sources, the versions of a title and its card.</summary>
    public interface IMovieService
    {
        /// <summary>Where it is searched (the user's servers and the Internet Archive).</summary>
        IReadOnlyList<string> SourceNames { get; }
        /// <summary>There are a catalogue, posters and synopses.</summary>
        bool HasInfo { get; }
        /// <summary>Whose data they are, to be shown.</summary>
        string InfoNotice { get; }
        /// <summary>text: what the user typed; "Título 1x02" and "Título S01E02" ask for an episode.</summary>
        Task<MovieSearchResult> SearchAsync(string text, CancellationToken ct);
        /// <summary>The films and series that exist with that name, whether some server has them or not. Throws if it cannot be known.</summary>
        Task<IReadOnlyList<MovieInfo>> SearchCatalogAsync(string text, CancellationToken ct);
        Task<List<MovieRelease>> GetReleasesAsync(MovieTitle title, CancellationToken ct);
        /// <summary>The rows of the catalogue, in the order they are shown.</summary>
        Task<IReadOnlyList<CatalogRow>> GetCatalogAsync(CancellationToken ct);
        /// <summary>A page of a row (the first is 1). Empty = there are no more. Throws if it cannot be had.</summary>
        Task<IReadOnlyList<CatalogItem>> GetCatalogPageAsync(CatalogRow row, int page, CancellationToken ct);
        /// <summary>Looks for a title of the catalogue (an episode, if it is a series) in all the sources, under its Spanish and its original name. At most one title, with what they all have.</summary>
        Task<MovieSearchResult> LocateAsync(MovieInfo info, int? season, int? episode, CancellationToken ct);
        /// <summary>LocateAsync and GetReleasesAsync at once, without waiting for the slow servers.</summary>
        /// <param name="soFar">All there is until now, best first, each time there is more. From any thread.</param>
        Task<FoundReleases> FindReleasesAsync(MovieInfo info, int? season, int? episode, Action<List<MovieRelease>> soFar, CancellationToken ct);
        /// <summary>The episodes of a season. Throws if they cannot be had.</summary>
        Task<IReadOnlyList<EpisodeInfo>> GetEpisodesAsync(MovieInfo series, int season, CancellationToken ct);
        /// <summary>The card of a title, or null if there is none. Never throws because of the network: a film can be watched without its poster.</summary>
        Task<MovieInfo> GetInfoAsync(MovieTitle title, CancellationToken ct);
        /// <summary>The card completed with running time and genres (the same one if it cannot be).</summary>
        Task<MovieInfo> GetDetailsAsync(MovieInfo info, CancellationToken ct);
        /// <summary>The picture file (JPEG), or null.</summary>
        Task<byte[]> GetImageAsync(string path, MovieImage kind, CancellationToken ct);
    }

    /// <summary>What the servers have of a title, and how each one did.</summary>
    public sealed class FoundReleases
    {
        public List<MovieRelease> Releases = new List<MovieRelease>();
        public List<MovieSourceStatus> Sources = new List<MovieSourceStatus>();
        /// <summary>Some server has the title, even if nothing in it can be watched.</summary>
        public bool Known;
        public string Description = "";
        /// <summary>null = the language of the title is not known.</summary>
        public OriginalVoice Voice;
    }

    public sealed class MovieService : IMovieService
    {
        private const string Tag = "movies";
        private static readonly Regex Episode = new Regex(@"^(.*\S)\s+(?:[sS]([0-9]{1,3})\s?[eE]([0-9]{1,4})|([0-9]{1,3})[xX]([0-9]{1,4}))$", RegexOptions.CultureInvariant);
        private readonly MovieSearch _search;
        private volatile ICardSource _cards;

        /// <param name="cards">null = without catalogue, posters or synopses.</param>
        public MovieService(MovieSearch search, ICardSource cards) { _search = search; _cards = cards; }

        /// <summary>The cards need no key; with one, they are asked straight to TMDB.</summary>
        public static MovieService FromConfig(AppConfig cfg, ServerDirectory directory = null, MacedoniaStore macedonia = null)
        {
            var search = MovieSearch.FromConfig(cfg, directory);
            search.Macedonia = macedonia;
            return new MovieService(search, (ICardSource)TmdbClient.FromConfig(cfg) ?? new AddonCards());
        }

        /// <summary>The key arrived, or changed, with the app already open.</summary>
        internal void UseKey(AppConfig cfg) { var tmdb = TmdbClient.FromConfig(cfg); if (tmdb != null) _cards = tmdb; }

        public IReadOnlyList<string> SourceNames
        {
            get
            {
                var names = _search.Sources.Select(s => s.Name).ToList();
                if (_search.Directory != null && _search.Directory.FilmServers.Count == 0) names.Add(_search.Directory.Name);     // its servers are not known yet
                return names;
            }
        }
        public bool HasInfo { get { return _cards != null; } }
        public string InfoNotice { get { var cards = _cards; return cards == null ? "" : cards.Notice; } }

        internal static MovieQuery ParseQuery(string text)
        {
            text = (text ?? "").Trim();
            var m = Episode.Match(text);
            if (m.Success)
            {
                int s = m.Groups[2].Success ? 2 : 4;
                return new MovieQuery { Title = m.Groups[1].Value, Season = int.Parse(m.Groups[s].Value), Episode = int.Parse(m.Groups[s + 1].Value) };
            }
            int year;
            var title = MovieText.SplitYear(text, out year);
            return new MovieQuery { Title = title, Year = year > 0 ? year : (int?)null };
        }

        public async Task<MovieSearchResult> SearchAsync(string text, CancellationToken ct)
        {
            var q = ParseQuery(text);
            var main = _search.SearchAsync(q, ct);
            // somebody who types the Spanish title of a film also wants what the servers keep under its original one
            var original = await OriginalTitleAsync(q, ct).ConfigureAwait(false);
            var res = await main.ConfigureAwait(false);
            if (original == null) return res;
            var more = await _search.SearchAsync(new MovieQuery { Title = original, Year = q.Year, Season = q.Season, Episode = q.Episode }, ct).ConfigureAwait(false);
            var seen = new HashSet<string>(res.Titles.Select(Key));
            res.Titles.AddRange(more.Titles.Where(t => seen.Add(Key(t))));
            return res;
        }

        public async Task<IReadOnlyList<MovieInfo>> SearchCatalogAsync(string text, CancellationToken ct)
        {
            if (_search.Macedonia != null) _search.Macedonia.WarmUp();
            var cards = _cards;
            var q = ParseQuery(text);
            var wanted = MovieText.Key(q.Title);
            if (cards == null || wanted.Length == 0) return new MovieInfo[0];
            var all = await MovieCatalog.AlternateAsync(q.Season.HasValue ? null : cards.SearchAsync(q.Title, q.Year, false, ct), cards.SearchAsync(q.Title, null, true, ct)).ConfigureAwait(false);
            // the one with that very name before the ones that contain it, and the year if it was typed
            return all.OrderBy(i => q.Year.HasValue && !(i.Year.HasValue && Math.Abs(i.Year.Value - q.Year.Value) <= 1)).ThenBy(i => MovieText.Key(i.Title) != wanted && MovieText.Key(i.OriginalTitle) != wanted).ToList();
        }

        private static string Key(MovieTitle t) { return MovieText.Key(t.Title) + "|" + t.Year + "|" + t.Season + "|" + t.Episode; }

        private async Task<string> OriginalTitleAsync(MovieQuery q, CancellationToken ct)
        {
            var name = await BrieflyAsync(async t =>
            {
                var info = await FindAsync(q.Title, q.Year, q.Season.HasValue, t).ConfigureAwait(false);
                return info == null ? null : await OrNullAsync(() => _cards.OriginalTitleAsync(info, t), t).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
            var key = MovieText.Key(name ?? "");
            return key.Length == 0 || key == MovieText.Key(q.Title) ? null : name;
        }

        /// <summary>The servers do not wait for ever for the other name of a title: null if it takes too long.</summary>
        private static async Task<T> BrieflyAsync<T>(Func<CancellationToken, Task<T>> ask, CancellationToken ct) where T : class
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(4));
                try { return await ask(cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
            }
        }

        public Task<List<MovieRelease>> GetReleasesAsync(MovieTitle title, CancellationToken ct) { return _search.GetReleasesAsync(title, ct); }

        // ---------------------------------------------------------------- the catalogue
        private const int ArchivePage = 20;
        /// <summary>A poster path that is the picture of an item of the Archive.</summary>
        private const string ArchivePicture = "archive:";

        private ArchiveMovieSource Archive { get { return _search.Sources.OfType<ArchiveMovieSource>().FirstOrDefault(); } }

        public async Task<IReadOnlyList<CatalogRow>> GetCatalogAsync(CancellationToken ct)
        {
            if (_search.Macedonia != null) _search.Macedonia.WarmUp();                                    // whoever opens the films is going to look for one
            var rows = new List<CatalogRow>();
            var cards = _cards;
            if (cards != null) rows.AddRange(await cards.RowsAsync(ct).ConfigureAwait(false));
            if (Archive != null) rows.Add(new CatalogRow { Id = MovieCatalog.ArchiveId, Title = "Cine libre: lo más descargado del Internet Archive" });
            return rows;
        }

        public async Task<IReadOnlyList<CatalogItem>> GetCatalogPageAsync(CatalogRow row, int page, CancellationToken ct)
        {
            if (row.Id != MovieCatalog.ArchiveId)
            {
                var cards = _cards;
                if (cards == null) return new CatalogItem[0];
                return (await cards.PageAsync(row, page, ct).ConfigureAwait(false)).Select(i => new CatalogItem { Info = i }).ToList();
            }
            var archive = Archive;
            if (archive == null) return new CatalogItem[0];
            var items = await archive.PopularAsync(ArchivePage, page, ct).ConfigureAwait(false);
            return await Task.WhenAll(items.Select(async it =>
            {
                var title = new MovieTitle { Title = it.Title, Year = it.Year, Description = it.Description };
                title.Items.Add(new KeyValuePair<IMovieSource, MovieItem>(archive, it));
                var info = await GetInfoAsync(title, ct).ConfigureAwait(false);
                return new CatalogItem { Found = title, Info = info ?? new MovieInfo { Title = it.Title, OriginalTitle = it.Title, Overview = it.Description, Year = it.Year, PosterPath = ArchivePicture + it.Id } };
            })).ConfigureAwait(false);
        }

        public async Task<FoundReleases> FindReleasesAsync(MovieInfo info, int? season, int? episode, Action<List<MovieRelease>> soFar, CancellationToken ct)
        {
            var gathering = new ReleaseGathering(_search, soFar, ct);
            var voice = VoiceAsync(info, gathering, ct);
            var res = await LocateAsync(info, season, episode, ct, gathering.Add).ConfigureAwait(false);
            await voice.ConfigureAwait(false);
            return new FoundReleases { Voice = voice.Result, Releases = await gathering.AllAsync().ConfigureAwait(false), Sources = res.Sources, Known = res.Titles.Count > 0, Description = res.Titles.Count > 0 ? res.Titles[0].Description : "" };
        }

        private async Task<OriginalVoice> VoiceAsync(MovieInfo info, ReleaseGathering gathering, CancellationToken ct)
        {
            var language = await BrieflyAsync(t => OrNullAsync(() => _cards.OriginalLanguageAsync(info, t), t), ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(language)) return null;
            info.OriginalLanguage = language;
            var title = await BrieflyAsync(t => OrNullAsync(() => _cards.OriginalTitleAsync(info, t), t), ct).ConfigureAwait(false);
            var voice = new OriginalVoice(language, title ?? info.OriginalTitle, info.Title);
            gathering.Hear(voice);
            return voice;
        }

        public Task<MovieSearchResult> LocateAsync(MovieInfo info, int? season, int? episode, CancellationToken ct) { return LocateAsync(info, season, episode, ct, null); }

        /// <param name="more">What a source has that is this title, as soon as it is known. Each item only once.</param>
        private async Task<MovieSearchResult> LocateAsync(MovieInfo info, int? season, int? episode, CancellationToken ct, Action<IMovieSource, IReadOnlyList<MovieItem>> more)
        {
            var title = new MovieTitle { Title = info.Title, Year = info.Year, Season = season, Episode = episode };
            var others = BrieflyAsync(t => OrNullAsync(() => _cards.OtherTitlesAsync(info, t), t), ct);
            var original = await BrieflyAsync(t => OrNullAsync(() => _cards.OriginalTitleAsync(info, t), t), ct).ConfigureAwait(false) ?? info.OriginalTitle;
            var names = new[] { info.Title, original }.Where(n => MovieText.Key(n).Length > 0).GroupBy(n => MovieText.Key(n)).ToDictionary(g => g.Key, g => g.First());
            var gate = new object();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var taken = new HashSet<MovieItem>();
            var otherName = new HashSet<MovieItem>(); var otherYear = new HashSet<MovieItem>();         // for the log
            Action<IMovieSource, IReadOnlyList<MovieItem>> take = (source, items) =>
            {
                var good = new List<MovieItem>();
                lock (gate)
                    foreach (var i in items)
                    {
                        if (taken.Contains(i) || i.Season != season || i.Episode != episode) continue;
                        if (!names.ContainsKey(MovieText.Key(i.Title)) && !IsBoth(i.Title, names.Keys)) { otherName.Add(i); continue; }
                        otherName.Remove(i);
                        if (!info.IsSeries && info.Year.HasValue && i.Year.HasValue && Math.Abs(i.Year.Value - info.Year.Value) > 1) { otherYear.Add(i); continue; }      // another film with the same name
                        taken.Add(i);
                        if (i.Id.Length > 0 && !seen.Add(source.Name + "|" + i.Id)) continue;
                        if (title.Description.Length == 0) title.Description = i.Description ?? "";
                        if (!info.IsSeries && !i.Year.HasValue) i.Year = info.Year;                      // the source can still find out that it is another film with the same name
                        title.Items.Add(new KeyValuePair<IMovieSource, MovieItem>(source, i));
                        good.Add(i);
                    }
                if (good.Count > 0 && more != null) more(source, good);
            };
            // the year is not asked for: the one a server has is often that of another release
            Func<IEnumerable<string>, Task<MovieSearchResult[]>> ask = titles => Task.WhenAll(titles.Select(n => _search.SearchAsync(new MovieQuery { Title = n, Season = season, Episode = episode }, ct, more == null ? null : take)));
            var first = ask(names.Values.ToList());
            var rest = await others.ConfigureAwait(false) ?? new string[0];
            lock (gate) rest = rest.Where(n => { var k = MovieText.Key(n); if (k.Length == 0 || names.ContainsKey(k)) return false; names[k] = n; return true; }).ToList();
            var found = await first.ConfigureAwait(false);
            if (rest.Count > 0) found = found.Concat(await ask(rest).ConfigureAwait(false)).ToArray();         // after the first ones, not to ask a server everything at once
            foreach (var i in found.SelectMany(f => f.Titles).SelectMany(t => t.Items)) take(i.Key, new[] { i.Value });      // now that all the names are known
            AceLog.Info("find", names.Count + " names" + (season.HasValue ? ", an episode" : "") + ": " + title.Items.Count + " results are it, " + otherName.Count + " left out for the name (" + string.Join(" ", otherName.Take(12).Select(i => Shape(i.Title, names.Keys))) + "), " + otherYear.Count + " for the year");
            var marked = otherName.Where(i => i.Mark != null).ToList();
            if (season.HasValue) AceLog.Info("find", "of the ones left out for the name, " + marked.Count + " say that season (" + string.Join(" ", marked.Select(i => Shape(i.Title, names.Keys))) + ")");
            var res = new MovieSearchResult { Sources = found.SelectMany(f => f.Sources).GroupBy(s => s.Name).Select(g => g.OrderBy(s => s.Error == null ? 0 : 1).First()).ToList() };
            if (title.Items.Count > 0) res.Titles.Add(title);
            return res;
        }

        /// <summary>For the log: how many words a title has before, of and after the closest of the names, not which ones ("0+3+2").</summary>
        private static string Shape(string title, ICollection<string> names)
        {
            var key = " " + MovieText.Key(title) + " ";
            var inside = names.Where(n => key.Contains(" " + n + " ")).OrderByDescending(n => n.Length).FirstOrDefault();
            if (inside == null) return "apart";
            int at = key.IndexOf(" " + inside + " ", StringComparison.Ordinal);
            Func<string, int> words = s => s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Length;
            return words(key.Substring(0, at)) + "+" + words(inside) + "+" + words(key.Substring(at + inside.Length + 2));
        }

        /// <summary>The names of the files often carry the two titles ("Luna nueva - His Girl Friday"). Only having one inside is not enough: "La noche del cazador" is not "La noche".</summary>
        private static bool IsBoth(string title, ICollection<string> names)
        {
            var key = MovieText.Key(title);
            return names.Any(a => names.Any(b => a != b && key == a + " " + b));
        }

        public Task<IReadOnlyList<EpisodeInfo>> GetEpisodesAsync(MovieInfo series, int season, CancellationToken ct)
        {
            if (_search.Macedonia != null) _search.Macedonia.WarmUp();
            var cards = _cards;
            return cards == null ? Task.FromResult<IReadOnlyList<EpisodeInfo>>(new EpisodeInfo[0]) : cards.GetEpisodesAsync(series, season, ct);
        }

        public Task<MovieInfo> GetInfoAsync(MovieTitle title, CancellationToken ct) { return FindAsync(title.Title, title.Year, title.Season.HasValue || title.Episode.HasValue, ct); }

        private Task<MovieInfo> FindAsync(string title, int? year, bool series, CancellationToken ct)
        {
            return OrNullAsync(() => _cards.FindAsync(title, year, series, ct), ct);
        }

        public async Task<MovieInfo> GetDetailsAsync(MovieInfo info, CancellationToken ct)
        {
            return info.Id <= 0 && info.ImdbId.Length == 0 ? info : await OrNullAsync(() => _cards.GetDetailsAsync(info, ct), ct).ConfigureAwait(false) ?? info;
        }

        public Task<byte[]> GetImageAsync(string path, MovieImage kind, CancellationToken ct)
        {
            var archive = path != null && path.StartsWith(ArchivePicture, StringComparison.Ordinal) ? Archive : null;
            if (archive != null) return OrNullAsync(() => archive.GetImageAsync(path.Substring(ArchivePicture.Length), ct), ct, false);
            return string.IsNullOrEmpty(path) ? Task.FromResult<byte[]>(null) : OrNullAsync(() => _cards.GetImageAsync(path, kind, ct), ct);
        }

        /// <summary>The cards are decoration: if they fail, or there is nobody to ask, there is none (and the log says why).</summary>
        private async Task<T> OrNullAsync<T>(Func<Task<T>> ask, CancellationToken ct, bool needsCards = true) where T : class
        {
            if (needsCards && _cards == null) return null;
            try { return await ask().ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException || ex is RemoteFetchException || ex is OperationCanceledException || ex is System.IO.IOException)
            {
                AceLog.Info(Tag, (needsCards ? "card: " : "picture: ") + ex.Message);
                return null;
            }
        }
    }
}
