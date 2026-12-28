using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AceEngine.App.Movies
{
    public sealed class SubtitleCue
    {
        public long StartMs, EndMs;
        /// <summary>One to four lines separated by \n, without formatting.</summary>
        public string Text = "";
    }

    /// <summary>The texts of a subtitle file in order of time. Immutable.</summary>
    public sealed class SubtitleTrack
    {
        public const int MaxBytes = 2 * 1024 * 1024;
        private const int MaxCues = 20000, MaxLines = 4, MaxLine = 200;
        private static readonly Regex Times = new Regex(@"^\s*(?:([0-9]{1,3}):)?([0-9]{1,2}):([0-9]{1,2})[,.]([0-9]{1,3})\s*-->\s*(?:([0-9]{1,3}):)?([0-9]{1,2}):([0-9]{1,2})[,.]([0-9]{1,3})", RegexOptions.CultureInvariant);
        private static readonly Regex Tags = new Regex(@"<[^<>]{0,100}>|\{\\[^{}]{0,100}\}", RegexOptions.CultureInvariant);

        private readonly List<SubtitleCue> _cues;
        public IReadOnlyList<SubtitleCue> Cues { get { return _cues; } }
        public SubtitleTrack(IEnumerable<SubtitleCue> cues) { _cues = cues.OrderBy(c => c.StartMs).ToList(); }

        /// <summary>SubRip or WebVTT. The file comes from outside: what is not understood is skipped and everything has a limit. Without a single text it is a FormatException.</summary>
        public static SubtitleTrack Parse(byte[] file)
        {
            if (file.Length > MaxBytes) throw new FormatException("subtitle file too large");
            string text;
            try { text = new UTF8Encoding(false, true).GetString(file); }
            catch (DecoderFallbackException) { text = Encoding.GetEncoding("iso-8859-1").GetString(file); }          // an old file
            var cues = new List<SubtitleCue>();
            SubtitleCue cue = null;
            var lines = new List<string>();
            Action close = () =>
            {
                if (cue != null && lines.Count > 0 && cue.EndMs > cue.StartMs) { cue.Text = string.Join("\n", lines); cues.Add(cue); }
                cue = null; lines.Clear();
            };
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim('\r', ' ', '\t', '\uFEFF');
                var m = line.IndexOf("-->", StringComparison.Ordinal) > 0 ? Times.Match(line) : Match.Empty;
                if (m.Success)
                {
                    close();
                    if (cues.Count >= MaxCues) break;
                    cue = new SubtitleCue { StartMs = Ms(m, 1), EndMs = Ms(m, 5) };
                }
                else if (line.Length == 0) close();
                else if (cue != null && lines.Count < MaxLines)
                {
                    line = new string(Tags.Replace(line, "").Where(c => !char.IsControl(c)).ToArray()).Trim();
                    if (line.Length > 0) lines.Add(line.Length <= MaxLine ? line : line.Substring(0, MaxLine));
                }
            }
            close();
            if (cues.Count == 0) throw new FormatException("no subtitles in the file");
            return new SubtitleTrack(cues);
        }

        private static long Ms(Match m, int g)
        {
            long h = m.Groups[g].Success ? long.Parse(m.Groups[g].Value) : 0;
            return ((h * 60 + long.Parse(m.Groups[g + 1].Value)) * 60 + long.Parse(m.Groups[g + 2].Value)) * 1000 + long.Parse(m.Groups[g + 3].Value.PadRight(3, '0'));
        }

        /// <summary>The text on screen at that instant, or null.</summary>
        public string At(long ms)
        {
            int lo = 0, hi = _cues.Count;                                       // first one that begins after ms
            while (lo < hi) { int mid = (lo + hi) / 2; if (_cues[mid].StartMs <= ms) lo = mid + 1; else hi = mid; }
            for (int i = lo - 1; i >= 0 && i >= lo - 3; i--) if (ms < _cues[i].EndMs) return _cues[i].Text;
            return null;
        }

        /// <summary>The last text before that instant; before all of them, the first.</summary>
        public string LastAt(long ms)
        {
            int i = _cues.FindLastIndex(c => c.StartMs <= ms);
            return _cues.Count == 0 ? null : _cues[Math.Max(0, i)].Text;
        }

        public SubtitleTrack Retimed(double scale, long offsetMs)
        {
            return new SubtitleTrack(_cues.Select(c => new SubtitleCue { StartMs = (long)(c.StartMs * scale) + offsetMs, EndMs = (long)(c.EndMs * scale) + offsetMs, Text = c.Text }));
        }

        // ---------------------------------------------------------------- synchronization
        private const int MinCues = 20, MaxShiftMs = 120000, BinMs = 200;
        private static readonly double Film = 24000.0 / 1001;
        /// <summary>The same film at another speed: cinema, PAL and NTSC.</summary>
        private static readonly double[] Scales = { 1, 25 / Film, Film / 25, 25 / 24.0, 24 / 25.0, 24 / Film, Film / 24 };

        /// <summary>
        /// This track with the times of another one that is known to fit the video, whatever its language: people start talking at the same instants in both. Each pair of texts votes for the
        /// shift that would make them begin together; the right shift (and speed) gets the votes of a good part of the film and a wrong one only chance. null if it is not clear.
        /// </summary>
        public SubtitleTrack AlignedTo(SubtitleTrack reference)
        {
            int smallest = Math.Min(_cues.Count, reference._cues.Count);
            if (smallest < MinCues) return null;
            int bins = 2 * MaxShiftMs / BinMs + 1, best = 0, bestBin = 0;
            double bestScale = 1;
            foreach (var scale in Scales)
            {
                var votes = new int[bins];
                foreach (var d in Shifts(reference, scale)) votes[(int)((d + MaxShiftMs) / BinMs)]++;
                for (int i = 1; i < bins - 1; i++)
                {
                    int v = votes[i - 1] + votes[i] + votes[i + 1];
                    if (v > best * 1.05) { best = v; bestBin = i; bestScale = scale; }
                }
            }
            if (best < smallest * 0.35) return null;
            long from = (long)(bestBin - 1) * BinMs - MaxShiftMs, to = from + 3 * BinMs;
            var close = Shifts(reference, bestScale).Where(d => d >= from && d < to).OrderBy(d => d).ToList();
            return Retimed(bestScale, close[close.Count / 2]);
        }

        private IEnumerable<long> Shifts(SubtitleTrack reference, double scale)
        {
            int first = 0;
            foreach (var c in _cues)
            {
                long at = (long)(c.StartMs * scale);
                while (first < reference._cues.Count && reference._cues[first].StartMs < at - MaxShiftMs) first++;
                for (int i = first; i < reference._cues.Count && reference._cues[i].StartMs <= at + MaxShiftMs; i++) yield return reference._cues[i].StartMs - at;
            }
        }
    }
}
