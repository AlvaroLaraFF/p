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
using PUi.Motion;
using PUi.Theme;
using SkiaSharp;

namespace PUi.Screens
{
    /// <summary>
    /// The home of the films: the catalogue in rows that slide sideways (what is most visited, each platform, the genres...) and the magnifier to look for a title by hand. OK opens the card
    /// of the title, which is where the servers are asked whether they have it. The rows are asked for when they are about to be seen, and their pages when their end is near.
    /// </summary>
    public sealed class CatalogScreen : SectionScreen
    {
        private const double RetrySecs = 30;
        private const int MaxPages = 10;
        private const string WatchingId = "watching";

        private sealed class Cell : Focusable { public Row Row; public int Index; public CatalogItem Item; }

        private sealed class Row
        {
            public CatalogRow Def;
            public readonly List<Cell> Cells = new List<Cell>();
            public readonly HashSet<string> Seen = new HashSet<string>();
            /// <summary>How far it is slid, in pixels.</summary>
            public readonly Anim Shift = new Anim(0, Bezier.Pop);
            public HStrip Strip;
            public int Pages;
            public bool Loading, Done;
            public double FailedAt = double.NegativeInfinity;
            public bool Failed { get { return !double.IsNegativeInfinity(FailedAt); } }
            /// <summary>Top of its title. A row that turned out to have nothing takes no room.</summary>
            public float Y;
            public bool Hidden { get { return Done && Cells.Count == 0; } }
        }

        private readonly List<Row> _rows = new List<Row>();
        private HStrip[] _strips = new HStrip[0];
        private bool _known, _asking, _hadInfo;
        private CancellationTokenSource _cts;

        // the page, from Layout()
        private float _left, _right, _top, _end, _titleSize, _titleH, _w, _h, _gap, _captionH, _pitchY;
        private List<string> _notice = new List<string>();
        private float _noticeY;
        private float NoticeSize { get { return Ctx.Compact ? 13 : 18; } }

        public override Section Section { get { return Section.Movies; } }
        public override string Name { get { return "Catalog"; } }
        private IMovieService Movies { get { return Ctx.Services.Movies; } }
        protected override IReadOnlyList<HStrip> Strips { get { return _strips; } }
        protected override SKRect? CastBox { get { return Ctx.Compact ? (Ctx.Style.SideRail ? Ctx.Style.RailCast : Ctx.Style.HeaderCastBox) : (SKRect?)null; } }

        protected override void OnEnter(bool first)
        {
            _cts = new CancellationTokenSource();
            FillWatching();
            Layout();
            if (first && Focused == null) FocusRail(Ctx.Now);
            if (!_known) AskRows();
        }

        public override void Leave()
        {
            base.Leave();
            _cts.Cancel();
            _asking = false;
            foreach (var r in _rows) r.Loading = false;
        }

        // ---------------------------------------------------------------- data
        /// <summary>The first row: what is half watched. It is not part of the catalogue, so it does not wait for it.</summary>
        private void FillWatching()
        {
            if (Movies == null) return;
            var items = Ctx.Services.Watching.Items;
            var row = _rows.FirstOrDefault(r => r.Def.Id == WatchingId);
            if (row == null)
            {
                if (items.Count == 0) return;
                _rows.Insert(0, row = NewRow(new CatalogRow { Id = WatchingId, Title = "Seguir viendo" }));
                row.Done = true;
                _strips = _rows.Select(r => r.Strip).ToArray();
            }
            string focused = Focused is Cell && ((Cell)Focused).Row == row ? "" : null;                              // the one that has just been watched is the first now
            row.Cells.Clear();
            foreach (var w in items)
            {
                var info = w.Info ?? new MovieInfo { Title = w.Title.Title, Year = w.Title.Year };
                row.Cells.Add(new Cell { Id = WatchingId + ":" + row.Cells.Count, Group = "posters", Row = row, Index = row.Cells.Count, Item = new CatalogItem { Info = info, Found = w.Title, Watched = w } });
            }
            if (focused == null) return;
            row.Shift.Snap(0);
            Layout();
            if (row.Cells.Count > 0) SetFocus(row.Cells[0], Ctx.Now, true); else FocusRail(Ctx.Now);
        }

        private void AskRows()
        {
            if (Movies == null) { _known = true; Layout(); return; }
            _asking = true;
            _hadInfo = Movies.HasInfo;
            var movies = Movies; var ct = _cts.Token;
            Task.Run(async () =>
            {
                IReadOnlyList<CatalogRow> rows = new CatalogRow[0];
                try { rows = await movies.GetCatalogAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception ex) { AceLog.Warn("ui", "film catalogue: " + ex.Message); }
                Ctx.Nav.Post(() =>
                {
                    if (ct.IsCancellationRequested) return;
                    _asking = false; _known = true;
                    _rows.RemoveAll(r => r.Def.Id != WatchingId);
                    foreach (var d in rows) _rows.Add(NewRow(d));
                    _strips = _rows.Select(r => r.Strip).ToArray();
                    Layout();
                    Ctx.Nav.Invalidate();
                });
            });
        }

