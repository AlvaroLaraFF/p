using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using AceEngine.App.Movies;
using AceEngine.App.Tv;
using PUi.App;
using PUi.Demo;
using PUi.Input;
using PUi.Platform;
using PUi.Screens;
using PUi.Testing;
using SkiaSharp;

namespace PDesktop
{
    /// <summary>
    /// `pdesk --serve [PORT]`: the app on this PC, used from the browser (keyboard on the TV, mouse as a finger on the phone and the tablet). The services, the engine and the playback are
    /// the ones of the devices, with the configuration of ~/p-config.json; the sound comes out of the speakers of the PC. It only listens on 127.0.0.1.
    /// </summary>
    internal sealed class WebPreview
    {
        /// <summary>It is drawn smaller than on the device: here there is no GPU, and it has to move with some ease.</summary>
        private const float Scale = 2f / 3;
        /// <summary>Seconds from one picture to the next.</summary>
        private const double Frame = 1 / 30.0;
        private readonly BlockingCollection<Action> _input = new BlockingCollection<Action>();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly object _gate = new object();
        private byte[] _frame = new byte[0];
        private long _seq, _asked, _left;                       // under _gate; _asked: when the browser wanted a picture for the last time; _left: when its page was closed, 0 if it was not
        /// <summary>Milliseconds without asking for a picture: nobody is looking.</summary>
        private const int Unseen = 5000;
        /// <summary>The page is closed: as on a telephone, the app stops. A reload closes it and opens it again.</summary>
        private const int Closed = 15000;
        /// <summary>The same without having said goodbye, and with nothing playing.</summary>
        private const int Forgotten = 10 * 60 * 1000;
        private bool _away;                                     // only the interface's thread: the app is stopped
        private readonly object _turn = new object();
        private volatile SKBitmap _next;
        private SKBitmap _spare;                                // under _turn: the picture to be compressed, and one to draw the following one on
        private Device _device;
        private DesktopPlatform _platform;
        private PApp _app;
        private TvRuntime _runtime;
        private readonly VideoSurface _player = new VideoSurface();
        private long _shown;
        private SKBitmap _bmp;

        private double Now { get { return _clock.Elapsed.TotalSeconds; } }

        public static int Run(int port, Device device)
        {
            using (var http = new HttpListener())
            {
                http.Prefixes.Add("http://127.0.0.1:" + port + "/");
                http.Start();
                Console.WriteLine("http://127.0.0.1:" + port + "/   (Ctrl+C to stop)");
                var p = new WebPreview { _device = device };
                p._runtime = Services(p._player);
                AppDomain.CurrentDomain.ProcessExit += (o, e) => p._runtime.Dispose();              // the port of the router is given back
                Task.Run(() => p.ListenAsync(http));
                new Thread(p.Compress) { IsBackground = true, Name = "jpeg" }.Start();
                p.Loop();                                                                          // this thread is the interface's
            }
            return 0;
        }

