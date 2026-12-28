using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using AceEngine.App.Movies;
using AceEngine.App.Tv;
using AceEngine.Sources;
using PUi.Core;
using PUi.Demo;
using PUi.Input;
using PUi.Platform;
using PUi.Screens;
using PUi.Testing;
using SkiaSharp;
using Xunit;
using static PUi.Tests.TouchRig;

namespace PUi.Tests
{
    /// <summary>The films: search, card, choice of version, and the player with a beginning and an end instead of a live edge.</summary>
    public class MoviesTests
    {
        private static Scenes.Rig Rig(Device device = null, Action<FakeMovies> setup = null)
        {
            var r = Scenes.NewRig(Fonts, device);
            r.Platform.ImmediatePost = false;
            if (setup != null) setup(Movies(r));
            r.App.Start();
            r.App.GoSection(Section.Movies);
            r.App.Push(new MoviesScreen());
            r.Advance(0.5);
            return r;
        }

        private static FakeMovies Movies(Scenes.Rig r) { return (FakeMovies)r.Services.Movies; }
        private static void Press(Scenes.Rig r, UiKey k, double dt = 0.4) { r.Platform.PressKey(k); r.Advance(r.Now + dt); }
        private static bool Says(Scenes.Rig r, string text) { return r.App.Current.Describe().Contains(text); }

        /// <summary>From the results to the card of the first film, with its versions.</summary>
        private static Scenes.Rig Card(Device device = null)
        {
            var r = Rig(device);
            r.SearchMovies("cine");
            if (r.Platform.Capabilities.HasTouch) TapOn(r, "movie:0"); else { Press(r, UiKey.Down); Press(r, UiKey.Ok); }
            r.WaitFor(() => Says(r, "versions=3"), "the versions");
            r.Advance(r.Now + 0.3);
            return r;
        }

        private static ScriptedPlayback Playing(Scenes.Rig r, long position = 600000)
        {
            var pb = r.Playback.Created.Last();
            Scenes.WaitStarted(pb);
            pb.Push(s => { s.Phase = PlayPhase.Playing; s.PositionMs = position; s.DurationMs = 5760000; s.Peers = 5; });
            r.Advance(r.Now + 0.2);
            return pb;
        }

        private static string[] Seeks(ScriptedPlayback pb) { return pb.Calls.Where(c => c.StartsWith("seek")).ToArray(); }

        // ---------------------------------------------------------------- the search
        [Fact]
        public void TypingWaitsForThePauseAndSearchesOnce()
        {
            var r = Rig();
            foreach (var c in "nosferatu") { r.Platform.Type(c.ToString()); r.Advance(r.Now + 0.2); }
            Assert.Empty(Movies(r).Searches);
            r.Advance(r.Now + MoviesScreen.SettleSecs);
            r.WaitFor(() => Says(r, "results=1"), "the result");
            Assert.Equal(new[] { "nosferatu" }, Movies(r).Searches);
        }

        [Fact]
        public void ASearchThatIsStillGoingIsForgottenWhenTheTextChanges()
        {
            var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var r = Rig(null, m => m.Gate = gate.Task);
            r.Platform.Type("sintel"); r.Advance(r.Now + 1);
            Assert.True(Says(r, "searching"));
            r.WaitFor(() => { lock (Movies(r).Searches) return Movies(r).Searches.Count == 1; }, "the first search to begin");
            Movies(r).Gate = Task.FromResult(0);
            r.Platform.Type(" x"); r.Advance(r.Now + 1);
            r.WaitFor(() => !Says(r, "searching"), "the second search");
            Assert.True(Says(r, "results=0"));
            gate.SetResult(0);                                               // the first one answers late, with one film
            System.Threading.Thread.Sleep(50);
            r.Advance(r.Now + 0.3);
            Assert.True(Says(r, "results=0"), r.App.Current.Describe());
        }

        [Fact]
        public void WithTheRemoteTheSearchWaitsForTheKeyboardToBeConfirmedAndGoesToTheFirstResult()
        {
            var r = Rig();
            Press(r, UiKey.Ok);
            Assert.True(Says(r, "keyboard"));
            foreach (var c in "cine") { r.Platform.Type(c.ToString()); r.Advance(r.Now + 1.5); }
            Assert.Empty(Movies(r).Searches);
            Press(r, UiKey.Back);                                            // closes the keyboard: the text is confirmed
            r.WaitFor(() => Says(r, "results=12"), "the results");
            Assert.True(Says(r, "focus movie:0"), r.App.Current.Describe());
            Assert.Equal(new[] { "cine" }, Movies(r).Searches);
        }

        [Fact]
        public void ServersThatDoNotAnswerAreNamed()
        {
            var res = new MovieSearchResult();
            res.Titles.Add(new MovieTitle { Title = "Uno" });
            res.Sources.Add(new MovieSourceStatus { Name = "Archivo", Count = 1 });
            Assert.Equal("1 título", MoviesScreen.Summary(1, res));
            for (int i = 0; i < 5; i++) res.Sources.Add(new MovieSourceStatus { Name = "s" + i, Error = "no responde" });
            Assert.Equal("1 título · sin respuesta: s0, s1, s2 y 2 más", MoviesScreen.Summary(1, res));
            Assert.Equal("Sin resultados · el catálogo no responde · sin respuesta: s0, s1, s2 y 2 más", MoviesScreen.Summary(0, res, true));
            res.Titles.Clear(); res.Sources.Clear();
            Assert.Equal("12 títulos · no hay ningún servidor configurado", MoviesScreen.Summary(12, res));
        }

        [Fact]
        public void TheTitlesThatExistAreShownWithoutWaitingForTheServersAndTheirOwnGoAfterThem()
        {
            var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var r = Rig(null, m => { m.Unknown.Add("Luna nueva"); m.ServersGate = gate.Task; });
            r.Platform.Type("luna"); r.Advance(r.Now + 1);
            r.WaitFor(() => Says(r, "results=1"), "the catalogue");          // "Viaje a la Luna"; the other one is only known by the servers
            Assert.True(Says(r, "searching"), r.App.Current.Describe());
            r.Render(r.Now + 0.1).Dispose();
            gate.SetResult(0);
            r.WaitFor(() => !Says(r, "searching"), "the servers");
            Assert.True(Says(r, "results=2"), r.App.Current.Describe());     // the one that both have is not repeated
            r.Render(r.Now + 0.1).Dispose();
        }

