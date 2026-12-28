using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Movies;
using AceEngine.Util;
using PUi.Core;
using PUi.Gfx;
using PUi.Input;
using PUi.Theme;
using SkiaSharp;

namespace PUi.Screens
{
    /// <summary>
    /// The search of the films: every film and series that exists with the title typed, as posters, and after them what only the user's servers know. OK opens the card, which says who has it.
    /// The search goes to the network, so it waits for the user to stop typing (or to confirm).
    /// </summary>
    public sealed class MoviesScreen : QueryScreen
    {
        /// <summary>From the last letter to the search.</summary>
        public const double SettleSecs = 0.8;
        /// <summary>The same with the keyboard on the screen, where a letter takes longer: one search per letter would be a waste for everybody.</summary>
        public const double SlowSettleSecs = 3;
        private const int MaxShown = 120;

        /// <summary>A result: a card of the catalogue (Title = null: it is looked for in the servers when it opens), or what the servers say and, when it arrives, its card.</summary>
        private sealed class Result { public MovieTitle Title; public MovieInfo Info; public bool Asked; public Focusable Item; }

        private List<Result> _results = new List<Result>();
        private string _status = "", _searched = "";
        /// <summary>What the servers have answered, and whether the catalogue has not.</summary>
        private MovieSearchResult _servers;
        private bool _noCatalog;
        /// <summary>The screen was left with the titles on it and the servers still being asked.</summary>
        private bool _unfinished;
        private bool _searching;
        /// <summary>The text was confirmed: when the results arrive the focus goes to the first one.</summary>
        private bool _toFirst;
        private double _searchAt = double.PositiveInfinity;
        private CancellationTokenSource _searchCts, _infoCts;
        private float _statusY, _statusH, _gridTop, _cellH, _captionH;

        public override Section Section { get { return Section.Movies; } }
        public override string Name { get { return ResultsMode ? "Movies '" + _query + "'" : "Movies"; } }
        protected override string Placeholder { get { return "Buscar películas y series"; } }
        protected override bool FieldBusy { get { return _searching; } }
        protected override Focusable FirstResult { get { return _results.Count > 0 && _searched == _query.Trim() ? _results[0].Item : null; } }
        private IMovieService Movies { get { return Ctx.Services.Movies; } }

        /// <param name="query">What to look for when it opens.</param>
        public MoviesScreen(string query = null) { _query = query ?? ""; }

        protected override void OnEnter(bool first)
        {
            _infoCts = new CancellationTokenSource();
            Layout();
            Build();
            if (first) { SetFocus(_field, Ctx.Now, true); if (_query.Trim().Length >= 2) { StartSearch(_query.Trim()); _toFirst = true; } }
            else if (_unfinished) StartSearch(_searched, true);
            else if (ResultsMode && _searched != _query.Trim()) _searchAt = Ctx.Now;                // it was left in the middle of a search
        }

        public override void Leave()
        {
            base.Leave();
            _unfinished = _searching && _searched == _query.Trim();
            StopSearch();
            _infoCts.Cancel();
            foreach (var r in _results) if (r.Info == null) r.Asked = false;
        }

        // ---------------------------------------------------------------- the search
        protected override void OnQueryChanged()
        {
            StopSearch();
            if (_query.Trim().Length < 2) { _results.Clear(); _status = ""; _searched = ""; _searchAt = double.PositiveInfinity; Build(); return; }
            _searchAt = Ctx.Now + (SlowKeyboard ? SlowSettleSecs : SettleSecs);
        }

        protected override void OnCommit(string query)
        {
            if (query == _searched) return;
            if (!_searching) StartSearch(query);
            _toFirst = true;
        }

        private void StopSearch()
        {
            if (_searchCts != null) _searchCts.Cancel();
            _searchCts = null; _searching = false; _toFirst = false;
        }