        private static TvRuntime Services(VideoSurface player)
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "p-config.json");
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "pdesk");
            Directory.CreateDirectory(data);
            DiagnosticLog.Start(Path.Combine(data, "pdesk.log"));
            KnownHosts.Handler = PUi.Host.KnownHostsHandler.Create;
            var cfg = new AppConfig { MacedoniaAtOnce = 0 };                                             // by the cores
            if (File.Exists(file)) cfg.ApplyJson(File.ReadAllText(file));
            cfg.VodBufferMiB = Math.Max(cfg.VodBufferMiB, 192);                                    // a PC has the memory: some minutes of a film ahead
            return TvServicesFactory.Create(cfg, data, new GstPlayerFactory(player), null);
        }

        // ---------- The interface ----------

        private void Loop()
        {
            lock (_gate) _asked = Environment.TickCount64 - Unseen;                                // nobody has looked yet, and it starts counting now
            Start(_device);
            double ticked = 0;
            bool looked = true;                                                                    // somebody was looking the last time
            while (true)
            {
                long unseen, left;
                lock (_gate) { unseen = Environment.TickCount64 - _asked; left = _left == 0 ? 0 : Environment.TickCount64 - _left; }
                bool looking = unseen < Unseen;
                // with nobody looking there is nothing to draw: only what the app does with time
                double wait = (ticked + (looking ? Frame : 0.25) - Now) * 1000;
                Action a;
                if (_input.TryTake(out a, Math.Max(1, (int)Math.Ceiling(wait)))) do Try(a); while (_input.TryTake(out a));
                Try(() =>
                {
                    bool away = !looking && (left > Closed || unseen > Forgotten && !(_app.Current is PlayerScreen));
                    if (away != _away) { _away = away; if (away) _app.OnPause(); else _app.OnResume(); }
                    _platform.RunPosted();
                    if (Now - ticked < Frame) return;
                    ticked = Now;
                    bool ui = _app.NeedsFrame(ticked);
                    if (looking && (ui || !looked || !_platform.Opaque && _player.Version != _shown)) Draw(ui || !looked);
                    looked = looking;
                });
            }
        }

        private static void Try(Action a) { try { a(); } catch (Exception ex) { Console.Error.WriteLine(ex); } }

        private void Start(Device device)
        {
            if (_app != null) _app.Dispose();
            _away = false;
            if (_bmp != null) { _bmp.Dispose(); _bmp = null; }
            _device = device;
            _platform = new DesktopPlatform(Path.Combine(AppContext.BaseDirectory, "fonts"))
            {
                Capabilities = device.Capabilities, PixelWidth = (int)(device.Width * Scale), PixelHeight = (int)(device.Height * Scale), Density = device.Density * Scale, ImmediatePost = false, SimulateRotation = device.Name == "phone"
            };
            var i4 = device.Insets;
            _platform.Insets = new ScreenInsets((int)(i4.Left * Scale), (int)(i4.Top * Scale), (int)(i4.Right * Scale), (int)(i4.Bottom * Scale));
            _app = new PApp(_runtime.Services, _platform) { AmbientInterval = 1 / 15.0 };             // the background moves slowly, and drawing it without a GPU took a core and a half
            _app.Start();
            Draw(true);
        }

        /// <param name="ui">false = only the video has moved.</param>
        private void Draw(bool ui)
        {
            int w = _platform.PixelWidth, h = _platform.PixelHeight;
            if (_bmp == null || _bmp.Width != w || _bmp.Height != h)
            {
                if (_bmp != null) _bmp.Dispose();
                _bmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
                ui = true;
            }
            SKBitmap whole;
            lock (_turn) { whole = _spare; _spare = null; }
            if (whole != null && (whole.Width != w || whole.Height != h)) { whole.Dispose(); whole = null; }
            if (whole == null) whole = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            if (ui) using (var c = new SKCanvas(_bmp)) { c.Clear(SKColors.Transparent); _app.Draw(c, null, Now, w, h); }
            using (var c = new SKCanvas(whole))
            {
                c.Clear(SKColors.Black);
                if (!_platform.Opaque)
                {
                    var v = _platform.VideoRect;
                    DrawVideo(c, v.HasValue ? new SKRect(v.Value.Left, v.Value.Top, v.Value.Right, v.Value.Bottom) : new SKRect(0, 0, w, h));
                }
                c.DrawBitmap(_bmp, 0, 0);
            }
            lock (_turn)
            {
                Done(_next);                                                                       // the one that nobody has compressed yet is already old
                _next = whole;
                Monitor.Pulse(_turn);
            }
        }

        /// <summary>Under _turn: it can be drawn on again.</summary>
        private void Done(SKBitmap b) { if (b == null) return; if (_spare == null) _spare = b; else b.Dispose(); }

        /// <summary>The thread that compresses the pictures: it takes longer than drawing them, and only while somebody is looking.</summary>
        private void Compress()
        {
            var how = new SKJpegEncoderOptions(82, SKJpegEncoderDownsample.Downsample420, SKJpegEncoderAlphaOption.Ignore);
            while (true)
            {
                lock (_gate) while (Environment.TickCount64 - _asked > Unseen) Monitor.Wait(_gate);
                SKBitmap b;
                lock (_turn)
                {
                    while (_next == null) Monitor.Wait(_turn);
                    b = _next; _next = null;
                }
                try
                {
                    using (var pixels = b.PeekPixels()) using (var d = pixels.Encode(how))
                    {
                        var file = d.ToArray();
                        lock (_gate) { _frame = file; _seq++; Monitor.PulseAll(_gate); }
                    }
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); }
                lock (_turn) Done(b);
            }
        }

        /// <summary>The whole picture inside the box, with black bars.</summary>
        private void DrawVideo(SKCanvas c, SKRect box)
        {
            _shown = _player.Version;
            _player.Read((pixels, w, h) =>
            {
                using (var picture = SKImage.FromPixels(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), pixels, w * 4))
                using (var paint = new SKPaint { FilterQuality = SKFilterQuality.Low }) c.DrawImage(picture, box.AspectFit(new SKSize(w, h)), paint);
            });
        }

        // ---------- The browser ----------

        private void Key(string k)
        {
            var keyboard = _platform.Capabilities.HasTouch ? (FakeTextInput)_platform.TextInput : null;
            bool typing = keyboard != null && keyboard.IsShown;
            if (k.Length == 1)
            {
                if (typing) keyboard.Type(k);
                else if (k == " " && _app.Current is PlayerScreen) _platform.PressKey(UiKey.PlayPause);
                else _platform.PressKey(UiKey.Char, k[0]);
            }
            else if (typing && k == "BackSpace") keyboard.Backspace();
            else if (typing && k == "Return") keyboard.PressAction();
            else if (typing && k == "Escape") keyboard.Dismiss();
            else _platform.Press(k);
        }

        private void Touch(string action, float x, float y)
        {
            if (!_platform.Capabilities.HasTouch) return;
            var m = _platform.Screen;
            PointerAction a;
            if (Enum.TryParse(action, out a)) _platform.Touch(a, m.ToLogicalX(x * m.PixelWidth), m.ToLogicalY(y * m.PixelHeight), 0, Now);
        }

        private async Task ListenAsync(HttpListener http)
        {
            while (http.IsListening)
                try { var c = await http.GetContextAsync(); var ignored = Task.Run(() => AnswerAsync(c)); }
                catch (Exception ex) when (ex is HttpListenerException || ex is InvalidOperationException)
                {
                    Console.Error.WriteLine(ex.Message);                                           // one that goes wrong is not the end: without this loop the page stops answering for good
                    await Task.Delay(100);
                }
        }

        private async Task AnswerAsync(HttpListenerContext c)
        {
            try
            {
                var q = c.Request.QueryString;
                byte[] body = new byte[0];
                switch (c.Request.HttpMethod + " " + c.Request.Url.AbsolutePath)
                {
                    case "GET /": c.Response.ContentType = "text/html; charset=utf-8"; body = Encoding.UTF8.GetBytes(Page.Replace("DEVICE", _device.Name)); break;
                    case "GET /frame":
                        long after;
                        long.TryParse(q["after"], out after);
                        lock (_gate)
                        {
                            long now = Environment.TickCount64;
                            bool back = now - _asked > Unseen;                                     // nobody was looking: the one there is, is old, and another one is about to be drawn
                            long had = back ? _seq : after;
                            _asked = now; _left = 0;
                            if (back) _input.Add(() => { });                                       // it wakes the interface up
                            Monitor.PulseAll(_gate);
                            while (_seq == had && Environment.TickCount64 - now < 2000) Monitor.Wait(_gate, 2000);
                            c.Response.Headers["X-Seq"] = _seq.ToString(CultureInfo.InvariantCulture);
                            if (_seq == after) c.Response.StatusCode = 204; else body = _frame;
                        }
                        c.Response.ContentType = "image/jpeg";
                        break;
                    case "POST /key": var k = q["k"] ?? ""; if (k.Length > 0 && k.Length < 30) _input.Add(() => Key(k)); break;
                    case "POST /touch":
                        float x, y;
                        if (float.TryParse(q["x"], NumberStyles.Float, CultureInfo.InvariantCulture, out x) && float.TryParse(q["y"], NumberStyles.Float, CultureInfo.InvariantCulture, out y)) { var a = q["a"]; _input.Add(() => Touch(a, x, y)); }
                        break;
                    case "POST /closed": lock (_gate) _left = Environment.TickCount64; break;
                    case "POST /device": var d = Device.ByName(q["name"]); _input.Add(() => Start(d)); break;
                    default: c.Response.StatusCode = 404; break;
                }
                c.Response.Headers["Cache-Control"] = "no-store";
                if (body.Length > 0) await c.Response.OutputStream.WriteAsync(body, 0, body.Length);
                c.Response.Close();
            }
            catch (Exception ex) when (ex is HttpListenerException || ex is IOException || ex is ObjectDisposedException) { }     // the browser went away
            catch (ArgumentException ex) { Console.Error.WriteLine(ex.Message); c.Response.StatusCode = 400; c.Response.Close(); }
        }

        private const string Page = @"<!DOCTYPE html><html lang=es><meta charset=utf-8><title>P!</title>