        [Fact]
        public void ATitleCanBeOpenedBeforeTheServersAnswerAndTheyAreAskedAgainOnComingBack()
        {
            var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var r = Rig(null, m => m.ServersGate = gate.Task);
            r.Platform.Type("faro"); r.Advance(r.Now + 1);
            r.WaitFor(() => Says(r, "results=1"), "the catalogue");
            Press(r, UiKey.Down); Press(r, UiKey.Ok);
            Assert.Contains("Movie El faro de los relojes", r.App.Current.Describe());       // a series that no server has mentioned
            Press(r, UiKey.Back);
            Assert.True(Says(r, "searching"), r.App.Current.Describe());
            Assert.True(Says(r, "focus movie:0"), r.App.Current.Describe());
            gate.SetResult(0);
            r.WaitFor(() => !Says(r, "searching"), "the servers");
            Assert.True(Says(r, "results=1"), r.App.Current.Describe());
            Assert.Equal(new[] { "faro", "faro" }, Movies(r).Searches);
        }

        [Fact]
        public void WithoutTheCatalogueThereIsWhatTheServersHave()
        {
            var r = Rig(null, m => m.NoCatalog = true);
            r.Platform.Type("cine"); r.Advance(r.Now + 1);
            r.WaitFor(() => Says(r, "results=12"), "the servers");
        }

        [Fact]
        public void AFailedSearchLeavesTheScreenUsable()
        {
            var r = Rig(null, m => m.Error = "sin red");
            r.Platform.Type("cine"); r.Advance(r.Now + 1);
            r.WaitFor(() => !Says(r, "searching"), "the search");
            r.Render(r.Now + 0.1).Dispose();
            Assert.True(Says(r, "results=0"));
            Movies(r).Error = null;
            r.Platform.Type("x"); Press(r, UiKey.Backspace, 1);
            r.WaitFor(() => Says(r, "results=12"), "the second try");
        }

        [Fact]
        public void WithoutTheFilmServiceTheSectionStillOpens()
        {
            var r = Scenes.NewRig(Fonts);
            r.Services.Movies = null;
            r.App.Start(); r.App.GoSection(Section.Movies); r.Advance(0.5);
            r.Render(r.Now + 0.1).Dispose();
            Assert.IsType<CatalogScreen>(r.App.Current);
            Press(r, UiKey.Right); Press(r, UiKey.Ok);                       // there is only the magnifier
            r.Platform.Type("cine"); r.Advance(r.Now + 1);
            r.Render(r.Now + 0.1).Dispose();
            Assert.IsType<MoviesScreen>(r.App.Current);
        }

        // ---------------------------------------------------------------- the pictures
        [Fact]
        public void PicturesAreKeptWithinTheirBudgetAndDroppedWhenMemoryIsShort()
        {
            var r = Rig(Device.Tablet);
            r.SearchMovies("cine");
            var posters = r.App.Context.Posters;
            Assert.InRange(posters.Bytes, 1, PosterCache.MaxBytes);
            float a;
            for (int i = 0; i < 40; i++) posters.Poster("/" + i + ".jpg", 300, 450, 10, 2, r.Now, out a);
            r.WaitFor(() => !posters.Loading, "the pictures");
            Assert.InRange(posters.Bytes, 1, PosterCache.MaxBytes);
            r.App.Context.TrimMemory();
            Assert.Equal(0, posters.Bytes);
            r.WaitPictures();
            Assert.True(posters.Bytes > 0);                                  // what is on screen comes back
        }

        [Fact]
        public void APosterThatHasGoneByIsNoLongerDownloadedAndCanBeAskedForAgain()
        {
            var service = System.Reflection.DispatchProxy.Create<AceEngine.App.Movies.IMovieService, SlowPictures>();
            var movies = (SlowPictures)service;
            var posted = new System.Collections.Concurrent.ConcurrentQueue<Action>();
            using (var posters = new PosterCache(service, posted.Enqueue))
            {
                float a; double now = 0;
                posters.Poster("/gone.jpg", 300, 450, 10, 1, now, out a);
                Assert.True(System.Threading.SpinWait.SpinUntil(() => movies.Asked.Count == 1, 10000));
                for (int i = 0; i <= PosterCache.GoneFrames; i++) posters.Poster("/here.jpg", 300, 450, 10, 1, now += 0.03, out a);
                Assert.False(movies.Asked.ToArray()[0].Value.IsCancellationRequested);
                posters.Poster("/new.jpg", 300, 450, 10, 1, now += 0.03, out a);           // when another one is needed, the ones that have gone by leave
                Assert.True(movies.Asked.ToArray()[0].Value.IsCancellationRequested);
                Assert.True(System.Threading.SpinWait.SpinUntil(() => movies.Asked.Count == 3, 10000));
                Assert.False(movies.Asked.Where(x => x.Key != "/gone.jpg").Any(x => x.Value.IsCancellationRequested));
                Assert.True(System.Threading.SpinWait.SpinUntil(() => posted.Count == 1, 10000));
                Action done; while (posted.TryDequeue(out done)) done();
                posters.Poster("/gone.jpg", 300, 450, 10, 1, now += 0.03, out a);
                Assert.True(System.Threading.SpinWait.SpinUntil(() => movies.Asked.Count(x => x.Key == "/gone.jpg") == 2, 10000));
            }
        }

        /// <summary>Its pictures never arrive.</summary>
        private class SlowPictures : System.Reflection.DispatchProxy
        {
            public readonly System.Collections.Concurrent.ConcurrentQueue<System.Collections.Generic.KeyValuePair<string, System.Threading.CancellationToken>> Asked =
                new System.Collections.Concurrent.ConcurrentQueue<System.Collections.Generic.KeyValuePair<string, System.Threading.CancellationToken>>();
            protected override object Invoke(System.Reflection.MethodInfo m, object[] args)
            {
                if (m.Name != "GetImageAsync") throw new NotSupportedException(m.Name);
                var ct = (System.Threading.CancellationToken)args[2];
                Asked.Enqueue(new System.Collections.Generic.KeyValuePair<string, System.Threading.CancellationToken>((string)args[0], ct));
                return Never(ct);
            }
            private static async System.Threading.Tasks.Task<byte[]> Never(System.Threading.CancellationToken ct) { await System.Threading.Tasks.Task.Delay(-1, ct); return null; }
        }

