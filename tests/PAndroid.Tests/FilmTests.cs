using System;
using System.Collections.Generic;
using System.Linq;
using AceEngine.App.Movies;
using Xunit;

namespace PAndroid.Tests
{
    public class FilmTests
    {
        /// <summary>A tone in one channel (or in all, with -1) and silence in the others.</summary>
        private static byte[] Tone(int rate, int channels, int only, double hz, int ms, int amplitude = 10000)
        {
            int frames = (int)((long)rate * ms / 1000);
            var res = new byte[frames * channels * 2];
            for (int f = 0; f < frames; f++)
                for (int c = 0; c < channels; c++)
                {
                    if (only >= 0 && c != only) continue;
                    short v = (short)(amplitude * Math.Sin(2 * Math.PI * hz * f / rate));
                    res[(f * channels + c) * 2] = (byte)v; res[(f * channels + c) * 2 + 1] = (byte)(v >> 8);
                }
            return res;
        }

        private static List<short> Mix(byte[] pcm, int rate, int channels, params int[] frames)
        {
            var m = new VoiceMixer(rate, channels); var res = new List<short>(); short[] mono = null;
            for (int at = 0, i = 0; at < pcm.Length; i++)
            {
                int n = Math.Min(pcm.Length - at, frames[i % frames.Length] * channels * 2);
                var piece = new byte[n + 6]; Array.Copy(pcm, at, piece, 0, n); at += n;                       // the array of a decoder is longer than what it holds
                int made = m.Convert(piece, n, ref mono);
                res.AddRange(mono.Take(made));
            }
            return res;
        }

        private static double Loudness(IEnumerable<short> s) { return Math.Sqrt(s.Average(v => (double)v * v)); }

        [Theory]
        [InlineData(8000)] [InlineData(16000)] [InlineData(22050)] [InlineData(44100)] [InlineData(48000)] [InlineData(96000)]
        public void ASecondOfAnySoundIsASecondForTheMeterHoweverItIsCut(int rate)
        {
            var pcm = Tone(rate, 2, -1, 500, 1000);
            var whole = Mix(pcm, rate, 2, 1 << 20);
            Assert.InRange(whole.Count, SpeechMeter.Rate - 1, SpeechMeter.Rate);
            Assert.InRange(Loudness(whole), 6700, 7200);                                                       // 10000 / sqrt(2)
            Assert.Equal(whole, Mix(pcm, rate, 2, 1, 7, 1024, 333));
        }

        [Theory]
        [InlineData(3, 2)] [InlineData(6, 2)] [InlineData(8, 2)]
        public void OfASurroundSoundOnlyTheChannelOfTheVoicesIsTaken(int channels, int voice)
        {
            for (int c = 0; c < channels; c++) Assert.InRange(Loudness(Mix(Tone(48000, channels, c, 500, 200), 48000, channels, 1024)), c == voice ? 6700 : 0, c == voice ? 7200 : 0.1);
        }

        [Fact]
        public void FullScaleDoesNotOverflowAndNonsenseIsRefused()
        {
            var loud = Enumerable.Range(0, 48000).SelectMany(i => new byte[] { 0x00, 0x80 }).ToArray();
            Assert.All(Mix(loud, 48000, 1, 1024), v => Assert.Equal(short.MinValue, v));
            Assert.Throws<ArgumentOutOfRangeException>(() => new VoiceMixer(0, 2)); Assert.Throws<ArgumentOutOfRangeException>(() => new VoiceMixer(48000, 0));
        }

        [Fact]
        public void SubtitlesMadeOfPicturesAreNotOffered()
        {
            Assert.True(FilmTracks.IsPicture("application/pgs", null)); Assert.True(FilmTracks.IsPicture("application/x-media3-cues", "application/vobsub")); Assert.True(FilmTracks.IsPicture("application/dvbsubs", null));
            Assert.False(FilmTracks.IsPicture("application/x-media3-cues", "application/x-subrip")); Assert.False(FilmTracks.IsPicture("text/x-ssa", null)); Assert.False(FilmTracks.IsPicture(null, null));
            Assert.Equal("", FilmTracks.Title(null)); Assert.Equal("Castellano 5.1", FilmTracks.Title(" Castellano\n 5.1 ")); Assert.Equal(60, FilmTracks.Title(new string('a', 500)).Length);
        }

        [Fact]
        public void TextsWithoutAnEndLastUntilTheNextOne()
        {
            var s = new GrowingSubtitle();
            s.Show(1000, "<i>Hola</i>"); Assert.Null(s.At(999)); Assert.Equal("Hola", s.At(60000));
            s.Show(2500, ""); Assert.Equal("Hola", s.At(2499)); Assert.Null(s.At(2500));
            s.Show(3000, "Uno"); s.Show(4000, "Dos"); Assert.Equal("Uno", s.At(3999)); Assert.Equal("Dos", s.At(4000));
            // a jump back with a text on screen: it ends where the jump began, and the ones before are still there
            s.Show(4500, ""); s.Show(1000, "Hola"); Assert.Equal("Hola", s.At(1500)); s.Show(900, ""); Assert.Equal("Hola", s.At(1500)); Assert.Equal("Dos", s.At(4200)); Assert.Null(s.At(4500));
        }
    }
}
