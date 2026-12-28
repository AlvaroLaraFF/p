using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Tv;
using AceEngine.Links;
using AceEngine.Util;

namespace AceEngine.App.Movies
{
    /// <summary>A title, with what each source has of it.</summary>
    public sealed class MovieTitle
    {
        public string Title = "";
        public int? Year, Season, Episode;
        public string Description = "";
        internal readonly List<KeyValuePair<IMovieSource, MovieItem>> Items = new List<KeyValuePair<IMovieSource, MovieItem>>();
        public IEnumerable<string> Sources { get { return Items.Select(i => i.Key.Name).Distinct(); } }
    }

    /// <summary>How a source did in a search. Error = null if it answered.</summary>
    public sealed class MovieSourceStatus
    {
        public string Name = "";
        public int Count;
        public string Error;
        public TimeSpan Elapsed;
    }

    public sealed class MovieSearchResult
    {
        public List<MovieTitle> Titles = new List<MovieTitle>();
        public List<MovieSourceStatus> Sources = new List<MovieSourceStatus>();
    }

    /// <summary>
    /// Asks all the sources (see ServerQueue) and merges what they return: the same title and year is one entry, with the releases of all of them. Each source has its own
    /// deadline, so one that is down or slow only loses its own results.
    /// </summary>
    public sealed class MovieSearch
    {
        private const string Tag = "movies";
        private readonly List<IMovieSource> _sources;

        internal readonly ServerQueue Queue = new ServerQueue { AtOnce = 40 };
        /// <summary>Until when servers are asked if what there is is already on the screen: there may be hundreds of them.</summary>
        public TimeSpan PatientTotal = TimeSpan.FromSeconds(60);
        public TimeSpan SourceTimeout = TimeSpan.FromSeconds(8);
        /// <summary>The same when what there is is shown without waiting for the rest: then a slow one is no nuisance.</summary>
        public TimeSpan PatientTimeout = TimeSpan.FromSeconds(20);
        public int MaxPerSource = 40;

        public MovieSearch(IEnumerable<IMovieSource> sources) { _sources = sources.ToList(); }

        /// <summary>The user's servers that come from a directory, or null. They are added to the sources.</summary>
        public ServerDirectory Directory;
        /// <summary>Macedonia store (async populated). Its torrent sources are added once loaded.</summary>
        public MacedoniaStore Macedonia;
        /// <summary>null = the seeds are the ones the servers say.</summary>
        internal SeedCounter Seeds;

        public IReadOnlyList<IMovieSource> Sources
        {
            get
            {
                var all = Directory == null ? new List<IMovieSource>(_sources) : _sources.Concat(Directory.FilmServers).ToList();
                if (Macedonia != null && Macedonia.HasCache)
                    all.AddRange(Macedonia.MovieSources());
                return all;
            }
        }

        /// <summary>The sources of the configuration: the servers of "movieServers", those of the directory and the Internet Archive unless "movieArchive" is false.</summary>
        public static MovieSearch FromConfig(AppConfig cfg, ServerDirectory directory = null)
        {
            var s = new List<IMovieSource>();
            foreach (var m in cfg.MovieServers) s.Add(new ServerMovieSource(m.Url, m.Name));
            if (cfg.MovieArchive) s.Add(new ArchiveMovieSource());
            return new MovieSearch(s) { Directory = directory, Seeds = new SeedCounter() };
        }

