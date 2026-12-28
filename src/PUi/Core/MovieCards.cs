using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AceEngine.App.Movies;
using PUi.Gfx;
using PUi.Theme;
using SkiaSharp;

namespace PUi.Core
{
    /// <summary>Drawing of the films: the poster card of a result, the row of a version, and the texts of both.</summary>
    public static class MovieCards
    {
        // ---------------------------------------------------------------- texts
        public static string Size(long bytes)
        {
            if (bytes >= 1L << 30) return Decimal1(bytes / (double)(1L << 30)) + " GB";
            return Math.Max(1, bytes >> 20).ToString(CultureInfo.InvariantCulture) + " MB";
        }

        public static string Runtime(int minutes) { return minutes < 60 ? minutes + " min" : minutes / 60 + " h" + (minutes % 60 > 0 ? " " + minutes % 60 + " min" : ""); }

        public static string Episode(int? season, int? episode)
        {
            return string.Join(" ", new[] { season.HasValue ? "T" + season : null, episode.HasValue ? "E" + episode : null }.Where(x => x != null));
        }

        /// <summary>"1968 · 1 h 36 min · Terror".</summary>
        public static string Facts(MovieTitle t, MovieInfo i)
        {
            var parts = new List<string>();
            int? year = t.Year ?? (i != null ? i.Year : null);
            if (year.HasValue) parts.Add(year.Value.ToString(CultureInfo.InvariantCulture));
            var ep = Episode(t.Season, t.Episode);
            if (ep.Length > 0) parts.Add(ep);
            if (i != null && i.RuntimeMinutes > 0) parts.Add(Runtime(i.RuntimeMinutes));
            if (i != null && i.Genres.Length > 0) parts.Add(string.Join(", ", i.Genres));
            return string.Join(" · ", parts);
        }

        public static string Rating(double r) { return Decimal1(r); }

        /// <summary>One decimal with a comma, without depending on the cultures the device has.</summary>
        private static string Decimal1(double v) { return v.ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ','); }

        /// <summary>How a version was recorded, container, language, size and picture.</summary>
        public static string Details(MovieRelease r)
        {
            var t = r.Traits;
            return string.Join(" · ", new[] { t.Cinema ? t.Recording + " (cine)" : t.Recording, (r.Container ?? "").ToUpperInvariant(), t.Audio.Count == 0 ? r.Language ?? "" : "", r.SizeBytes > 0 ? Size(r.SizeBytes.Value) : "",
                t.Range, t.Codec, t.Sound }.Where(x => x.Length > 0));
        }

        /// <summary>"Episodio 2, comprobado", "Dentro de la temporada 1"... or empty if no episode was asked for.</summary>
        public static string Fit(MovieRelease r)
        {
            if (r.Fit == EpisodeFit.NotAsked) return "";
            if (r.Fit == EpisodeFit.Unsure) return "Episodio sin confirmar";
            return (r.Fit == EpisodeFit.Exact ? "Episodio " + r.Episode : "Dentro de la temporada " + r.Season) + (r.Checked ? ", comprobado" : "");
        }

        private static readonly string[] Mine = { "Castellano", "Español", "Latino", "Inglés" };
        /// <summary>The languages of the user before the others, whatever order the site names them in: with a long list they are the ones that are looked for.</summary>
        private static IEnumerable<string> MineFirst(IEnumerable<string> languages) { return languages.OrderBy(l => { int i = Array.IndexOf(Mine, l); return i < 0 ? Mine.Length : i; }); }

        /// <summary>"Audio: Castellano, Inglés · Subtítulos: Español", or empty if it does not say.</summary>
        public static string Speech(MovieRelease r)
        {
            var t = r.Traits;
            string audio = string.Join(", ", MineFirst(t.Audio)), subs = string.Join(", ", MineFirst(t.Subtitles));
            if (t.Voices.Length > 0 && t.Audio.Count < 2) audio += audio.Length > 0 ? " (" + t.Voices + ")" : t.Voices;
            if (t.HasSubtitles && subs.Length == 0) subs = "sí";
            if (t.Burned) subs += " (incrustados)";
            return string.Join(" · ", new[] { audio.Length > 0 ? "Audio: " + audio : "", subs.Length > 0 ? "Subtítulos: " + subs : "" }.Where(x => x.Length > 0));
        }