        [Fact]
        public void AFileThatIsNotAPictureIsRefused()
        {
            Assert.Null(PosterCache.Prepare(new byte[] { 1, 2, 3 }, 10, 15, (c, s) => { }));
            Assert.Null(PosterCache.Prepare(new byte[0], 10, 15, (c, s) => { }));
        }

        // ---------------------------------------------------------------- the card
        [Fact]
        public void OkOnAPosterOpensTheCardAndOkOnAVersionPlaysThatFile()
        {
            var r = Card();
            Assert.IsType<MovieScreen>(r.App.Current);
            Assert.True(Says(r, "focus release:0"), r.App.Current.Describe());
            Press(r, UiKey.Down); Press(r, UiKey.Ok);
            var player = Assert.IsType<PlayerScreen>(r.App.Current);
            var ch = player.Context.Current;
            Assert.True(player.Context.IsMovie);
            Assert.Equal(FakeMovies.Films[0].Title, ch.Name);
            Assert.Equal(LinkKind.Torrent, ch.Entry.Kind);
            Assert.EndsWith("720p.mp4", ch.Entry.FilePath);
            Press(r, UiKey.Back);
            Assert.IsType<MovieScreen>(r.App.Current);
            Assert.True(Says(r, "focus release:1"), r.App.Current.Describe());    // where it was
            Press(r, UiKey.Back);
            Assert.True(Says(r, "focus movie:0"), r.App.Current.Describe());
            Assert.Single(Movies(r).Searches);                               // coming back does not search again
        }

        [Fact]
        public void OnATouchScreenTheSameWithTheFinger()
        {
            foreach (var device in new[] { Device.Phone, Device.Tablet })
            {
                var r = Card(device);
                TapOn(r, "release:2");
                Assert.True(Assert.IsType<PlayerScreen>(r.App.Current).Context.IsMovie);
            }
        }

        [Fact]
        public void VersionsThatCannotBeAskedForOfferToTryAgain()
        {
            var r = Rig();
            r.SearchMovies("sintel");
            Movies(r).Error = "sin red";
            Press(r, UiKey.Down); Press(r, UiKey.Ok);
            r.WaitFor(() => Says(r, "error="), "the error");
            r.Render(r.Now + 0.1).Dispose();
            Assert.True(Says(r, "focus retry"), r.App.Current.Describe());
            Movies(r).Error = null;
            Press(r, UiKey.Ok);
            r.WaitFor(() => Says(r, "versions=3"), "the versions");
            Assert.True(Says(r, "focus release:0"), r.App.Current.Describe());
        }

        [Fact]
        public void TextsOfTheCard()
        {
            var t = new MovieTitle { Title = "X", Year = 1968, Season = 1, Episode = 2 };
            Assert.Equal("1968 · T1 E2 · 1 h 36 min · Terror, Drama", MovieCards.Facts(t, new MovieInfo { RuntimeMinutes = 96, Genres = new[] { "Terror", "Drama" } }));
            Assert.Equal("1968 · T1 E2", MovieCards.Facts(t, null));
            Assert.Equal("4,4 GB", MovieCards.Size(4724464025)); Assert.Equal("700 MB", MovieCards.Size(734003200)); Assert.Equal("2 h", MovieCards.Runtime(120));
            Assert.Equal("MKV · Español", MovieCards.Details(new MovieRelease { Container = "mkv", Language = "Español" }));
            var r = new MovieRelease { Container = "mkv", SizeBytes = 4724464025, Traits = ReleaseTraits.In("X 1968 1080p WEB-DL HDR x265 DDP5.1 Castellano Inglés Subs Español") };
            Assert.Equal("WEB-DL · MKV · 4,4 GB · HDR · HEVC · 5.1", MovieCards.Details(r)); Assert.Equal("Audio: Castellano, Inglés · Subtítulos: Español", MovieCards.Speech(r));
            Assert.Equal("Episodio 2, comprobado", MovieCards.Fit(new MovieRelease { Season = 1, Episode = 2, Fit = EpisodeFit.Exact, Checked = true })); Assert.Equal("", MovieCards.Fit(r));
            Assert.Equal("Dentro de la temporada 1", MovieCards.Fit(new MovieRelease { Season = 1, Episode = 2, Fit = EpisodeFit.Inside })); Assert.Equal("Episodio sin confirmar", MovieCards.Fit(new MovieRelease { Fit = EpisodeFit.Unsure }));
            Assert.Equal("CAM (cine)", MovieCards.Details(new MovieRelease { Traits = ReleaseTraits.In("X 1968 HDCAM") }));
            // the languages of the user go first, whatever order the site names them in
            Assert.Equal("Audio: Castellano, Inglés, Francés, Portugués · Subtítulos: Español, Inglés, Italiano",
                MovieCards.Speech(new MovieRelease { Traits = ReleaseTraits.InPage("<li>Idioma: Inglés, Francés, Portugués, Castellano</li><li>Subtítulos: Italiano, Inglés, Español</li>") }));
            Assert.Equal("Audio: versión original · Subtítulos: Español", MovieCards.Speech(new MovieRelease { Traits = ReleaseTraits.In("X 1968 VOSE") }));
            Assert.Equal("Audio: dual · Subtítulos: sí", MovieCards.Speech(new MovieRelease { Traits = ReleaseTraits.In("X 1968 720p Dual Subs") })); Assert.Equal("", MovieCards.Speech(new MovieRelease()));
        }

        // ---------------------------------------------------------------- the player
        [Fact]
        public void TheFilmHasNoLiveButtonAndLeftAndRightMoveFasterTheMoreTheyAreRepeated()
        {
            var r = Card();
            Press(r, UiKey.Ok);
            var pb = Playing(r);
            Press(r, UiKey.Ok);                                              // the panel, on play/pause
            Press(r, UiKey.Right);
            for (int i = 0; i < 6; i++) Press(r, UiKey.Ok, 0.2);
            Assert.Equal(new[] { 10, 10, 10, 10, 30, 30 }.Select(s => "seek " + s * 1000), Seeks(pb));
            r.Advance(r.Now + 1);
            Press(r, UiKey.Ok);
            Assert.Equal("seek 10000", Seeks(pb).Last());                    // after a pause, small steps again
            Assert.DoesNotContain("golive", pb.Calls);
        }

