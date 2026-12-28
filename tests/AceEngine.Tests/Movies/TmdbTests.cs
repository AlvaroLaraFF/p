using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using AceEngine.App.Movies;
using Xunit;

namespace AceEngine.Tests.Movies
{
    public class TmdbTests
    {
        private const string Key = "00000000000000000000000000000000", Token = "header0000.payload0000.firma0000";
        private const string Night = "{\"id\":10331,\"title\":\"La noche de los muertos vivientes\",\"original_title\":\"Night of the Living Dead\",\"release_date\":\"1968-10-04\","
            + "\"overview\":\"Sinopsis\",\"poster_path\":\"/a1.jpg\",\"backdrop_path\":\"/../x.jpg\",\"vote_average\":7.6}";

        private sealed class Stub : HttpMessageHandler
        {
            public readonly List<HttpRequestMessage> Seen = new List<HttpRequestMessage>();
            public Func<Uri, HttpResponseMessage> Reply;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) { lock (Seen) Seen.Add(r); return Task.FromResult(Reply(r.RequestUri)); }
        }

        private static HttpResponseMessage Ok(string text) { return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) }; }
        private static Stub Results(params string[] items) { return new Stub { Reply = u => Ok("{\"results\":[" + string.Join(",", items) + "]}") }; }
        private static TmdbClient Client(Stub s, string key = Key) { return new TmdbClient(key, new HttpClient(s)); }

        [Fact]
        public async Task CardOfATitle()
        {
            var s = Results("null", "{\"id\":0,\"title\":\"x\"}", Night);
            var c = Client(s);
            var m = await c.FindAsync("Night of the living dead (1968)", 1968, false, CancellationToken.None);
            Assert.Equal("La noche de los muertos vivientes", m.Title);
            Assert.Equal(1968, m.Year);
            Assert.Equal("Sinopsis", m.Overview);
            Assert.Equal("/a1.jpg", m.PosterPath);
            Assert.Equal("", m.BackdropPath);                                              // a path that is not a plain name is not used
            Assert.Equal(7.6, m.Rating);
            Assert.Equal("https://api.themoviedb.org/3/search/movie?include_adult=false&query=Night%20of%20the%20living%20dead&year=1968&language=es-ES&api_key=" + Key, s.Seen.Single().RequestUri.AbsoluteUri);
            await c.FindAsync("night of the living dead", 1968, false, CancellationToken.None);
            Assert.Single(s.Seen);                                                         // remembered
        }

        [Theory]
        [InlineData("La noche de los muertos vivientes", null, true)]
        [InlineData("Night of the Living Dead", 1969, true)]
        [InlineData("Night of the Living Dead", 1990, false)]                              // the remake: not that poster
        [InlineData("Night of the Living Dead 30th anniversary", 1968, true)]
        [InlineData("Night of the Living Dead 30th anniversary", null, false)]
        [InlineData("Night", 1968, true)]
        [InlineData("Nightmare", 1968, false)]
        public async Task OnlyWhenItIsSurelyTheSame(string title, int? year, bool expected)
        {
            Assert.Equal(expected, await Client(Results(Night)).FindAsync(title, year, false, CancellationToken.None) != null);
        }

        [Fact]
        public async Task TheTokenOnlyGoesToTheApi()
        {
            var s = new Stub { Reply = u => u.Host == "api.themoviedb.org" ? Ok("{\"id\":5,\"name\":\"Serie\",\"runtime\":95,\"genres\":[{\"name\":\"Terror\"},{},7]}") : Ok("jpeg") };
            var c = Client(s, Token);
            var m = await c.GetDetailsAsync(new MovieInfo { Id = 5, IsSeries = true }, CancellationToken.None);
            Assert.Equal(95, m.RuntimeMinutes);
            Assert.Equal(new[] { "Terror" }, m.Genres);
            Assert.Equal("jpeg", Encoding.UTF8.GetString(await c.GetImageAsync("/a1.jpg", "w342", CancellationToken.None)));
            Assert.Equal("https://api.themoviedb.org/3/tv/5?append_to_response=watch/providers&language=es-ES", s.Seen[0].RequestUri.AbsoluteUri);
            Assert.Equal("Bearer " + Token, s.Seen[0].Headers.Authorization.ToString());
            Assert.Equal("https://image.tmdb.org/t/p/w342/a1.jpg", s.Seen[1].RequestUri.AbsoluteUri);
            Assert.Null(s.Seen[1].Headers.Authorization);
            foreach (var bad in new[] { "/../x.jpg", "//evil.example/x.jpg", "x.jpg", "/a?b", "", null })
                await Assert.ThrowsAsync<ArgumentException>(() => c.GetImageAsync(bad, "w342", CancellationToken.None));
        }

        [Fact]
        public void TheKeyIsNotLogged()
        {
            var c = AppConfig.Parse("{\"tmdbKey\":\" " + Token + " \"}");
            Assert.Equal(Token, c.TmdbKey);
            Assert.NotNull(TmdbClient.FromConfig(c));
            Assert.DoesNotContain("0000", c.ToJson());
            Assert.Null(TmdbClient.FromConfig(AppConfig.Parse(c.ToJson())));               // the mask is not a key
            foreach (var bad in new[] { "short", "<API_KEY_OF_THE_USER>", "0000000000000000&x=1" }) Assert.Equal("", AppConfig.Parse("{\"tmdbKey\":\"" + bad + "\"}").TmdbKey);
        }

        // ---------- The service of the interface ----------

        private sealed class Titles : IMovieSource
        {
            public readonly List<string> Asked = new List<string>();
            public string Name { get { return "casa"; } }
            public Task<IReadOnlyList<MovieItem>> SearchAsync(MovieQuery q, int max, CancellationToken ct)
            {
                lock (Asked) Asked.Add(q.Title + "|" + q.Year + "|" + q.Season + "|" + q.Episode);
                return Task.FromResult<IReadOnlyList<MovieItem>>(new[] { new MovieItem { Title = q.Title, Releases = new MovieRelease[0] }, new MovieItem { Title = "Otra", Releases = new MovieRelease[0] } });
            }
            public Task<IReadOnlyList<MovieRelease>> GetReleasesAsync(MovieItem i, CancellationToken ct) { return Task.FromResult(i.Releases); }
        }

        [Fact]
        public async Task ASpanishTitleAlsoFindsTheOriginalOne()
        {
            var src = new Titles();
            var service = new MovieService(new MovieSearch(new[] { src }), Client(Results(Night)));
            var r = await service.SearchAsync("la noche de los muertos vivientes", CancellationToken.None);
            Assert.Equal(new[] { "la noche de los muertos vivientes", "Otra", "Night of the Living Dead" }, r.Titles.Select(t => t.Title));
            Assert.Equal(new[] { "la noche de los muertos vivientes|||", "Night of the Living Dead|||" }, src.Asked);
        }

        [Fact]
        public async Task WithoutKeyOrWithTmdbDownItSearchesTheSame()
        {
            var failing = new Stub { Reply = u => new HttpResponseMessage(HttpStatusCode.Unauthorized) };
            foreach (var tmdb in new[] { null, Client(failing) })
            {
                var service = new MovieService(new MovieSearch(new[] { new Titles() }), tmdb);
                Assert.Equal(tmdb != null, service.HasInfo);
                var r = await service.SearchAsync("Sintel", CancellationToken.None);
                Assert.Equal(2, r.Titles.Count);
                Assert.Null(await service.GetInfoAsync(r.Titles[0], CancellationToken.None));
                Assert.Null(await service.GetImageAsync("/a.jpg", MovieImage.Poster, CancellationToken.None));
                var info = new MovieInfo { Id = 3 };
                Assert.Same(info, await service.GetDetailsAsync(info, CancellationToken.None));
            }
        }

        [Theory]
        [InlineData("Serie buena 1x02", "Serie buena", null, 1, 2)]
        [InlineData("Serie S01E10", "Serie", null, 1, 10)]
        [InlineData("Nosferatu (1922)", "Nosferatu", 1922, null, null)]
        [InlineData("2001", "2001", null, null, null)]
        [InlineData("1x02", "1x02", null, null, null)]
        [InlineData("  ", "", null, null, null)]
        public void WhatTheUserTypes(string text, string title, int? year, int? season, int? episode)
        {
            var q = MovieService.ParseQuery(text);
            Assert.Equal(title, q.Title); Assert.Equal(year, q.Year); Assert.Equal(season, q.Season); Assert.Equal(episode, q.Episode);
        }

        // ---------------------------------------------------------------- the catalogue
        private const string Providers = "{\"results\":[{\"provider_id\":8,\"provider_name\":\"Netflix\"},{\"provider_id\":2,\"provider_name\":\"Apple TV\"},{\"provider_id\":350,\"provider_name\":\"Apple TV+\"},"
            + "{\"provider_id\":1796,\"provider_name\":\"Netflix basic with Ads\"},{\"provider_id\":7,\"provider_name\":\"Desconocida\"},null,"
            + "{\"provider_id\":9,\"provider_name\":\"Amazon Prime Video\",\"display_priorities\":{\"US\":1}},{\"provider_id\":119,\"provider_name\":\"Amazon Prime Video\",\"display_priorities\":{\"ES\":1}}]}";
        private static string Item(int id, string name, string more = "") { return "{\"id\":" + id + ",\"title\":\"" + name + "\",\"name\":\"" + name + "\",\"poster_path\":\"/p" + id + ".jpg\"" + more + "}"; }
        private static string List(params string[] items) { return "{\"results\":[" + string.Join(",", items) + "]}"; }

        [Fact]
        public async Task TheCatalogueHasARowForEachPlatformOfTheCountry()
        {
            var s = new Stub { Reply = u => Ok(u.AbsolutePath.Contains("providers") ? Providers : u.AbsolutePath.EndsWith("discover/tv") ? List(Item(1, "Serie")) : List(Item(1, "Uno"), Item(2, "Dos"), "{\"id\":3,\"title\":\"Sin cartel\"}")) };
            var service = new MovieService(new MovieSearch(new IMovieSource[0]), Client(s));
            var rows = await service.GetCatalogAsync(CancellationToken.None);
            Assert.Equal(new[] { "Netflix", "Prime Video", "Apple TV" }, rows.Where(r => r.Id.StartsWith("platform:")).Select(r => r.Title));
            Assert.Contains(rows, r => r.Id == "platform:119");                              // Spain's, not another country's
            Assert.Contains(rows, r => r.Id == "platform:350");                              // the subscription, not the shop
            Assert.Equal("trending", rows[0].Id);
            var page = await service.GetCatalogPageAsync(rows.First(r => r.Id == "platform:8"), 2, CancellationToken.None);
            Assert.Equal(new[] { "Uno", "Serie", "Dos" }, page.Select(i => i.Info.Title));   // films and series in turn, and nothing without a poster
            Assert.Equal(new[] { false, true, false }, page.Select(i => i.Info.IsSeries));
            var asked = s.Seen.Select(r => r.RequestUri.PathAndQuery).First(p => p.Contains("discover/movie"));
            foreach (var part in new[] { "watch_region=ES", "with_watch_providers=8", "with_watch_monetization_types=flatrate", "page=2", "language=es-ES" }) Assert.Contains(part, asked);
            int before = s.Seen.Count;
            await service.GetCatalogPageAsync(rows.First(r => r.Id == "platform:8"), 2, CancellationToken.None);
            Assert.Equal(before, s.Seen.Count);                                              // remembered
        }

        [Fact]
        public async Task TheTrendingRowMixesFilmsAndSeriesWithoutPeople()
        {
            var s = Results(Item(1, "Peli", ",\"media_type\":\"movie\""), Item(2, "Alguien", ",\"media_type\":\"person\""), Item(3, "Serie", ",\"media_type\":\"tv\""));
            var service = new MovieService(new MovieSearch(new IMovieSource[0]), Client(s));
            var rows = await service.GetCatalogAsync(CancellationToken.None);
            var page = await service.GetCatalogPageAsync(rows[0], 1, CancellationToken.None);
            Assert.Equal(new[] { "Peli:False", "Serie:True" }, page.Select(i => i.Info.Title + ":" + i.Info.IsSeries));
        }

        [Fact]
        public async Task WithoutPlatformsTheRestOfTheCatalogueIsThereAndAPageThatFailsIsAnError()
        {
            var s = new Stub { Reply = u => new HttpResponseMessage(HttpStatusCode.InternalServerError) };
            var service = new MovieService(new MovieSearch(new IMovieSource[0]), Client(s));
            var rows = await service.GetCatalogAsync(CancellationToken.None);
            Assert.True(rows.Count > 5);
            Assert.DoesNotContain(rows, r => r.Id.StartsWith("platform:"));
            await Assert.ThrowsAnyAsync<Exception>(() => service.GetCatalogPageAsync(rows[0], 1, CancellationToken.None));
        }

        [Fact]
        public async Task TheCardOfASeriesHasItsSeasonsAndItsPlatforms()
        {
            var s = new Stub { Reply = u => Ok(u.AbsolutePath.EndsWith("/season/2")
                ? "{\"episodes\":[{\"episode_number\":1,\"name\":\"Piloto\",\"runtime\":44,\"overview\":\"Empieza\"},{\"name\":\"sin número\"},7]}"
                : "{\"id\":5,\"name\":\"Serie\",\"seasons\":[{\"season_number\":0,\"episode_count\":9},{\"season_number\":1,\"episode_count\":8},{\"season_number\":2,\"episode_count\":6}],"
                    + "\"watch/providers\":{\"results\":{\"ES\":{\"flatrate\":[{\"provider_name\":\"Netflix\"}]},\"US\":{\"flatrate\":[{\"provider_name\":\"Otra\"}]}}}}") };
            var c = Client(s);
            var m = await c.GetDetailsAsync(new MovieInfo { Id = 5, IsSeries = true }, CancellationToken.None);
            Assert.Equal(new[] { "1:8", "2:6" }, m.Seasons.Select(x => x.Key + ":" + x.Value));
            Assert.Equal(new[] { "Netflix" }, m.Platforms);
            var e = Assert.Single(await c.GetEpisodesAsync(m, 2, CancellationToken.None));
            Assert.Equal("2x1 Piloto 44 Empieza", e.Season + "x" + e.Number + " " + e.Title + " " + e.RuntimeMinutes + " " + e.Overview);
        }

        /// <summary>A server with some titles: it answers with those whose name contains what is asked.</summary>
        private sealed class Shelf : IMovieSource
        {
            public readonly List<MovieItem> Items = new List<MovieItem>();
            public readonly List<string> Asked = new List<string>();
            public bool Broken;
            public string Name { get; set; } = "Estante";
            public Task<IReadOnlyList<MovieItem>> SearchAsync(MovieQuery q, int max, CancellationToken ct)
            {
                lock (Asked) Asked.Add(q.Title);
                if (Broken) throw new InvalidOperationException("roto");
                return Task.FromResult<IReadOnlyList<MovieItem>>(Items.Where(i => i.Title.IndexOf(q.Title, StringComparison.OrdinalIgnoreCase) >= 0 && i.Season == q.Season && i.Episode == q.Episode).ToList());
            }
            public Task<IReadOnlyList<MovieRelease>> GetReleasesAsync(MovieItem item, CancellationToken ct) { return Task.FromResult(item.Releases); }
            public Shelf With(string title, int? year, string hash, int? season = null, int? episode = null)
            {
                Items.Add(new MovieItem { Id = title + year + season + episode, Title = title, Year = year, Season = season, Episode = episode, Releases = new[] { new MovieRelease { Link = "magnet:?xt=urn:btih:" + hash.PadLeft(40, '0'), Source = Name, Quality = "1080p" } } });
                return this;
            }
        }

        [Fact]
        public async Task ATitleOfTheCatalogueIsLookedForUnderItsTwoNamesInAllTheServers()
        {
            var a = new Shelf { Name = "a" }.With("La noche", 1968, "1").With("La noche", 1990, "2").With("La noche del cazador", 1968, "3");
            var b = new Shelf { Name = "b" }.With("The Night", 1969, "4").With("The Night", null, "5");
            var down = new Shelf { Name = "c", Broken = true };
            var service = new MovieService(new MovieSearch(new[] { a, b, down }), null);
            var res = await service.LocateAsync(new MovieInfo { Id = 1, Title = "La noche", OriginalTitle = "The Night", Year = 1968 }, null, null, CancellationToken.None);
            var title = Assert.Single(res.Titles);
            Assert.Equal(new[] { "a", "b" }, title.Sources);
            Assert.Equal(new[] { "a:", "b:", "c:roto" }, res.Sources.Select(s => s.Name + ":" + s.Error));
            var releases = await service.GetReleasesAsync(title, CancellationToken.None);
            Assert.Equal(new[] { '1', '4', '5' }, releases.Select(r => r.Link.Last()).OrderBy(c => c));      // neither the remake nor another title
            Assert.Equal(2, a.Asked.Count);
            Assert.Empty((await service.LocateAsync(new MovieInfo { Id = 2, Title = "Nadie", Year = 2000 }, null, null, CancellationToken.None)).Titles);
        }

        [Fact]
        public async Task AnEpisodeIsLookedForWithItsSeasonAndNumber()
        {
            var a = new Shelf().With("Serie", null, "1", 1, 2).With("Serie", null, "2", 1, 3).With("Serie", 2020, "3");
            var service = new MovieService(new MovieSearch(new[] { a }), null);
            var title = Assert.Single((await service.LocateAsync(new MovieInfo { Id = 1, IsSeries = true, Title = "Serie", OriginalTitle = "Serie", Year = 2015 }, 1, 2, CancellationToken.None)).Titles);
            Assert.Equal('1', Assert.Single(await service.GetReleasesAsync(title, CancellationToken.None)).Link.Last());
            Assert.Single(a.Asked);                                                          // the same name twice is one question
        }

        [Fact]
        public async Task TheArchiveIsARowThatNeedsNoKeyAndItsTitlesAreAlreadyFound()
        {
            var s = new Stub { Reply = u => u.AbsolutePath.StartsWith("/services/img/") ? Ok("jpeg") : Ok("{\"response\":{\"docs\":[{\"identifier\":\"nosferatu\",\"title\":\"Nosferatu\",\"year\":1922}]}}") };
            var service = new MovieService(new MovieSearch(new[] { new ArchiveMovieSource(new HttpClient(s)) }), null);
            var row = Assert.Single(await service.GetCatalogAsync(CancellationToken.None));
            var item = Assert.Single(await service.GetCatalogPageAsync(row, 2, CancellationToken.None));
            Assert.Contains("&page=2", s.Seen[0].RequestUri.Query);
            Assert.Contains("licenseurl", s.Seen[0].RequestUri.Query);                       // only the ones with a free licence
            Assert.Equal(new[] { "Internet Archive" }, item.Found.Sources);
            Assert.Equal("Nosferatu", item.Info.Title);
            Assert.Same(item.Info, await service.GetDetailsAsync(item.Info, CancellationToken.None));
            Assert.Equal("jpeg", Encoding.UTF8.GetString(await service.GetImageAsync(item.Info.PosterPath, MovieImage.Poster, CancellationToken.None)));
            Assert.Equal("/services/img/nosferatu", s.Seen.Last().RequestUri.AbsolutePath);
            Assert.Null(await service.GetImageAsync("archive:../x", MovieImage.Poster, CancellationToken.None));
        }
    }
}
