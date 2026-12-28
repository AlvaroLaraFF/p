using System;
using System.Linq;
using AceEngine.App;
using AceEngine.App.Movies;
using PUi.Core;
using PUi.Demo;
using PUi.Input;
using PUi.Screens;
using PUi.Testing;
using Xunit;

namespace PUi.Tests
{
    /// <summary>The versions that answer, on the card of a film, and going on with another one when the chosen one gives nothing.</summary>
    public class ReleaseAnswersTests
    {
        private static bool Says(Scenes.Rig r, string text) { return r.App.Current.Describe().Contains(text); }
        private static void Press(Scenes.Rig r, UiKey k) { r.Platform.PressKey(k); r.Advance(r.Now + 0.4); }

        private static Scenes.Rig Card(FakeReleaseProbe probe, Device device = null)
        {
            var r = Scenes.NewRig(TouchRig.Fonts, device);
            r.Platform.ImmediatePost = false;
            r.Services.Releases = probe;
            r.App.Start();
            r.App.Push(new MovieScreen(new MovieTitle { Title = FakeMovies.Films[0].Title, Year = FakeMovies.Films[0].Year }, null));
            r.WaitFor(() => Says(r, "versions=3"), "the versions");
            return r;
        }

        /// <summary>The versions of FakeMovies come in this order: 1080p, 720p and 480p.</summary>
        private static string Quality(Scenes.Rig r) { return ((PlayerScreen)r.App.Current).Context.Current.Quality; }

        [Fact]
        public void TheOnesThatAnswerGoUpAndTheDeadOnesDown()
        {
            var r = Card(new FakeReleaseProbe { Now = v => v.Quality != "720p" });
            r.WaitFor(() => Says(r, "answers=AAS"), "the answers");
            r.Render(r.Now + 0.1).Dispose();
            Assert.True(Says(r, "focus release:0"), r.App.Current.Describe());                     // nobody has moved: it is on the best one
            Press(r, UiKey.Ok);
            Assert.Equal("1080p", Quality(r));
        }

        [Fact]
        public void TheFocusStaysOnItsVersionWhenTheOrderChanges()
        {
            var probe = new FakeReleaseProbe();
            var r = Card(probe);
            r.WaitFor(() => probe.Asked.Count == 3, "the questions");
            Press(r, UiKey.Down); Press(r, UiKey.Up);                                              // on the first one, chosen by the user
            probe.Answer(v => v.Quality != "1080p");
            r.WaitFor(() => Says(r, "answers=AAS"), "the answers");
            Assert.True(Says(r, "focus release:2"), r.App.Current.Describe());
            Press(r, UiKey.Ok);
            Assert.Equal("1080p", Quality(r));
        }

        [Fact]
        public void LeavingTheCardStopsAskingAndComingBackAsksForTheRest()
        {
            var probe = new FakeReleaseProbe();
            var r = Card(probe);
            r.WaitFor(() => probe.Asked.Count == 3, "the questions");
            Press(r, UiKey.Ok);
            Assert.IsType<PlayerScreen>(r.App.Current);
            r.WaitFor(() => probe.Asked.Values.All(t => t.Task.IsCanceled), "the end of the questions");
            probe.Now = v => true;
            Press(r, UiKey.Back);
            r.WaitFor(() => Says(r, "answers=AAA"), "the answers");
        }

        [Fact]
        public void InTheBackgroundNothingIsAsked()
        {
            var probe = new FakeReleaseProbe();
            var r = Card(probe);
            r.WaitFor(() => probe.Asked.Count == 3, "the questions");
            r.App.OnPause();
            r.WaitFor(() => probe.Asked.Values.All(t => t.Task.IsCanceled), "the end of the questions");
            probe.Now = v => false;
            r.App.OnResume();
            r.WaitFor(() => Says(r, "answers=SSS"), "the answers");
        }