        private Row NewRow(CatalogRow def)
        {
            var r = new Row { Def = def };
            r.Strip = new HStrip
            {
                Region = () => { float y = r.Hidden ? -10000 : r.Y - Scroll.Offset(Ctx.Now); return new SKRect(ContentRegion.Left, y + _titleH, ContentRegion.Right, y + _titleH + _h + _captionH); },
                Max = () => MaxShift(r), Get = now => r.Shift.Value(now), Set = v => r.Shift.Snap(v)
            };
            return r;
        }

        /// <summary>Asks for what is about to be seen: the first page of the rows near the screen and the next one of those that are near their end.</summary>
        private void AskPages(double now)
        {
            float top = Scroll.Offset(now) - _pitchY, bottom = Scroll.Target + Scroll.ViewBottom + 2 * _pitchY;
            foreach (var r in _rows)
            {
                if (r.Loading || r.Done || r.Y < top || r.Y > bottom || now - r.FailedAt < RetrySecs) continue;
                if (r.Cells.Count == 0 || r.Shift.Target + 2 * (_right - _left) > r.Cells.Count * (_w + _gap)) AskPage(r);
            }
        }

        private void AskPage(Row r)
        {
            r.Loading = true;
            var movies = Movies; var ct = _cts.Token;
            int page = r.Pages + 1;
            Task.Run(async () =>
            {
                IReadOnlyList<CatalogItem> items = null;
                try { items = await movies.GetCatalogPageAsync(r.Def, page, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception ex) { AceLog.Warn("ui", "film catalogue, " + r.Def.Id + ": " + ex.Message); }
                Ctx.Nav.Post(() =>
                {
                    if (ct.IsCancellationRequested) return;
                    r.Loading = false;
                    r.FailedAt = items == null ? Ctx.Now : double.NegativeInfinity;
                    if (items != null)
                    {
                        r.Pages = page;
                        r.Done = items.Count == 0 || page >= MaxPages;
                        foreach (var it in items)
                            if (r.Seen.Add(it.Info.IsSeries + "|" + it.Info.Id + "|" + it.Info.Title + "|" + it.Info.Year))           // the lists move while they are being read
                                r.Cells.Add(new Cell { Id = r.Def.Id + ":" + r.Cells.Count, Group = "posters", Row = r, Index = r.Cells.Count, Item = it });
                    }
                    Layout();
                    Ctx.Nav.Invalidate();
                });
            });
        }

        // ---------------------------------------------------------------- layout
        protected override void OnSurfaceChanged(double now)
        {
            Layout();
            foreach (var r in _rows) if (r.Shift.Target > MaxShift(r)) r.Shift.Snap(MaxShift(r));
            Ctx.Nav.Invalidate();
        }

        private float MaxShift(Row r) { return Math.Max(0, r.Cells.Count * (_w + _gap) - _gap - (_right - _left)); }

        private void Layout()
        {
            _top = LayoutHome();
            bool small = Ctx.Compact, phone = small && Ctx.Style.Phone;
            _left = small ? Ctx.Style.HomeL : Tokens.MainLeft; _right = small ? Ctx.Style.HomeR : Tokens.MainLeft + Tokens.MainWidth;
            _titleSize = phone ? 17 : small ? 20 : 27; _titleH = phone ? 34 : small ? 40 : 54;
            _w = phone ? 112 : small ? 140 : 176; _h = _w * 1.5f; _gap = phone ? 10 : small ? 14 : 22;
            _captionH = small ? 40 : 58; _pitchY = _titleH + _h + 4 + _captionH + (small ? 14 : 22);
            Scroll.Margin = small ? 12 : 28;
            Scroll.ViewTop = small ? Ctx.Style.Main.Top : Tokens.MainTop;
            Scroll.ViewBottom = small ? Ctx.Style.Main.Bottom : Tokens.H - Tokens.MainBottom;

            float y = _top;
            var notice = Ctx.Gx.WrapText(Notice(), NoticeSize, 600, _right - _left, 6);
            float noticeH = notice.Count * NoticeSize * 1.5f;
            bool first = !_hadInfo && _known;                                                     // what is missing goes before the rows; whose data they are, after them
            if (first) { _noticeY = y; y += noticeH + (small ? 14 : 24); }
            Content.Clear();
            foreach (var r in _rows)
            {
                r.Y = y;
                if (r.Hidden) continue;
                foreach (var cell in r.Cells)
                {
                    float x = _left + cell.Index * (_w + _gap);
                    cell.R = new SKRect(x, y + _titleH, x + _w, y + _titleH + _h);
                    cell.FocusScale = small ? 1.03f : 1.07f;
                    Content.Add(cell);
                }
                y += _pitchY;
            }
            _end = y;
            Content.Add(Magnifier);
            _notice = _known ? notice : new List<string>();
            if (!first) { _noticeY = y; y += noticeH; }
            Scroll.ContentHeight = y;
            ResetWarm();
            // the focus waits in the menu for the first row (they do not arrive in order), unless the user has already taken it somewhere
            if (Focused != null && (!RailFocused || UserMoved)) return;
            var start = _rows.FirstOrDefault(r => !r.Hidden && !r.Failed);
            if (start != null && start.Cells.Count > 0) SetFocus(start.Cells[0], Ctx.Now, true);
            else if (Focused == null) FocusRail(Ctx.Now);
        }

        private string Notice()
        {
            if (Movies == null) return "Las películas no están disponibles en este dispositivo";
            return _hadInfo ? Movies.InfoNotice : "El catálogo completo no está disponible: solo el cine libre del Internet Archive";
        }

        // ---------------------------------------------------------------- focus and keys
        protected override void OnFocusChanged(Focusable f, double now)
        {
            var cell = f as Cell;
            if (cell == null || PointerFocus) return;
            // the title of the row and the name under the poster have to be seen too
            Scroll.EnsureVisible(new SKRect(f.R.Left, cell.Row.Y, f.R.Right, f.R.Bottom + _captionH), now);
            float off = cell.Row.Shift.Target;
            if (f.R.Left - off < _left) off = f.R.Left - _left;
            else if (f.R.Right - off > _right) off = f.R.Right - _right;
            cell.Row.Shift.Set(Math.Max(0, Math.Min(off, MaxShift(cell.Row))), now, 0.3);
        }

        protected override bool HandleKey(KeyPress key, double now)
        {
            var cell = Focused as Cell;
            if (cell == null) return false;
            switch (key.Key)
            {
                case UiKey.Left:
                    if (cell.Index > 0) SetFocus(cell.Row.Cells[cell.Index - 1], now); else if (!BottomBar) FocusRail(now);
                    return true;
                case UiKey.Right:
                    if (cell.Index + 1 < cell.Row.Cells.Count) SetFocus(cell.Row.Cells[cell.Index + 1], now);
                    return true;
                case UiKey.Up: case UiKey.Down:
                    {
                        int step = key.Key == UiKey.Down ? 1 : -1, i = _rows.IndexOf(cell.Row) + step;
                        while (i >= 0 && i < _rows.Count && _rows[i].Cells.Count == 0)
                        {
                            if (!_rows[i].Hidden && !_rows[i].Failed) return true;                    // it is about to arrive: it is not skipped
                            i += step;
                        }
                        if (i < 0) SetFocus(Magnifier, now);
                        else if (i < _rows.Count) SetFocus(Under(cell, _rows[i]), now);
                        else if (BottomBar) FocusRail(now);
                        else Scroll.EnsureVisible(new SKRect(0, _noticeY, 0, Scroll.ContentHeight), now);
                        return true;
                    }
            }
            return false;
        }

        /// <summary>The poster of another row that is on the screen above or below this one: each row is slid on its own.</summary>
        private Cell Under(Cell from, Row to)
        {
            float x = from.R.Left - from.Row.Shift.Target + to.Shift.Target - _left;
            return to.Cells[Math.Max(0, Math.Min(to.Cells.Count - 1, (int)Math.Round(x / (_w + _gap))))];
        }

        protected override void Activate(Focusable item)
        {
            if (item == Magnifier) { Ctx.Nav.Push(new MoviesScreen()); return; }
            var cell = item as Cell;
            if (cell == null) return;
            if (cell.Item.Watched != null) { Ctx.Nav.Push(new MovieScreen(cell.Item.Watched)); return; }
            Ctx.Nav.Push(cell.Item.Found != null ? new MovieScreen(cell.Item.Found, cell.Item.Info) : new MovieScreen(cell.Item.Info));
        }

        protected override SKRect ScreenRect(Focusable f, double now, float scrollY)
        {
            var cell = f as Cell;
            return cell == null ? base.ScreenRect(f, now, scrollY) : TouchHit.Offset(f.R, -cell.Row.Shift.Value(now), -scrollY);
        }

        protected override float RadiusOf(Focusable f) { return Ctx.Compact ? 14 : 18; }

        // ---------------------------------------------------------------- frame
        protected override void OnUpdate(double now)
        {
            if (Movies == null) return;
            if (_known && !_asking && Movies.HasInfo != _hadInfo) { _known = false; AskRows(); }               // it arrived with the app open
            AskPages(now);
        }

        private bool OnScreen(Row r, double now) { float y = r.Y - Scroll.Offset(now); return !r.Hidden && y < Scroll.ViewBottom + 60 && y + _pitchY > 0; }
        protected override bool ShowsProgress(double now) { return !_known || _rows.Any(r => r.Loading && r.Cells.Count == 0 && OnScreen(r, now)); }
        protected override bool ExtraAnimating(double now) { return Ctx.Posters.Fading(now) || _rows.Any(r => r.Shift.Active(now)); }

        protected override void DrawHeader(SKCanvas c, double now)
        {
            if (!Ctx.Style.SideRail) { DrawHomeTitle(c, "Cine"); DrawMagnifier(c, now); }
            DrawCast(c);
        }

        protected override void DrawContent(SKCanvas c, double now)
        {
            var gx = Ctx.Gx;
            float sy = Scroll.Offset(now);
            c.Save();
            c.Translate(0, -sy);
            if (!Ctx.Compact || Ctx.Style.SideRail) { DrawHomeTitle(c, "Cine"); DrawMagnifier(c, now); }
            float line = NoticeSize * 1.5f, y = _noticeY;
            foreach (var l in _notice) { gx.DrawText(c, l, _left, gx.Baseline(y, line, NoticeSize, 600), NoticeSize, 600, Tokens.TextA(0.50f)); y += line; }
            if (!_known) for (int i = 0; i < 3; i++) DrawSkeleton(c, _end + i * _pitchY, true, now);
            foreach (var r in _rows)
            {
                if (!OnScreen(r, now)) continue;
                gx.DrawText(c, gx.Ellipsize(r.Def.Title, _titleSize, 800, _right - _left), _left, gx.Baseline(r.Y, _titleH - 10, _titleSize, 800), _titleSize, 800, Tokens.Text, -_titleSize * 0.01f);
                if (r.Cells.Count == 0)
                {
                    if (r.Failed && !r.Loading) gx.DrawText(c, "No se ha podido cargar", _left, gx.Baseline(r.Y + _titleH, line, NoticeSize, 600), NoticeSize, 600, Tokens.TextA(0.55f));
                    else DrawSkeleton(c, r.Y, false, now);
                    continue;
                }
                float shift = r.Shift.Value(now), l0 = ContentRegion.Left - _w - 20, r0 = ContentRegion.Right + 20;
                c.Save();
                c.Translate(-shift, 0);
                foreach (var cell in r.Cells) if (cell != Focused && cell.R.Left - shift > l0 && cell.R.Left - shift < r0) DrawCell(c, cell, now);
                var focused = Focused as Cell;
                if (focused != null && focused.Row == r) DrawCell(c, focused, now);
                c.Restore();
            }
            c.Restore();
        }

        private void DrawCell(SKCanvas c, Cell cell, double now) { MovieCards.Poster(Ctx, c, cell, cell.Item.Found ?? NoTitle, cell.Item.Info, now, _captionH, cell.Item.Watched == null ? 0 : cell.Item.Watched.Part); }
        private static readonly MovieTitle NoTitle = new MovieTitle();

        private void DrawSkeleton(SKCanvas c, float y, bool title, double now)
        {
            float rad = Ctx.Compact ? 14 : 18, end = ContentRegion.Right;
            if (title) Ctx.Fx.Shimmer(c, new SKRect(_left, y + 6, _left + _w * 1.4f, y + 6 + _titleSize), _titleSize / 2, now);
            for (float x = _left; x < end; x += _w + _gap)
            {
                var r = new SKRect(x, y + _titleH, x + _w, y + _titleH + _h);
                Ctx.Gx.FillRR(c, r, rad, Tokens.White(0.05f));
                Ctx.Gx.StrokeRR(c, r, rad, 1, Tokens.White(0.07f));
                Ctx.Fx.Shimmer(c, new SKRect(x, r.Bottom + 10, x + _w * 0.7f, r.Bottom + 10 + (Ctx.Compact ? 12 : 16)), Ctx.Compact ? 6 : 8, now);
            }
        }

        public override string Describe()
        {
            return base.Describe() + " rows=" + _rows.Count(r => !r.Hidden) + " loaded=" + _rows.Count(r => r.Cells.Count > 0) + (!_known || _rows.Any(r => r.Loading) ? " loading" : "")
                + (_rows.Any(r => r.Failed) ? " failed" : "");
        }
    }
}