        /// <param name="answered">What each source has, as soon as it answers and from any thread.</param>
        public async Task<MovieSearchResult> SearchAsync(MovieQuery query, CancellationToken ct, Action<IMovieSource, IReadOnlyList<MovieItem>> answered = null)
        {
            var res = new MovieSearchResult();
            if (query == null || MovieText.Key(query.Title).Length == 0) return res;
            if (Directory != null)
            {
                await Directory.EnsureAsync(ct).ConfigureAwait(false);
                if (Directory.Error != null) res.Sources.Add(new MovieSourceStatus { Name = Directory.Name, Error = Directory.Error });
            }
            var sources = Sources;
            var answers = await Queue.AskAsync(sources, s => s.Name, async s =>
            {
                var a = await AskAsync(s, t => s.SearchAsync(query, MaxPerSource, t), ct, answered != null ? PatientTimeout : SourceTimeout).ConfigureAwait(false);
                if (answered != null && a.Items.Count > 0) answered(s, a.Items);
                return a;
            }, (s, a) => a.Status.Error == null, ct, answered != null ? PatientTotal : (TimeSpan?)null).ConfigureAwait(false);
            AceLog.Info("find", sources.Count + " servers: " + answers.Count(a => a != null && a.Status.Error == null) + " answered, " + answers.Count(a => a != null && a.Items.Count > 0) + " with something, "
                + answers.Count(a => a != null && a.Status.Error != null) + " failed, " + answers.Count(a => a == null) + " not asked for lack of time");

            var byKey = new Dictionary<string, MovieTitle>(StringComparer.Ordinal);
            for (int i = 0; i < sources.Count; i++)
            {
                if (answers[i] == null) { res.Sources.Add(new MovieSourceStatus { Name = sources[i].Name, Error = "no ha dado tiempo a preguntarle" }); continue; }
                res.Sources.Add(answers[i].Status);
                foreach (var it in answers[i].Items)
                {
                    var key = MovieText.Key(it.Title) + "|" + it.Year + "|" + it.Season + "|" + it.Episode;
                    MovieTitle t;
                    if (!byKey.TryGetValue(key, out t))
                    {
                        byKey[key] = t = new MovieTitle { Title = it.Title, Year = it.Year, Season = it.Season, Episode = it.Episode };
                        res.Titles.Add(t);
                    }
                    if (t.Description.Length == 0) t.Description = it.Description ?? "";
                    t.Items.Add(new KeyValuePair<IMovieSource, MovieItem>(sources[i], it));
                }
            }
            var wanted = MovieText.Key(query.Title);
            res.Titles = res.Titles.OrderBy(t => Rank(MovieText.Key(t.Title), wanted)).ToList();                // stable: within a rank, the order of the sources
            return res;
        }

        /// <summary>All the releases of a title, best first and without repeats (same torrent and same file).</summary>
        public async Task<List<MovieRelease>> GetReleasesAsync(MovieTitle title, CancellationToken ct)
        {
            var answers = await Task.WhenAll(title.Items.Select(i => AskAsync(i.Key, t => i.Key.GetReleasesAsync(i.Value, t), ct, SourceTimeout))).ConfigureAwait(false);
            if (answers.Length > 0 && answers.All(a => a.Status.Error != null)) throw new InvalidOperationException("ninguna fuente ha respondido: " + answers[0].Status.Error);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var releases = answers.SelectMany(a => a.Items).Where(r => seen.Add(Identity(r))).ToList();
            if (Seeds != null) await Seeds.FillAsync(releases, ct).ConfigureAwait(false);
            return MovieText.Sort(releases);
        }

        /// <summary>The releases of a title of a source; empty if it does not answer.</summary>
        internal async Task<IReadOnlyList<MovieRelease>> GetReleasesAsync(IMovieSource source, MovieItem item, CancellationToken ct)
        {
            return (await AskAsync(source, t => source.GetReleasesAsync(item, t), ct, PatientTimeout).ConfigureAwait(false)).Items;
        }

        /// <summary>The same torrent and the same file.</summary>
        internal static string Identity(MovieRelease r)
        {
            MagnetLink m;
            string error;
            if (r.Hash != null) return Hex.ToHex(r.Hash) + "|" + r.FilePath;
            return (MagnetLink.TryParse(r.Link, out m, out error) ? m.InfoHashHex : r.Link) + "|" + r.FilePath;
        }

        private static int Rank(string title, string wanted)
        {
            if (title == wanted) return 0;
            if (title.StartsWith(wanted + " ", StringComparison.Ordinal)) return 1;
            return (" " + title + " ").Contains(" " + wanted + " ") ? 2 : 3;
        }

        private sealed class Answer<T>
        {
            public IReadOnlyList<T> Items = new T[0];
            public MovieSourceStatus Status;
        }

        private async Task<Answer<T>> AskAsync<T>(IMovieSource source, Func<CancellationToken, Task<IReadOnlyList<T>>> ask, CancellationToken ct, TimeSpan deadline)
        {
            var a = new Answer<T> { Status = new MovieSourceStatus { Name = source.Name } };
            var sw = Stopwatch.StartNew();
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                try
                {
                    var work = Task.Run(() => ask(cts.Token));
                    // the deadline does not depend on the source honouring the cancellation
                    if (await Task.WhenAny(work, Task.Delay(deadline, ct)).ConfigureAwait(false) != work)
                    {
                        ct.ThrowIfCancellationRequested();
                        cts.Cancel();
                        var ignored = work.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                        a.Status.Error = "sin respuesta en " + deadline.TotalSeconds + " s";
                    }
                    else
                    {
                        a.Items = await work.ConfigureAwait(false) ?? a.Items;
                        a.Status.Count = a.Items.Count;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { a.Status.Error = ex.Message; }
            }
            a.Status.Elapsed = sw.Elapsed;
            if (a.Status.Error != null) AceLog.Info(Tag, source.Name + ": " + a.Status.Error);
            return a;
        }
    }
}