        /// <summary>" · sin respuesta: casa, trastero y 2 más", or nothing if they all answered.</summary>
        public static string Down(IEnumerable<MovieSourceStatus> sources)
        {
            var down = sources.Where(s => s.Error != null).Select(s => s.Name).ToList();
            return down.Count == 0 ? "" : " · sin respuesta: " + string.Join(", ", down.Take(3)) + (down.Count > 3 ? " y " + (down.Count - 3) + " más" : "");
        }

        /// <summary>"7 versiones en 3 servidores".</summary>
        public static string Where(IReadOnlyList<MovieRelease> releases)
        {
            var names = releases.Select(r => r.Source).Where(s => s.Length > 0).Distinct().ToList();
            return (releases.Count == 1 ? "1 versión" : releases.Count + " versiones") + (names.Count == 0 ? "" : " en " + (names.Count == 1 ? names[0] : names.Count + " servidores"));
        }

        public static bool HasPicture(MovieInfo i) { return i != null && (!string.IsNullOrEmpty(i.PosterPath) || !string.IsNullOrEmpty(i.BackdropPath)); }

        /// <summary>The picture of a film, out of focus, to fill the screen while it loads: the poster on a tall one and the wide picture on the others.</summary>
        public static SKImage Blurred(UiContext u, MovieInfo i, double now, out float alpha)
        {
            var all = u.SurfaceLogical;
            bool poster = string.IsNullOrEmpty(i.BackdropPath) || all.Height > all.Width && !string.IsNullOrEmpty(i.PosterPath);
            return u.Posters.Blurred(poster ? i.PosterPath : i.BackdropPath, poster ? MovieImage.Poster : MovieImage.Backdrop, all.Width, all.Height, now, out alpha);
        }

        /// <summary>Name of the file of a version, without its folders.</summary>
        public static string File(MovieRelease r)
        {
            var f = r.FilePath ?? "";
            return f.Substring(f.LastIndexOf('/') + 1);
        }

