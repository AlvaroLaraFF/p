using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AceEngine.Util;

namespace AceEngine.App.Movies
{
    /// <summary>A film or a series that was left half way: what was being watched, from where and until which moment.</summary>
    public sealed class WatchedTitle
    {
        public MovieTitle Title = new MovieTitle();
        public MovieInfo Info;
        /// <summary>The version that was being watched; empty = the next episode of a series, that has to be looked for.</summary>
        public string Link = "", FilePath, FileName = "", Quality = "";
        public long PositionMs, DurationMs;
        public DateTime SeenAt;
        /// <summary>The language that was being listened to, and the one of the version if its file does not say it (see OriginalVoice.Heard).</summary>
        public string Sound = "", Spoken = "";
        /// <summary>From 0 to 1.</summary>
        public float Part { get { return DurationMs <= 0 ? 0 : (float)Math.Max(0, Math.Min(1, (double)PositionMs / DurationMs)); } }

        /// <summary>A series is only once, with the last episode.</summary>
        internal string Key
        {
            get
            {
                bool series = Title.Season.HasValue || Info != null && Info.IsSeries;
                string who = Info != null && Info.ImdbId.Length > 0 ? Info.ImdbId : Info != null && Info.Id > 0 ? Info.Id.ToString(CultureInfo.InvariantCulture) : MovieText.Key(Title.Title) + "|" + (series ? null : Title.Year);
                return (series ? "s|" : "f|") + who;
            }
        }
    }

    /// <summary>
    /// The titles that are being watched, the most recent first, in data/watching.json. A film goes away when it ends and a series goes on to its next episode. A damaged file is ignored.
    /// </summary>
    public sealed class WatchingStore
    {
        public const int Max = 20;
        public const string FileName = "watching.json";
        private const string Tag = "watching";
        private const int MaxFileBytes = 512 * 1024;
        /// <summary>Less than this is having a look; and with less than this left it has been watched: the rest are the credits.</summary>
        private const long FewMs = 60000;
        private const double AlmostAll = 0.95;

        private readonly string _path;
        private readonly object _gate = new object();
        private List<WatchedTitle> _items = new List<WatchedTitle>();

        /// <param name="dataDir">null = only in memory.</param>
        public WatchingStore(string dataDir)
        {
            _path = string.IsNullOrEmpty(dataDir) ? null : Path.Combine(dataDir, FileName);
            if (_path != null) _items = Load();
        }

        public IReadOnlyList<WatchedTitle> Items { get { lock (_gate) return _items.ToArray(); } }

        /// <summary>Where that film or episode was left, whatever the version; 0 = it is not half watched.</summary>
        public long PositionOf(MovieTitle title, MovieInfo info)
        {
            var key = new WatchedTitle { Title = title, Info = info }.Key;
            return Items.Where(w => w.Key == key && w.Title.Season == title.Season && w.Title.Episode == title.Episode).Select(w => w.PositionMs).FirstOrDefault();
        }

        /// <summary>It is being watched and goes by there. At the end of a film it is taken away; at the end of an episode, the next one takes its place.</summary>
        public void Note(WatchedTitle t, bool ended = false)
        {
            if (t == null || !ended && (t.PositionMs < FewMs || t.DurationMs <= 0)) return;
            if (!ended && t.Part >= AlmostAll) ended = true;
            lock (_gate)
            {
                var list = _items.Where(x => x.Key != t.Key).ToList();
                var next = ended ? Next(t) : t;
                if (next != null) { next.SeenAt = DateTime.UtcNow; list.Insert(0, next); }
                _items = list.Take(Max).ToList();
                Save();
            }
        }

        private static WatchedTitle Next(WatchedTitle t)
        {
            if (!t.Title.Season.HasValue || !t.Title.Episode.HasValue || t.Info == null) return null;
            int season = t.Title.Season.Value, episode = t.Title.Episode.Value + 1;
            var seasons = t.Info.Seasons;
            if (seasons.Length == 0) return null;
            if (episode > seasons.Where(s => s.Key == season).Select(s => s.Value).FirstOrDefault())
            {
                var after = seasons.Where(s => s.Key > season && s.Value > 0).OrderBy(s => s.Key).ToList();
                if (after.Count == 0) return null;
                season = after[0].Key; episode = 1;
            }
            return new WatchedTitle { Title = new MovieTitle { Title = t.Title.Title, Year = t.Title.Year, Season = season, Episode = episode }, Info = t.Info, Sound = t.Sound };
        }