<style>
body{margin:0;height:100vh;display:flex;flex-direction:column;background:#15151d;color:#dfe3ea;font:14px system-ui,sans-serif}
header{display:flex;gap:8px;align-items:center;padding:8px 14px;flex-wrap:wrap}
header b{margin-right:6px} #help{opacity:.75;margin-left:auto}
button{background:#2a2a38;color:inherit;border:1px solid #444;border-radius:8px;padding:6px 12px;font:inherit;cursor:pointer}
button[aria-pressed=true]{background:#17cdb4;color:#071412;border-color:#17cdb4}
main{flex:1;min-height:0;display:flex;align-items:center;justify-content:center;padding:0 12px 12px}
canvas{max-width:100%;max-height:100%;border-radius:10px;box-shadow:0 8px 40px #000a;touch-action:none}
</style>
<header><b>P!</b>
<button data-d=tv>Tele</button><button data-d=phone>Móvil</button><button data-d=tablet>Tableta</button>
<span id=remote><button data-k=Left>◀</button> <button data-k=Up>▲</button> <button data-k=Down>▼</button> <button data-k=Right>▶</button> <button data-k=Return>OK</button> <button data-k=Escape>Atrás</button></span>
<span id=help></span></header><main><canvas id=c></canvas></main>
<script>
const c=document.getElementById('c'),g=c.getContext('2d'),post=u=>fetch(u,{method:'POST'});let dev='DEVICE',seq=-1,down=false,chain=Promise.resolve();
const send=u=>{chain=chain.then(()=>post(u)).catch(()=>{})};
function mark(){document.querySelectorAll('[data-d]').forEach(b=>b.setAttribute('aria-pressed',b.dataset.d==dev));document.getElementById('remote').hidden=dev!='tv';
document.getElementById('help').textContent=dev=='tv'?'Flechas, Intro y Esc = mando · escribe con el teclado':'El ratón es el dedo · escribe con el teclado · Esc = atrás'}
document.querySelectorAll('[data-d]').forEach(b=>b.onclick=()=>{dev=b.dataset.d;send('/device?name='+dev);mark();b.blur()});
document.querySelectorAll('[data-k]').forEach(b=>b.onclick=()=>{send('/key?k='+b.dataset.k);b.blur()});
const keys={ArrowUp:'Up',ArrowDown:'Down',ArrowLeft:'Left',ArrowRight:'Right',Enter:'Return',Escape:'Escape',Backspace:'BackSpace',PageUp:'Prior',PageDown:'Next',F1:'F1',F2:'F2',F3:'F3',F4:'F4'};
addEventListener('keydown',e=>{if(e.ctrlKey||e.metaKey||e.altKey)return;const k=keys[e.key]||(e.key.length==1?e.key:null);if(!k)return;e.preventDefault();send('/key?k='+encodeURIComponent(k))});
function touch(a,e){const r=c.getBoundingClientRect();send(`/touch?a=${a}&x=${(e.clientX-r.left)/r.width}&y=${(e.clientY-r.top)/r.height}`)}
c.onpointerdown=e=>{down=true;c.setPointerCapture(e.pointerId);touch('Down',e)};c.onpointermove=e=>{if(down)touch('Move',e)};c.onpointerup=e=>{if(down){down=false;touch('Up',e)}};
addEventListener('pagehide',()=>navigator.sendBeacon('/closed'));
(async()=>{for(;;){if(document.hidden)await new Promise(r=>document.addEventListener('visibilitychange',r,{once:true}));try{const r=await fetch('/frame?after='+seq);seq=+r.headers.get('X-Seq');if(r.status==200){const i=await createImageBitmap(await r.blob());if(c.width!=i.width||c.height!=i.height){c.width=i.width;c.height=i.height}g.drawImage(i,0,0)}}catch(e){await new Promise(f=>setTimeout(f,1000))}}})();mark();
</script></html>";
    }
}
