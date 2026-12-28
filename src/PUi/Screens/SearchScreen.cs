using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Tv;
using AceEngine.Util;
using PUi.Core;
using PUi.Gfx;
using PUi.Input;
using PUi.Motion;
using PUi.Platform;
using PUi.Theme;
using SkiaSharp;

namespace PUi.Screens
{
    /// <summary>
    /// Search (design Search and SearchResults): field with fluid border, recent searches and Explore by kinds; as you type, instant results over the
    /// channels of the lists (and providers if any) with the live ones being checked. Own on-screen keyboard, and the remote's keys type directly.
    /// </summary>
    public sealed class SearchScreen : QueryScreen
    {
        private const float ChipsY = 214, ChipH = 38;
        private readonly List<Focusable> _chips = new List<Focusable>();
        private readonly List<Focusable> _tiles = new List<Focusable>();
        private List<string> _chipTexts = new List<string>();
        private IReadOnlyList<ExploreKind> _kinds;
        private readonly ChannelListModel _model = new ChannelListModel { Top = 236 };

        // where things are: the TV's numbers until Layout() puts a phone's or a tablet's
        private float _chipsY = ChipsY, _chipH = ChipH, _rowsTop = 236, _chipGap = 12;
        private int _cols = 4;
        private float _tileH = 80, _tileGapX = 24, _tilePitchY = 104, _gridGap = 56;
        private List<Channel> _results = new List<Channel>();
        /// <summary>No channel has that name: the way to look for it among the films.</summary>
        private readonly Focusable _films = new Focusable { Id = "films", Group = "films", FocusScale = 1f };
        private CancellationTokenSource _remoteCts;
        private string _askedFor;                                // the text for which SearchRemoteAsync has already answered
        private List<Channel> _fromServers = new List<Channel>(); // and what it answered
        /// <summary>Horizontal shift of the recent searches (up to 10): if they do not fit on one line, the focus slides them.</summary>
        private readonly Anim _chipOff = new Anim(0, Bezier.Pop);

        public SearchScreen()
        {
            // the recent searches slide sideways by touch when they do not fit on one line
            _chipStrip = new HStrip
            {
                Region = () => TouchHit.Offset(ChipsRegion, 0, -Scroll.Offset(Ctx.Now)),
                Max = () => ChipsMaxOffset,
                Get = now => _chipOff.Value(now),
                Set = v => _chipOff.Snap(v)
            };
            _strips = new[] { _chipStrip };
        }

        private readonly HStrip _chipStrip;
        private readonly HStrip[] _strips;
        protected override IReadOnlyList<HStrip> Strips { get { return _strips; } }
        private SKRect ChipsRegion
        {
            get
            {
                if (Ctx != null && Ctx.Compact) return new SKRect(Ctx.Style.Main.Left, _chipsY - 12, Ctx.Style.Main.Right, _chipsY + _chipH + 12);
                return new SKRect(Tokens.MainLeft - 14, ChipsY - 40, Tokens.MainLeft + Tokens.MainWidth + 14, ChipsY + ChipH + 40);
            }
        }

        /// <summary>Puts the page's measures where this device wants them: the TV's constants, or the phone's and tablet's (design-movil PhoneSearch).</summary>
        private void Layout()
        {
            LayoutField();
            if (!Ctx.Compact) return;
            var st = Ctx.Style;
            _chipH = 44; _chipsY = _fieldY + _fieldH + 16; _chipGap = 8;
            _rowsTop = _fieldY + _fieldH + 14;
            _cols = st.Cols; _tileH = 72; _tileGapX = st.Phone ? 10 : 12; _tilePitchY = _tileH + _tileGapX; _gridGap = 22;
            _model.Left = _left; _model.Width = _right - _left; _model.Top = _rowsTop; _model.RowH = CompactCards.RowHeight(st); _model.Gap = CompactCards.RowGap(st);
            Scroll.Margin = 12;
        }

