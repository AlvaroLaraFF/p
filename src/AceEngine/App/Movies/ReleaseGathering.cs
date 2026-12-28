using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.Util;

namespace AceEngine.App.Movies
{
    /// <summary>Asks for the releases of the titles as the search finds them, and says what there is each time there is more.</summary>
    internal sealed class ReleaseGathering
    {
        /// <summary>Pages of a source at once, and until when new ones are started: with a hundred results the last ones are not worth the wait.</summary>
        private const int AtOnce = 6;
        private static readonly TimeSpan PerSource = TimeSpan.FromSeconds(15);

        /// <summary>Sources whose pages are being asked for; the others wait for their turn, and their time does not count until then.</summary>
        private readonly SemaphoreSlim _turn = new SemaphoreSlim(24);

        private readonly TorrentPeek _peek = new TorrentPeek();
        private volatile OriginalVoice _voice;

        /// <summary>It is known what language the title was made in: what there is, is put in order again.</summary>
        public void Hear(OriginalVoice voice) { _voice = voice; bool any; lock (_gate) any = _all.Count > 0; if (any) Tell(); }

        private readonly MovieSearch _search;
        private readonly Action<List<MovieRelease>> _soFar;
        private readonly CancellationToken _ct;
        private readonly object _gate = new object();
        private readonly List<Task> _tasks = new List<Task>();
        private readonly List<MovieRelease> _all = new List<MovieRelease>();
        private readonly Dictionary<string, MovieRelease> _seen = new Dictionary<string, MovieRelease>(StringComparer.OrdinalIgnoreCase);

        public ReleaseGathering(MovieSearch search, Action<List<MovieRelease>> soFar, CancellationToken ct) { _search = search; _soFar = soFar; _ct = ct; }

        public void Add(IMovieSource source, IReadOnlyList<MovieItem> items)
        {
            lock (_gate) _tasks.Add(Task.Run(() => AskAsync(source, items)));
        }

        /// <summary>When nothing else is going to be added.</summary>
        public async Task<List<MovieRelease>> AllAsync()
        {
            Task[] tasks;
            lock (_gate) tasks = _tasks.ToArray();
            await Task.WhenAll(tasks).ConfigureAwait(false);
            AceLog.Info("find", "in all: " + _all.Count + " versions, " + _all.Count(r => r.Seeds > 0) + " with seeds, " + _all.Count(r => r.Seeds == 0) + " without, " + _all.Count(r => r.Seeds == null) + " not known");
            AceLog.Info("find", "torrents read: " + _peek.Checked + " with what was asked for, " + _peek.Other + " without it, " + _peek.Gone + " that are not there, " + _peek.Pages + " that are a page and not a torrent; the episode: " + _all.Count(r => r.Fit == EpisodeFit.Exact)
                + " are it, " + _all.Count(r => r.Fit == EpisodeFit.Inside) + " have it inside, " + _all.Count(r => r.Fit == EpisodeFit.Unsure) + " do not say");
            AceLog.Info("find", "of them say: how it was recorded " + _all.Count(r => r.Traits.Recording.Length > 0) + ", the languages " + _all.Count(r => r.Traits.Audio.Count > 0) + ", several without naming them "
                + _all.Count(r => r.Traits.Audio.Count == 0 && r.Traits.Voices.Length > 0) + ", subtitles " + _all.Count(r => r.Traits.HasSubtitles) + ", the codec " + _all.Count(r => r.Traits.Codec.Length > 0));
            return Sorted();
        }

        private async Task AskAsync(IMovieSource source, IReadOnlyList<MovieItem> items)
        {
            var mine = new List<MovieRelease>();
            var left = new Queue<MovieItem>(items);
            await _turn.WaitAsync(_ct).ConfigureAwait(false);
            try { await PagesAsync(source, left, mine).ConfigureAwait(false); }
            finally { _turn.Release(); }
            if (mine.Count == 0 || _search.Seeds == null) return;
            await _search.Seeds.FillAsync(mine, _ct).ConfigureAwait(false);
            Tell();
        }

        private async Task PagesAsync(IMovieSource source, Queue<MovieItem> left, List<MovieRelease> mine)
        {
            var clock = Stopwatch.StartNew();
            await Task.WhenAll(Enumerable.Range(0, Math.Min(AtOnce, left.Count)).Select(async _ =>
            {
                while (true)
                {
                    MovieItem item;
                    lock (left)
                    {
                        if (left.Count == 0 || clock.Elapsed > PerSource) return;
                        item = left.Dequeue();
                    }
                    _ct.ThrowIfCancellationRequested();
                    var releases = await _search.GetReleasesAsync(source, item, _ct).ConfigureAwait(false);
                    foreach (var r in releases) if (r.Episode.HasValue) r.Fit = Fit(EpisodeMark.In(MacedoniaMovieSource.NameOf(r.Link)) ?? item.Mark);
                    var good = await Task.WhenAll(releases.Select(r => _peek.LookAsync(r, _ct))).ConfigureAwait(false);
                    releases = releases.Where((r, i) => good[i]).ToList();
                    bool some = false;
                    lock (_gate)
                        foreach (var r in releases)
                        {
                            MovieRelease same;
                            var id = MovieSearch.Identity(r);
                            if (_seen.TryGetValue(id, out same)) { same.Traits = same.Traits.Or(r.Traits); if (same.Quality.Length == 0) same.Quality = r.Quality; same.SizeBytes = same.SizeBytes ?? r.SizeBytes; if (same.Fit == EpisodeFit.Unsure) same.Fit = r.Fit; }
                            else { _seen[id] = r; _all.Add(r); mine.Add(r); some = true; }
                        }
                    if (some) Tell();
                }
            }).ToList()).ConfigureAwait(false);
        }

        private static EpisodeFit Fit(EpisodeMark mark) { return mark == null ? EpisodeFit.Unsure : mark.OneEpisode.HasValue ? EpisodeFit.Exact : EpisodeFit.Inside; }

        private void Tell() { if (_soFar != null) _soFar(Sorted()); }

        private List<MovieRelease> Sorted() { lock (_gate) return MovieText.Sort(_all, _voice); }
    }
}