        [Fact]
        public void DraggingThePositionBarGoesToThatMinute()
        {
            var r = Card(Device.Phone);
            TapOn(r, "release:0");
            var pb = Playing(r);
            Assert.False(Has(r, "live"));
            var tl = Target(r, "timeline");
            r.Tap(tl.Rect.Left + tl.Rect.Width / 2, CenterY(tl));
            var seek = Assert.Single(Seeks(pb));
            Assert.StartsWith("seekto ", seek);
            Assert.InRange(long.Parse(seek.Substring(7)), 5760000 * 0.45, 5760000 * 0.55);
        }

        // ---------------------------------------------------------------- the subtitles
        private static FakeSubtitles Subs(Scenes.Rig r) { return (FakeSubtitles)r.Services.Subtitles; }

        /// <summary>A film at minute 10 with its panel up.</summary>
        private static Scenes.Rig Film(out ScriptedPlayback pb, Device device = null)
        {
            var r = Card(device);
            if (r.Platform.Capabilities.HasTouch) TapOn(r, "release:0"); else Press(r, UiKey.Ok);
            pb = Playing(r);
            if (!r.Platform.Capabilities.HasTouch) Press(r, UiKey.Ok);
            else if (!Has(r, "subtitles")) r.Tap(r.Platform.Screen.CanvasLogicalWidth / 2, 60);
            return r;
        }

        [Fact]
        public void TheSentenceOfEachMomentIsDrawnAndNothingIsDrawnInBetween()
        {
            ScriptedPlayback pb;
            var r = Film(out pb);
            r.PickSubtitles(false);
            var asked = Assert.Single(Subs(r).Requests);
            Assert.Equal(FakeMovies.Films[0].Title, asked.Title.Title); Assert.NotNull(asked.Info); Assert.EndsWith("1080p.mkv", asked.FileName);
            pb.Push(s => s.PositionMs = 602900); r.Advance(r.Now + 0.05);
            Assert.True(Says(r, "text='Frase número 120'"), r.App.Current.Describe());
            r.Render(r.Now + 0.01).Dispose();
            Assert.False(r.App.NeedsFrame(r.Now));                           // the same sentence: nothing to draw
            r.Advance(r.Now + 0.2);                                          // without another word from the player: the clock goes on
            Assert.True(Says(r, "text=''"), r.App.Current.Describe());
            Assert.True(r.App.NeedsFrame(r.Now));                            // to take it away
            r.Render(r.Now + 0.01).Dispose();
            Assert.False(r.App.NeedsFrame(r.Now));
            pb.Push(s => { s.PositionMs = 605100; s.Phase = PlayPhase.Paused; }); r.Advance(r.Now + 10);
            Assert.True(Says(r, "(121)"), r.App.Current.Describe());         // on pause it stays
        }

        [Fact]
        public void TheDelayIsCorrectedWithTheRemoteAndTheSubtitlesCanBeRemoved()
        {
            ScriptedPlayback pb;
            var r = Film(out pb);
            r.PickSubtitles(true);
            for (int i = 0; i < 3; i++) Press(r, UiKey.Right, 0.1);
            Press(r, UiKey.Left, 0.1);
            Assert.True(Says(r, "delay=500"), r.App.Current.Describe());
            pb.Push(s => { s.PositionMs = 600300; s.Phase = PlayPhase.Paused; }); r.Advance(r.Now + 0.1);
            Assert.True(Says(r, "text=''"), r.App.Current.Describe());       // at 600.3 s without the correction there would be a sentence
            Press(r, UiKey.Down); Press(r, UiKey.Ok);
            Assert.False(Says(r, "subtitle=") || Says(r, " menu"), r.App.Current.Describe());
            Assert.Empty(Seeks(pb));
        }

        [Fact]
        public void WithTheFingerOnEveryDevice()
        {
            foreach (var device in new[] { Device.Phone, Device.Tablet, Device.TabletPortrait })
            {
                ScriptedPlayback pb;
                var r = Film(out pb, device);
                r.PickSubtitles(true);
                TapOn(r, "subs:plus"); TapOn(r, "subs:plus"); TapOn(r, "subs:minus");
                Assert.True(Says(r, "delay=250") && Says(r, " menu"), device.Name + " " + r.App.Current.Describe());
                r.Tap(4, 4);                                                 // outside: it closes
                Assert.False(Says(r, " menu"), device.Name + " " + r.App.Current.Describe());
                Assert.IsType<PlayerScreen>(r.App.Current);
            }
        }

        [Fact]
        public void TheOnesThatDoNotFitAreInOtherPages()
        {
            ScriptedPlayback pb;
            var r = Film(out pb, Device.PhoneLandscape);
            r.PickSubtitles(true);
            Assert.True(Has(r, "subs:0") && Has(r, "subs:4") && !Has(r, "subs:more"), "above the usual subtitles there is room for the five");
            r.Services.Settings.SubtitleStyle.Size = 160; r.Services.Settings.SubtitleStyle.Position = SubtitleStyle.HighestPosition;
            Assert.True(Has(r, "subs:0") && !Has(r, "subs:4"));
            var seen = new System.Collections.Generic.HashSet<int>();
            for (int turn = 0; turn < 6 && (turn == 0 || !Has(r, "subs:0")); turn++)
            {
                for (int i = 0; i < 5; i++) if (Has(r, "subs:" + i)) seen.Add(i);
                TapOn(r, "subs:more");
            }
            Assert.Equal(5, seen.Count);                                     // all of them, and from the last page to the first
            Assert.True(Has(r, "subs:0"));
            while (!Has(r, "subs:4")) TapOn(r, "subs:more");
            TapOn(r, "subs:4");
            r.WaitFor(() => Says(r, "subtitle=5"), "the English one");
        }

