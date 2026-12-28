using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using AceEngine.Util;
using PUi.Core;
using PUi.Input;
using PUi.Platform;
using PUi.Theme;
using SkiaSharp;

namespace PUi.Screens
{
    /// <summary>
    /// The update of the list of servers, from Settings: it takes minutes and almost all the network, so it has the whole screen and there is nothing else to do in it. Whoever leaves stops it (Back twice, or
    /// the app going to the background), the list there was stays, and the next time it goes on where it was left.
    /// </summary>
    public sealed class ServersScreen : IScreen, IMacedoniaProgress
    {
        private enum State { Running, Stopped, Failed, Done }

        private sealed class Told { public string Phase = "visiting", Detail = ""; public double Fraction; }

        private const double AskAgain = 4;                          // seconds the second Back is waited for

        private UiContext _ctx;
        private CancellationTokenSource _cts;                       // null = it is not running
        private State _state;
        private volatile Told _told = new Told();
        private Told _drawn;
        private double _startedAt, _startedWith = -1, _backAt = double.NegativeInfinity;
        private bool _asked, _pressed;
        private ScreenMetrics _laidFor;
        private readonly Focusable _button = new Focusable { Id = "servers:button", FocusScale = 1.03f };

        public string Name { get { return "Servers"; } }
        public bool WindowOpaque { get { return true; } }

        // ---------------------------------------------------------------- lifecycle
        public void Enter(UiContext ctx) { _ctx = ctx; _button.SetFocused(!ctx.TouchFirst, ctx.Now, true); Start(); }
        public void Leave() { Stop(); }
        public void Suspend() { if (_cts == null) return; Stop(); _state = State.Stopped; }
        public void Resume() { _ctx.Nav.Invalidate(); }

        private void Start()
        {
            _state = State.Running; _told = new Told(); _asked = false; _startedAt = _ctx.Now; _startedWith = -1;
            var cts = _cts = new CancellationTokenSource();
            KeepScreenOn(true);
            var servers = _ctx.Services.Servers;
            Task.Run(async () =>
            {
                var end = State.Failed;
                try { if (await servers.RefreshAsync(this, cts.Token).ConfigureAwait(false)) end = State.Done; }
                catch (OperationCanceledException) { end = State.Stopped; }
                catch (Exception ex) { AceLog.Warn("ui", "servers: " + ex.Message); }
                _ctx.Nav.Post(() =>
                {
                    if (cts != _cts) return;                        // it was stopped from here
                    _cts = null; _state = end;
                    KeepScreenOn(false);
                    _ctx.Nav.Invalidate();
                });
            });
        }

        private void Stop()
        {
            var cts = _cts;
            if (cts == null) return;
            _cts = null;
            KeepScreenOn(false);
            Task.Run(() => cts.Cancel());                           // it closes the connections, and this is the interface
        }

        private void KeepScreenOn(bool on)
        {
            try { _ctx.Platform.Window.KeepScreenOn = on; } catch (Exception ex) { AceLog.Warn("ui", "keep screen on: " + ex.Message); }
        }

        void IMacedoniaProgress.OnProgress(string phase, double fraction, string detail) { _told = new Told { Phase = phase, Fraction = fraction, Detail = detail ?? "" }; }

        // ---------------------------------------------------------------- keys and touch
        public void OnKey(KeyPress key)
        {
            if (key.Key == UiKey.Ok) { Press(); return; }
            if (key.Key != UiKey.Back) return;
            if (_state == State.Running && !_asked) { _asked = true; _backAt = _ctx.Now; return; }
            _ctx.Nav.Pop();
        }

        private void Press()
        {
            if (_state == State.Done) _ctx.Nav.Pop();
            else if (_state != State.Running) Start();
        }

        public void OnPointer(PointerEvent e)
        {
            bool on = _state != State.Running && TouchHit.Find(TouchTargets(), e.X, e.Y, TouchSizes.MinTargetLogical(_ctx.Surface), _ctx.SurfaceLogical) != null;
            if (e.Action == PointerAction.Down) _pressed = on;
            else if (e.Action == PointerAction.Cancel) _pressed = false;
            else if (e.Action == PointerAction.Up && _pressed) { _pressed = false; if (on) Press(); }
        }

        public IReadOnlyList<TouchTarget> TouchTargets()
        {
            if (_state == State.Running || !_ctx.HasTouch) return new TouchTarget[0];
            return new[] { new TouchTarget { Id = _button.Id, Rect = _button.R, Radius = _button.R.Height / 2, Focus = _button, Tap = Press } };
        }

        // ---------------------------------------------------------------- frame
        public FrameDemand Update(double now)
        {
            if (_asked && now - _backAt > AskAgain) { _asked = false; return FrameDemand.Full; }
            if (!ReferenceEquals(_laidFor, _ctx.Surface)) return FrameDemand.Full;
            if (_state != State.Running) return _button.Animating(now) ? FrameDemand.Full : FrameDemand.Decor;
            if (_told.Phase == "channels") return FrameDemand.Ambient;
            return ReferenceEquals(_told, _drawn) ? FrameDemand.Idle : FrameDemand.Full;           // minutes with the processor busy: it is drawn when there is something new to say
        }