        // ---------------------------------------------------------------- the file
        private List<WatchedTitle> Load()
        {
            try
            {
                var file = new FileInfo(_path);
                object root;
                if (!file.Exists || file.Length > MaxFileBytes || !MiniJson.TryParse(File.ReadAllText(_path, Encoding.UTF8), out root)) return new List<WatchedTitle>();
                return (MiniJson.GetArray(MiniJson.AsObject(root) ?? new Dictionary<string, object>(), "titles") ?? new List<object>()).Select(o => Read(MiniJson.AsObject(o))).Where(t => t != null).Take(Max).ToList();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { AceLog.Warn(Tag, "cannot be read: " + ex.Message); return new List<WatchedTitle>(); }
        }

        private void Save()
        {
            if (_path == null) return;
            try
            {
                File.WriteAllText(_path + ".tmp", MiniJson.Stringify(new Dictionary<string, object> { { "titles", _items.Select(t => (object)Write(t)).ToList() } }), new UTF8Encoding(false));
                if (File.Exists(_path)) File.Delete(_path);
                File.Move(_path + ".tmp", _path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { AceLog.Warn(Tag, "cannot be saved: " + ex.Message); }
        }

        private static Dictionary<string, object> Write(WatchedTitle t)
        {
            var d = new Dictionary<string, object>
            {
                { "title", t.Title.Title }, { "year", (long?)t.Title.Year }, { "season", (long?)t.Title.Season }, { "episode", (long?)t.Title.Episode }, { "description", t.Title.Description },
                { "link", t.Link }, { "path", t.FilePath }, { "file", t.FileName }, { "quality", t.Quality }, { "position", t.PositionMs }, { "duration", t.DurationMs }, { "sound", t.Sound }, { "spoken", t.Spoken },
                { "seenAt", t.SeenAt.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) }
            };
            var i = t.Info;
            if (i != null) d["card"] = new Dictionary<string, object>
            {
                { "id", i.Id }, { "imdb", i.ImdbId }, { "series", i.IsSeries }, { "title", i.Title }, { "original", i.OriginalTitle }, { "language", i.OriginalLanguage }, { "overview", i.Overview }, { "year", (long?)i.Year },
                { "rating", i.Rating }, { "poster", i.PosterPath }, { "backdrop", i.BackdropPath }, { "minutes", (long)i.RuntimeMinutes }, { "genres", i.Genres.Cast<object>().ToList() },
                { "seasons", i.Seasons.Select(s => (object)new List<object> { (long)s.Key, (long)s.Value }).ToList() }
            };
            return d;
        }

        private static WatchedTitle Read(Dictionary<string, object> d)
        {
            if (d == null || string.IsNullOrEmpty(MiniJson.GetString(d, "title"))) return null;
            Func<Dictionary<string, object>, string, string> text = (o, k) => MiniJson.GetString(o, k) ?? "";
            Func<Dictionary<string, object>, string, int?> number = (o, k) => { var n = MiniJson.GetLong(o, k); return n.HasValue && n >= 0 && n < 100000 ? (int?)n : null; };
            DateTime seen;
            DateTime.TryParse(text(d, "seenAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out seen);
            var t = new WatchedTitle
            {
                Title = new MovieTitle { Title = text(d, "title"), Year = number(d, "year"), Season = number(d, "season"), Episode = number(d, "episode"), Description = text(d, "description") },
                Link = text(d, "link"), FilePath = MiniJson.GetString(d, "path"), FileName = text(d, "file"), Quality = text(d, "quality"), PositionMs = Math.Max(0, MiniJson.GetLong(d, "position") ?? 0),
                DurationMs = Math.Max(0, MiniJson.GetLong(d, "duration") ?? 0), Sound = text(d, "sound"), Spoken = text(d, "spoken"), SeenAt = seen
            };
            var c = MiniJson.GetObject(d, "card");
            if (c == null) return t;
            object rating;
            c.TryGetValue("rating", out rating);
            t.Info = new MovieInfo
            {
                Id = MiniJson.GetLong(c, "id") ?? 0, ImdbId = text(c, "imdb"), IsSeries = MiniJson.GetBool(c, "series") == true, Title = text(c, "title"), OriginalTitle = text(c, "original"), OriginalLanguage = text(c, "language"),
                Overview = text(c, "overview"), Year = number(c, "year"), Rating = rating is double || rating is long ? Convert.ToDouble(rating, CultureInfo.InvariantCulture) : 0, PosterPath = text(c, "poster"),
                BackdropPath = text(c, "backdrop"), RuntimeMinutes = number(c, "minutes") ?? 0, Genres = (MiniJson.GetArray(c, "genres") ?? new List<object>()).OfType<string>().ToArray(),
                Seasons = (MiniJson.GetArray(c, "seasons") ?? new List<object>()).Select(MiniJson.AsArray).Where(s => s != null && s.Count == 2 && s[0] is long && s[1] is long)
                    .Select(s => new KeyValuePair<int, int>((int)(long)s[0], (int)(long)s[1])).ToArray()
            };
            return t;
        }
    }
}