        [Fact]
        public void AVersionThatGivesNothingLeavesItsPlaceToTheNext()
        {
            var r = Card(new FakeReleaseProbe { Now = v => true });
            r.WaitFor(() => Says(r, "answers=AAA"), "the answers");
            Press(r, UiKey.Ok);
            string first = Quality(r);
            Scenes.WaitStarted(r.Playback.Created[0]);
            r.Playback.Created[0].Push(s => s.Phase = PlayPhase.Resolving);
            // nobody comes
            for (int i = 0; i < 8; i++) r.Advance(r.Now + 2);
            Assert.Single(r.Playback.Created);
            for (int i = 0; i < 8; i++) r.Advance(r.Now + 2);
            Assert.Equal(2, r.Playback.Created.Count);
            Assert.NotEqual(first, Quality(r));
            r.Render(r.Now + 0.1).Dispose();                                                       // with its notice
            // the second one plays; once it has been seen for a while it is not changed for another one
            var second = r.Playback.Created.Last(); Scenes.WaitStarted(second);
            second.Push(s => { s.Phase = PlayPhase.Playing; s.PositionMs = 1000; s.DurationMs = 5000000; s.Peers = 3; });
            for (int i = 0; i < 20; i++) r.Advance(r.Now + 2);
            second.Push(s => { s.Phase = PlayPhase.Error; s.Error = "se ha cortado"; });
            for (int i = 0; i < 40; i++) r.Advance(r.Now + 2);
            Assert.Equal(2, r.Playback.Created.Count);
        }

        [Fact]
        public void IfThePlayerCannotWithItTheNextOneHasAnotherCodecAndComesAtOnce()
        {
            var r = Card(new FakeReleaseProbe { Now = v => true });
            r.WaitFor(() => Says(r, "answers=AAA"), "the answers");
            var film = FilmPlay.Open(new MovieTitle { Title = "X", Year = 1968 }, null, Named("X 1968 1080p HEVC", "a"), "en").Film;
            film.Others.Add(Named("X 1968 2160p HEVC", "b")); film.Others.Add(Named("X 1968 720p x264", "c"));
            Assert.Equal("c", film.Next(true).Current.Quality); Assert.Equal("b", film.Next().Current.Quality);
            Assert.Equal("b", film.Next(true).Film.Next(true).Current.Quality);                    // there is nothing else

            Press(r, UiKey.Ok);
            var pb = r.Playback.Created.Last(); Scenes.WaitStarted(pb);
            pb.Push(s => { s.Phase = PlayPhase.Playing; s.PositionMs = 500; s.DurationMs = 5000000; s.Peers = 7; });      // the decoder gives some frames and fails
            r.Advance(r.Now + 1);
            pb.Push(s => { s.Phase = PlayPhase.Retrying; s.Retry = 1; s.Error = "error del reproductor"; s.PlayerFailed = true; });
            r.Advance(r.Now + 0.2);
            Assert.Equal(2, r.Playback.Created.Count);
            Assert.True(((PlayerScreen)r.App.Current).Context.Film.Unplayable);
        }

        private static MovieRelease Named(string name, string id) { return new MovieRelease { Link = "magnet:?xt=urn:btih:" + 9.ToString("x40"), Quality = id, Traits = ReleaseTraits.In(name) }; }

        [Fact]
        public void ItWaitsForAVersionThatIsFilling()
        {
            var p = new VersionPatience();
            Func<PlayPhase, int, int, double, double, bool> over = (phase, peers, percent, kbs, now) => p.IsOver(new PlaybackStatus { Phase = phase, Peers = peers, BufferPercent = percent, DownBytesPerSec = kbs * 1024 }, now);
            Assert.False(over(PlayPhase.Resolving, 0, 0, 0, 0)); Assert.False(over(PlayPhase.Resolving, 0, 0, 0, 24)); Assert.True(over(PlayPhase.Resolving, 0, 0, 0, 26));
            p.Reset();
            Assert.False(over(PlayPhase.Resolving, 0, 0, 0, 100)); Assert.False(over(PlayPhase.Buffering, 2, 0, 5, 140)); Assert.True(over(PlayPhase.Buffering, 2, 0, 5, 146));
            p.Reset();
            Assert.False(over(PlayPhase.Buffering, 7, 0, 400, 0)); Assert.False(over(PlayPhase.Buffering, 7, 0, 400, 110)); Assert.True(over(PlayPhase.Buffering, 7, 0, 400, 121));      // big pieces
            p.Reset();
            for (int i = 0; i < 100; i++) Assert.False(over(PlayPhase.Buffering, 1, i, 20, 200 + i * 30));      // slow, but it comes
            Assert.False(over(PlayPhase.Preparing, 1, 100, 0, 4000)); Assert.False(over(PlayPhase.Preparing, 1, 100, 0, 4200));
            Assert.True(over(PlayPhase.Error, 0, 0, 0, 4201));
        }

        [Fact]
        public void ThePhoneShowsThemToo()
        {
            var r = Card(new FakeReleaseProbe { Now = v => v.Quality == "1080p" }, Device.Phone);
            r.WaitFor(() => Says(r, "answers=ASS"), "the answers");
            r.Render(r.Now + 0.1).Dispose();
        }
    }
}