        [Fact]
        public void TheReasonIsShownIfThereAreNoSubtitlesAndItCanBeTriedAgain()
        {
            ScriptedPlayback pb;
            var r = Film(out pb);
            Subs(r).Error = "OpenSubtitles no responde";
            Press(r, UiKey.Right); Press(r, UiKey.Right); Press(r, UiKey.Ok);
            r.WaitFor(() => Says(r, "note='OpenSubtitles no responde'"), "the reason");
            r.Render(r.Now + 0.1).Dispose();
            Subs(r).Error = null;
            Press(r, UiKey.Ok);
            r.WaitFor(() => Says(r, "subs=5"), "the list");
            Press(r, UiKey.Back);
            Assert.IsType<PlayerScreen>(r.App.Current);

            r.Services.Subtitles = null;                                     // nobody to ask
            Press(r, UiKey.Back); Press(r, UiKey.Ok); Playing(r); Press(r, UiKey.Ok);
            Press(r, UiKey.Right); Press(r, UiKey.Right); Press(r, UiKey.Ok);
            Assert.True(Says(r, "note='No hay subtítulos'"), r.App.Current.Describe());
        }

        [Fact]
        public void TheSoundsAndSubtitlesOfTheFileAreChosenInTheMenu()
        {
            foreach (var device in new[] { Device.Phone, Device.Tablet })
            {
                ScriptedPlayback pb;
                var r = Film(out pb, device);
                var tracks = new FakeTracks(); pb.Tracks = tracks;
                r.OpenSubtitles();
                Assert.True(Has(r, "subs:inside4") && Has(r, "subs:inside2") && Has(r, "subs:inside0") && !Has(r, "subs:inside1"), "Spanish and English, and the French one apart");
                Assert.True(CenterY(Target(r, "subs:inside4")) < CenterY(Target(r, "subs:inside2")), "the whole one before the one with only the signs");
                TapOn(r, "subs:languages");
                Assert.True(Has(r, "subs:inside1") && !Has(r, "subs:languages"));
                TapOn(r, "subs:inside4");
                pb.Push(s => { s.PositionMs = 601000; s.Phase = PlayPhase.Paused; }); r.Advance(r.Now + 0.1);
                Assert.Equal(4, tracks.Text);
                Assert.True(Says(r, "text='Pista 4, frase 120'") && !Says(r, " menu"), r.App.Current.Describe());

                r.OpenSubtitles();                                            // its times are corrected as those of the others
                for (int i = 0; i < 12; i++) r.TapTarget("subs:minus");
                Assert.True(Says(r, "delay=-3000"), r.App.Current.Describe());
                TapOn(r, "subs:sounds");
                Assert.True(Has(r, "subs:sound1") && !Has(r, "subs:sound2") && !Has(r, "subs:minus"));
                TapOn(r, "subs:sound1"); r.Advance(r.Now + 0.1);
                Assert.Equal(1, tracks.Sound); Assert.Equal(-1, tracks.Text);           // with the Spanish voices, none
                r.OpenSubtitles(); TapOn(r, "subs:texts"); TapOn(r, "subs:inside4");

                pb.Tracks = tracks = new FakeTracks(); r.Advance(r.Now + 0.1);          // the player had to be opened again: everything as it was
                Assert.Equal(4, tracks.Text); Assert.Equal(1, tracks.Sound);

                r.OpenSubtitles(); TapOn(r, "subs:texts"); TapOn(r, "subs:0");          // a downloaded one takes its place
                r.WaitFor(() => Says(r, " subtitle=1"), "the downloaded one");
                Assert.False(Says(r, " inside="), r.App.Current.Describe());
                TapOn(r, "subs:off"); r.Advance(r.Now + 0.1);
                Assert.Equal(-1, tracks.Text);
            }
        }

        /// <summary>The film as it starts, with these tracks inside.</summary>
        private static Scenes.Rig Starting(FakeTracks tracks, out ScriptedPlayback pb, Scenes.Rig r = null)
        {
            r = r ?? Card(Device.Phone);
            TapOn(r, "release:0");
            pb = r.Playback.Created.Last(); pb.Tracks = tracks;
            Playing(r);
            if (!Has(r, "subtitles")) r.Tap(r.Platform.Screen.CanvasLogicalWidth / 2, 60);
            return r;
        }

        [Fact]
        public void TheOriginalVoicesComeWithSpanishSubtitlesAndTheSpanishOnesWithNone()
        {
            var tracks = new FakeTracks { Sound = 1 }; ScriptedPlayback pb;
            var r = Starting(tracks, out pb);
            Assert.Equal(0, tracks.Sound); Assert.Equal(4, tracks.Text);                         // not the one that only has the signs
            Assert.Empty(Subs(r).Requests);                                                      // the file has them: nothing to look for
            r.OpenSubtitles(); TapOn(r, "subs:sounds"); TapOn(r, "subs:sound1"); r.Advance(r.Now + 0.1);
            Assert.Equal(1, tracks.Sound); Assert.Equal(-1, tracks.Text);
            r.OpenSubtitles(); TapOn(r, "subs:sounds"); TapOn(r, "subs:sound0"); r.Advance(r.Now + 0.1);
            Assert.Equal(0, tracks.Sound); Assert.Equal(4, tracks.Text);
        }

        [Fact]
        public void WhatIsLeftWithEachSoundIsWhatThereIsTheNextTime()
        {
            var tracks = new FakeTracks(); ScriptedPlayback pb;
            var r = Starting(tracks, out pb);
            int saves = 0; r.Services.SaveSettings = () => saves++;
            r.OpenSubtitles(); TapOn(r, "subs:off"); r.Advance(r.Now + 0.1);
            Assert.Equal(-1, tracks.Text); Assert.Equal("", r.Services.Settings.SubtitlesWith("en")); Assert.Equal(1, saves);
            r.OpenSubtitles(); TapOn(r, "subs:sounds"); TapOn(r, "subs:sound1");
            r.OpenSubtitles(); TapOn(r, "subs:texts"); TapOn(r, "subs:inside4");
            Assert.Equal("es", r.Services.Settings.SubtitlesWith("es")); Assert.Equal("", r.Services.Settings.SubtitlesWith("en")); Assert.Equal("es", r.Services.Settings.SubtitlesWith("fr"));

            while (!Says(r, "versions=3")) Press(r, UiKey.Back);
            tracks = new FakeTracks();
            Starting(tracks, out pb, r);
            Assert.Equal(0, tracks.Sound); Assert.Equal(-1, tracks.Text); Assert.Empty(Subs(r).Loaded);
        }

