using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Movies;
using AceEngine.Util;
using PUi.Gfx;
using SkiaSharp;

namespace PUi.Core
{
    /// <summary>
    /// The pictures of the films: asked for when they are drawn, downloaded and prepared in the background (already at the size and with the shape they are drawn with, so that drawing them is
    /// only copying) and kept while they fit. Everything but the preparation happens on the interface thread.
    /// </summary>
    public sealed class PosterCache : IDisposable
    {
        public const long MaxBytes = 24L << 20;
        private const int MaxSourcePixels = 8 * 1000 * 1000;
        private const double FadeSecs = 0.25, RetrySecs = 30;
        /// <summary>Frames without being drawn after which it is no longer downloaded: scrolling fast, the ones that are on screen would wait for hundreds that have already gone by.</summary>
        public const int GoneFrames = 30;
        private const int MaxEmpty = 500;

        private sealed class Entry { public string Key; public SKImage Image; public double Since; public long LastUsed, Frame; public CancellationTokenSource Loading; }

        private readonly Dictionary<string, Entry> _map = new Dictionary<string, Entry>();
        private readonly IMovieService _movies;
        private readonly Action<Action> _post;
        private CancellationTokenSource _cts = new CancellationTokenSource();
        private long _tick, _bytes, _frame;
        private double _frameAt = double.NaN;

        /// <param name="post">Runs something on the interface thread and has the screen drawn again.</param>
        public PosterCache(IMovieService movies, Action<Action> post) { _movies = movies; _post = post; }

        public long Bytes { get { return _bytes; } }
        /// <summary>Some picture is on its way.</summary>
        public bool Loading { get { return _map.Values.Any(e => e.Loading != null); } }

        /// <summary>The poster with rounded corners, or null while it is not here. alpha: how much of its entrance has happened.</summary>
        public SKImage Poster(string path, float w, float h, float radius, float k, double now, out float alpha)
        {
            int pw = (int)Math.Ceiling(w * k), ph = (int)Math.Ceiling(h * k);
            return Get(path, MovieImage.Poster, pw, ph, now, out alpha, (c, src) =>
            {
                using (var rr = new SKRoundRect(new SKRect(0, 0, pw, ph), radius * k, radius * k)) c.ClipRoundRect(rr, SKClipOperation.Intersect, true);
                Cover(c, src, pw, ph);
            });
        }

        /// <summary>The wide picture of a card's background, fading out to the left and to the bottom.</summary>
        public SKImage Backdrop(string path, float w, float h, float k, double now, out float alpha)
        {
            k = Math.Min(k, 1280f / w);                                            // the file is 1280 wide
            int pw = (int)Math.Ceiling(w * k), ph = (int)Math.Ceiling(h * k);
            return Get(path, MovieImage.Backdrop, pw, ph, now, out alpha, (c, src) =>
            {
                Cover(c, src, pw, ph);
                Fade(c, pw, ph, new SKPoint(0, 0), new SKPoint(pw * 0.75f, 0));
                Fade(c, pw, ph, new SKPoint(0, ph), new SKPoint(0, ph * 0.25f));
            });
        }

        /// <summary>A picture slightly out of focus that fills everything, to put things on it: it can still be seen what it is. It is kept small: enlarged it looks the same.</summary>
        public SKImage Blurred(string path, MovieImage kind, float w, float h, double now, out float alpha)
        {
            const float Side = 480, Sigma = 1.8f;
            const int Margin = 6;                                                  // what the blur takes from outside: without it the edges fade to black
            float k = Side / Math.Max(w, h);
            int pw = (int)Math.Ceiling(w * k), ph = (int)Math.Ceiling(h * k);
            return Get(path, kind, pw, ph, now, out alpha, (c, src) =>
            {
                using (var sharp = new SKBitmap(pw + 2 * Margin, ph + 2 * Margin, SKColorType.Rgba8888, SKAlphaType.Premul))
                using (var blur = SKImageFilter.CreateBlur(Sigma, Sigma)) using (var p = new SKPaint { ImageFilter = blur })
                {
                    using (var s = new SKCanvas(sharp)) Cover(s, src, sharp.Width, sharp.Height);
                    c.DrawBitmap(sharp, -Margin, -Margin, p);
                }
            }, "blurred");
        }

        private static void Cover(SKCanvas c, SKBitmap src, int pw, int ph)
        {
            float s = Math.Max((float)pw / src.Width, (float)ph / src.Height), w = src.Width * s, h = src.Height * s;
            using (var p = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true })
                c.DrawBitmap(src, new SKRect((pw - w) / 2, (ph - h) / 2, (pw + w) / 2, (ph + h) / 2), p);
        }

