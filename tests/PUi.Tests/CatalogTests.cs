using System;
using System.Linq;
using System.Threading.Tasks;
using AceEngine.App;
using AceEngine.App.Movies;
using PUi.Core;
using PUi.Demo;
using PUi.Input;
using PUi.Platform;
using PUi.Screens;
using PUi.Testing;
using Xunit;
using static PUi.Tests.TouchRig;

namespace PUi.Tests
{
    /// <summary>The home of the films: rows that are loaded as they are reached, the card of a title that has to be looked for in the servers, and the series with their episodes.</summary>
    public class CatalogTests
    {
        private static Scenes.Rig Rig(Device device = null, Action<FakeMovies> setup = null)
        {
            var r = Scenes.NewRig(Fonts, device);
            r.Platform.ImmediatePost = false;
            if (setup != null) setup(Movies(r));
            r.App.Start();
            r.App.GoSection(Section.Movies);
            return r;
        }

        private static Scenes.Rig Loaded(Device device = null, Action<FakeMovies> setup = null) { var r = Rig(device, setup); r.WaitCatalog(); return r; }
        private static FakeMovies Movies(Scenes.Rig r) { return (FakeMovies)r.Services.Movies; }
        private static string Now(Scenes.Rig r) { return r.App.Current.Describe(); }
        private static void Press(Scenes.Rig r, UiKey k, int times = 1) { for (int i = 0; i < times; i++) { r.Platform.PressKey(k); r.Advance(r.Now + 0.4); } }
        private static void Settle(Scenes.Rig r) { r.WaitFor(() => { r.App.NeedsFrame(r.Now); return !Now(r).Contains(" loading"); }, "the rows"); }

        [Fact]
        public void TheCatalogueOpensOnItsFirstRowAndOnlyAsksForWhatIsNear()
        {
            var r = Loaded();
            Assert.IsType<CatalogScreen>(r.App.Current);
            Assert.Contains("[focus trending:0]", Now(r));
            Assert.Contains("rows=17", Now(r));
            Assert.Contains("trending 1", Movies(r).Pages);
            Assert.DoesNotContain(Movies(r).Pages, p => p.StartsWith("horror") || p.StartsWith("archive"));
            Assert.Equal(Movies(r).Pages.Count, Movies(r).Pages.Distinct().Count());
        }

        // ---------------------------------------------------------------- what is half watched
        private static WatchedTitle Half(int film, long position)
        {
            var f = FakeMovies.Films[film];
            return new WatchedTitle
            {
                Title = new MovieTitle { Title = f.Title, Year = f.Year }, Info = new MovieInfo { Id = film + 1, Title = f.Title, OriginalTitle = f.Title, OriginalLanguage = "en", Year = f.Year },
                Link = "magnet:?xt=urn:btih:" + new string('a', 40), FileName = "film.mkv", Quality = "1080p", PositionMs = position, DurationMs = 5760000, Sound = "en"
            };
        }

        private static ScriptedPlayback Watch(Scenes.Rig r, long position, PlayPhase phase = PlayPhase.Playing)
        {
            var pb = r.Playback.Created.Last();
            Scenes.WaitStarted(pb);
            pb.Push(s => { s.Phase = phase; s.PositionMs = position; s.DurationMs = 5760000; s.Peers = 5; });
            r.Advance(r.Now + 0.2);
            return pb;
        }

        [Fact]
        public void WhatIsHalfWatchedIsTheFirstRowAndGoesOnFromWhereItWas()
        {
            var r = Scenes.NewRig(Fonts, null);
            r.Platform.ImmediatePost = false;
            r.Services.Watching.Note(Half(1, 900000)); r.Services.Watching.Note(Half(0, 1200000));
            r.App.Start(); r.App.GoSection(Section.Movies); r.WaitCatalog();
            Assert.Contains("[focus watching:0]", Now(r)); Assert.Contains("rows=18", Now(r));
            r.Render(r.Now + 0.01).Dispose();
            Press(r, UiKey.Right); Press(r, UiKey.Ok);
            r.WaitFor(() => r.App.Current is PlayerScreen, "the player");
            var pb = Watch(r, 1000);
            Assert.Contains(pb.Calls, c => c.StartsWith("seekto 9000") || c.StartsWith("seekto 90"));
            Watch(r, 1500000);
            while (r.App.Current is PlayerScreen) Press(r, UiKey.Back);
            Assert.IsType<MovieScreen>(r.App.Current);                                              // its card, in case another version is wanted
            Press(r, UiKey.Back);
            Assert.Equal(1500000, r.Services.Watching.Items[0].PositionMs);
            Assert.Equal(FakeMovies.Films[1].Title, r.Services.Watching.Items[0].Title.Title);
            Assert.Contains("[focus watching:0]", Now(r));                                          // the last one watched is the first now
        }