        [Fact]
        public void IfTheFileDoesNotHaveThemTheyAreLookedFor()
        {
            var tracks = new FakeTracks { Texts = new MediaTrack[0] }; ScriptedPlayback pb;
            var r = Starting(tracks, out pb);
            r.WaitFor(() => Says(r, " subtitle=1"), "the Spanish ones");
            Assert.Equal(1, Subs(r).Loaded.Single().FileId);
        }

        [Fact]
        public void TheTabsWithTheRemote()
        {
            ScriptedPlayback pb;
            var r = Film(out pb);
            var tracks = new FakeTracks(); pb.Tracks = tracks;
            r.OpenSubtitles();
            for (int i = 0; i < 4; i++) Press(r, UiKey.Up);
            Press(r, UiKey.Left);
            Assert.True(Says(r, " menu=sounds"), r.App.Current.Describe());
            Press(r, UiKey.Down); Press(r, UiKey.Ok);
            Assert.Equal(1, tracks.Sound);                                    // Spanish goes first
            Assert.False(Says(r, " menu"), r.App.Current.Describe());
        }

        // ---------------------------------------------------------------- how the subtitles look
        /// <summary>The box with the pixels of that color in the picture (nothing else in the scene has it), or empty.</summary>
        private static SkiaSharp.SKRectI Where(Scenes.Rig r, SkiaSharp.SKColor color, double part = 0.45)
        {
            var box = new SkiaSharp.SKRectI(int.MaxValue, int.MaxValue, -1, -1);
            int width; SKColor[] all;
            using (var bmp = r.Render(r.Now + 0.1)) { width = bmp.Width; all = bmp.Pixels; }
            for (int y = 0; y < all.Length / width; y++) for (int x = 0; x < width * part; x++)      // at the left of the menu
                    if (all[y * width + x] == color) box = new SkiaSharp.SKRectI(Math.Min(box.Left, x), Math.Min(box.Top, y), Math.Max(box.Right, x), Math.Max(box.Bottom, y));
            return box.Right < 0 ? SkiaSharp.SKRectI.Empty : box;
        }

        [Fact]
        public void TheLookOfTheSubtitlesIsChosenWithTheRemoteAndSeenAtOnce()
        {
            ScriptedPlayback pb;
            var r = Film(out pb);
            int saves = 0; r.Services.SaveSettings = () => saves++;
            var look = r.Services.Settings.SubtitleStyle;
            r.PickSubtitles(true);
            pb.Push(s => { s.PositionMs = 601000; s.Phase = PlayPhase.Paused; }); r.Advance(r.Now + 0.1);
            r.SubtitleLook();
            Assert.True(Says(r, " menu=style"), r.App.Current.Describe());
            var yellow = SubtitleLook.Text(SubtitleColor.Yellow);
            Assert.True(Where(r, yellow).IsEmpty);
            Press(r, UiKey.Right);
            Assert.Equal(SubtitleColor.Yellow, look.Color); Assert.Equal(1, saves);
            var usual = Where(r, yellow);
            Assert.False(usual.IsEmpty);

            Press(r, UiKey.Down); Press(r, UiKey.Left);                       // the background: the last one
            Assert.Equal(SubtitleBack.Blue, look.Back); Assert.False(Where(r, SubtitleLook.Back(SubtitleBack.Blue)).IsEmpty);
            Press(r, UiKey.Down); Press(r, UiKey.Right);
            var big = Where(r, yellow);
            Assert.Equal(130, look.Size); Assert.True(big.Height > usual.Height * 1.2 && Math.Abs(big.Bottom - usual.Bottom) < 25, usual + " " + big);
            Press(r, UiKey.Down); Press(r, UiKey.Right); Press(r, UiKey.Right);
            Assert.Equal(2, look.Position); Assert.InRange(big.Bottom - Where(r, yellow).Bottom, 60, 90);
            for (int i = 0; i < 4; i++) Press(r, UiKey.Left);
            Assert.Equal(-1, look.Position); Assert.True(Where(r, yellow).Bottom > big.Bottom);

            Press(r, UiKey.Down); Press(r, UiKey.Ok);
            Assert.True(look.IsUsual && Where(r, yellow).IsEmpty);
            Press(r, UiKey.Back);                                             // it is inside the subtitles: back to them
            Assert.True(Says(r, " menu row=look"), r.App.Current.Describe());
            Press(r, UiKey.Ok); Press(r, UiKey.Up); Press(r, UiKey.Ok);       // and with the title
            Assert.True(Says(r, " menu row=look"), r.App.Current.Describe());
            Press(r, UiKey.Back);
            Assert.False(Says(r, " menu"));
            Assert.Empty(Seeks(pb));
        }

        [Fact]
        public void TheLookIsChosenWithTheFingerAndAnExampleIsSeenWithoutSubtitles()
        {
            foreach (var device in new[] { Device.Phone, Device.PhoneLandscape, Device.Tablet, Device.TabletPortrait })
            {
                ScriptedPlayback pb;
                var r = Film(out pb, device);
                var look = r.Services.Settings.SubtitleStyle;
                r.OpenSubtitles(); TapOn(r, "subs:look");
                foreach (var id in new[] { "color", "back", "size", "position" }) TapOn(r, "subs:" + id + ":plus");
                Assert.True(look.Color == SubtitleColor.Yellow && look.Back == SubtitleBack.SoftBlack && look.Size == 130 && look.Position == 1, device.Name);
                int yellow = 0;
                using (var bmp = r.Render(r.Now + 0.1)) foreach (var p in bmp.Pixels) if (p == SubtitleLook.Text(SubtitleColor.Yellow)) yellow++;
                Assert.True(yellow > 300, device.Name + " " + yellow);
                TapOn(r, "subs:color:minus"); Assert.Equal(SubtitleColor.White, look.Color);
                TapOn(r, "subs:usual"); Assert.True(look.IsUsual);
                TapOn(r, "subs:style"); Assert.True(!Says(r, "=style") && Says(r, " menu") && Has(r, "subs:look"));
            }
        }

