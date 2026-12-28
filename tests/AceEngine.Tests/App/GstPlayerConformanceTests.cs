using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using PDesktop;
using Xunit;

namespace AceEngine.Tests.App
{
    /// <summary>The player of the PC, with a real film of 60 seconds made on the spot. Only compiled where GStreamer is installed.</summary>
    public class GstPlayerConformanceTests : PlayerBackendConformanceTests
    {
        private static readonly Lazy<string> Film = new Lazy<string>(() => Make("p-gst-test.mkv", "videotestsrc num-buffers=1500 ! video/x-raw,width=160,height=90,framerate=25/1 ! jpegenc"));

        private static string Make(string name, string source)
        {
            var path = Path.Combine(Path.GetTempPath(), name);
            using (var p = Process.Start(new ProcessStartInfo("gst-launch-1.0", "-q " + source + " ! matroskamux ! filesink location=" + path) { UseShellExecute = false })) p.WaitForExit();
            return new Uri(path).AbsoluteUri;
        }

        private readonly VideoSurface _surface = new VideoSurface();
        private readonly TcpListener _mute = new TcpListener(IPAddress.Loopback, 0);
        private bool _slow;

        internal override IPlayerBackend CreateBackend() { return new GstPlayerBackend(_surface); }
        protected override string PlayableUrl { get { return _slow ? "http://127.0.0.1:" + ((IPEndPoint)_mute.LocalEndpoint).Port + "/" : Film.Value; } }
        protected override string UnreachableUrl { get { return "http://127.0.0.1:9/film.mkv"; } }
        protected override bool IsVod { get { return true; } }
        /// <summary>A server that takes the connection and never answers.</summary>
        internal override void MakePrepareSlow(IPlayerBackend b) { _mute.Start(); _slow = true; }
        internal override void RaiseFailure(IPlayerBackend b, PlayerFailure f) { ((GstPlayerBackend)b).RaiseFailure(f); }
        internal override void RaiseCompleted(IPlayerBackend b) { ((GstPlayerBackend)b).RaiseCompleted(); }
        internal override void RaiseBuffering(IPlayerBackend b, int percent) { ((GstPlayerBackend)b).RaiseBuffering(percent); }
        public override void Dispose() { base.Dispose(); _mute.Stop(); }

        [Fact]
        public async Task ThePicturesArriveAndGoAwayWithThePlayer()
        {
            var b = CreateBackend();
            await b.PrepareAndStartAsync(PlayableUrl, false, CancellationToken.None);
            long first = _surface.Version;
            await Task.Delay(500);
            Assert.InRange(_surface.Version - first, 8, 16);                                    // 25 a second
            int width = 0, height = 0;
            _surface.Read((p, w, h) => { width = w; height = h; });
            Assert.Equal("160x90", width + "x" + height);
            Assert.Equal("160x90 25 fps", b.StreamInfo);
            Assert.InRange(b.DurationMs, 59000, 61000);
            b.Dispose();
            width = 0;
            _surface.Read((p, w, h) => width = w);
            Assert.Equal(0, width);
        }

        [Fact]
        public async Task WhatOnlyHasSoundPlaysToo()
        {
            using (var b = CreateBackend())
            {
                var started = b.PrepareAndStartAsync(Make("p-gst-test.mka", "audiotestsrc wave=silence num-buffers=1000 ! audioconvert ! vorbisenc"), false, CancellationToken.None);
                Assert.Same(started, await Task.WhenAny(started, Task.Delay(8000)));
                await started;
                Assert.True(b.DurationMs > 10000);
            }
        }

        private static string WithTracks(string name, string[] sounds, params string[] texts)
        {
            var jpeg = Path.Combine(Path.GetTempPath(), "p-gst-test.jpg");
            using (var p = Process.Start(new ProcessStartInfo("gst-launch-1.0", "-q videotestsrc num-buffers=1 ! video/x-raw,width=160,height=90 ! jpegenc ! filesink location=" + jpeg) { UseShellExecute = false })) p.WaitForExit();
            var path = Path.Combine(Path.GetTempPath(), name);
            FilmWithTracks.Write(path, File.ReadAllBytes(jpeg), sounds, texts);
            return new Uri(path).AbsoluteUri;
        }

        private static async Task Until(Func<bool> done, Func<string> what)
        {
            for (int i = 0; i < 100 && !done(); i++) await Task.Delay(50);
            Assert.True(done(), what());
        }