        [Fact]
        public void WhenItEndsItIsNotThereAnyMore()
        {
            var r = Scenes.NewRig(Fonts, null);
            r.Platform.ImmediatePost = false;
            r.Services.Watching.Note(Half(0, 5000000));
            r.App.Start(); r.App.GoSection(Section.Movies); r.WaitCatalog();
            Press(r, UiKey.Ok);
            r.WaitFor(() => r.App.Current is PlayerScreen, "the player");
            Watch(r, 5400000); Watch(r, 5760000, PlayPhase.Ended);
            r.WaitFor(() => r.App.Current is MovieScreen, "the card");
            Press(r, UiKey.Back);
            Assert.Empty(r.Services.Watching.Items);
            Assert.IsType<CatalogScreen>(r.App.Current); Assert.Contains("rows=17", Now(r)); Assert.DoesNotContain("watching", Now(r));
        }

        [Fact]
        public void EachRowIsSlidOnItsOwnAndDownGoesToThePosterUnderneath()
        {
            var r = Loaded();
            Press(r, UiKey.Right, 9);
            Assert.Contains("[focus trending:9]", Now(r));                     // the last one that fits: two were slid out
            Press(r, UiKey.Down);
            Assert.Contains("[focus films:7]", Now(r));
            Press(r, UiKey.Up);
            Assert.Contains("[focus trending:9]", Now(r));
            Press(r, UiKey.Up);
            Assert.Contains("[focus search]", Now(r));
            Press(r, UiKey.Down);
            Assert.Contains("[focus trending:9]", Now(r));
            Press(r, UiKey.Left, 10);
            Assert.Contains("[menu 1]", Now(r));
        }

        [Fact]
        public void TheEndOfARowBringsItsNextPageUntilThereAreNoMore()
        {
            var r = Loaded();
            Press(r, UiKey.Down);
            for (int i = 0; i < 40; i++) { Press(r, UiKey.Right); Settle(r); }
            Assert.Contains("[focus films:35]", Now(r));                       // three pages of twelve
            Assert.Equal(new[] { "films 1", "films 2", "films 3", "films 4" }, Movies(r).Pages.Where(p => p.StartsWith("films ")).ToArray());
        }

        [Fact]
        public void TheRowsThatAreEmptyDisappearAndTheOnesThatFailAreSkippedAndTriedAgain()
        {
            var r = Loaded(null, m => m.BrokenRows.Add("films"));
            Assert.Contains(" failed", Now(r));
            Press(r, UiKey.Down);
            Assert.Contains("[focus series:0]", Now(r));
            r.Render(r.Now + 0.1).Dispose();
            Movies(r).BrokenRows.Clear();
            r.Advance(r.Now + 31); Settle(r);
            Assert.DoesNotContain(" failed", Now(r));
            Press(r, UiKey.Up);
            Assert.Contains("[focus films:0]", Now(r));
            for (int i = 0; i < 20; i++) { Press(r, UiKey.Down); Settle(r); }
            Assert.Contains("[focus archive:0]", Now(r));
            Assert.Contains("rows=16", Now(r));                                // one had nothing
        }

        [Fact]
        public void WithoutTheKeyThereAreOnlyTheFreeFilmsAndTheRestAppearsWhenItArrives()
        {
            var r = Loaded(null, m => m.HasInfo = false);
            Assert.Contains("[focus archive:0]", Now(r));
            Assert.Contains("rows=1 ", Now(r) + " ");
            Movies(r).HasInfo = true;
            r.WaitCatalog();
            Assert.Contains("rows=17", Now(r));
        }