        // ---------------------------------------------------------------- a result: poster and title under it
        /// <summary>it.R is the poster's box; the title goes under it, captionH high. watched: how much of it has been seen, 0 to 1.</summary>
        public static void Poster(UiContext u, SKCanvas c, Focusable it, MovieTitle t, MovieInfo info, double now, float captionH, float watched = 0)
        {
            var gx = u.Gx;
            var r = it.R;
            bool small = u.Compact;
            float rad = small ? 14 : 18, f = it.Focus.Value(now), ring = it.Ring.Value(now), scale = 1 + (it.FocusScale - 1) * f;
            string title = info != null ? info.Title : t.Title;
            string year = (t.Year ?? (info != null ? info.Year : null)).ToString(), ep = Episode(t.Season, t.Episode);
            c.Save();
            c.Translate(it.CenterX, it.CenterY); c.Scale(scale); c.Translate(-it.CenterX, -it.CenterY);
            if (f > 0.01f) u.Fx.Shadow(c, r, rad, 0.55f * f, 20, 56);
            float a;
            var img = info == null ? NoPicture(out a) : u.Posters.Poster(info.PosterPath, r.Width, r.Height, rad, u.K, now, out a);
            if (a < 0.999f)
            {
                gx.FillRR(c, r, rad, Tokens.White(0.06f + 0.07f * f));
                gx.StrokeRR(c, r, rad, 1, Tokens.White(0.10f));
                var b = Grow(r);
                float size = small ? 13 : 19;
                var ph = u.Sprites.TryGet("mph|" + title + "|" + (int)r.Width, b, u.K, cv =>
                {
                    gx.DrawIcon(cv, Icons.Film, it.CenterX, r.Top + r.Height * 0.32f, small ? 26 : 44, Tokens.TextA(0.30f), 1.6f);
                    var lines = gx.WrapText(title, size, 700, r.Width - (small ? 16 : 32), 4);
                    float lh = size * 1.3f, y = r.Top + r.Height * 0.50f;
                    foreach (var l in lines) { gx.DrawTextAligned(cv, l, it.CenterX, gx.Baseline(y, lh, size, 700), size, 700, Tokens.TextA(0.66f), 0.5f); y += lh; }
                });
                if (ph != null) gx.DrawImage(c, ph, b, 1 - a);
            }
            if (img != null) gx.DrawImage(c, img, r, a);
            if (ep.Length > 0)
            {
                float es = small ? 12 : 15, w = gx.MeasureText(ep, es, 700) + 16, h = es * 1.7f;
                var er = new SKRect(r.Left + 8, r.Top + 8, r.Left + 8 + w, r.Top + 8 + h);
                gx.FillRR(c, er, 8, Tokens.C(7, 7, 17, 0.78f));
                gx.DrawText(c, ep, er.Left + 8, gx.Baseline(er.Top, h, es, 700), es, 700, Tokens.Text);
            }
            if (watched > 0)
            {
                float bh = small ? 4 : 6, m = small ? 10 : 14, w = r.Width - 2 * m;
                var bar = new SKRect(r.Left + m, r.Bottom - m - bh, r.Right - m, r.Bottom - m);
                gx.FillRR(c, new SKRect(bar.Left - 3, bar.Top - 3, bar.Right + 3, bar.Bottom + 3), bh / 2 + 3, Tokens.C(7, 7, 17, 0.62f));
                gx.FillRR(c, bar, bh / 2, Tokens.White(0.28f));
                gx.FillRR(c, new SKRect(bar.Left, bar.Top, bar.Left + Math.Max(bh, w * watched), bar.Bottom), bh / 2, Tokens.Accent2);
            }
            if (ring > 0.01f) u.Fx.FluidRing(c, r, rad, ring, now);
            c.Restore();
            var cap = new SKRect((float)Math.Floor(r.Left), (float)Math.Floor(r.Bottom + 4), (float)Math.Ceiling(r.Right), (float)Math.Ceiling(r.Bottom + 4 + captionH));
            if (info != null && info.IsSeries && ep.Length == 0) year += (year.Length > 0 ? " · " : "") + "Serie";
            var ci = u.Sprites.TryGet("mcap|" + title + "|" + year + "|" + (int)r.Width, cap, u.K, cv =>
            {
                float ts = small ? 13 : 18, ys = small ? 12 : 15, th = ts * 1.4f, yh = ys * 1.4f, y = cap.Top + (small ? 2 : 8);
                gx.DrawText(cv, gx.Ellipsize(title, ts, 700, r.Width), r.Left, gx.Baseline(y, th, ts, 700), ts, 700, Tokens.TextA(0.92f));
                gx.DrawText(cv, year, r.Left, gx.Baseline(y + th, yh, ys, 600), ys, 600, Tokens.TextA(0.55f));
            });
            if (ci != null) gx.DrawImage(c, ci, cap);
        }

        private static SKImage NoPicture(out float alpha) { alpha = 0; return null; }
        private static SKRect Grow(SKRect r) { return new SKRect((float)Math.Floor(r.Left) - 1, (float)Math.Floor(r.Top) - 1, (float)Math.Ceiling(r.Right) + 1, (float)Math.Ceiling(r.Bottom) + 1); }

        // ---------------------------------------------------------------- a season or an episode
        /// <summary>A row with a text at each end. arrow: a season, which opens (down when it is open).</summary>
        public static void Line(UiContext u, SKCanvas c, Focusable it, string text, string detail, bool arrow, bool open, double now, bool warm = false)
        {
            bool small = u.Compact;
            Cards.Card(u, c, it, small ? 16 : 22, now, "mline|" + text + "|" + detail + "|" + arrow + open, arrow ? 0.07f : 0.04f, Tokens.White(0.09f), 1, 20, 56, (cv, gx, r, f) =>
            {
                float pad = small ? 14 : 28, ts = small ? 15 : 21, ds = small ? 13 : 17, right = r.Right - pad, ic = small ? 16 : 20;
                if (arrow) { gx.DrawIcon(cv, open ? Icons.ArrowDown : Icons.Chevron, right - ic / 2, r.Top + r.Height / 2, ic, Tokens.TextA(0.60f), 2f); right -= ic + 12; }
                float dw = gx.MeasureText(detail, ds, 600);
                gx.DrawText(cv, detail, right - dw, gx.Baseline(r.Top, r.Height, ds, 600), ds, 600, Tokens.TextA(0.55f));
                gx.DrawText(cv, gx.Ellipsize(text, ts, arrow ? 800 : 600, right - dw - 16 - r.Left - pad), r.Left + pad, gx.Baseline(r.Top, r.Height, ts, 700), ts, arrow ? 800 : 600, Tokens.TextA(arrow ? 1f : 0.88f));
            }, null, 1f, true, warm, null, false);
        }

