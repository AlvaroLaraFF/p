using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Movies;
using AceEngine.App.Tv;
using AceEngine.Sources;
using AceEngine.Util;
using PUi.Core;
using PUi.Gfx;
using PUi.Motion;
using PUi.Theme;
using SkiaSharp;

namespace PUi.Screens
{
    /// <summary>
    /// The card of a film: poster, year, genres, synopsis and the versions the servers have of it, best first. OK on a version plays it. A title of the catalogue is looked for in the servers
    /// when its card opens. The card of a series has its seasons instead; OK on one shows its episodes, and OK on an episode opens the card of the episode.
    /// </summary>
    public sealed class MovieScreen : SectionScreen
    {
        private MovieTitle _title;
        private MovieInfo _info;
        /// <summary>It comes from the catalogue: nobody has been asked yet whether they have it.</summary>
        private bool _locate;
        private WatchedTitle _goOn;
        /// <summary>The card the versions were asked for with, where the language of the title is written down as soon as it is known.</summary>
        private MovieInfo _askedWith;
        /// <summary>The card of a whole series, and which of its seasons is open.</summary>
        private readonly bool _series;
        private int _open;
        private readonly Dictionary<int, IReadOnlyList<EpisodeInfo>> _episodes = new Dictionary<int, IReadOnlyList<EpisodeInfo>>();
        private bool _asking;
        private bool _detailed;
        private List<MovieRelease> _releases;
        /// <summary>The same ones as the service sorts them, without what is known of who shares them.</summary>
        private List<MovieRelease> _offered;
        private ReleaseChecks _checks;
        /// <summary>There can still be more versions.</summary>
        private bool _searching;
        private string _error;
        private CancellationTokenSource _cts;
        private readonly List<Focusable> _rows = new List<Focusable>();
        private readonly Focusable _retry = new Focusable { Id = "retry", Group = "retry", FocusScale = 1.03f };

        // the page, from Layout()
        private SKRect _poster, _retryBox;
        private float _x, _w, _titleY, _factsX, _factsY, _platformsY, _overviewY, _headY, _rowsY;
        private List<string> _titleLines = new List<string>(), _facts = new List<string>(), _platforms = new List<string>(), _overview = new List<string>();
        private float TitleSize { get { return Ctx.Compact ? 24 : 50; } }
        private float TextSize { get { return Ctx.Compact ? 14 : 21; } }
        private float FactsSize { get { return Ctx.Compact ? 13 : 20; } }

        /// <summary>A title that is known to be in some server (a result of the search).</summary>
        public MovieScreen(MovieTitle title, MovieInfo info) { _title = title; _info = info; }

        /// <summary>A title of the catalogue.</summary>
        public MovieScreen(MovieInfo info)
        {
            _title = new MovieTitle { Title = info.Title, Year = info.Year }; _info = info;
            _series = info.IsSeries; _locate = !_series;
        }

        /// <summary>What was left half way: it plays at once from where it was, and its card is what there is when the player is left. The next episode of a series has to be chosen first.</summary>
        public MovieScreen(WatchedTitle w)
        {
            _title = w.Title; _info = w.Info ?? new MovieInfo { Title = w.Title.Title, Year = w.Title.Year, IsSeries = w.Title.Season.HasValue };
            _locate = true; _detailed = _title.Season.HasValue;
            _goOn = w.Link.Length > 0 ? w : null;
        }

        private MovieScreen(MovieInfo series, EpisodeInfo e)
        {
            string about = e.Title.Length == 0 ? e.Overview : "«" + e.Title + "». " + e.Overview;
            _title = new MovieTitle { Title = series.Title, Year = series.Year, Season = e.Season, Episode = e.Number, Description = about };
            _info = series; _detailed = true; _locate = true;
        }

        public override Section Section { get { return Section.Movies; } }
        public override string Name { get { return "Movie " + _title.Title; } }
        public override bool IsRoot { get { return false; } }