        [Fact]
        public void HoweverHighTheyAreTheyDoNotLeaveThePicture()
        {
            ScriptedPlayback pb;
            var r = Film(out pb, Device.Phone);
            var look = r.Services.Settings.SubtitleStyle;
            r.PickSubtitles(true); TapOn(r, "subs:look");
            look.Color = SubtitleColor.Yellow; look.Size = 160; look.Position = SubtitleStyle.HighestPosition;
            float unit = 0; var box = new SkiaSharp.SKRectI();
            using (var bmp = r.Render(r.Now + 0.1)) unit = bmp.Width / r.Platform.Screen.CanvasLogicalWidth;
            box = Where(r, SubtitleLook.Text(SubtitleColor.Yellow));
            Assert.False(box.IsEmpty);
            Assert.True(box.Bottom / unit < r.App.Current.TouchTargets().First(t => t.Id == "subs:box").Rect.Top, "over the picture and not over the menu");
        }

        [Fact]
        public void BetweenTwoSentencesTheLastOneStaysWhileTheirLookIsChosen()
        {
            ScriptedPlayback pb;
            var r = Film(out pb);
            r.Services.Settings.SubtitleStyle.Color = SubtitleColor.Yellow;
            var yellow = SubtitleLook.Text(SubtitleColor.Yellow);
            Action<long> at = ms => { pb.Push(s => { s.PositionMs = ms; s.Phase = PlayPhase.Paused; }); r.Advance(r.Now + 0.1); };
            r.PickSubtitles(true);
            at(601000); r.SubtitleLook();
            var said = Where(r, yellow, 1);
            Assert.False(said.IsEmpty);
            at(604500);
            Assert.True(Says(r, "text=''"), r.App.Current.Describe());
            Assert.Equal(said, Where(r, yellow, 1));                          // not an example in its place: it looked like two subtitles at the same time
            Press(r, UiKey.Back);
            Assert.True(Where(r, yellow, 1).IsEmpty);
        }

        [Fact]
        public void ChangingTheLookLeavesNothingOfTheOneBefore()
        {
            bool mock = PlayerScreen.MockVideo;
            PlayerScreen.MockVideo = false;
            try
            {
                foreach (var device in new[] { null, Device.PhoneLandscape, Device.Phone, Device.Tablet })
                {
                    ScriptedPlayback pb;
                    var r = Film(out pb, device);
                    var look = r.Services.Settings.SubtitleStyle; look.Color = SubtitleColor.Red;
                    r.PickSubtitles(true); r.SubtitleLook();
                    pb.Push(s => { s.PositionMs = 601000; s.Phase = PlayPhase.Playing; });
                    using (var screen = r.Render(r.Now + 0.1))                        // the same canvas all the time, as on a device
                    using (var canvas = new SKCanvas(screen))
                    {
                        Func<SubtitleColor, int> count = c => screen.Pixels.Count(p => p == SubtitleLook.Text(c));
                        Assert.True(count(SubtitleColor.Red) > 200, r.App.Current.Describe());
                        look.Color = SubtitleColor.Yellow; look.StepPosition(3); look.StepSize(1);
                        for (int i = 1; i < 10; i++) if (r.App.NeedsFrame(r.Now + i * 0.05)) r.App.Draw(canvas, null, r.Now + i * 0.05, screen.Width, screen.Height);
                        Assert.True(count(SubtitleColor.Yellow) > 200);
                        Assert.Equal(0, count(SubtitleColor.Red));
                    }
                }
            }
            finally { PlayerScreen.MockVideo = mock; }
        }

        [Fact]
        public void NothingStaysOverTheFilmWhenTheLoadingRingGoes()
        {
            bool mock = PlayerScreen.MockVideo;
            PlayerScreen.MockVideo = false;
            try
            {
                foreach (var device in new[] { null, Device.PhoneLandscape })
                    foreach (double step in new[] { 0.045, 0.16, 0.3 })                   // a frame that takes long: the next one is already after the end of the fade
                {
                    ScriptedPlayback pb;
                    var r = Film(out pb, device);
                    r.Advance(r.Now + 8);
                    pb.Push(s => { s.Phase = PlayPhase.Buffering; s.BufferPercent = 60; });
                    using (var screen = r.Render(r.Now + 1))
                    using (var canvas = new SKCanvas(screen))
                    {
                        Assert.Contains(screen.Pixels, p => p.Alpha > 0);
                        pb.Push(s => s.Phase = PlayPhase.Playing);
                        for (int i = 1; i * step < 8; i++)                                // as the app does it: it is only drawn when the screen asks for it
                        {
                            double t = r.Now + i * step;
                            if (r.App.NeedsFrame(t)) r.App.Draw(canvas, null, t, screen.Width, screen.Height);
                        }
                        Assert.DoesNotContain(screen.Pixels, p => p.Alpha > 0);
                    }
                }
            }
            finally { PlayerScreen.MockVideo = mock; }
        }

        private static List<SKColor> Column(Scenes.Rig r, float x, int from, float unit)
        {
            using (var bmp = r.Render(r.Now + 0.1)) return Enumerable.Range(from, bmp.Height - from).Select(y => bmp.GetPixel((int)Math.Min(bmp.Width - 1, x * unit), y)).ToList();
        }

        [Fact]
        public void TheMenuNeitherMovesTheSubtitlesNorCoversThem()
        {
            foreach (var device in new[] { null, Device.PhoneLandscape, Device.Tablet, Device.Phone })
                foreach (int size in new[] { 100, 160 })
                {
                    ScriptedPlayback pb;
                    var r = Film(out pb, device);
                    string at = (device == null ? "tv" : device.Name) + " " + size + " ";
                    r.Services.Settings.SubtitleStyle.Color = SubtitleColor.Red; r.Services.Settings.SubtitleStyle.Size = size;
                    var red = SubtitleLook.Text(SubtitleColor.Red);
                    r.PickSubtitles(true);
                    pb.Push(s => { s.PositionMs = 601000; s.Phase = PlayPhase.Playing; }); r.Advance(r.Now + 0.1);
                    var open = Where(r, red, 1);
                    float unit; using (var bmp = r.Render(r.Now + 0.1)) unit = bmp.Width / r.Platform.Screen.CanvasLogicalWidth;
                    Assert.True(Says(r, " menu") && !open.IsEmpty, at + r.App.Current.Describe());
                    if (device != null)
                    {
                        var box = r.App.Current.TouchTargets().First(t => t.Id == "subs:box").Rect;
                        float bar = device.Insets.Top;
                        Assert.True((open.Top - bar) / unit > box.Bottom || (open.Bottom - bar) / unit < box.Top, at + open + " " + box);
                    }
                    var below = Column(r, 1700, open.Top - 8, unit);
                    r.Platform.PressKey(UiKey.Back); r.Advance(r.Now + 6);
                    pb.Push(s => s.PositionMs = 601000); r.Advance(r.Now + 0.1);
                    Assert.True(Says(r, " text='") && !Says(r, " menu"), at + r.App.Current.Describe());
                    Assert.Equal(open, Where(r, red, 1));
                    if (device == null) Assert.Equal(below, Column(r, 1700, open.Top - 8, unit));        // no touch targets to ask: under the menu there is only the picture
                }
        }