        protected override void OnSurfaceChanged(double now)
        {
            Layout();
            Build();
            _chipOff.Snap(Math.Max(0, Math.Min(_chipOff.Target, ChipsMaxOffset)));
            Ctx.Nav.Invalidate();
        }

        public override Section Section { get { return Section.Tv; } }
        public override string Name { get { return ResultsMode ? "Search '" + _query + "'" : "Search"; } }

        protected override void OnEnter(bool first)
        {
            Ctx.Services.Checker.StatusChanged += OnStatus;
            Ctx.Services.Settings.Changed += MarkDirty;
            Layout();
            UpdateKinds();
            if (first) { Build(); SetFocus(_field, Ctx.Now, true); }
            else
            {
                // the settings (minimum resolution, language) may have changed while this screen was not active
                if (ResultsMode) { _results = ChannelFilter.Apply(Ctx.Services.Search.Search(_query), Ctx.Services.Settings, true); AddFromServers(); _model.SetChannels(_results); if (_results.Count > 0) Ctx.Services.Checker.Check(_results); }
                Build();
                StartRemote(_query);
                MarkDirty();
            }
        }

        /// <summary>What was being searched for is left: when it arrived it would have its channels checked, with the app in the background.</summary>
        public override void Suspend() { base.Suspend(); if (_remoteCts != null) _remoteCts.Cancel(); }
        public override void Resume()
        {
            base.Resume();
            if (_results.Count > 0) Ctx.Services.Checker.Check(_results);
            StartRemote(_query);
        }

        public override void Leave()
        {
            base.Leave();
            Ctx.Services.Checker.StatusChanged -= OnStatus;
            Ctx.Services.Settings.Changed -= MarkDirty;
            if (_remoteCts != null) _remoteCts.Cancel();
            Ctx.Services.Checker.Stop();                        // on leaving the screen what is being checked (the results) is cancelled: nothing stays in the background
        }

        private void OnStatus(Channel c, ChannelStatus st) { MarkDirty(); }

        /// <summary>The Explore kinds that are shown: all of them, or with the Settings filters only those that keep some channel.</summary>
        private void UpdateKinds()
        {
            var all = Ctx.Services.Search.Kinds;
            var s = Ctx.Services.Settings;
            if (!ChannelFilter.Active(s, true)) { _kinds = all; return; }
            _kinds = all.Where(k => ChannelFilter.Apply(Ctx.Services.Search.Explore(k.Id), s, true).Count > 0).ToList();
        }

        // ---------------------------------------------------------------- layout
        private void Build()
        {
            string focusId = Focused != null && !RailFocused ? Focused.Id : null;
            Content.Clear(); Content.Add(_field);
            _chips.Clear(); _tiles.Clear();
            var gx = Ctx.Gx;
            _chipTexts = Ctx.Services.Search.RecentQueries.ToList();
            float x = _left;
            bool compact = Ctx.Compact;
            // with results, the recent searches are not shown (the design removes them and the results start right below the field)
            foreach (var t in ResultsMode ? new List<string>() : _chipTexts)
            {
                float w = compact ? gx.MeasureText(t, 14, 600) + 16 + 15 + 8 + 16 : gx.MeasureText(t, 16, 600) + 32;
                _chips.Add(new Focusable { Id = "chip:" + t, Group = "chips", FocusScale = 1f, R = new SKRect(x, _chipsY, x + w, _chipsY + _chipH), Tag = t });
                x += w + _chipGap;
            }
            Content.AddRange(_chips);
            if (_chipOff.Target > ChipsMaxOffset) _chipOff.Set(ChipsMaxOffset, Ctx.Now, 0.2);
            float gridTop = compact ? (_chips.Count > 0 ? _chipsY + _chipH + _gridGap : _chipsY) : _chips.Count > 0 ? ChipsY + ChipH + 56 : FieldY + FieldH + 56;
            if (!ResultsMode)
            {
                int cols = compact ? _cols : 4;
                float tw = compact ? (_right - _left - _tileGapX * (cols - 1)) / cols : (Tokens.MainWidth - 72) / 4f;
                for (int i = 0; i < _kinds.Count; i++)
                {
                    int col = i % cols, row = i / cols;
                    float tx = _left + col * (tw + _tileGapX), ty = gridTop + row * _tilePitchY;
                    _tiles.Add(new Focusable { Id = "k:" + _kinds[i].Id, Group = "grid", FocusScale = compact ? 1.03f : 1.05f, R = new SKRect(tx, ty, tx + tw, ty + _tileH), Tag = i });
                }
                Content.AddRange(_tiles);
                Scroll.ContentHeight = gridTop + ((_kinds.Count + cols - 1) / cols) * _tilePitchY;
            }
            else
            {
                _model.Top = _rowsTop;
                _model.Refresh(Ctx.Services.Checker, Ctx.Services.Settings.OnlyLive, Ctx.Now);
                AddRows();
            }
            if (compact) { Scroll.ViewTop = ResultsMode ? _rowsTop : _chipsY; Scroll.ViewBottom = Ctx.Style.Main.Bottom; }
            else { Scroll.ViewTop = Tokens.MainTop; Scroll.ViewBottom = Tokens.H - Tokens.MainBottom; }
            if (focusId != null && !RailFocused)
            {
                var keep = Content.FirstOrDefault(f => f.Id == focusId);
                Focused = null;
                SetFocus(keep ?? _field, Ctx.Now, true);
            }
        }