        // ---------------------------------------------------------------- a version of a film
        public static float ReleaseHeight(UiContext u) { return u.Compact ? 68 : 84; }

        public static void Release(UiContext u, SKCanvas c, Focusable it, MovieRelease v, double now, bool warm = false)
        {
            bool small = u.Compact;
            string key = "mrel|" + v.Quality + "|" + Details(v) + "|" + Fit(v) + "|" + Speech(v) + "|" + File(v) + "|" + v.Seeds + "|" + v.Source + "|" + v.Answer;
            Cards.Card(u, c, it, small ? 18 : 24, now, key, 0.05f, Tokens.White(0.09f), 1, 20, 56, (cv, gx, r, f) =>
            {
                float pad = small ? 14 : 28, qs = small ? 16 : 24, ds = small ? 14 : 19, fs = small ? 12 : 15, x = r.Left + pad, right = r.Right - pad;
                bool dead = v.Answer == ReleaseAnswer.Silent;
                float ink = dead ? 0.5f : 1f;                                                       // one that nobody shares is still there, but it does not call
                string file = string.Join(" · ", new[] { Fit(v), Speech(v), File(v) }.Where(t => t.Length > 0)), details = Details(v), seeds = v.Seeds.HasValue ? v.Seeds.Value.ToString(CultureInfo.InvariantCulture) : "";
                float lh = qs * 1.35f, fh = fs * 1.4f, top = r.Top + (r.Height - lh - fh) / 2;
                // right: the seeds, and under them who has it
                float seedsW = 0;
                if (seeds.Length > 0)
                {
                    float ic = small ? 14 : 18;
                    seedsW = ic + 6 + gx.MeasureText(seeds, ds, 700);
                    gx.DrawIcon(cv, Icons.Seeds, right - seedsW + ic / 2, top + lh / 2, ic, dead ? Tokens.TextA(0.3f) : Tokens.Accent, 1.8f);
                    gx.DrawText(cv, seeds, right - seedsW + ic + 6, gx.Baseline(top, lh, ds, 700), ds, 700, Tokens.TextA(0.86f * ink));
                }
                string source = gx.Ellipsize(v.Source, fs, 600, r.Width * 0.35f);
                float sourceW = gx.MeasureText(source, fs, 600);
                gx.DrawText(cv, source, right - sourceW, gx.Baseline(top + lh, fh, fs, 600), fs, 600, Tokens.TextA(0.50f * ink));
                // left: the dot, quality and details, and under them the languages and the name of the file
                float dot = small ? 4f : 5.5f;
                AnswerDot(gx, cv, v.Answer, x + dot, top + lh / 2, dot);
                x += dot * 2 + (small ? 9 : 14);
                string q = v.Quality.Length > 0 ? v.Quality : "Vídeo";
                gx.DrawText(cv, q, x, gx.Baseline(top, lh, qs, 800), qs, 800, Tokens.TextA(ink));
                float qw = gx.MeasureText(q, qs, 800) + (small ? 10 : 18);
                gx.DrawText(cv, gx.Ellipsize(details, ds, 600, right - seedsW - 12 - x - qw), x + qw, gx.Baseline(top, lh, ds, 600), ds, 600, Tokens.TextA(0.78f * ink));
                gx.DrawText(cv, gx.Ellipsize(file, fs, 500, right - sourceW - 16 - x), x, gx.Baseline(top + lh, fh, fs, 500), fs, 500, Tokens.TextA(0.50f * ink));
            }, null, 1f, true, warm, null, false);
        }

        /// <summary>Whether somebody shares it: full, as a live channel, if it answers; hollow if nobody does; faint while it is not known. The shape says it too, for who does not tell the colors apart.</summary>
        private static void AnswerDot(Gx gx, SKCanvas c, ReleaseAnswer a, float cx, float cy, float r)
        {
            if (a == ReleaseAnswer.Answers) gx.FillCircle(c, cx, cy, r, Tokens.Accent);
            else if (a == ReleaseAnswer.Silent) gx.StrokeCircle(c, cx, cy, r * 0.8f, r * 0.4f, Tokens.WithAlpha(Tokens.Warn, 0.85f));
            else gx.FillCircle(c, cx, cy, r * 0.6f, Tokens.TextA(0.25f));
        }
    }
}
