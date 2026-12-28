using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.Util;

namespace AceEngine.App.Movies
{
    /// <summary>What the subtitles are for.</summary>
    public sealed class SubtitleRequest
    {
        public MovieTitle Title = new MovieTitle();
        /// <summary>Its card, if there is one: the number of the film finds more than its name.</summary>
        public MovieInfo Info;
        /// <summary>Name of the video file: the subtitles made for a release with a similar name fit better.</summary>
        public string FileName = "";
        /// <summary>MovieHash of the video, perhaps still being worked out (null = unknown): with it the subtitles made for this very file are found.</summary>
        public Task<string> Fingerprint;
    }

    /// <summary>How sure it is that the subtitle goes with the picture.</summary>
    public enum SubtitleSync { Unknown, Exact, Aligned, Voices }

    public sealed class SubtitleList
    {
        public List<SubtitleChoice> Choices = new List<SubtitleChoice>();
        /// <summary>A subtitle made for this very file, in any language: the others are synchronized with it.</summary>
        public SubtitleChoice Reference;
    }

    public sealed class LoadedSubtitle { public SubtitleTrack Track; public SubtitleSync Sync; }

    public interface ISubtitleService
    {
        /// <summary>The best ones first. Throws SubtitleException with the reason for the user.</summary>
        Task<SubtitleList> FindAsync(SubtitleRequest request, CancellationToken ct);
        /// <summary>Downloads one and synchronizes it if it is not known to fit and there is something to do it with.</summary>
        Task<LoadedSubtitle> LoadAsync(SubtitleList list, SubtitleChoice choice, CancellationToken ct);
    }

    /// <summary>The add-on that needs no key first. The API with the user's own key, if there is one, for what the add-on does not have or when it does not answer.</summary>
    public sealed class SubtitleService : ISubtitleService
    {
        private const int PerLanguage = 5, MaxChoices = 8;
        private readonly AddonSubtitles _addon;
        private readonly OpenSubtitlesClient _client;
        private readonly Func<MovieInfo, CancellationToken, Task<MovieInfo>> _details;
        private readonly string[] _languages;
        /// <summary>The fingerprint needs both ends of the film, which may take: past this, it is searched only by name.</summary>
        public TimeSpan HashTimeout = TimeSpan.FromSeconds(8);

        /// <param name="addon">Or null.</param>
        /// <param name="client">Or null.</param>
        /// <param name="details">The card of a title with its IMDb number, which the one at hand may not have.</param>
        public SubtitleService(AddonSubtitles addon, OpenSubtitlesClient client, IEnumerable<string> languages, Func<MovieInfo, CancellationToken, Task<MovieInfo>> details = null)
        {
            _addon = addon; _client = client; _languages = languages.ToArray(); _details = details;
        }

        public static SubtitleService FromConfig(AppConfig cfg, Func<MovieInfo, CancellationToken, Task<MovieInfo>> details)
        {
            return new SubtitleService(new AddonSubtitles(), cfg.OpenSubtitlesKey.Length == 0 ? null : new OpenSubtitlesClient(cfg.OpenSubtitlesKey), cfg.SubtitleLanguages, details);
        }

        public async Task<SubtitleList> FindAsync(SubtitleRequest r, CancellationToken ct)
        {
            SubtitleList list = null; SubtitleException failure = null;
            if (_addon != null)
            {
                try { list = await FromAddonAsync(r, ct).ConfigureAwait(false); }
                catch (SubtitleException ex) { failure = ex; }
            }
            if (_client != null && (list == null || list.Choices.Count == 0)) return await FromApiAsync(r, ct).ConfigureAwait(false);
            if (failure != null) throw failure;
            return list ?? new SubtitleList();
        }

        /// <summary>null if the title has no IMDb number.</summary>
        private async Task<SubtitleList> FromAddonAsync(SubtitleRequest r, CancellationToken ct)
        {
            var info = r.Info;
            if (info != null && info.ImdbId.Length == 0 && info.Id > 0 && _details != null) info = await _details(info, ct).ConfigureAwait(false);
            // of a series without its episode there is nothing to ask for
            if (info == null || !AddonCards.IsImdb(info.ImdbId) || r.Title.Season.HasValue != r.Title.Episode.HasValue) return null;
            string hash = await HashAsync(r.Fingerprint, ct).ConfigureAwait(false);
            var all = await _addon.SearchAsync(info.ImdbId, r.Title.Season, r.Title.Episode, hash, ct).ConfigureAwait(false);
            return Best(all, all.Where(c => c.Exact).ToList(), r, hash);
        }