        private string FilmsText { get { return "Buscar en películas y series"; } }
        private float FilmsSize { get { return Ctx.Compact ? 15 : 20; } }

        private void AddRows()
        {
            foreach (var r in _model.Visible) Content.Add(r.Item);
            Scroll.ContentHeight = _model.ContentBottom;
            if (_results.Count > 0 || _query.Trim().Length < 2 || Ctx.Services.Movies == null) return;
            float h = Ctx.Compact ? 48 : 60, w = Ctx.Gx.MeasureText(FilmsText, FilmsSize, 700) + 56;
            _films.R = new SKRect(_left, _rowsTop, _left + w, _rowsTop + h);
            Content.Add(_films);
        }

        private void DrawFilms(SKCanvas c, double now)
        {
            if (!Content.Contains(_films)) return;
            Cards.Card(Ctx, c, _films, _films.R.Height / 2, now, "sfilms", 0.08f, Tokens.White(0.14f), 1, 20, 56, (cv, g, r, f) =>
                g.DrawTextAligned(cv, FilmsText, (r.Left + r.Right) / 2, g.Baseline(r.Top, r.Height, FilmsSize, 700), FilmsSize, 700, Tokens.Text, 0.5f), null);
        }

        // ---------------------------------------------------------------- query
        protected override string Placeholder { get { return "Buscar canales"; } }
        protected override bool FieldBusy { get { return ResultsMode && _model.Total > 0 && _model.Done < _model.Total; } }
        protected override Focusable FirstResult { get { return Content.FirstOrDefault(f => f.Group == "rows" || f == _films); } }
        protected override void OnCommit(string query) { Ctx.Services.Search.AddRecentQuery(query); }

        protected override void OnQueryChanged()
        {
            if (_remoteCts != null) _remoteCts.Cancel();
            _remoteCts = null; _askedFor = null; _fromServers = new List<Channel>();
            if (_query.Length == 0)
            {
                Ctx.Services.Checker.Stop();
                _results = new List<Channel>(); _model.SetChannels(_results);
                Build();
                return;
            }
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            _results = ChannelFilter.Apply(Ctx.Services.Search.Search(_query), Ctx.Services.Settings, true);
            long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
            _model.SetChannels(_results);
            if (_results.Count > 0) Ctx.Services.Checker.Check(_results);
            long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
            _model.Refresh(Ctx.Services.Checker, Ctx.Services.Settings.OnlyLive, Ctx.Now);
            Build();
            long t3 = System.Diagnostics.Stopwatch.GetTimestamp();
            double f = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if ((t3 - t0) * f > 30) AceLog.Info("ui", "search '" + _query + "': search " + (int)((t1 - t0) * f) + " ms, check " + (int)((t2 - t1) * f) + " ms, layout " + (int)((t3 - t2) * f) + " ms");
            StartRemote(_query);
        }