        [Fact]
        public void ATitleOpensItsCardAndTheServersAreAskedThen()
        {
            var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var r = Loaded();
            Movies(r).Gate = gate.Task;
            Press(r, UiKey.Ok);
            Assert.IsType<MovieScreen>(r.App.Current);
            Assert.Contains("Movie La noche de los muertos vivientes", Now(r));
            r.Render(r.Now + 0.1).Dispose();                                   // the synopsis is there while they answer
            Assert.Contains("versions=-", Now(r));
            gate.SetResult(0);
            r.WaitFor(() => Now(r).Contains("versions=3"), "the versions");
            Press(r, UiKey.Ok);
            Assert.IsType<PlayerScreen>(r.App.Current);
            Press(r, UiKey.Back, 2);
            if (r.App.Current is MovieScreen) Press(r, UiKey.Back);
            Assert.Contains("[focus trending:0]", Now(r));                     // where it was
        }

        [Fact]
        public void AVersionCanBeWatchedWhileTheOthersAreStillComing()
        {
            var rest = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var r = Loaded(null, m => m.Rest = rest.Task);
            Press(r, UiKey.Ok);
            r.WaitFor(() => Now(r).Contains("versions=1"), "the first version");
            r.Render(r.Now + 0.1).Dispose();
            Press(r, UiKey.Ok);
            Assert.IsType<PlayerScreen>(r.App.Current);
            r.Render(r.Now + 0.1).Dispose();                                   // the picture of the film behind the title
            Press(r, UiKey.Back);
            if (r.App.Current is PlayerScreen) Press(r, UiKey.Back);
            Assert.Contains("versions=1", Now(r));                             // what there was is still there, and the search goes on
            rest.SetResult(0);
            r.WaitFor(() => Now(r).Contains("versions=3"), "the others");
        }

        [Fact]
        public void ATitleThatNobodyHasSaysSoAndCanBeLookedForAgain()
        {
            var r = Loaded(null, m => { m.Missing.Add(FakeMovies.Films[0].Title); m.Down.Add("Casa"); });
            Press(r, UiKey.Ok);
            r.WaitFor(() => Now(r).Contains("error="), "the answer");
            Assert.Contains("No está en ninguno de tus servidores · sin respuesta: Casa", Now(r));
            r.Render(r.Now + 0.1).Dispose();
            Movies(r).Missing.Clear();
            Press(r, UiKey.Ok);
            r.WaitFor(() => Now(r).Contains("versions=3"), "the versions");
        }

        [Fact]
        public void ASeriesHasSeasonsThatOpenAndEachEpisodeItsOwnCard()
        {
            var r = Loaded();
            r.OpenSeries();
            Press(r, UiKey.Down, 2);
            Assert.Contains("[focus episode:1:2]", Now(r));
            Press(r, UiKey.Ok);
            r.WaitFor(() => Now(r).Contains("versions=3"), "the versions of the episode");
            Press(r, UiKey.Ok);
            Assert.Equal(FakeMovies.Series[0].Title + " · T1 E2", ((PlayerScreen)r.App.Current).Context.Current.Name);
            Press(r, UiKey.Back, 2);
            while (!Now(r).Contains("seasons=")) Press(r, UiKey.Back);
            Assert.Contains("[focus episode:1:2]", Now(r));
            Press(r, UiKey.Up, 2); Press(r, UiKey.Ok);
            Assert.Contains("open=0", Now(r));                                 // OK again closes it
            Press(r, UiKey.Down);
            Assert.Contains("[focus season:2]", Now(r));
        }

        [Fact]
        public void WithAFingerTheRowsSlideAndAPosterOpens()
        {
            foreach (var device in new[] { Device.Phone, Device.TabletPortrait, Device.Tablet })
            {
                var r = Loaded(device);
                var t = Target(r, "trending:2");
                float x = CenterX(t), y = CenterY(t);
                r.Drag(x, y, x - 150, y, 0.3); r.Advance(r.Now + 1);
                Assert.True(CenterX(Target(r, "trending:2")) < x - 100, device.Name);
                Assert.Equal(CenterX(t), CenterX(Target(r, "films:2")), 1);     // the other rows stay
                TapOn(r, "trending:2");
                Assert.IsType<MovieScreen>(r.App.Current);
                TapOn(r, "back");
                Assert.IsType<CatalogScreen>(r.App.Current);
            }
        }
    }
}
