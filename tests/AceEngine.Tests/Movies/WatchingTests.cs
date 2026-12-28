using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AceEngine.App.Movies;
using AceEngine.App.Tv;
using Xunit;

namespace AceEngine.Tests.Movies
{
    /// <summary>What is half watched, and the subtitles that go with each sound.</summary>
    public sealed class WatchingTests : IDisposable
    {
        private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "watch-" + Guid.NewGuid().ToString("N"))).FullName;
        public void Dispose() { Directory.Delete(_dir, true); }

        private static WatchedTitle Film(string name, long position = 600000, string link = "magnet:?xt=urn:btih:00")
        {
            return new WatchedTitle
            {
                Title = new MovieTitle { Title = name, Year = 1968 }, Info = new MovieInfo { ImdbId = "tt" + name.Length, Title = name, Year = 1968, OriginalLanguage = "en", Rating = 7.8, Genres = new[] { "Terror" }, PosterPath = "/p.jpg" },
                Link = link, FilePath = "a/b.mkv", FileName = "b.mkv", Quality = "1080p", PositionMs = position, DurationMs = 5400000, Sound = "en", Spoken = "en"
            };
        }

        private static WatchedTitle Episode(int season, int episode, long position = 600000)
        {
            return new WatchedTitle
            {
                Title = new MovieTitle { Title = "Series", Season = season, Episode = episode }, Link = "magnet:?xt=urn:btih:01", PositionMs = position, DurationMs = 2400000,
                Info = new MovieInfo { ImdbId = "tt9", IsSeries = true, Title = "Series", Seasons = new[] { new KeyValuePair<int, int>(1, 2), new KeyValuePair<int, int>(2, 1) } }
            };
        }

        private static string Names(WatchingStore s) { return string.Join(",", s.Items.Select(w => w.Title.Title + (w.Title.Season.HasValue ? " " + w.Title.Season + "x" + w.Title.Episode : ""))); }

        [Fact]
        public void TheLastOneGoesFirstAndEachTitleOnlyOnce()
        {
            var s = new WatchingStore(null);
            s.Note(Film("One")); s.Note(Film("Three")); s.Note(Film("One", 900000));
            Assert.Equal("One,Three", Names(s)); Assert.Equal(900000, s.Items[0].PositionMs);
            s.Note(Film("Seven", 20000));                                                          // only a look at it
            Assert.Equal("One,Three", Names(s));
        }

        [Fact]
        public void ItIsAllThereWhenTheAppIsOpenedAgain()
        {
            new WatchingStore(_dir).Note(Film("One"));
            new WatchingStore(_dir).Note(Episode(1, 2));
            var s = new WatchingStore(_dir);
            Assert.Equal("Series 1x2,One", Names(s));
            var film = s.Items[1];
            Assert.Equal("magnet:?xt=urn:btih:00", film.Link); Assert.Equal("a/b.mkv", film.FilePath); Assert.Equal("b.mkv", film.FileName); Assert.Equal("1080p", film.Quality);
            Assert.Equal(600000, film.PositionMs); Assert.Equal(5400000, film.DurationMs); Assert.Equal("en", film.Sound); Assert.Equal("en", film.Spoken);
            Assert.Equal("en", film.Info.OriginalLanguage); Assert.Equal(7.8, film.Info.Rating); Assert.Equal("Terror", film.Info.Genres.Single()); Assert.Equal("/p.jpg", film.Info.PosterPath); Assert.Equal(1968, film.Title.Year);
            Assert.True(DateTime.UtcNow - film.SeenAt < TimeSpan.FromMinutes(1));
            Assert.Equal(2, s.Items[0].Info.Seasons.Length); Assert.True(s.Items[0].Info.IsSeries);
        }

        [Fact]
        public void AFilmThatEndsGoesAwayAndASeriesGoesOnToTheNextEpisode()
        {
            var s = new WatchingStore(_dir);
            s.Note(Film("One")); s.Note(Film("One"), true);
            Assert.Empty(s.Items);
            s.Note(Film("One")); s.Note(Film("One", 5300000));                                     // the credits
            Assert.Empty(s.Items);
            s.Note(Episode(1, 1), true);
            Assert.Equal("Series 1x2", Names(s)); Assert.Equal("", s.Items[0].Link); Assert.Equal(0, s.Items[0].PositionMs);
            s.Note(Episode(1, 2), true);
            Assert.Equal("Series 2x1", Names(new WatchingStore(_dir)));
            s.Note(Episode(2, 1), true);
            Assert.Empty(s.Items);
        }

        [Fact]
        public void ItKnowsWhereEachEpisodeWasLeft()
        {
            var s = new WatchingStore(null); var e = Episode(1, 2, 700000);
            s.Note(e);
            Assert.Equal(700000, s.PositionOf(e.Title, e.Info));
            Assert.Equal(0, s.PositionOf(Episode(1, 1).Title, e.Info)); Assert.Equal(0, s.PositionOf(Film("One").Title, Film("One").Info));
        }

        [Fact]
        public void ThereAreNotTooManyAndADamagedFileIsIgnored()
        {
            var s = new WatchingStore(null);
            for (int i = 1; i <= 30; i++) s.Note(Film(new string('a', i)));
            Assert.Equal(WatchingStore.Max, s.Items.Count);
            File.WriteAllText(Path.Combine(_dir, WatchingStore.FileName), "{\"titles\":[{\"title\":\"One\",\"position\":\"x\",\"card\":{\"seasons\":[[1],\"a\",[1,2]],\"rating\":\"b\"}},7,{},{\"title\":");
            Assert.Empty(new WatchingStore(_dir).Items);
            File.WriteAllText(Path.Combine(_dir, WatchingStore.FileName), "{\"titles\":[{\"title\":\"One\",\"position\":\"x\",\"card\":{\"seasons\":[[1],\"a\",[1,2]],\"rating\":\"b\"}},7,{}]}");
            Assert.Single(Assert.Single(new WatchingStore(_dir).Items).Info.Seasons);
        }

        // ---------------------------------------------------------------- the subtitles of each sound
        [Fact]
        public void AtFirstTheForeignSoundsHaveSpanishSubtitlesAndTheSpanishOneNone()
        {
            var s = new UserSettings();
            Assert.Equal("es", s.SubtitlesWith("en")); Assert.Equal("es", s.SubtitlesWith("ja")); Assert.Equal("", s.SubtitlesWith("es"));
        }

        [Fact]
        public void WhatWasLeftWithEachSoundIsKept()
        {
            var store = UserSettingsStore.InDirectory(_dir); var s = store.Load();
            s.SubtitleFor["en"] = "en"; s.SubtitleFor["fr"] = ""; s.SubtitleFor["es"] = "es";
            store.Save(s);
            s = UserSettingsStore.InDirectory(_dir).Load();
            Assert.Equal("en", s.SubtitlesWith("en")); Assert.Equal("", s.SubtitlesWith("fr")); Assert.Equal("es", s.SubtitlesWith("es")); Assert.Equal("es", s.SubtitlesWith("it"));
        }

        [Fact]
        public void WhatIsNotALanguageIsNotTaken()
        {
            string path = Directory.GetFiles(_dir).FirstOrDefault();
            UserSettingsStore.InDirectory(_dir).Save(new UserSettings());
            path = Directory.GetFiles(_dir).Single();
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"es\": \"\"", "\"es\": \"../x\", \"EN\": \"es\", \"it\": 7").Replace("\"es\":\"\"", "\"es\":\"../x\",\"EN\":\"es\",\"it\":7"));
            Assert.Contains("../x", File.ReadAllText(path));
            var s = UserSettingsStore.InDirectory(_dir).Load();
            Assert.Equal("", s.SubtitlesWith("es")); Assert.False(s.SubtitleFor.ContainsKey("EN")); Assert.False(s.SubtitleFor.ContainsKey("it"));
        }
    }
}
