using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace AceEngine.App.Movies
{
    /// <summary>The texts of a subtitle that comes inside the film, as the player reads them. Safe from any thread.</summary>
    public sealed class GrowingSubtitle
    {
        private const int MaxCues = 20000;
        private static readonly Regex Tags = new Regex(@"<[^<>]{0,200}>|\{\\[^{}]{0,200}\}", RegexOptions.CultureInvariant);
        private readonly object _gate = new object();
        private readonly SortedList<long, SubtitleCue> _cues = new SortedList<long, SubtitleCue>();
        private SubtitleCue _open;                                                                            // on screen, until nobody knows when; under _gate

        /// <summary>The same text may come several times (after a seek): it stays once. Two at the same moment (a sign and somebody talking) are shown together.</summary>
        public void Add(long startMs, long endMs, string text, bool markup)
        {
            text = Clean(text, markup);
            if (text.Length > 0) Put(startMs, endMs, text);
        }

        /// <summary>For a player that says what is on screen, but not until when: this text from that instant on, until the next call. Empty = nothing.</summary>
        public void Show(long atMs, string text)
        {
            text = Clean(text, false);
            lock (_gate)
            {
                if (_open != null) Put(_open.StartMs, atMs, _open.Text);
                _open = text.Length == 0 ? null : new SubtitleCue { StartMs = atMs, EndMs = long.MaxValue, Text = text };
            }
        }

        private static string Clean(string text, bool markup)
        {
            text = Tags.Replace(text ?? "", "");
            if (markup) text = WebUtility.HtmlDecode(text);
            var lines = text.Split('\n').Select(l => new string(l.Where(c => !char.IsControl(c)).ToArray()).Trim()).Where(l => l.Length > 0).Take(4).Select(l => l.Length <= 200 ? l : l.Substring(0, 200));
            return string.Join("\n", lines);
        }

        private void Put(long startMs, long endMs, string text)
        {
            if (endMs <= startMs) return;
            lock (_gate)
            {
                SubtitleCue same;
                if (_cues.TryGetValue(startMs, out same))
                {
                    if (!("\n" + same.Text + "\n").Contains("\n" + text + "\n")) _cues[startMs] = new SubtitleCue { StartMs = startMs, EndMs = Math.Max(endMs, same.EndMs), Text = same.Text + "\n" + text };
                }
                else if (_cues.Count < MaxCues) _cues.Add(startMs, new SubtitleCue { StartMs = startMs, EndMs = endMs, Text = text });
            }
        }

        /// <summary>A line of an ASS or SSA subtitle as it comes in a film: eight fields that are not for the reader, and the text.</summary>
        public void AddStyled(long startMs, long endMs, string line)
        {
            int at = 0;
            for (int i = 0; i < 8 && at >= 0; i++) at = line.IndexOf(',', at) + 1 is var next && next > 0 ? next : -1;
            if (at < 0 || line.Contains("\\p1")) return;                                                     // a drawing
            Add(startMs, endMs, line.Substring(at).Replace("\\N", "\n").Replace("\\n", " ").Replace("\\h", " "), false);
        }

        public int Count { get { lock (_gate) return _cues.Count; } }

        /// <summary>The text on screen at that instant, or null.</summary>
        public string At(long ms)
        {
            lock (_gate)
            {
                if (_open != null && ms >= _open.StartMs) return _open.Text;
                var starts = _cues.Keys;
                int lo = 0, hi = starts.Count;                                   // first one that begins after ms
                while (lo < hi) { int mid = (lo + hi) / 2; if (starts[mid] <= ms) lo = mid + 1; else hi = mid; }
                for (int i = lo - 1; i >= 0 && i >= lo - 3; i--) if (ms < _cues.Values[i].EndMs) return _cues.Values[i].Text;
                return null;
            }
        }
    }

    /// <summary>The codes of the languages, which every place writes its own way.</summary>
    public static class Languages
    {
        private static readonly Dictionary<string, string> Long = new Dictionary<string, string>
        {
            { "spa", "es" }, { "esp", "es" }, { "cas", "es" }, { "spl", "es" }, { "spn", "es" }, { "pob", "pt" }, { "eng", "en" }, { "fre", "fr" }, { "fra", "fr" }, { "ger", "de" }, { "deu", "de" }, { "ita", "it" }, { "por", "pt" }, { "cat", "ca" }, { "glg", "gl" },
            { "baq", "eu" }, { "eus", "eu" }, { "rus", "ru" }, { "jpn", "ja" }, { "chi", "zh" }, { "zho", "zh" }, { "kor", "ko" }, { "ara", "ar" }, { "dut", "nl" }, { "nld", "nl" }, { "pol", "pl" }, { "swe", "sv" },
            { "dan", "da" }, { "nor", "no" }, { "fin", "fi" }, { "tur", "tr" }, { "gre", "el" }, { "ell", "el" }, { "heb", "he" }, { "hin", "hi" }, { "cze", "cs" }, { "ces", "cs" }, { "hun", "hu" }, { "rum", "ro" },
            { "ron", "ro" }, { "ukr", "uk" }, { "vie", "vi" }, { "tha", "th" }, { "ind", "id" }, { "may", "ms" }, { "msa", "ms" }, { "slo", "sk" }, { "slk", "sk" }, { "bul", "bg" }, { "hrv", "hr" }, { "srp", "sr" },
        };

        /// <summary>"spa", "es-419" -> "es". What is not known stays as it is; "und" is nothing.</summary>
        public static string Short(string code)
        {
            code = (code ?? "").Trim().ToLowerInvariant().Split('-', '_')[0];
            string two;
            return code == "und" || code == "mul" || code == "zxx" ? "" : Long.TryGetValue(code, out two) ? two : code;
        }
    }
}