        public void Draw(SKCanvas c, double now)
        {
            var gx = _ctx.Gx;
            var told = _drawn = _told;
            _laidFor = _ctx.Surface;
            _ctx.DrawBackdrop(c, now);

            bool small = _ctx.Compact;
            float cx = _ctx.CW / 2, width = small ? Math.Min(_ctx.CW - 56, 560) : 960;
            float title = small ? 25 : 46, text = small ? 16 : 26, note = small ? 14 : 21, gap = small ? 26 : 44;
            float y = _ctx.CH * (small ? 0.32f : 0.33f);

            foreach (var l in gx.WrapText(Title(), title, 800, width, 2)) y = Line(c, l, cx, y, title, 800, Tokens.Text);
            y += gap;
            if (_state == State.Running)
            {
                bool channels = told.Phase == "channels";
                float h = small ? 8 : 12, x = cx - width / 2, done = channels ? 1 : (float)Math.Max(0, Math.Min(1, told.Fraction));
                gx.FillRR(c, new SKRect(x, y, x + width, y + h), h / 2, Tokens.White(0.14f));
                if (done > 0) gx.FillRR(c, new SKRect(x, y, x + Math.Max(h, width * done), y + h), h / 2, Tokens.Accent);
                y += h + gap * 0.6f;
                string line = channels ? "Buscando sus canales" : told.Detail.Length == 0 ? "Preparando la lista…" : (int)(done * 100) + " % · " + told.Detail;
                string left = channels ? "" : Left(told, now);
                if (!small && left.Length > 0) { line += " · " + left; left = ""; }
                if (channels) _ctx.Fx.Spinner(c, cx - gx.MeasureText(line, text, 700) / 2 - text, y + gx.LineHeight(text, 700) / 2, text * 0.8f, now, Tokens.Accent2);
                y = Line(c, line, cx, y, text, 700, Tokens.Text);
                if (left.Length > 0) Line(c, left, cx, y, text, 700, Tokens.Text);
                y += small ? text * 1.4f + gap : gap;                                     // on a phone its line is always there: nothing moves when it appears
            }
            foreach (var l in gx.WrapText(Note(), note, 500, width, 5)) y = Line(c, l, cx, y, note, 500, Tokens.TextA(0.7f));
            y += gap;
            if (_state == State.Running)
            {
                Line(c, _asked ? "Pulsa Atrás otra vez para parar y salir" : "Atrás: parar y salir", cx, y, note, 700, _asked ? Tokens.Warn : Tokens.TextA(0.5f));
                return;
            }
            string label = _state == State.Done ? "Listo" : _state == State.Stopped ? "Continuar" : "Reintentar";
            float bw = gx.MeasureText(label, text, 700) + (small ? 56 : 84), bh = small ? 50 : 68;
            _button.R = new SKRect(cx - bw / 2, y, cx + bw / 2, y + bh);
            Cards.Card(_ctx, c, _button, bh / 2, now, "servers|" + label, 0.08f, Tokens.White(0.14f), 1, 20, 56, (cv, g, r, f) =>
                g.DrawTextAligned(cv, label, (r.Left + r.Right) / 2, g.Baseline(r.Top, r.Height, text, 700), text, 700, Tokens.Text, 0.5f), null);
        }

        private float Line(SKCanvas c, string s, float cx, float y, float size, int weight, SKColor color)
        {
            float h = size * 1.4f;
            _ctx.Gx.DrawTextAligned(c, s, cx, _ctx.Gx.Baseline(y, h, size, weight), size, weight, color, 0.5f);
            return y + h;
        }

        private string Title()
        {
            switch (_state)
            {
                case State.Done: return "Servidores actualizados";
                case State.Stopped: return "La actualización se ha parado";
                case State.Failed: return "No se han podido actualizar los servidores";
                default: return "Actualizando los servidores";
            }
        }

        private string Note()
        {
            int n = _ctx.Services.Servers.Count;
            switch (_state)
            {
                case State.Done: return n == 1 ? "La app tiene ahora 1 servidor." : "La app tiene ahora " + n + " servidores.";
                case State.Stopped: return "Has salido de la app. Mientras tanto siguen valiendo los servidores que había. Si continúas antes de un día, sigue por donde iba.";
                case State.Failed: return "Comprueba la conexión y vuelve a intentarlo. Mientras tanto siguen valiendo los servidores que había.";
                default: return "Deja la app abierta en esta pantalla: si sales, se para. La próxima vez sigue por donde iba.";
            }
        }

        /// <summary>"quedan unos 9 min", once it has gone on for long enough to know.</summary>
        private string Left(Told t, double now)
        {
            if (_startedWith < 0) { _startedWith = t.Fraction; _startedAt = now; }
            double done = t.Fraction - _startedWith, spent = now - _startedAt;
            if (spent < 15 || done < 0.01) return "";
            double minutes = spent * (1 - t.Fraction) / done / 60;
            return minutes < 1 ? "queda menos de 1 min" : "quedan unos " + Math.Ceiling(minutes).ToString("0", CultureInfo.InvariantCulture) + " min";
        }

        public string Describe() { return "Servers " + _state + " " + _told.Phase + " " + (int)(_told.Fraction * 100) + " %" + (_asked ? " asked" : ""); }
    }
}
