using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AceEngine.App.Movies;
using Xunit;
using Xunit.Abstractions;

namespace AceEngine.Tests.Movies
{
    /// <summary>The place of a subtitle by the voices of the film, with invented voices: a tone that changes with every syllable, over music that holds its notes.</summary>
    public class SpeechAlignerTests
    {
        private readonly ITestOutputHelper _out;
        public SpeechAlignerTests(ITestOutputHelper output) { _out = output; }

        /// <summary>The sentences of a film of so many minutes, in ms.</summary>
        private static List<SubtitleCue> Script(int seed, int minutes)
        {
            var rnd = new Random(seed); var cues = new List<SubtitleCue>();
            for (long at = 4000; at < minutes * 60000L; ) { long lasts = 900 + rnd.Next(2600); cues.Add(new SubtitleCue { StartMs = at, EndMs = at + lasts, Text = "Frase número " + cues.Count }); at += lasts + (rnd.Next(4) == 0 ? 3000 + rnd.Next(9000) : 200 + rnd.Next(1500)); }
            return cues;
        }

        /// <summary>The sound of that film between two instants, in pieces of a tenth of a second.</summary>
        private static Task Play(List<SubtitleCue> said, long from, long to, Func<long, short[], int, bool> heard)
        {
            var rnd = new Random(3); var block = new short[1600]; double voice = 0, note = 0, hz = 150, low = 0, open = 0.3, tune = 220, syllable = 1, pace = 0;
            int next = 0;
            for (long at = from; at < to; at += 100)
            {
                if (at % 4000 == 0) tune = 180 + rnd.Next(300);
                while (next < said.Count && said[next].EndMs <= at) next++;
                bool talks = next < said.Count && said[next].StartMs <= at;
                for (int k = 0; k < block.Length; k++)
                {
                    if ((syllable += pace) >= 1) { syllable = 0; pace = 1 / (16000 * (0.12 + 0.12 * rnd.NextDouble())); hz = 110 + rnd.Next(140); open = 0.05 + 0.9 * rnd.NextDouble(); }
                    voice += hz / 16000; note += tune / 16000;
                    low += open * ((talks ? (voice % 1 - 0.5) * syllable * (1 - syllable) * 4 : 0) - low);
                    double music = 0;
                    for (int h = 1; h <= 9; h += 2) music += Math.Sin(2 * Math.PI * note * h) / h;
                    block[k] = (short)(low * 12000 + music * 700 + rnd.Next(-2, 3));
                }
                if (!heard(at, block, block.Length)) break;
            }
            return Task.CompletedTask;
        }

        private static SubtitleTrack Track(IEnumerable<SubtitleCue> cues, double scale = 1, long shift = 0)
        {
            return new SubtitleTrack(cues.Select(c => new SubtitleCue { StartMs = (long)(c.StartMs * scale) + shift, EndMs = (long)(c.EndMs * scale) + shift, Text = c.Text }).Where(c => c.StartMs >= 0));
        }

        [Theory]
        [InlineData(0, 1, 0)] [InlineData(-23400, 1, 0)] [InlineData(41700, 1, 600000)] [InlineData(5200, 0.95904, 600000)] [InlineData(-3100, 1.0427083, 0)]
        public async Task ASubtitleGoesToItsPlaceWhateverItsDelayAndItsSpeed(long shift, double scale, long from)
        {
            var said = Script(11, 30);
            var track = Track(said, scale, shift);
            var sw = System.Diagnostics.Stopwatch.StartNew(); long heardTo = 0;
            var match = await SpeechSync.FindAsync(track, heard => Play(said, from, 1800000, (at, b, n) => { heardTo = at; return heard(at, b, n); }));
            _out.WriteLine("oído hasta " + heardTo / 1000 + " s; " + sw.ElapsedMilliseconds + " ms; " + (match == null ? "nada" : match.Scale + " " + match.ShiftMs));
            Assert.NotNull(match);
            var fixedTrack = track.Retimed(match.Scale, match.ShiftMs);
            foreach (var cue in said.Where(c => c.StartMs > from + 60000 && c.StartMs < from + 400000))
                Assert.Equal(cue.Text, fixedTrack.At((cue.StartMs + cue.EndMs) / 2));
        }

        [Fact]
        public async Task TheSubtitleOfAnotherFilmIsNotAccepted()
        {
            for (int other = 20; other < 23; other++)
                Assert.Null(await SpeechSync.FindAsync(Track(Script(other, 30)), heard => Play(Script(11, 30), 0, 420000, heard)));
        }

        [Theory]
        [InlineData("Subtítulos por TusSubtítulos", false)] [InlineData("Traducción: Usuario_001", false)] [InlineData("Synced and corrected by User_001\nwww.example.com", false)]
        [InlineData("Advertise your product or brand here", false)] [InlineData("[PUERTA SE CIERRA]", false)] [InlineData("(suspira)", false)] [InlineData("♪ La, la, la ♪", false)] [InlineData("...", false)] [InlineData("", false)]
        [InlineData("—¿Has oído eso?\n—No.", true)] [InlineData("(susurra) Ven aquí", true)] [InlineData("La traducía de memoria", true)]
        public void OnlyWhatSomebodySaysCounts(string text, bool said) { Assert.Equal(said, SpeechAligner.IsSaid(text)); }

        [Fact]
        public async Task TheThanksAtTheBeginningAreNotTheFirstWord()
        {
            var said = Script(11, 30);
            var thanks = new[] { new SubtitleCue { StartMs = 0, EndMs = 4000, Text = "Subtítulos por Usuario_001" }, new SubtitleCue { StartMs = 4500, EndMs = 9000, Text = "Más en www.example.com" } };
            var track = new SubtitleTrack(thanks.Concat(Track(said, 1, 12000).Cues));
            var match = await SpeechSync.FindAsync(track, heard => Play(said, 0, 1800000, heard));
            Assert.NotNull(match);
            Assert.InRange(match.ShiftMs, -12400, -11600);
        }
    }
}
