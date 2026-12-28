using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AceEngine.App.Movies
{
    /// <summary>What has to be done to the times of a subtitle for it to go with the film.</summary>
    public sealed class SpeechMatch { public double Scale = 1; public long ShiftMs; }

    /// <summary>
    /// Puts a subtitle in its place by the voices of the film: it is moved until its sentences fall where people talk. Not one sentence but all the ones of the minutes that have been heard, since any
    /// noise can pass for the first word; and only the ones that somebody says, without the credits of whoever made the subtitle nor the notes for the deaf.
    /// What is not clear is null, and it is a matter of listening for longer. Since it is tried again and again, chance has many opportunities: one try is not enough, see SpeechSync.
    /// </summary>
    public static class SpeechAligner
    {
        private const int StepFrames = 5, Steps = 900;                                     // shifts of 0.1 s, up to 90 s each way
        private const int Apart = 15, Near = 5;                                            // how far another shift has to be to be another one, and what is the same one
        private const double Clear = 22, Margin = 1.9, Floor = 5;
        private const int MinSentences = 12;
        private static readonly double Film = 24000.0 / 1001;
        /// <summary>The same film from the cinema and from European television. The other differences are too small to be seen in some minutes.</summary>
        private static readonly double[] Scales = { 1, 25 / Film, Film / 25 };

        private static readonly Regex Credits = new Regex(@"subt[ií]tul|subtitles?\b.*\bby\b|traducci[oó]n|traducid[oa] por|translat(ed|ion) by|transcri(pci|bed|to por)|sincroni[zs]|synchroni[sz]|\bsync(ed)?\b.*\bby\b|\bresync|correcci[oó]n|corregid[oa]|corrected by|captioned|opensubtitles|addic7ed|subdivx|osdb|advertise your|support us|vip member|https?:|www\.|\w\.(com|net|org|es|tv|io)\b|\w@\w",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Note = new Regex(@"^\W*(\[[^\]]*\]|\([^)]*\)|[♪♫#].*)\W*$", RegexOptions.CultureInvariant | RegexOptions.Singleline);

        /// <summary>Somebody says it in the film.</summary>
        internal static bool IsSaid(string text) { return text.Any(char.IsLetter) && !Credits.IsMatch(text) && !Note.IsMatch(text); }

        /// <summary>null if it is not clear.</summary>
        public static SpeechMatch Find(SubtitleTrack track, SpeechMeter heard) { return Find(track.Cues.Where(c => IsSaid(c.Text)).ToList(), heard.Voice(), (int)(heard.StartMs / SpeechMeter.FrameMs)); }

        internal static SpeechMatch Find(List<SubtitleCue> cues, double[] voice, int from)
        {
            Score best = null; double bestScale = 1;
            foreach (var scale in Scales)
            {
                var s = new Score(cues, scale, voice, from, 0, voice.Length);
                if (best == null || s.Best > best.Best) { best = s; bestScale = scale; }
            }
            if (best.Best < Clear || best.Best < Margin * Math.Max(Floor, best.Second) || best.Sentences < MinSentences) return null;
            // each half by itself has to say the same
            var inside = cues.Select(c => (int)(c.StartMs * bestScale / SpeechMeter.FrameMs) + best.Shift - from).Where(f => f >= 0 && f < voice.Length).ToList();
            int middle = inside[inside.Count / 2];
            foreach (var part in new[] { new[] { 0, middle }, new[] { middle, voice.Length } })
            {
                if (part[1] - part[0] < 200) return null;
                var s = new Score(cues, bestScale, voice, from, part[0], part[1]);
                if (s.BestNear(best.Shift) < 0.75 * s.Best) return null;
            }
            return new SpeechMatch { Scale = bestScale, ShiftMs = best.Shift * SpeechMeter.FrameMs };
        }

        /// <summary>For every shift, how much more voice there is under the sentences than outside them, in standard deviations.</summary>
        private sealed class Score
        {
            private readonly double[] _values = new double[2 * Steps + 1];
            private readonly int _best;
            public readonly int Sentences;
            public double Best { get { return _values[_best]; } }
            public int Shift { get { return (_best - Steps) * StepFrames; } }
            public double Second { get { return _values.Where((v, i) => Math.Abs(i - _best) > Apart).Max(); } }
            public double BestNear(int shift) { int at = shift / StepFrames + Steps; return _values.Where((v, i) => Math.Abs(i - at) <= Near).Max(); }

            public Score(List<SubtitleCue> cues, double scale, double[] voice, int from, int start, int end)
            {
                int n = end - start;
                double mean = 0, power = 0;
                for (int i = start; i < end; i++) mean += voice[i] / n;
                var sum = new double[n + 1];
                for (int i = 0; i < n; i++) { double v = voice[start + i] - mean; sum[i + 1] = sum[i] + v; power += v * v / n; }
                var begins = cues.Select(c => (int)Math.Round(c.StartMs * scale / SpeechMeter.FrameMs) - from - start).ToArray();
                var ends = cues.Select(c => (int)Math.Round(c.EndMs * scale / SpeechMeter.FrameMs) - from - start).ToArray();
                for (int k = 0; k < _values.Length; k++)
                {
                    int shift = (k - Steps) * StepFrames, covered = 0, sentences = 0;
                    double inside = 0;
                    for (int i = 0; i < begins.Length; i++)
                    {
                        int a = Math.Max(0, begins[i] + shift), b = Math.Min(n, ends[i] + shift);
                        if (b <= a) continue;
                        covered += b - a; inside += sum[b] - sum[a]; sentences++;
                    }
                    if (covered < 100 || covered > n * 0.95) continue;
                    _values[k] = inside / Math.Sqrt(covered * (1 - covered / (double)n)) / Math.Sqrt(power + 1e-9);
                    if (_values[k] > _values[_best]) { _best = k; Sentences = sentences; }
                }
            }
        }
    }

    /// <summary>
    /// Listens to a film ahead of the picture until two tries in a row put the subtitle in the same place.
    /// Measured with the voices of three open films (Sintel, Tears of Steel, Cosmos Laundromat), listening from 60 s to 15 min as here: of 450 subtitles moved at random (up to 40 s, and at the three
    /// speeds) 400 go to their place, none to a wrong one and 50 are left as they were, with half of them clear at 200 s; and of 450 of another film, 1 is accepted. With a single try and a margin of
    /// 1.5, 51 of 180 were.
    /// </summary>
    public static class SpeechSync
    {
        private const int FirstTryMs = 60000, EveryMs = 20000, EnoughMs = 15 * 60000, SameMs = 300;

        /// <summary>listen = IFilmListener.ListenAsync of this film from a little before what is on screen. null if after a quarter of an hour of film it is not clear.</summary>
        public static async System.Threading.Tasks.Task<SpeechMatch> FindAsync(SubtitleTrack track, Func<Func<long, short[], int, bool>, System.Threading.Tasks.Task> listen)
        {
            var meter = new SpeechMeter();
            SpeechMatch found = null, last = null;
            int next = FirstTryMs, tried = 0;
            Action attempt = () =>
            {
                var now = SpeechAligner.Find(track, meter);
                if (now != null && last != null && now.Scale == last.Scale && Math.Abs(now.ShiftMs - last.ShiftMs) <= SameMs) found = now;
                last = now; tried = meter.HeardMs;
            };
            await listen((at, samples, count) =>
            {
                meter.Add(at, samples, count);
                if (meter.HeardMs < next) return true;
                next = meter.HeardMs + EveryMs;
                attempt();
                return found == null && meter.HeardMs < EnoughMs;
            }).ConfigureAwait(false);
            if (found == null && meter.HeardMs > tried + 5000 && meter.HeardMs >= FirstTryMs) attempt();          // the film ended
            Util.AceLog.Info("movies", "subtitle and voices: " + (found == null ? "not clear" : "shift " + found.ShiftMs + " ms, speed x" + found.Scale.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture)) + " after " + meter.HeardMs / 1000 + " s of film from " + meter.StartMs / 1000 + " s");
            return found;
        }
    }
}