        [Fact]
        public void AnyColorCanBeReadOnAnyBackground()
        {
            foreach (SubtitleColor c in Enum.GetValues(typeof(SubtitleColor)))
            {
                Assert.True(SubtitleLook.Contrast(SubtitleLook.Text(c), SubtitleLook.Edge(c)) >= 4.5, c.ToString());
                foreach (SubtitleBack b in Enum.GetValues(typeof(SubtitleBack)))
                    Assert.True(SubtitleLook.NeedsEdge(c, b) || SubtitleLook.Contrast(SubtitleLook.Text(c), SubtitleLook.Back(b)) >= 4.5, c + " on " + b);
            }
        }

        /// <summary>The voices of the example subtitles, each one that much later: a changing tone while somebody talks and nothing between sentences.</summary>
        private static Func<long, Func<long, short[], int, bool>, CancellationToken, Task> Voices(long later, List<long> asked)
        {
            return (from, heard, ct) => Task.Run(() =>
            {
                lock (asked) asked.Add(from);
                var rnd = new Random(3); var block = new short[1600]; double phase = 0, hz = 150, low = 0, open = 0.3, syllable = 1, pace = 0; int next = 0;
                for (long at = from; at < from + 20 * 60000; at += 100)
                {
                    ct.ThrowIfCancellationRequested();
                    while (next < FakeSubtitles.Uneven.Count && FakeSubtitles.Uneven[next].EndMs + later <= at) next++;
                    bool talks = next < FakeSubtitles.Uneven.Count && FakeSubtitles.Uneven[next].StartMs + later <= at;
                    for (int k = 0; k < block.Length; k++)
                    {
                        if ((syllable += pace) >= 1) { syllable = 0; pace = 1 / (16000 * (0.12 + 0.12 * rnd.NextDouble())); hz = 110 + rnd.Next(140); open = 0.05 + 0.9 * rnd.NextDouble(); }
                        phase += hz / 16000; low += open * ((talks ? (phase % 1 - 0.5) * syllable * (1 - syllable) * 4 : 0) - low);
                        block[k] = (short)(low * 12000 + rnd.Next(-2, 3));
                    }
                    if (!heard(at, block, block.Length)) return;
                }
            });
        }

        [Fact]
        public void ADownloadedSubtitlePutsItselfInItsPlaceByTheVoices()
        {
            ScriptedPlayback pb;
            var r = Film(out pb);
            Subs(r).Irregular = true;
            var asked = new List<long>();
            pb.Ear = Voices(7400, asked);
            r.OpenSubtitles();
            Press(r, UiKey.Down); Press(r, UiKey.Ok);                         // the second one: it is not known to fit
            r.WaitFor(() => Says(r, " subtitle=2"), "the subtitle");
            r.Advance(r.Now + 0.1);
            r.WaitFor(() => { r.Advance(r.Now + 0.05); return asked.Count > 0 && !Says(r, " listening"); }, "the end of the listening");
            Assert.InRange(asked[0], 590000, 602000);                         // from what is on screen
            var said = FakeSubtitles.Uneven.First(c => c.StartMs > 650000);
            pb.Push(s => { s.PositionMs = said.StartMs + 7400 + 400; s.Phase = PlayPhase.Paused; }); r.Advance(r.Now + 0.1);
            Assert.True(Says(r, said.Text + "'"), r.App.Current.Describe());
            pb.Push(s => s.PositionMs = said.StartMs + 7400 - 400); r.Advance(r.Now + 0.1);
            Assert.False(Says(r, said.Text + "'"), r.App.Current.Describe());
            Assert.True(Says(r, "delay=0"), r.App.Current.Describe());
        }

        [Fact]
        public void WhoeverCorrectsItByHandHasTheLastWord()
        {
            ScriptedPlayback pb;
            var r = Film(out pb);
            Subs(r).Irregular = true;
            var asked = new List<long>(); bool stopped = false;
            pb.Ear = async (from, heard, ct) => { lock (asked) asked.Add(from); try { await Task.Delay(-1, ct); } finally { stopped = true; } };
            r.OpenSubtitles();
            Press(r, UiKey.Down); Press(r, UiKey.Ok);
            r.WaitFor(() => { r.Advance(r.Now + 0.05); return Says(r, " listening"); }, "the listening");
            Press(r, UiKey.Right, 0.1);
            Assert.True(Says(r, "delay=250") && !Says(r, " listening"), r.App.Current.Describe());
            r.WaitFor(() => stopped, "the end of the listening");
            r.Advance(r.Now + 1);
            Assert.Single(asked);
        }

        [Fact]
        public void AtTheEndItReturnsToTheCardAndFilmsAreNotRecentChannels()
        {
            var r = Card();
            int recents = r.Recents.Items.Count;
            Press(r, UiKey.Ok);
            var pb = Playing(r);
            r.Advance(r.Now + 60);
            Assert.Equal(recents, r.Recents.Items.Count);
            pb.Push(s => s.Phase = PlayPhase.Ended);
            r.Advance(r.Now + 0.3);
            Assert.IsType<MovieScreen>(r.App.Current);
        }

        [Fact]
        public void ComingBackToTheAppGoesOnFromTheSameMinute()
        {
            var r = Card();
            Press(r, UiKey.Ok);
            Playing(r, 1800000);
            r.App.OnPause();
            r.App.OnResume();
            r.Advance(r.Now + 0.3);
            Assert.IsType<PlayerScreen>(r.App.Current);
            Assert.Equal(2, r.Playback.Created.Count);
            Assert.Equal(new[] { "seekto 1800000" }, Seeks(Playing(r, 0)));
        }
    }
}