        private async Task<SubtitleList> FromApiAsync(SubtitleRequest r, CancellationToken ct)
        {
            var byName = _client.SearchAsync(NameQuery(r), ct);
            var exact = new List<SubtitleChoice>();
            string hash = await HashAsync(r.Fingerprint, ct).ConfigureAwait(false);
            if (hash != null)
            {
                try { exact = await _client.SearchAsync(new Dictionary<string, string> { { "moviehash", hash }, { "moviehash_match", "only" } }, ct).ConfigureAwait(false); }
                catch (SubtitleException ex) { AceLog.Warn("movies", "subtitles by fingerprint: " + ex.Message); }
                foreach (var c in exact) c.Exact = true;
            }
            var found = await byName.ConfigureAwait(false);
            var seen = new HashSet<long>(exact.Select(c => c.FileId));
            return Best(exact.Concat(found.Where(c => seen.Add(c.FileId))).ToList(), exact, r, hash);
        }

        private SubtitleList Best(List<SubtitleChoice> all, List<SubtitleChoice> exact, SubtitleRequest r, string hash)
        {
            var list = new SubtitleList { Reference = exact.Where(c => !c.Machine).OrderByDescending(c => c.Downloads).FirstOrDefault() };
            foreach (var lang in _languages)
                list.Choices.AddRange(all.Where(c => c.Language == lang).OrderByDescending(c => c.Exact).ThenBy(c => c.Machine)
                    .ThenByDescending(c => Math.Round(Likeness(c.Release, r.FileName), 1)).ThenByDescending(c => c.Downloads).Take(PerLanguage));
            if (list.Choices.Count > MaxChoices) list.Choices.RemoveRange(MaxChoices, list.Choices.Count - MaxChoices);
            AceLog.Info("movies", "subtitles: " + list.Choices.Count + " of " + all.Count + ", " + exact.Count + " for this file (fingerprint " + (hash ?? "unknown") + ")");
            return list;
        }

        private Dictionary<string, string> NameQuery(SubtitleRequest r)
        {
            var q = new Dictionary<string, string> { { "languages", string.Join(",", _languages.OrderBy(l => l, StringComparer.Ordinal)) } };
            bool episode = r.Title.Season.HasValue || r.Title.Episode.HasValue;
            if (r.Info != null && r.Info.Id > 0) q[episode ? "parent_tmdb_id" : "tmdb_id"] = r.Info.Id.ToString(CultureInfo.InvariantCulture);
            else if (r.Info != null && r.Info.ImdbId.Length > 2) q[episode ? "parent_imdb_id" : "imdb_id"] = r.Info.ImdbId.Substring(2).TrimStart('0');
            else
            {
                int ignored;
                q["query"] = MovieText.SplitYear(r.Title.Title, out ignored);
                q["type"] = episode ? "episode" : "movie";
                if (r.Title.Year.HasValue && !episode) q["year"] = r.Title.Year.Value.ToString(CultureInfo.InvariantCulture);
            }
            if (r.Title.Season.HasValue) q["season_number"] = r.Title.Season.Value.ToString(CultureInfo.InvariantCulture);
            if (r.Title.Episode.HasValue) q["episode_number"] = r.Title.Episode.Value.ToString(CultureInfo.InvariantCulture);
            return q;
        }

        private async Task<string> HashAsync(Task<string> hash, CancellationToken ct)
        {
            if (hash == null) return null;
            if (await Task.WhenAny(hash, Task.Delay(HashTimeout, ct)).ConfigureAwait(false) != hash) { ct.ThrowIfCancellationRequested(); return null; }
            try { return await hash.ConfigureAwait(false); }
            catch (Exception ex) { AceLog.Warn("movies", "fingerprint: " + ex.Message); return null; }
        }

        /// <summary>How much of the words of the release are in the name of the file (0 to 1).</summary>
        internal static double Likeness(string release, string file)
        {
            var words = Words(release); var mine = Words(file);
            return words.Count == 0 ? 0 : (double)words.Count(mine.Contains) / words.Count;
        }

        private static HashSet<string> Words(string s)
        {
            return new HashSet<string>(new string((s ?? "").ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
        }

        private Task<SubtitleTrack> DownloadAsync(SubtitleChoice c, CancellationToken ct) { return c.Link.Length > 0 ? _addon.DownloadAsync(c.Link, ct) : _client.DownloadAsync(c.FileId, ct); }

        public async Task<LoadedSubtitle> LoadAsync(SubtitleList list, SubtitleChoice choice, CancellationToken ct)
        {
            var track = await DownloadAsync(choice, ct).ConfigureAwait(false);
            if (choice.Exact) return new LoadedSubtitle { Track = track, Sync = SubtitleSync.Exact };
            if (list.Reference == null) return new LoadedSubtitle { Track = track };
            try
            {
                var aligned = track.AlignedTo(await DownloadAsync(list.Reference, ct).ConfigureAwait(false));
                AceLog.Info("movies", "subtitle " + (aligned == null ? "could not be synchronized" : "synchronized: " + track.Cues[0].StartMs + " -> " + aligned.Cues[0].StartMs + " ms"));
                if (aligned != null) return new LoadedSubtitle { Track = aligned, Sync = SubtitleSync.Aligned };
            }
            catch (SubtitleException ex) { AceLog.Warn("movies", "subtitle for synchronizing: " + ex.Message); }
            return new LoadedSubtitle { Track = track };
        }
    }
}