        private bool AddFromServers()
        {
            var ids = new HashSet<string>(_results.Select(c => c.Id));
            var add = ChannelFilter.Apply(_fromServers, Ctx.Services.Settings, true).Where(c => ids.Add(c.Id)).ToList();
            if (add.Count > 0) _results = _results.Concat(add).ToList();
            return add.Count > 0;
        }

        private void StartRemote(string q)
        {
            if (q.Length < 2 || q == _askedFor) return;
            var cts = new CancellationTokenSource(); _remoteCts = cts;
            var ct = cts.Token;
            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(450, ct).ConfigureAwait(false);
                    var extra = await Ctx.Services.Search.SearchRemoteAsync(q, ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested) return;
                    extra = extra == null ? new List<Channel>() : ChannelFilter.Apply(extra, Ctx.Services.Settings, true);
                    Ctx.Nav.Post(() =>
                    {
                        if (ct.IsCancellationRequested || q != _query) return;
                        _askedFor = q; _fromServers = extra.ToList();
                        if (!AddFromServers()) return;
                        _model.SetChannels(_results);
                        Ctx.Services.Checker.Check(_results);
                        MarkDirty();
                    });
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { AceLog.Warn("ui", "remote search: " + ex.Message); }
            });
        }

        protected override void WarmItem(SKCanvas c, Focusable f, double now)
        {
            if (f.Group == "grid") { var k = _kinds[(int)f.Tag]; Cards.Explore(Ctx, c, f, k.Id, k.Name, now, true); }
            else if (f.Group == "rows")
            {
                int i = Content.IndexOf(f), fi = Focused == null ? 0 : Content.IndexOf(Focused);
                if (Math.Abs(i - Math.Max(0, fi)) > 16) return;
                var row = _model.Visible.FirstOrDefault(r => r.Item == f);
                if (row != null) Cards.Row(Ctx, c, f, row.View, now, 1f, true);
            }
        }

        protected override void Activate(Focusable item)
        {
            if (item == _films) { Ctx.Nav.Push(new MoviesScreen(_query.Trim())); return; }
            if (item.Group == "chips") { var t = (string)item.Tag; SetQuery(t); SetFocus(_field, Ctx.Now); return; }
            if (item.Group == "grid")
            {
                var kind = _kinds[(int)item.Tag];
                var channels = ChannelFilter.Apply(Ctx.Services.Search.Explore(kind.Id), Ctx.Services.Settings, true);
                string id = kind.Id;
                Ctx.Nav.Push(new CategoryScreen(kind.Name, channels, Section.Tv, ct => Ctx.Services.Search.ExploreRemoteAsync(id, ct)));
                return;
            }
            if (item.Group == "rows")
            {
                var row = _model.Visible.FirstOrDefault(r => r.Item == item);
                if (row == null) return;
                if (_query.Trim().Length >= 2) Ctx.Services.Search.AddRecentQuery(_query.Trim());
                if (CastRedirect(row.Channel)) return;                  // sending to another screen: the channel goes there, not to the player
                var list = _model.VisibleChannels();
                Ctx.Nav.Push(new PlayerScreen(new PlayContext(list, list.IndexOf(row.Channel))));
            }
        }

        // ---------------------------------------------------------------- frame
        protected override void OnUpdate(double now)
        {
            if (TakeDirty())
            {
                if (ResultsMode)
                {
                    _model.Refresh(Ctx.Services.Checker, Ctx.Services.Settings.OnlyLive, now);
                    string focusId = Focused != null && !RailFocused ? Focused.Id : null;
                    Content.Clear(); Content.Add(_field); Content.AddRange(_chips);
                    AddRows();
                    if (focusId != null && Focused != null && !Content.Contains(Focused))
                    {
                        var keep = Content.FirstOrDefault(f => f.Id == focusId);
                        if (keep != null) { Focused = null; SetFocus(keep, now, true); }
                    }
                }
                var chips = Ctx.Services.Search.RecentQueries;
                if (!chips.SequenceEqual(_chipTexts)) Build();
            }
        }

        protected override bool ShowsProgress(double now) { return ResultsMode && _model.Total > 0 && _model.Done < _model.Total; }

        // The open keyboard no longer asks for full frames non-stop: its ring and the cursor are decoration (they slow down at rest) and each pressed key redraws on its own
        protected override bool ExtraAnimating(double now) { return base.ExtraAnimating(now) || _model.Animating(now) || _chipOff.Active(now); }

        /// <summary>Target horizontal shift of the recent searches (0 if they all fit on one line) and whether any is left outside.</summary>
        public float ChipOffset { get { return _chipOff.Target; } }
        public float ChipOverflow { get { return ChipsMaxOffset; } }
        public IReadOnlyList<Focusable> Chips { get { return _chips; } }

        /// <summary>Total width of the recent-search pills and maximum shift.</summary>
        private float ChipsMaxOffset
        {
            get
            {
                if (_chips.Count == 0) return 0;
                // the TV: until the last pill ends where the field does; a phone or a tablet: until it is as far from the screen's edge as the first one was from the other
                if (Ctx != null && Ctx.Compact) return Math.Max(0, _chips[_chips.Count - 1].R.Right + _left - Ctx.CW);
                return Math.Max(0, _chips[_chips.Count - 1].R.Right - (Tokens.MainLeft + Tokens.MainWidth));
            }
        }

        /// <summary>With the focus on a pill, the row slides just enough for it to be seen whole (the others are reached with the focus).</summary>
        protected override void OnFocusChanged(Focusable f, double now)
        {
            if (f.Group != "chips" || PointerFocus) return;
            float off = _chipOff.Target, left = _left, right = _right;
            if (f.R.Left - off < left) off = f.R.Left - left;
            else if (f.R.Right - off > right) off = f.R.Right - right;
            off = Math.Max(0, Math.Min(off, ChipsMaxOffset));
            if (Math.Abs(off - _chipOff.Target) > 0.5f) _chipOff.Set(off, now, 0.3);
        }

        // ---------------------------------------------------------------- drawing
        private void DrawCompactContent(SKCanvas c, double now)
        {
            var st = Ctx.Style;
            float sy = Scroll.Offset(now), top = (ResultsMode ? _rowsTop : _chipsY) - 6;
            c.Save();
            c.ClipRect(new SKRect(st.Main.Left, top, st.Main.Right, st.Main.Bottom + 8));
            c.Translate(0, -sy);
            if (_chips.Count > 0)
            {
                c.Save();
                c.ClipRect(new SKRect(st.Main.Left, _chipsY - 12, st.Main.Right, _chipsY + _chipH + 12));
                c.Translate(-_chipOff.Value(now), 0);
                foreach (var ch in _chips) DrawChip(c, ch, now);
                c.Restore();
            }
            if (!ResultsMode)
            {
                foreach (var t in _tiles) if (t != Focused) DrawTile(c, t, now);
                if (Focused != null && Focused.Group == "grid") DrawTile(c, Focused, now);
            }
            else { RowListView.Draw(Ctx, c, _model, Focused, now, sy); DrawFilms(c, now); }
            c.Restore();
        }

        protected override void DrawContent(SKCanvas c, double now)
        {
            if (Ctx.Compact) { DrawCompactContent(c, now); DrawKeyboard(c, now); return; }
            var gx = Ctx.Gx;
            float sy = Scroll.Offset(now);
            c.Save();
            c.Translate(0, -sy);
            DrawField(c, now);
            if (_chips.Count > 0)
            {
                c.Save();
                c.ClipRect(new SKRect(Tokens.MainLeft - 14, ChipsY - 40, Tokens.MainLeft + Tokens.MainWidth + 14, ChipsY + ChipH + 40));
                c.Translate(-_chipOff.Value(now), 0);
                foreach (var ch in _chips) DrawChip(c, ch, now);
                c.Restore();
            }
            if (!ResultsMode)
            {
                foreach (var t in _tiles) if (t != Focused) DrawTile(c, t, now);
                if (Focused != null && Focused.Group == "grid") DrawTile(c, Focused, now);
            }
            else
            {
                c.Save();
                c.ClipRect(new SKRect(Tokens.MainLeft - 40, _model.Top - 30, Tokens.W, Tokens.H));
                RowListView.Draw(Ctx, c, _model, Focused, now, sy);
                DrawFilms(c, now);
                c.Restore();
            }
            c.Restore();
            DrawKeyboard(c, now);
        }

        private void DrawTile(SKCanvas c, Focusable t, double now)
        {
            var k = _kinds[(int)t.Tag];
            Cards.Explore(Ctx, c, t, k.Id, k.Name, now);
        }

        private void DrawChip(SKCanvas c, Focusable ch, double now)
        {
            var gx = Ctx.Gx;
            float f = ch.Focus.Value(now), ring = ch.Ring.Value(now);
            if (Ctx.Compact)
            {
                var cf = Tokens.Lerp(Tokens.White(0.06f), Tokens.C(157, 107, 255, 0.28f), f);
                gx.FillRR(c, ch.R, _chipH / 2, cf);
                gx.StrokeRR(c, ch.R, _chipH / 2, 1, Tokens.White(0.10f));
                gx.DrawIcon(c, Icons.Clock, ch.R.Left + 16 + 7.5f, (ch.R.Top + ch.R.Bottom) / 2, 15, Tokens.TextA(0.55f), 2f);
                gx.DrawText(c, (string)ch.Tag, ch.R.Left + 16 + 15 + 8, gx.Baseline(ch.R.Top, _chipH, 14, 600), 14, 600, Tokens.Text);
                if (ring > 0.01f) Ctx.Fx.FluidRing(c, ch.R, _chipH / 2, ring, now);
                return;
            }
            var fill = Tokens.Lerp(Tokens.White(0.07f), Tokens.C(157, 107, 255, 0.28f), f);
            gx.FillRR(c, ch.R, ChipH / 2, fill);
            string t = (string)ch.Tag;
            gx.DrawText(c, t, ch.R.Left + 16, gx.Baseline(ch.R.Top, ChipH, 16, 600), 16, 600, Tokens.TextA(0.86f));
            if (ring > 0.01f) Ctx.Fx.FluidRing(c, ch.R, ChipH / 2, ring, now);
        }

        // ---------------------------------------------------------------- touch
        protected override SKRect ScreenRect(Focusable f, double now, float scrollY)
        {
            var r = TouchHit.Offset(f.R, 0, f == _field && Ctx.Compact ? 0 : -scrollY);
            return f.Group == "chips" ? TouchHit.Offset(r, -_chipOff.Value(now), 0) : r;
        }

        protected override SKRect? ContentClip(Focusable f, double now)
        {
            if (Ctx.Compact)
            {
                if (f == _field) return CanvasRect;
                var main = Ctx.Style.Main;
                float top = (ResultsMode ? _rowsTop : _chipsY) - 6;
                if (f.Group == "chips") return TouchHit.Intersect(TouchHit.Offset(ChipsRegion, 0, -Scroll.Offset(now)), new SKRect(main.Left, top, main.Right, main.Bottom));
                return new SKRect(main.Left, top, main.Right, main.Bottom);
            }
            return f.Group == "chips" ? TouchHit.Offset(ChipsRegion, 0, -Scroll.Offset(now)) : ContentRegion;
        }

        protected override float RadiusOf(Focusable f)
        {
            if (Ctx.Compact) return f == _field ? _fieldH / 2 : f.Group == "chips" ? _chipH / 2 : 20;
            return f == _field ? 48 : f.Group == "chips" ? ChipH / 2 : 24;
        }

        public override string Describe()
        {
            return base.Describe() + " query='" + _query + "' results=" + _model.Visible.Count + KeyboardState;
        }
    }
}