        [Fact]
        public async Task TheSoundsAndTheTextsInsideAreChosenWhileItPlays()
        {
            using (var b = CreateBackend())
            {
                await b.PrepareAndStartAsync(WithTracks("p-gst-tracks.mkv", new[] { "eng", "spa" }, "srt:spa", "pgs:spa", "ass:eng"), false, CancellationToken.None);
                var tracks = (IFilmTracks)b;
                Func<string> all = () => string.Join(" ", tracks.Sounds.Select(t => t.Index + "=" + t.Language)) + " | " + string.Join(" ", tracks.Texts.Select(t => t.Index + "=" + t.Language + "(" + t.Title + ")")) + " | " + tracks.Sound + " " + tracks.Text + " at " + b.PositionMs;
                await Until(() => all().StartsWith("0=en 1=es | 0=es(srt spa) 2=en(ass eng)"), all);       // the one made of pictures is not offered: it cannot be shown
                Assert.Equal(-1, tracks.Text);                                                             // none until one is chosen
                tracks.SelectText(2);
                await b.SeekAsync(28000, CancellationToken.None);
                await Until(() => tracks.TextAt(29000) == "ass:eng 9\nmás", () => all() + " '" + tracks.TextAt(29000) + "'");
                Assert.Null(tracks.TextAt(30500));
                tracks.SelectText(0); tracks.SelectSound(1);
                await b.SeekAsync(40000, CancellationToken.None);
                await Until(() => tracks.TextAt(41000) == "srt:spa 13" && tracks.Sound == 1, () => all() + " '" + tracks.TextAt(41000) + "'");
                tracks.SelectText(-1);
                Assert.Null(tracks.TextAt(41000));
                long before = b.PositionMs;
                await Until(() => b.PositionMs > before + 500, all);                                       // and it goes on
            }
        }

        [Fact]
        public async Task AFilmWithOnlySubtitlesMadeOfPicturesPlays()
        {
            using (var b = CreateBackend())
            {
                await b.PrepareAndStartAsync(WithTracks("p-gst-pgs.mkv", new[] { "spa" }, "pgs:spa", "pgs:eng"), false, CancellationToken.None);
                await b.SeekAsync(20000, CancellationToken.None);
                await Until(() => b.PositionMs > 21500, () => "at " + b.PositionMs);                       // past one of them
                Assert.Empty(((IFilmTracks)b).Texts);
            }
        }

        [Fact]
        public async Task TheSoundIsHeardAheadOfThePictureAndFromWhereItIsAsked()
        {
            var film = Make("p-gst-voice.mkv", "audiotestsrc num-buffers=900 samplesperbuffer=1024 freq=440 ! audio/x-raw,rate=44100,channels=2 ! audioconvert ! vorbisenc");
            long first = -1, next = -1; int loud = 0;
            var sw = Stopwatch.StartNew();
            await new GstPlayerFactory(_surface).ListenAsync(film, 5000, (at, samples, count) =>
            {
                if (first < 0) first = at; else Assert.InRange(at - next, -60, 60);                        // without holes
                next = at + count / 16;
                for (int i = 0; i < count; i++) loud = Math.Max(loud, Math.Abs((int)samples[i]));
                return next < 15000;
            }, CancellationToken.None);
            Assert.InRange(first, 4000, 5100);
            Assert.InRange(next, 15000, 17000);
            Assert.True(loud > 10000, "loudest: " + loud);
            Assert.True(sw.ElapsedMilliseconds < 8000, "ten seconds of film in " + sw.ElapsedMilliseconds + " ms");
        }

        [Fact]
        public async Task TheEndOfTheFilmIsTold()
        {
            using (var b = CreateBackend())
            {
                var end = new TaskCompletionSource<bool>();
                b.Completed += () => end.TrySetResult(true);
                await b.PrepareAndStartAsync(PlayableUrl, false, CancellationToken.None);
                await b.SeekAsync(59500, CancellationToken.None);
                Assert.Same(end.Task, await Task.WhenAny(end.Task, Task.Delay(5000)));
            }
        }

        [Fact]
        public async Task ASeekInPauseShowsThePictureOfThatMoment()
        {
            using (var b = CreateBackend())
            {
                await b.PrepareAndStartAsync(PlayableUrl, false, CancellationToken.None);
                b.Pause();
                await Task.Delay(100);
                long before = _surface.Version;
                await b.SeekAsync(20000, CancellationToken.None);
                await Task.Delay(200);
                Assert.True(_surface.Version > before);
                Assert.InRange(b.PositionMs, 20000, 20100);
            }
        }
    }
}