        protected override void OnEnter(bool first)
        {
            _cts = new CancellationTokenSource();
            Layout();
            if (_goOn != null)
            {
                var play = FilmPlay.Open(_goOn); var ct = _cts.Token;
                _goOn = null;
                Ctx.Nav.Post(() => { if (!ct.IsCancellationRequested) Ctx.Nav.Push(new PlayerScreen(play)); });
                return;
            }
            if (!_detailed) LoadInfo();
            if (_series) { if (_open > 0 && !_episodes.ContainsKey(_open)) LoadEpisodes(_open); }
            else if (_releases == null || _searching) LoadReleases();                                      // somebody who started to watch one while there were more to come
            else CheckReleases();
        }

        public override void Leave() { base.Leave(); _cts.Cancel(); _asking = false; StopChecks(); }
        public override void Suspend() { base.Suspend(); StopChecks(); }                                   // they would start the engine again in the background
        public override void Resume() { base.Resume(); CheckReleases(); }

        // ---------------------------------------------------------------- who shares them
        private void StopChecks() { if (_checks != null) _checks.Dispose(); _checks = null; }

        /// <summary>The versions there are now, from the service. They are asked for from the first one on, and put in order as they answer.</summary>
        private void TakeReleases(List<MovieRelease> list) { _offered = list; _releases = list == null ? null : MovieText.ByAnswer(list, Voice()); CheckReleases(); }

        private void CheckReleases()
        {
            if (_offered == null || Ctx.Services.Releases == null) return;
            if (_checks == null)
            {
                ReleaseChecks mine = null;
                mine = _checks = new ReleaseChecks(Ctx.Services.Releases, () => Ctx.Nav.Post(() => { if (_checks == mine) OnAnswers(); }));
            }
            _checks.Offer(_offered);
        }

        private void OnAnswers()
        {
            // a finger that is already going through the list does not have it moved under it: the marks are enough
            if (!(Ctx.TouchFirst && UserMoved)) { _releases = MovieText.ByAnswer(_offered, Voice()); Layout(); }
            Ctx.Nav.Invalidate();
        }

        private string Original { get { return _info != null && _info.OriginalLanguage.Length > 0 ? _info.OriginalLanguage : _askedWith != null ? _askedWith.OriginalLanguage : ""; } }
        private OriginalVoice Voice() { return new OriginalVoice(Original, _info == null ? "" : _info.OriginalTitle, _info == null ? _title.Title : _info.Title); }