        private static void Fade(SKCanvas c, int pw, int ph, SKPoint clear, SKPoint full)
        {
            using (var sh = SKShader.CreateLinearGradient(clear, full, new[] { new SKColor(0, 0, 0, 0), new SKColor(0, 0, 0, 255) }, new[] { 0f, 1f }, SKShaderTileMode.Clamp))
            using (var p = new SKPaint { Shader = sh, BlendMode = SKBlendMode.DstIn })
                c.DrawRect(new SKRect(0, 0, pw, ph), p);
        }

        private SKImage Get(string path, MovieImage kind, int pw, int ph, double now, out float alpha, Action<SKCanvas, SKBitmap> draw, string look = "")
        {
            alpha = 0;
            if (string.IsNullOrEmpty(path) || _movies == null || pw <= 0 || ph <= 0) return null;
            string key = kind + "|" + path + "|" + pw + "x" + ph + look;
            Entry e;
            if (!_map.TryGetValue(key, out e)) _map[key] = e = new Entry { Key = key, Since = double.NegativeInfinity };
            e.LastUsed = ++_tick;
            if (now != _frameAt) { _frameAt = now; _frame++; }
            e.Frame = _frame;
            if (e.Image != null)
            {
                if (double.IsNaN(e.Since)) e.Since = now;
                alpha = (float)Math.Max(0, Math.Min(1, (now - e.Since) / FadeSecs));
                return e.Image;
            }
            if (e.Loading == null && now - e.Since > RetrySecs) { DropGone(); Load(e, path, kind, pw, ph, draw, now); }
            return null;
        }

        /// <summary>Some picture is still appearing (it needs frames).</summary>
        public bool Fading(double now) { return _map.Values.Any(e => e.Image != null && !(now - e.Since >= FadeSecs) && _tick - e.LastUsed < 200); }

        private void DropGone()
        {
            foreach (var e in _map.Values) if (e.Loading != null && _frame - e.Frame > GoneFrames) e.Loading.Cancel();
            if (_map.Count < 2 * MaxEmpty) return;
            foreach (var e in _map.Values.Where(x => x.Image == null && x.Loading == null && x.Frame != _frame).OrderByDescending(x => x.LastUsed).Skip(MaxEmpty).ToList()) _map.Remove(e.Key);
        }

        private void Load(Entry e, string path, MovieImage kind, int pw, int ph, Action<SKCanvas, SKBitmap> draw, double now)
        {
            var one = e.Loading = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            var ct = one.Token;
            Task.Run(async () =>
            {
                SKImage img = null;
                try
                {
                    var data = await _movies.GetImageAsync(path, kind, ct).ConfigureAwait(false);
                    if (data != null) img = Prepare(data, pw, ph, draw);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { AceLog.Warn("ui", "picture: " + ex.Message); }
                _post(() =>
                {
                    bool gone = ct.IsCancellationRequested;
                    e.Loading = null; one.Dispose();
                    Entry cur;
                    if (img == null || gone || !_map.TryGetValue(e.Key, out cur) || cur != e) { if (img != null) img.Dispose(); e.Since = gone ? double.NegativeInfinity : now; return; }
                    e.Image = img; e.Since = double.NaN;                          // its entrance begins the first time it is drawn
                    _bytes += img.Width * img.Height * 4L;
                    Evict();
                });
            });
        }

        public static SKImage Prepare(byte[] data, int pw, int ph, Action<SKCanvas, SKBitmap> draw)
        {
            var size = SKBitmap.DecodeBounds(data);                                // before decoding: a small file can describe a huge picture
            if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > MaxSourcePixels) return null;
            using (var src = SKBitmap.Decode(data))
            {
                if (src == null) return null;
                using (var dst = new SKBitmap(pw, ph, SKColorType.Rgba8888, SKAlphaType.Premul))
                {
                    using (var c = new SKCanvas(dst)) { c.Clear(SKColors.Transparent); draw(c, src); }
                    dst.SetImmutable();
                    return SKImage.FromBitmap(dst);
                }
            }
        }

        /// <summary>The ones that have gone longest without being drawn leave.</summary>
        private void Evict()
        {
            foreach (var e in _map.Values.Where(x => x.Image != null).OrderBy(x => x.LastUsed).ToList())
            {
                if (_bytes <= MaxBytes) return;
                Remove(e);
            }
        }

        private void Remove(Entry e) { _bytes -= e.Image.Width * e.Image.Height * 4L; e.Image.Dispose(); _map.Remove(e.Key); }

        /// <summary>Drops everything and stops what is being downloaded; what is on screen is asked for again.</summary>
        public void Clear()
        {
            _cts.Cancel(); _cts = new CancellationTokenSource();
            foreach (var e in _map.Values) if (e.Image != null) e.Image.Dispose();
            _map.Clear(); _bytes = 0;
        }

        public void Dispose() { Clear(); }
    }
}