        /// <param name="onlyServers">The titles are already on the screen.</param>
        private void StartSearch(string q, bool onlyServers = false)
        {
            StopSearch();
            _searchAt = double.PositiveInfinity; _unfinished = false;
            if (Movies == null) return;
            var cts = _searchCts = new CancellationTokenSource();
            _searching = true;
            if (!onlyServers) { _status = "Buscando…"; Build(); }
            var movies = Movies;
            Task.Run(async () =>
            {
                MovieSearchResult res = null;
                IReadOnlyList<MovieInfo> known = null;
                string error = null;
                var servers = movies.SearchAsync(q, cts.Token);
                if (!onlyServers)
                {
                    try { known = await movies.SearchCatalogAsync(q, cts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
                    catch (Exception ex) { AceLog.Warn("ui", "film catalogue search: " + ex.Message); }
                    Ctx.Nav.Post(() => { if (!cts.IsCancellationRequested) ShowCatalog(q, known); });
                }
                try { res = await servers.ConfigureAwait(false); }
                catch (OperationCanceledException) when (cts.IsCancellationRequested) { return; }
                catch (Exception ex) { AceLog.Warn("ui", "film search: " + ex.Message); error = ex.Message; }
                Ctx.Nav.Post(() => { if (!cts.IsCancellationRequested) ShowResults(q, res, error); });
            });
        }

        /// <summary>The catalogue answers before the servers: its titles are shown while these are still being waited for.</summary>
        private void ShowCatalog(string q, IReadOnlyList<MovieInfo> known)
        {
            _noCatalog = known == null; _servers = null;
            _results = known == null ? new List<Result>() : known.Take(MaxShown).Select(i => new Result { Info = i, Asked = true }).ToList();
            Scroll.Snap(0);
            if (_results.Count == 0) { Build(); return; }
            _searched = q;
            _status = Titles(_results.Count) + " · mirando en tus servidores…";
            Show();
        }

        private void ShowResults(string q, MovieSearchResult res, string error)
        {
            _searching = false; _searched = q; _servers = res;
            if (res != null)
            {
                var known = _results.Where(r => r.Title == null).Select(r => r.Info).ToList();
                _results.AddRange(res.Titles.Where(t => t.Season.HasValue || t.Episode.HasValue || !known.Any(i => Same(i, t))).Take(Math.Max(0, MaxShown - _results.Count)).Select(t => new Result { Title = t }));
            }
            _status = res != null ? Summary(_results.Count, res, _noCatalog) : (_results.Count > 0 ? Titles(_results.Count) + " · tus servidores no se han podido mirar: " : "No se ha podido buscar: ") + error;
            Show();
            _toFirst = false;
        }

        private void Show()
        {
            Build();
            if (_toFirst && Focused == _field && FirstResult != null) SetFocus(FirstResult, Ctx.Now);
            Ctx.Nav.Invalidate();
        }

        private static bool Same(MovieInfo i, MovieTitle t)
        {
            var name = MovieText.Key(t.Title);
            return (MovieText.Key(i.Title) == name || MovieText.Key(i.OriginalTitle) == name) && (!i.Year.HasValue || !t.Year.HasValue || Math.Abs(i.Year.Value - t.Year.Value) <= 1);
        }

        private static string Titles(int n) { return n == 1 ? "1 título" : n + " títulos"; }

        /// <summary>"12 títulos · sin respuesta: casa, trastero".</summary>
        public static string Summary(int titles, MovieSearchResult res, bool noCatalog = false)
        {
            return (titles == 0 ? "Sin resultados" : Titles(titles)) + (noCatalog ? " · el catálogo no responde" : "") + (res.Sources.Count == 0 ? " · no hay ningún servidor configurado" : MovieCards.Down(res.Sources));
        }

        private int _asking;
        /// <summary>Asks for the cards of the results that are on screen or about to be.</summary>
        private void AskInfo(double now)
        {
            if (Movies == null || !Movies.HasInfo) return;
            float top = Scroll.Offset(now) + Scroll.ViewTop - _cellH, bottom = Scroll.Offset(now) + Scroll.ViewBottom + _cellH;
            foreach (var r in _results)
            {
                if (r.Asked || r.Item.R.Bottom < top || r.Item.R.Top > bottom) continue;
                r.Asked = true; _asking++;
                var one = r; var ct = _infoCts.Token;
                Task.Run(async () =>
                {
                    MovieInfo info = null;
                    try { info = await Movies.GetInfoAsync(one.Title, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { AceLog.Warn("ui", "film card: " + ex.Message); }
                    Ctx.Nav.Post(() =>
                    {
                        _asking--;
                        if (info == null) return;
                        one.Info = info;
                        // the server had it under its original name: it was already among the titles of the catalogue
                        if (!one.Title.Season.HasValue && !one.Title.Episode.HasValue && info.Id > 0 && _results.Any(x => x.Title == null && x.Info.Id == info.Id && x.Info.IsSeries == info.IsSeries) && _results.Remove(one))
                        {
                            if (_servers != null) _status = Summary(_results.Count, _servers, _noCatalog);
                            Build();
                        }
                        Ctx.Nav.Invalidate();
                    });
                });
            }
        }

        // ---------------------------------------------------------------- layout
        private void Layout()
        {
            LayoutField();
            _statusY = _fieldY + _fieldH + (Ctx.Compact ? 10 : 20);
            _statusH = Ctx.Compact ? 24 : 34;
            _gridTop = _statusY + _statusH + (Ctx.Compact ? 12 : 26);
            _captionH = Ctx.Compact ? 40 : 58;
            Scroll.Margin = Ctx.Compact ? 12 : 28;
        }

        protected override void OnSurfaceChanged(double now) { Layout(); Build(); Ctx.Nav.Invalidate(); }

        private void Build()
        {
            string focusId = Focused != null && !RailFocused ? Focused.Id : null;
            Content.Clear(); Content.Add(_field);
            float gap = Ctx.Compact ? 12 : 24, width = _right - _left;
            int cols = !Ctx.Compact ? 7 : Ctx.Style.Phone ? 3 : (int)Math.Max(4, Math.Floor((width + gap) / 160));
            float w = (width - gap * (cols - 1)) / cols, h = (float)Math.Round(w * 1.5f);
            _cellH = h + 4 + _captionH + (Ctx.Compact ? 10 : 20);
            for (int i = 0; i < _results.Count; i++)
            {
                float x = _left + (i % cols) * (w + gap), y = _gridTop + (i / cols) * _cellH;
                _results[i].Item = new Focusable { Id = "movie:" + i, Group = "movies", FocusScale = Ctx.Compact ? 1.03f : 1.06f, R = new SKRect(x, y, x + w, y + h), Tag = i };
                Content.Add(_results[i].Item);
            }
            Scroll.ViewTop = Ctx.Compact ? _statusY : Tokens.MainTop;
            Scroll.ViewBottom = Ctx.Compact ? Ctx.Style.Main.Bottom : Tokens.H - Tokens.MainBottom;
            Scroll.ContentHeight = _results.Count == 0 ? 0 : _gridTop + ((_results.Count + cols - 1) / cols) * _cellH;
            ResetWarm();
            if (focusId != null)
            {
                var keep = Content.FirstOrDefault(f => f.Id == focusId) ?? _field;
                Focused = null;
                SetFocus(keep, Ctx.Now, true);
            }
        }

        // the title under the last row has to be seen too, not only its poster
        protected override void OnFocusChanged(Focusable f, double now)
        {
            if (f.Group == "movies" && !PointerFocus) Scroll.EnsureVisible(new SKRect(f.R.Left, f.R.Top, f.R.Right, f.R.Bottom + _captionH), now);
        }

        // ---------------------------------------------------------------- keys
        protected override void Activate(Focusable item)
        {
            if (item.Group != "movies") return;
            var r = _results[(int)item.Tag];
            Ctx.Nav.Push(r.Title != null ? new MovieScreen(r.Title, r.Info) : new MovieScreen(r.Info));
        }

        // ---------------------------------------------------------------- frame
        protected override void OnUpdate(double now)
        {
            if (now >= _searchAt) StartSearch(_query.Trim());
            AskInfo(now);
        }

        protected override bool ShowsProgress(double now) { return _searching || !double.IsPositiveInfinity(_searchAt); }
        protected override bool ExtraAnimating(double now) { return base.ExtraAnimating(now) || _results.Count > 0 && Ctx.Posters.Fading(now); }

        protected override void DrawContent(SKCanvas c, double now)
        {
            float sy = Scroll.Offset(now);
            c.Save();
            if (Ctx.Compact) c.ClipRect(new SKRect(Ctx.Style.Main.Left, _statusY - 4, Ctx.Style.Main.Right, Ctx.Style.Main.Bottom + 8));
            c.Translate(0, -sy);
            if (!Ctx.Compact) DrawField(c, now);
            if (_results.Count == 0 && _status.Length == 0) DrawIntro(c);
            else
            {
                float size = Ctx.Compact ? 13 : 18;
                Ctx.Gx.DrawText(c, Ctx.Gx.Ellipsize(_status, size, 600, _right - _left), _left + (Ctx.Compact ? 4 : 0), Ctx.Gx.Baseline(_statusY, _statusH, size, 600), size, 600, Tokens.TextA(0.62f));
            }
            float top = sy + Scroll.ViewTop - _cellH, bottom = sy + Scroll.ViewBottom + 40;
            foreach (var r in _results) if (r.Item != Focused && r.Item.R.Bottom > top && r.Item.R.Top < bottom) DrawResult(c, r, now);
            if (Focused != null && Focused.Group == "movies") DrawResult(c, _results[(int)Focused.Tag], now);
            c.Restore();
            DrawKeyboard(c, now);
        }

        private static readonly MovieTitle NoTitle = new MovieTitle();
        private void DrawResult(SKCanvas c, Result r, double now) { MovieCards.Poster(Ctx, c, r.Item, r.Title ?? NoTitle, r.Info, now, _captionH); }

        /// <summary>With nothing typed: where it is going to be looked for.</summary>
        private void DrawIntro(SKCanvas c)
        {
            var gx = Ctx.Gx;
            bool small = Ctx.Compact;
            float size = small ? 14 : 20, lh = size * 1.6f, y = _statusY + (small ? 4 : 8);
            var names = Movies == null ? new string[0] : Movies.SourceNames;
            var lines = new List<string>();
            if (Movies != null && Movies.HasInfo) lines.Add("Escribe el título de cualquier película o serie");
            lines.Add(names.Count == 0 ? "No hay ningún servidor configurado (movieServers o serverDirectory en config.json)" : "Se mira si está en: " + string.Join(", ", names.Take(5)) + (names.Count > 5 ? " y " + (names.Count - 5) + " más" : ""));
            lines.Add("Para ir a un episodio, escribe la temporada y el episodio: «título 1x02»");
            if (Movies != null && Movies.HasInfo) lines.Add(Movies.InfoNotice);
            foreach (var line in lines)
                foreach (var l in gx.WrapText(line, size, 600, _right - _left - 8, 3))
                {
                    gx.DrawText(c, l, _left + 4, gx.Baseline(y, lh, size, 600), size, 600, Tokens.TextA(0.55f));
                    y += lh;
                }
        }

        protected override SKRect? ContentClip(Focusable f, double now)
        {
            if (!Ctx.Compact) return ContentRegion;
            var m = Ctx.Style.Main;
            return f == _field ? CanvasRect : new SKRect(m.Left, _statusY - 4, m.Right, m.Bottom);
        }

        protected override float RadiusOf(Focusable f) { return f == _field ? _field.R.Height / 2 : Ctx.Compact ? 14 : 18; }

        public override string Describe() { return base.Describe() + " query='" + _query + "' results=" + _results.Count + (_searching ? " searching" : "") + (_asking > 0 ? " asking" : "") + KeyboardState; }
    }
}
