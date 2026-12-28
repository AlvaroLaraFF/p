using System;
using System.Collections.Generic;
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
    /// The search of a section (channels, films): the field with its fluid border and cursor, PUi's on-screen keyboard, the system keyboard of a phone and the remote's
    /// keys that type directly. The screen says what to look for when the text changes (OnQueryChanged) and what to do when it is confirmed (OnCommit).
    /// </summary>
    public abstract class QueryScreen : SectionScreen
    {
        protected const float FieldY = 96, FieldH = 96;
        protected readonly Focusable _field = new Focusable { Id = "field", Group = "field", FocusScale = 1f, R = new SKRect(Tokens.MainLeft, FieldY, Tokens.MainLeft + Tokens.MainWidth, FieldY + FieldH) };
        protected string _query = "";
        protected bool ResultsMode { get { return _query.Length > 0; } }
        protected float _fieldY = FieldY, _fieldH = FieldH, _left = Tokens.MainLeft, _right = Tokens.MainLeft + Tokens.MainWidth;
        private float _keyW = 96, _keyH = 68, _keyGap = 10, _kbPad = 28;
        private OnScreenKeyboard _kb;
        private readonly Anim _kbAnim = new Anim(0, Bezier.Pop);

        /// <summary>What the empty field says.</summary>
        protected abstract string Placeholder { get; }
        /// <summary>The field shows a spinner.</summary>
        protected abstract bool FieldBusy { get; }
        /// <summary>Where the focus goes when the text is confirmed (null = it stays on the field).</summary>
        protected abstract Focusable FirstResult { get; }
        protected abstract void OnQueryChanged();
        /// <summary>The user finished typing (two letters at least).</summary>
        protected abstract void OnCommit(string query);

        private void Commit() { if (_query.Trim().Length >= 2) OnCommit(_query.Trim()); }

        /// <summary>Puts the field and the keyboard where this device wants them: the TV's constants, or the phone's and tablet's.</summary>
        protected void LayoutField()
        {
            if (!Ctx.Compact) return;
            var st = Ctx.Style;
            _left = st.ListL; _right = st.ListR;
            _fieldH = st.Phone ? 54 : 58; _fieldY = st.HeaderCy - _fieldH / 2;
            _field.R = new SKRect(st.BackBox.Right + 4, _fieldY, _right, _fieldY + _fieldH);              // after the arrow that goes back to the section
            // PUi's own keyboard, for a touch device without a system one: as wide as the keys allow
            float panelW = Math.Min(st.ListR - st.ListL, st.Phone ? 400 : 640);
            _keyGap = st.Phone ? 6 : 8; _kbPad = st.Phone ? 12 : 20;
            _keyW = (panelW - 2 * _kbPad - 9 * _keyGap) / 10f; _keyH = st.Phone ? 44 : 52;
        }

        public override void Suspend() { base.Suspend(); CloseIme(true, true); }
        public override void Leave() { base.Leave(); CloseIme(true, true); }

        protected void SetQuery(string text)
        {
            if (text == _query) return;
            _query = text;
            if (_imeBound != null && !_fromIme && text != _imeText) { _imeText = text; _imeBound.SetText(text); }
            OnQueryChanged();
        }

        protected override bool ExtraAnimating(double now) { return _kbAnim.Active(now); }
        protected override void DrawHeader(SKCanvas c, double now) { DrawChrome(c, now); DrawField(c, now); }
        // on a phone or a tablet the search field stays at the top while the rest scrolls under it
        protected override bool ScrollsWithContent(Focusable f) { return !(Ctx.Compact && f == _field); }
        public override bool IsRoot { get { return false; } }

        /// <summary>PUi's own keyboard is open (with a remote, a letter takes a couple of seconds).</summary>
        protected bool SlowKeyboard { get { return _kb != null; } }

        /// <summary>Which keyboard is open (for the log).</summary>
        protected string KeyboardState { get { return (_kb != null ? " keyboard" : "") + (_imeBound != null ? " ime" : ""); } }

        // ---------------------------------------------------------------- keys
        protected override bool HandleKey(KeyPress key, double now)
        {
            if (_imeBound != null)
            {
                // the system keyboard is the only source of text while it is up
                if (key.Key == UiKey.Char || key.Key == UiKey.Backspace) return true;
                if (key.Key == UiKey.Back) { CloseIme(true, true); return true; }
            }
            if (_kb != null) { HandleKeyboard(key, now); return true; }
            if (key.Key == UiKey.Char && key.Ch != '\0')
            {
                if (_query.Length < 60) SetQuery(_query + char.ToLowerInvariant(key.Ch));
                SetFocus(_field, now);
                return true;
            }
            if (key.Key == UiKey.Backspace) { if (_query.Length > 0) SetQuery(_query.Substring(0, _query.Length - 1)); return true; }
            if (key.Key == UiKey.Ok && Focused == _field) { OpenKeyboard(now); return true; }
            if (key.Key == UiKey.Down && Focused == _field && FirstResult != null) { SetFocus(FirstResult, now); return true; }     // the best one, not the one under the middle of the field
            return false;
        }

        // ---------------------------------------------------------------- system keyboard (touch platforms)
        private ITextInput _imeBound;           // the system keyboard while it is open (null = closed)
        private string _imeText = "";           // what the system keyboard holds, to tell it only what it does not know
        private bool _fromIme;

        /// <summary>The system keyboard, if this device types by touch and the platform has one. Otherwise null: PUi's own keyboard is used.</summary>
        private ITextInput SystemKeyboard { get { return Ctx.HasTouch ? Ctx.Platform.TextInput : null; } }

        private void OpenIme(ITextInput ime)
        {
            if (_imeBound != null) return;
            _imeBound = ime; _imeText = _query;
            ime.TextChanged += OnImeText; ime.Submitted += OnImeSubmitted; ime.Dismissed += OnImeDismissed;
            ime.Show(new TextInputRequest { Text = _query, MaxLength = 60, Action = TextInputAction.Search });
            Ctx.Nav.Invalidate();
        }

        /// <summary>Closes the system keyboard. tellPlatform=false when the platform closed it itself (Dismissed).</summary>
        private void CloseIme(bool commit, bool tellPlatform)
        {
            var ime = _imeBound;
            if (ime == null) return;
            _imeBound = null;
            ime.TextChanged -= OnImeText; ime.Submitted -= OnImeSubmitted; ime.Dismissed -= OnImeDismissed;
            if (tellPlatform) { try { ime.Hide(); } catch (Exception ex) { AceLog.Warn("ui", "ime hide: " + ex.Message); } }
            if (commit) Commit();
            if (Ctx != null) Ctx.Nav.Invalidate();
        }

        private void OnImeText(string text)
        {
            string t = (text ?? "").ToLowerInvariant();
            if (t.Length > 60) t = t.Substring(0, 60);
            _imeText = text ?? "";
            _fromIme = true;
            try { SetQuery(t); SetFocus(_field, Ctx.Now); } finally { _fromIme = false; }
            Ctx.Nav.Invalidate();
        }

        private void OnImeSubmitted()
        {
            CloseIme(true, true);
            var first = FirstResult;
            if (first != null) SetFocus(first, Ctx.Now);
        }

        private void OnImeDismissed() { CloseIme(true, false); }

        protected override void OnScrollStart() { CloseIme(true, true); }

        protected override void TapContent(Focusable f, double now)
        {
            if (f == _field) { OpenKeyboard(now); return; }
            base.TapContent(f, now);
        }

        private void OpenKeyboard(double now)
        {
            var ime = SystemKeyboard;
            if (ime != null) { OpenIme(ime); return; }
            _kb = new OnScreenKeyboard();
            _kb.SetText(_query);
            _kbAnim.Snap(0); _kbAnim.Set(1, now, 0.3);
        }

        private void CloseKeyboard(bool commit)
        {
            if (_kb == null) return;
            _kb = null;
            if (commit) Commit();
        }

        private void HandleKeyboard(KeyPress key, double now)
        {
            var kb = _kb;
            switch (key.Key)
            {
                case UiKey.Up: case UiKey.Down: case UiKey.Left: case UiKey.Right:
                    if (!kb.Move(key.Key) && key.Key == UiKey.Up) CloseKeyboard(false);
                    return;
                case UiKey.Ok:
                    kb.Press();
                    SetQuery(kb.Text.ToString());
                    if (kb.SubmitRequested)
                    {
                        CloseKeyboard(true);
                        var first = FirstResult;
                        if (first != null) SetFocus(first, now);
                    }
                    return;
                case UiKey.Char: if (key.Ch != '\0') { kb.Type(char.ToLowerInvariant(key.Ch)); SetQuery(kb.Text.ToString()); } return;
                case UiKey.Backspace: kb.Backspace(); SetQuery(kb.Text.ToString()); return;
                case UiKey.Back: CloseKeyboard(true); return;
            }
        }

        protected override void GoBack()
        {
            if (ResultsMode) { SetQuery(""); SetFocus(_field, Ctx.Now); return; }
            base.GoBack();
        }

        // ---------------------------------------------------------------- the field
        private void DrawFieldCompact(SKCanvas c, double now)
        {
            var gx = Ctx.Gx;
            var st = Ctx.Style;
            string text = _query;
            bool active = _kb != null || _imeBound != null || (!Quiet && Focused == _field);
            float size = st.Phone ? 17 : 19, icon = st.Phone ? 20 : 22, textX = 16 + icon + 10;
            Cards.Card(Ctx, c, _field, _field.R.Height / 2, now, "cfield|" + Placeholder + "|" + text + "|" + (int)_field.R.Width + "|" + (st.Phone ? "p" : "t"), 0.08f, Tokens.WithAlpha(Tokens.Accent, 0.55f), 1.5f, 20, 56, (cv, g, r, f) =>
            {
                g.DrawIcon(cv, Icons.Search, r.Left + 16 + icon / 2, r.Top + r.Height / 2, icon, Tokens.TextA(0.70f), 1.8f);
                float by = g.Baseline(r.Top, r.Height, size, 600);
                if (text.Length == 0) g.DrawText(cv, Placeholder, r.Left + textX, by, size, 600, Tokens.TextA(0.40f));
                else g.DrawText(cv, g.Ellipsize(text, size, 600, r.Width - textX - 52), r.Left + textX, by, size, 600, Tokens.Text);
            }, null);
            if (FieldBusy) Ctx.Fx.Spinner(c, _field.R.Right - 20 - 9, _field.R.Top + _field.R.Height / 2, 18, now, Tokens.Accent2);
            if (active && (Ctx.Decor.Stopped || ((int)(Ctx.Decor.Driven ? Ctx.Decor.Value * 2 : now * 2)) % 2 == 0))
            {
                float tw = text.Length == 0 ? 0 : gx.MeasureText(gx.Ellipsize(text, size, 600, _field.R.Width - textX - 52), size, 600);
                float cx = _field.R.Left + textX + tw + 2, cy = _field.R.Top + _field.R.Height / 2;
                gx.FillRR(c, new SKRect(cx, cy - size * 0.6f, cx + 2, cy + size * 0.6f), 1, Tokens.WithAlpha(Tokens.Accent, 0.9f));
            }
        }

        protected void DrawField(SKCanvas c, double now)
        {
            if (Ctx.Compact) { DrawFieldCompact(c, now); return; }
            var gx = Ctx.Gx;
            string text = _query;
            Cards.Card(Ctx, c, _field, 48, now, "field|" + Placeholder + "|" + text, 0.07f, Tokens.White(0.14f), 1, 20, 56, (cv, g, r, f) =>
            {
                g.DrawIcon(cv, Icons.Search, r.Left + 36 + 17, r.Top + 31 + 17, 34, Tokens.Text, 1.8f);
                float tx = r.Left + 92, by = g.Baseline(r.Top, r.Height, 30, 600);
                if (text.Length == 0) g.DrawText(cv, Placeholder, tx, by, 30, 600, Tokens.TextA(0.36f));
                else g.DrawText(cv, g.Ellipsize(text, 30, 600, r.Width - 92 - 100), tx, by, 30, 600, Tokens.Text);
            }, null);
            if (FieldBusy) Ctx.Fx.Spinner(c, _field.R.Right - 40 - 11, _field.R.Top + 37 + 11, 22, now, Tokens.Accent2);
            if (_kb != null || _imeBound != null || (!Quiet && Focused == _field))
            {
                // blinking text cursor
                // the cursor blinks with the decoration clock: at rest (stopped) it stays on
                if (Ctx.Decor.Stopped || ((int)(Ctx.Decor.Driven ? Ctx.Decor.Value * 2 : now * 2)) % 2 == 0)
                {
                    float tw = text.Length == 0 ? 0 : gx.MeasureText(gx.Ellipsize(text, 30, 600, _field.R.Width - 92 - 100), 30, 600);
                    float cx = _field.R.Left + 92 + tw + 3, cy = _field.R.Top + FieldH / 2;
                    gx.FillRR(c, new SKRect(cx, cy - 18, cx + 2.5f, cy + 18), 1, Tokens.WithAlpha(Tokens.Accent, 0.9f));
                }
            }
        }

        // ---------------------------------------------------------------- touch
        protected override void CollectTargets(List<TouchTarget> into, double now)
        {
            base.CollectTargets(into, now);
            if (_kb == null) return;
            // PUi's own keyboard (a touch device without a system keyboard): the panel blocks what is under it and each key presses itself
            var panel = KbPanel();
            into.Add(new TouchTarget { Id = "kb", Rect = panel, Radius = 36 * KbF, Layer = 1, Press = false });
            for (int r = 0; r < _kb.Layout.Count; r++)
                foreach (var k in _kb.Layout[r])
                {
                    int row = r; var key = k;
                    into.Add(new TouchTarget { Id = "key:" + (k.Action == KbAction.Char ? k.Label : k.Action.ToString()), Rect = KeyRect(panel, r, k), Radius = 18 * KbF, Layer = 2,
                        Tap = () => { _kb.Row = row; _kb.Cell = key.Col; HandleKeyboard(new KeyPress(UiKey.Ok, "touch"), Ctx.Now); Ctx.Nav.Invalidate(); } });
                }
        }

        // ---------------------------------------------------------------- on-screen keyboard
        /// <summary>Size of the keyboard's drawing relative to the TV's (a key is 68 units tall there).</summary>
        private float KbF { get { return _keyH / 68f; } }

        private SKRect KbPanel()
        {
            float w = 10 * _keyW + 9 * _keyGap + 2 * _kbPad, h = 5 * _keyH + 4 * _keyGap + 2 * _kbPad;
            if (Ctx.Compact)
            {
                var m = Ctx.Style.Main;
                float cx = (m.Left + m.Right) / 2;
                return new SKRect(cx - w / 2, m.Bottom - h - (Ctx.Style.SideRail ? -8 : 8), cx + w / 2, m.Bottom - (Ctx.Style.SideRail ? -8 : 8));
            }
            float x = (Tokens.MainLeft + Tokens.W - Tokens.MainRight) / 2 - w / 2, y = Tokens.H - Tokens.MainBottom - h;
            return new SKRect(x, y, x + w, y + h);
        }

        private SKRect KeyRect(SKRect panel, int row, KbKey k)
        {
            float x = panel.Left + _kbPad + k.Col * (_keyW + _keyGap), y = panel.Top + _kbPad + row * (_keyH + _keyGap);
            return new SKRect(x, y, x + k.Span * _keyW + (k.Span - 1) * _keyGap, y + _keyH);
        }

        private Icon KeyIcon(KbAction a) { return a == KbAction.Space ? Icons.Space : a == KbAction.Backspace ? Icons.Backspace : a == KbAction.Clear ? Icons.Close : Icons.Search; }

        /// <summary>PUi's own keyboard, over the page, while it is open.</summary>
        protected void DrawKeyboard(SKCanvas c, double now)
        {
            if (_kb == null) return;
            var gx = Ctx.Gx;
            var panel = KbPanel();
            float a = _kbAnim.Value(now);
            c.Save();
            c.Translate(0, (1 - a) * 40);
            var bounds = new SKRect(panel.Left - 4, panel.Top - 4, panel.Right + 4, panel.Bottom + 4);
            float f0 = KbF;
            var img = Ctx.Sprites.Get("kb|static|" + (int)_keyW + "x" + (int)_keyH, bounds, Ctx.K, cv =>
            {
                gx.FillRR(cv, panel, 36 * f0, Tokens.C(10, 12, 20, Ctx.Compact ? 0.97f : 0.90f));
                gx.StrokeRR(cv, panel, 36 * f0, 1, Tokens.White(0.14f));
                for (int r = 0; r < _kb.Layout.Count; r++)
                    foreach (var k in _kb.Layout[r])
                    {
                        var kr = KeyRect(panel, r, k);
                        bool submit = k.Action == KbAction.Submit;
                        gx.FillRR(cv, kr, 18 * f0, submit ? Tokens.WithAlpha(Tokens.Accent, 0.9f) : Tokens.White(0.08f));
                        if (k.Action == KbAction.Char) gx.DrawTextAligned(cv, k.Label, (kr.Left + kr.Right) / 2, gx.Baseline(kr.Top, kr.Height, 28 * f0, 700), 28 * f0, 700, Tokens.Text, 0.5f);
                        else gx.DrawIcon(cv, KeyIcon(k.Action), (kr.Left + kr.Right) / 2, (kr.Top + kr.Bottom) / 2, 32 * f0, submit ? Tokens.KnobOn : Tokens.TextA(0.9f), 2f);
                    }
            });
            gx.DrawImage(c, img, bounds, a);
            // focused key
            var fk = _kb.Focused; var fr = KeyRect(panel, _kb.Row, fk);
            gx.FillRR(c, fr, 18 * f0, Tokens.White(0.16f * a));
            Ctx.Fx.FluidRing(c, fr, 18 * f0, a, now, false);
            c.Restore();
        }
    }
}
