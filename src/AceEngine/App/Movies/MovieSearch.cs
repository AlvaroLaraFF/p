using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
    /// Asks all the sources at once and merges what they return: the same title and year is one entry, with the releases of all of them. Each source has its own
    /// deadline, so one that is down or slow only loses its own results.
    /// </summary>
    public sealed class MovieSearch
    {
        public const int MaxItemsPerTitle = 40;
        private const string Tag = "movies";
        private readonly List<IMovieSource> _sources;

        public TimeSpan SourceTimeout = TimeSpan.FromSeconds(8);
        public int MaxPerSource = 40;

        public MovieSearch(IEnumerable<IMovieSource> sources) { _sources = sources.ToList(); }

        public IReadOnlyList<IMovieSource> Sources { get { return _sources; } }

        /// <summary>The sources of the configuration: the servers of "movieServers" and the Internet Archive unless "movieArchive" is false.</summary>
        public static MovieSearch FromConfig(AppConfig cfg)
        {
            var s = new List<IMovieSource>();
            foreach (var m in cfg.MovieServers) s.Add(new ServerMovieSource(m.Url, m.Name));
            if (cfg.MovieArchive) s.Add(new ArchiveMovieSource());
            return new MovieSearch(s);
        }

        public async Task<MovieSearchResult> SearchAsync(MovieQuery query, CancellationToken ct)
        {
            var res = new MovieSearchResult();
            if (query == null || MovieText.Key(query.Title).Length == 0) return res;
            var answers = await Task.WhenAll(_sources.Select(s => AskAsync(s, t => s.SearchAsync(query, MaxPerSource, t), ct))).ConfigureAwait(false);

            var byKey = new Dictionary<string, MovieTitle>(StringComparer.Ordinal);
            for (int i = 0; i < _sources.Count; i++)
            {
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
                    if (t.Items.Count < MaxItemsPerTitle) t.Items.Add(new KeyValuePair<IMovieSource, MovieItem>(_sources[i], it));
                }
            }
            var wanted = MovieText.Key(query.Title);
            res.Titles = res.Titles.OrderBy(t => Rank(MovieText.Key(t.Title), wanted)).ToList();                // stable: within a rank, the order of the sources
            return res;
        }

        /// <summary>All the releases of a title, best first and without repeats (same torrent and same file).</summary>
        public async Task<List<MovieRelease>> GetReleasesAsync(MovieTitle title, CancellationToken ct)
        {
            var answers = await Task.WhenAll(title.Items.Select(i => AskAsync(i.Key, t => i.Key.GetReleasesAsync(i.Value, t), ct))).ConfigureAwait(false);
            if (answers.Length > 0 && answers.All(a => a.Status.Error != null)) throw new InvalidOperationException("ninguna fuente ha respondido: " + answers[0].Status.Error);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return MovieText.Sort(answers.SelectMany(a => a.Items).Where(r => seen.Add(Identity(r))));
        }

        private static string Identity(MovieRelease r)
        {
            MagnetLink m;
            string error;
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

        private async Task<Answer<T>> AskAsync<T>(IMovieSource source, Func<CancellationToken, Task<IReadOnlyList<T>>> ask, CancellationToken ct)
        {
            var a = new Answer<T> { Status = new MovieSourceStatus { Name = source.Name } };
            var sw = Stopwatch.StartNew();
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                try
                {
                    var work = Task.Run(() => ask(cts.Token));
                    // the deadline does not depend on the source honouring the cancellation
                    if (await Task.WhenAny(work, Task.Delay(SourceTimeout, ct)).ConfigureAwait(false) != work)
                    {
                        ct.ThrowIfCancellationRequested();
                        cts.Cancel();
                        var ignored = work.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                        a.Status.Error = "sin respuesta en " + SourceTimeout.TotalSeconds + " s";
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