        // ---------------------------------------------------------------- data
        private void LoadInfo()
        {
            var movies = Ctx.Services.Movies; var ct = _cts.Token;
            Task.Run(async () =>
            {
                try
                {
                    var info = _info ?? await movies.GetInfoAsync(_title, ct).ConfigureAwait(false);
                    if (info != null) info = await movies.GetDetailsAsync(info, ct).ConfigureAwait(false);
                    Ctx.Nav.Post(() => { if (ct.IsCancellationRequested) return; _detailed = true; if (info != null) _info = info; ShowSeasons(); Layout(); Ctx.Nav.Invalidate(); });
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { AceLog.Warn("ui", "film card: " + ex.Message); }
            });
        }

        /// <summary>A series: its seasons came with the card. With only one, it is opened.</summary>
        private void ShowSeasons()
        {
            if (!_series) return;
            _error = _info.Seasons.Length == 0 ? "No se han podido cargar las temporadas" : null;
            if (_info.Seasons.Length == 1 && _open == 0) LoadEpisodes(_info.Seasons[0].Key);
        }

        private void LoadEpisodes(int season)
        {
            _open = season; _asking = true;
            var movies = Ctx.Services.Movies; var ct = _cts.Token; var info = _info;
            Task.Run(async () =>
            {
                IReadOnlyList<EpisodeInfo> list = null;
                try { list = await movies.GetEpisodesAsync(info, season, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception ex) { AceLog.Warn("ui", "episodes: " + ex.Message); }
                Ctx.Nav.Post(() =>
                {
                    if (ct.IsCancellationRequested) return;
                    if (_open == season) _asking = false;
                    // without their names they can still be chosen: how many there are is known
                    _episodes[season] = list != null && list.Count > 0 ? list
                        : Enumerable.Range(1, info.Seasons.First(s => s.Key == season).Value).Select(n => new EpisodeInfo { Season = season, Number = n }).ToList();
                    Layout(); Ctx.Nav.Invalidate();
                });
            });
        }

        private static bool CanBeWatched(MovieRelease r) { return LinkEntry.FromTorrent("", r.Link, r.FilePath).Kind == LinkKind.Torrent; }

        private void LoadReleases()
        {
            _error = null; _searching = true;
            Layout();
            var movies = Ctx.Services.Movies; var ct = _cts.Token;
            var title = _title; var info = _askedWith = _info;
            Task.Run(async () =>
            {
                List<MovieRelease> list = null;
                string error = null, down = "";
                try
                {
                    if (_locate)
                    {
                        var res = await movies.FindReleasesAsync(info, title.Season, title.Episode, some =>
                        {
                            some = some.Where(CanBeWatched).ToList();
                            if (some.Count > 0) Ctx.Nav.Post(() => { if (ct.IsCancellationRequested || !_searching || _releases != null && _releases.Count > some.Count) return; TakeReleases(some); Layout(); Ctx.Nav.Invalidate(); });
                        }, ct).ConfigureAwait(false);
                        down = MovieCards.Down(res.Sources);
                        if (res.Sources.Count == 0) error = "No hay ningún servidor configurado";
                        else if (!res.Known) error = "No está en ninguno de tus servidores" + down;
                        else { list = res.Releases; if (title.Description.Length == 0) title.Description = res.Description; }
                    }
                    else list = await movies.GetReleasesAsync(title, ct).ConfigureAwait(false);
                    if (error == null) list = list.Where(CanBeWatched).ToList();
                    if (error == null && list.Count == 0) error = "Ningún servidor tiene una versión que se pueda ver" + down;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception ex) { AceLog.Warn("ui", "film versions: " + ex.Message); error = "No se han podido pedir las versiones: " + ex.Message; }
                Ctx.Nav.Post(() => { if (ct.IsCancellationRequested) return; _searching = false; TakeReleases(error == null ? list : null); _error = error; Layout(); Ctx.Nav.Invalidate(); });
            });
        }

        // ---------------------------------------------------------------- layout
        protected override void OnSurfaceChanged(double now) { Layout(); Ctx.Nav.Invalidate(); }

        private void Layout()
        {
            var gx = Ctx.Gx;
            string title = _info != null ? _info.Title : _title.Title;
            string overview = _info != null && _info.Overview.Length > 0 && !(_title.Episode.HasValue && _title.Description.Length > 0) ? _info.Overview : _title.Description;
            float left, top, right, textLine = TextSize * 1.5f, titleLine = TitleSize * 1.16f;
            float below;                                                                                 // where what goes under the poster starts, if the text is beside it
            if (Ctx.Compact)
            {
                var st = Ctx.Style;
                left = st.ListL; right = st.ListR; top = st.HeaderCy + st.HeaderBtn / 2 + 12;
                float pw = st.Phone ? 116 : 180;
                _poster = new SKRect(left, top, left + pw, top + pw * 1.5f);
                _x = _poster.Right + 16;
                Scroll.Margin = 12; Scroll.ViewTop = top - 8; Scroll.ViewBottom = st.Main.Bottom;
            }
            else
            {
                left = Tokens.MainLeft; right = Tokens.MainLeft + Tokens.MainWidth; top = 96;
                _poster = new SKRect(left, top, left + 320, top + 480);
                _x = _poster.Right + 56;
                Scroll.ViewTop = Tokens.MainTop; Scroll.ViewBottom = Tokens.H - Tokens.MainBottom;
            }
            _w = right - _x;
            _titleY = top + (Ctx.Compact ? 0 : 4);
            _titleLines = gx.WrapText(title, TitleSize, 800, _w, Ctx.Compact ? 3 : 2);
            _factsY = _titleY + _titleLines.Count * titleLine + (Ctx.Compact ? 6 : 14);
            float ratingW = Rated ? FactsSize * 2.3f + gx.MeasureText(MovieCards.Rating(_info.Rating), FactsSize, 700) : 0;
            _factsX = _x + (Ctx.Compact ? 0 : ratingW);                                                   // small screens: the rating on its own line, over the rest
            _facts = gx.WrapText(MovieCards.Facts(_title, _info), FactsSize, 600, _x + _w - _factsX, Ctx.Compact ? 2 : 1);
            float factsBottom = _factsY + FactsSize * 1.5f * Math.Max(1, _facts.Count + (Ctx.Compact && Rated ? 1 : 0));
            _platformsY = factsBottom;
            _platforms = _info == null || _info.Platforms.Length == 0 ? new List<string>() : gx.WrapText("En streaming: " + string.Join(", ", _info.Platforms) + " (según JustWatch)", FactsSize, 600, _w, 2);
            factsBottom += _platforms.Count * FactsSize * 1.5f;
            // a phone: the synopsis and the versions take the whole width, under the poster
            bool under = Ctx.Compact && Ctx.Style.Phone;
            below = under ? Math.Max(_poster.Bottom, factsBottom) + 16 : factsBottom + 14;
            _overviewY = below;
            _overview = gx.WrapText(overview, TextSize, 500, under ? right - left : _w, under ? 8 : Ctx.Compact ? 6 : 7);
            float rx = under ? left : _x, rw = right - rx;
            _headY = _overviewY + _overview.Count * textLine + (Ctx.Compact ? 14 : 26);
            _rowsY = _headY + (Ctx.Compact ? 34 : 48);
            float rowH = MovieCards.ReleaseHeight(Ctx), gap = Ctx.Compact ? 10 : 14;

            string focusId = Focused != null && !RailFocused ? Focused.Id : null;
            var chosen = focusId != null && UserMoved ? Focused.Tag as MovieRelease : null;                // the focus goes with its version when the order changes; if nobody has touched it, with the best one
            Content.Clear(); _rows.Clear();
            int n = _releases == null ? 0 : _releases.Count;
            for (int i = 0; i < n; i++)
                _rows.Add(new Focusable { Id = "release:" + i, Group = "rows", FocusScale = 1.012f, Tag = _releases[i], R = new SKRect(rx, _rowsY + i * (rowH + gap), rx + rw, _rowsY + i * (rowH + gap) + rowH) });
            float bottom = _rowsY + n * (rowH + gap);
            if (_series && _detailed) bottom = LayoutSeasons(rx, rx + rw);
            Content.AddRange(_rows);
            if (_error != null)
            {
                float bw = gx.MeasureText("Reintentar", TextSize, 700) + 56, bh = Ctx.Compact ? 48 : 60, by = _rowsY + textLine * 2 + 8;
                _retry.R = _retryBox = new SKRect(rx, by, rx + bw, by + bh);
                Content.Add(_retry);
                bottom = by + bh;
            }
            Scroll.ContentHeight = Math.Max(_poster.Bottom, bottom) + (Ctx.Compact ? 8 : 0);
            ResetWarm();
            if (Content.Count == 0) { if (!RailFocused && Focused != null) { Focused.SetFocused(false, Ctx.Now, true); Focused = null; } return; }
            if (RailFocused && UserMoved) return;
            if (!RailFocused) Focused = null;
            SetFocus((chosen == null ? null : Content.FirstOrDefault(f => f.Tag == chosen)) ?? Content.FirstOrDefault(f => f.Id == focusId) ?? Content[0], Ctx.Now, true);
            // the first version is in view with the page at its top: the synopsis is not scrolled away before it can be read
            if (focusId == null && Content[0].R.Bottom + Scroll.Margin <= Scroll.ViewBottom) Scroll.Snap(0);
        }

        /// <summary>The seasons, and under the open one its episodes. Returns where they end.</summary>
        private float LayoutSeasons(float left, float right)
        {
            float y = _rowsY, h = Ctx.Compact ? 52 : 68, gap = Ctx.Compact ? 8 : 12, indent = Ctx.Compact ? 16 : 36;
            foreach (var s in _info.Seasons)
            {
                _rows.Add(new Focusable { Id = "season:" + s.Key, Group = "rows", FocusScale = 1.012f, Tag = s, R = new SKRect(left, y, right, y + h) });
                y += h + gap;
                IReadOnlyList<EpisodeInfo> list;
                if (s.Key != _open || !_episodes.TryGetValue(s.Key, out list)) continue;
                foreach (var e in list)
                {
                    _rows.Add(new Focusable { Id = "episode:" + s.Key + ":" + e.Number, Group = "rows", FocusScale = 1.012f, Tag = e, R = new SKRect(left + indent, y, right, y + h) });
                    y += h + gap;
                }
            }
            return y;
        }

        // ---------------------------------------------------------------- keys
        protected override void Activate(Focusable item)
        {
            if (item == _retry && _series) { _error = null; _detailed = false; LoadInfo(); Layout(); return; }
            if (item == _retry) { StopChecks(); TakeReleases(null); LoadReleases(); return; }
            if (item.Tag is EpisodeInfo) { Ctx.Nav.Push(new MovieScreen(_info, (EpisodeInfo)item.Tag)); return; }
            if (item.Tag is KeyValuePair<int, int>)
            {
                int season = ((KeyValuePair<int, int>)item.Tag).Key;
                if (_open == season) { _open = 0; _asking = false; }
                else if (_episodes.ContainsKey(season)) { _open = season; _asking = false; }
                else LoadEpisodes(season);
                Layout(); Ctx.Nav.Invalidate();
                return;
            }
            var v = (MovieRelease)item.Tag;
            var play = FilmPlay.Open(_title, _info, v, Original);
            var voice = Voice();
            play.Film.Others.AddRange(_releases.Where(r => r != v && r.Answer != ReleaseAnswer.Silent && !r.Traits.Cinema && voice.Alike(r, v)).Take(FilmPlay.MostOthers));
            play.Film.PositionMs = Ctx.Services.Watching.PositionOf(_title, _info);
            Ctx.Nav.Push(new PlayerScreen(play));
        }

        // ---------------------------------------------------------------- drawing
        /// <summary>With so many without an answer and none with one, it is not only the versions.</summary>
        private const int NobodyAnswers = 5;
        private bool Checking { get { return _checks != null && _checks.Busy; } }
        private bool Loading { get { return _series ? !_detailed || _asking : _searching || Checking; } }

        private string Heading()
        {
            if (_series) return !_detailed ? "Cargando las temporadas…" : _asking ? "Cargando los episodios…" : _info.Seasons.Length == 0 ? "" : _info.Seasons.Length == 1 ? "1 temporada" : _info.Seasons.Length + " temporadas";
            if (_releases != null)
            {
                int ok = _releases.Count(r => r.Answer == ReleaseAnswer.Answers), dead = _releases.Count(r => r.Answer == ReleaseAnswer.Silent);
                if (ok == 0 && dead >= NobodyAnswers && !Checking) return Ctx.Compact ? "No responde ninguna: ¿será la conexión?" : "No responde ninguna de las " + dead + " comprobadas: puede ser tu conexión";
                string many = _releases.Count == 1 ? "1 versión" : _releases.Count + " versiones", now = ok == 0 ? "" : ok == 1 ? " · 1 responde" : " · " + ok + " responden";
                if (now.Length == 0) return MovieCards.Where(_releases) + (_searching ? ". Buscando más…" : "");
                return many + now + (_searching && !Ctx.Compact ? ". Buscando más…" : "");
            }
            if (!Loading) return "";
            int n = _locate ? Ctx.Services.Movies.SourceNames.Count : 0;
            return n == 0 ? "Buscando versiones…" : "Buscando en " + (n == 1 ? Ctx.Services.Movies.SourceNames[0] : n + " servidores") + "…";
        }

        private void DrawRow(SKCanvas c, Focusable f, double now, bool warm = false)
        {
            var v = f.Tag as MovieRelease;
            if (v != null) { MovieCards.Release(Ctx, c, f, v, now, warm); return; }
            var e = f.Tag as EpisodeInfo;
            if (e != null) { MovieCards.Line(Ctx, c, f, e.Number + ". " + (e.Title.Length > 0 ? e.Title : "Episodio " + e.Number), e.RuntimeMinutes > 0 ? MovieCards.Runtime(e.RuntimeMinutes) : "", false, false, now, warm); return; }
            var s = (KeyValuePair<int, int>)f.Tag;
            MovieCards.Line(Ctx, c, f, "Temporada " + s.Key, s.Value == 1 ? "1 episodio" : s.Value + " episodios", true, s.Key == _open, now, warm);
        }

        protected override bool ShowsProgress(double now) { return Loading; }
        protected override bool ExtraAnimating(double now) { return _info != null && Ctx.Posters.Fading(now); }

        protected override void WarmItem(SKCanvas c, Focusable f, double now) { if (f.Group == "rows" && _rows.IndexOf(f) < 12) DrawRow(c, f, now, true); }

        protected override void DrawHeader(SKCanvas c, double now) { DrawChrome(c, now); }

        protected override void DrawBehind(SKCanvas c, double now)
        {
            if (_info == null) return;
            float a;
            if (!_series && MovieCards.HasPicture(_info)) MovieCards.Blurred(Ctx, _info, now, out a);      // so that it is ready when a version is chosen
            float w = Ctx.Compact ? Ctx.CW : Tokens.W, bw = Ctx.Compact && Ctx.Style.Phone ? w : w * 0.71f, bh = bw * 9 / 16, y = -Scroll.Offset(now) * 0.5f;
            var back = Ctx.Posters.Backdrop(_info.BackdropPath, bw, bh, Ctx.K, now, out a);
            if (back != null) Ctx.Gx.DrawImage(c, back, new SKRect(w - bw, y, w, y + bh), 0.42f * a);
        }

        protected override void DrawContent(SKCanvas c, double now)
        {
            var gx = Ctx.Gx;
            float sy = Scroll.Offset(now);
            c.Save();
            if (Ctx.Compact) c.ClipRect(new SKRect(Ctx.Style.Main.Left, Scroll.ViewTop, Ctx.Style.Main.Right, Ctx.Style.Main.Bottom + 8));
            c.Translate(0, -sy);
            DrawPoster(c, now);
            float titleLine = TitleSize * 1.16f, y = _titleY;
            foreach (var l in _titleLines) { gx.DrawText(c, l, _x, gx.Baseline(y, titleLine, TitleSize, 800), TitleSize, 800, Tokens.Text, -TitleSize * 0.024f); y += titleLine; }
            DrawFacts(c);
            float textLine = TextSize * 1.5f, tx = Ctx.Compact && Ctx.Style.Phone ? _poster.Left : _x;
            y = _overviewY;
            foreach (var l in _overview) { gx.DrawText(c, l, tx, gx.Baseline(y, textLine, TextSize, 500), TextSize, 500, Tokens.TextA(0.80f)); y += textLine; }
            // the versions
            float hs = Ctx.Compact ? 16 : 24, hh = hs * 1.4f;
            string head = Heading();
            gx.DrawText(c, head, tx, gx.Baseline(_headY, hh, hs, 800), hs, 800, Tokens.Text);
            if (Loading) Ctx.Fx.Spinner(c, tx + gx.MeasureText(head, hs, 800) + hs, _headY + hh / 2, hs * 0.9f, now, Tokens.Accent2);
            if (_error != null) DrawError(c, tx, textLine, now);
            float top = sy + Scroll.ViewTop - 120, bottom = sy + Scroll.ViewBottom + 40;
            foreach (var r in _rows) if (r != Focused && r.R.Bottom > top && r.R.Top < bottom) DrawRow(c, r, now);
            if (Focused != null && Focused.Group == "rows") DrawRow(c, Focused, now);
            c.Restore();
        }

        private void DrawPoster(SKCanvas c, double now)
        {
            var gx = Ctx.Gx;
            float rad = Ctx.Compact ? 14 : 24, a = 0;
            var img = _info == null ? null : Ctx.Posters.Poster(_info.PosterPath, _poster.Width, _poster.Height, rad, Ctx.K, now, out a);
            if (a < 0.999f)
            {
                gx.FillRR(c, _poster, rad, Tokens.White(0.06f));
                gx.StrokeRR(c, _poster, rad, 1, Tokens.White(0.10f));
                gx.DrawIcon(c, Icons.Film, (_poster.Left + _poster.Right) / 2, (_poster.Top + _poster.Bottom) / 2, _poster.Width * 0.24f, Tokens.TextA(0.28f), 1.4f);
            }
            if (img != null) gx.DrawImage(c, img, _poster, a);
        }

        private bool Rated { get { return _info != null && _info.Rating > 0; } }

        private void DrawFacts(SKCanvas c)
        {
            var gx = Ctx.Gx;
            float line = FactsSize * 1.5f, x = _x, y = _factsY;
            if (Rated)
            {
                gx.DrawIcon(c, Icons.Star, x + FactsSize / 2, y + line / 2, FactsSize * 1.05f, Tokens.Accent3);
                string r = MovieCards.Rating(_info.Rating);
                gx.DrawText(c, r, x + FactsSize * 1.3f, gx.Baseline(y, line, FactsSize, 700), FactsSize, 700, Tokens.Text);
                if (Ctx.Compact) y += line;
            }
            foreach (var l in _facts)
            {
                gx.DrawText(c, l, _factsX, gx.Baseline(y, line, FactsSize, 600), FactsSize, 600, Tokens.TextA(0.70f));
                y += line;
            }
            y = _platformsY;
            foreach (var l in _platforms) { gx.DrawText(c, l, _x, gx.Baseline(y, line, FactsSize, 600), FactsSize, 600, Tokens.TextA(0.55f)); y += line; }
        }

        private void DrawError(SKCanvas c, float x, float line, double now)
        {
            var gx = Ctx.Gx;
            float y = _headY;
            foreach (var l in gx.WrapText(_error, TextSize, 600, _poster.Left + (Ctx.Compact ? Ctx.Style.ListR - Ctx.Style.ListL : Tokens.MainWidth) - x, 3))
            {
                gx.DrawText(c, l, x, gx.Baseline(y, line, TextSize, 600), TextSize, 600, Tokens.Warn);
                y += line;
            }
            Cards.Card(Ctx, c, _retry, _retryBox.Height / 2, now, "mretry", 0.08f, Tokens.White(0.14f), 1, 20, 56, (cv, g, r, f) =>
                g.DrawTextAligned(cv, "Reintentar", (r.Left + r.Right) / 2, g.Baseline(r.Top, r.Height, TextSize, 700), TextSize, 700, Tokens.Text, 0.5f), null);
        }

        protected override SKRect? ContentClip(Focusable f, double now)
        {
            if (!Ctx.Compact) return ContentRegion;
            return new SKRect(Ctx.Style.Main.Left, Scroll.ViewTop, Ctx.Style.Main.Right, Ctx.Style.Main.Bottom);
        }

        public override string Describe() { return base.Describe() + (_series ? " seasons=" + (_info.Seasons.Length) + " open=" + _open : "") + " versions=" + (_releases == null ? "-" : _releases.Count + (_releases.Any(r => r.Answer != ReleaseAnswer.Unknown) ? " answers=" + string.Concat(_releases.Select(r => r.Answer.ToString()[0])) : "")) + (_error != null ? " error=" + _error : "") + (_detailed ? "" : " asking"); }
    }
}
