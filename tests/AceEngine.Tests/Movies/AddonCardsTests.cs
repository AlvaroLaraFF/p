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
    /// <summary>The cards that need no key: public add-ons of Stremio, asked one after another.</summary>
    public class AddonCardsTests
    {
        private const string First = "tmdb.elfhosted.com", Second = "tmdb.watcher6.de5.net", Spain = "tmdb-streaming-services.orkestr.run", Cinemeta = "v3-cinemeta.strem.io";

        private sealed class Net : HttpMessageHandler
        {
            public readonly List<Uri> Seen = new List<Uri>();
            /// <summary>What an address answers; null = 404.</summary>
            public Func<Uri, string> Reply = u => null;
            /// <summary>The hosts that never answer.</summary>
            public readonly HashSet<string> Asleep = new HashSet<string>();
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
            {
                lock (Seen) Seen.Add(r.RequestUri);
                if (Asleep.Contains(r.RequestUri.Host)) await Task.Delay(Timeout.Infinite, ct);
                var text = Reply(r.RequestUri);
                return text == null ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) };
            }
            public string[] Hosts { get { lock (Seen) return Seen.Select(u => u.Host).ToArray(); } }
        }

        private static AddonCards Cards(Net n, int patienceMs = 20000) { return new AddonCards(new HttpClient(n), TimeSpan.FromMilliseconds(patienceMs)); }
        private static string Item(string id, string name, string more = "") { return "{\"id\":\"" + id + "\",\"name\":\"" + name + "\",\"poster\":\"https://image.tmdb.org/t/p/w500/p.jpg\"" + more + "}"; }
        private static string List(params string[] items) { return "{\"metas\":[" + string.Join(",", items) + "]}"; }
        private static string Card(string id, string name, string more = "") { return "{\"meta\":" + Item(id, name, more) + "}"; }
        private static string[] Titles(IEnumerable<MovieInfo> l) { return l.Select(m => m.Title).ToArray(); }

        [Fact]
        public async Task ThereIsACatalogueWithoutAnyKey()
        {
            var service = MovieService.FromConfig(AppConfig.Parse("{\"movieArchive\":false}"));
            Assert.True(service.HasInfo);
            Assert.Contains("TMDB", service.InfoNotice); Assert.Contains("JustWatch", service.InfoNotice);
            var rows = await service.GetCatalogAsync(CancellationToken.None);
            Assert.Equal("trending", rows[0].Id);
            foreach (var name in new[] { "Netflix", "Prime Video", "Disney+", "HBO Max", "Apple TV", "Movistar Plus+", "SkyShowtime", "Filmin", "Terror" }) Assert.Contains(rows, r => r.Title == name);
            Assert.Equal(rows.Count, rows.Select(r => r.Id).Distinct().Count());
        }

        [Fact]
        public async Task ARowOfAPlatformAlternatesFilmsAndSeriesOfSpain()
        {
            var n = new Net { Reply = u => u.Host != Spain ? null : u.AbsolutePath.Contains("/series/") ? List(Item("tt0000022", "Serie", ",\"year\":2020"))
                : List(Item("tt0000011", "Uno", ",\"year\":2026,\"imdbRating\":\"7.5\",\"description\":\"Sinopsis\""), "{\"id\":\"tt0000012\",\"name\":\"Sin cartel\"}", "null", Item("nada", "Sin número"), Item("tt0000013", "Dos")) };
            var c = Cards(n);
            var row = (await c.RowsAsync(CancellationToken.None)).Single(r => r.Title == "Netflix");
            var page = await c.PageAsync(row, 2, CancellationToken.None);
            Assert.Equal(new[] { "Uno", "Serie", "Dos" }, Titles(page));
            Assert.Equal("tt0000011 2026 7.5 Sinopsis /p.jpg False", page[0].ImdbId + " " + page[0].Year + " " + page[0].Rating.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + page[0].Overview + " " + page[0].PosterPath + " " + page[0].IsSeries);
            Assert.True(page[1].IsSeries);
            Assert.All(page, m => Assert.Equal(new[] { "Netflix" }, m.Platforms));
            Assert.Contains("/api/stremio/catalog/movie/netflix-movies/skip=20.json", n.Seen.Select(u => u.AbsolutePath));
            int before = n.Seen.Count;
            await c.PageAsync(row, 2, CancellationToken.None);
            Assert.Equal(before, n.Seen.Count);                                              // remembered
        }

        [Fact]
        public async Task ACopyThatFailsIsReplacedByTheNextOneWhichIsThenAskedFirst()
        {
            // the add-on says that it has failed with a title, not with an error
            var n = new Net { Reply = u => u.Host == First ? List(Item("tmdb:no-content", "Error Loading Content")) : u.Host == Second ? List(Item("tmdb:7", "Siete")) : null };
            var c = Cards(n);
            Assert.Equal(7, (await c.SearchAsync("siete", null, false, CancellationToken.None)).Single().Id);
            Assert.Equal(new[] { First, Second }, n.Hosts);
            await c.SearchAsync("otra", null, false, CancellationToken.None);
            Assert.Equal(new[] { First, Second, Second }, n.Hosts);
        }

        [Fact]
        public async Task ACopyThatIsSlowDoesNotMakeAnybodyWait()
        {
            var n = new Net { Reply = u => u.Host == Second ? List(Item("tmdb:7", "Siete")) : null };
            n.Asleep.Add(First);
            Assert.Single(await Cards(n, 30).SearchAsync("siete", null, false, CancellationToken.None));
        }

        [Fact]
        public async Task IfNobodyAnswersItIsAnErrorAndNothingFoundIsNot()
        {
            var n = new Net();
            await Assert.ThrowsAnyAsync<Exception>(() => Cards(n).SearchAsync("siete", null, false, CancellationToken.None));
            Assert.Equal(4, n.Seen.Count);                                                   // the three copies and the last resort
            n.Reply = u => List();
            Assert.Empty(await Cards(n).SearchAsync("siete", null, false, CancellationToken.None));
            Assert.Empty(await Cards(n).SearchAsync("  ", null, false, CancellationToken.None));
            using (var cts = new CancellationTokenSource())
            {
                n.Asleep.Add(First);
                var t = Cards(n).SearchAsync("siete", null, false, cts.Token);
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t);
            }
        }

        [Fact]
        public async Task TheTextOfTheSearchIsEscaped()
        {
            var n = new Net { Reply = u => List() };
            await Cards(n).SearchAsync("¿qué? a/b&c+d (1999)", null, true, CancellationToken.None);
            Assert.EndsWith("/catalog/series/tmdb.search/search=%C2%BFqu%C3%A9%3F%20a%2Fb%26c%2Bd.json", n.Seen.Single().AbsoluteUri);
            Assert.Contains("/%7B%22language%22%3A%22es-ES%22%7D/", n.Seen.Single().AbsoluteUri);
        }

        /// <summary>A film with its Spanish name in the copies of TMDB and the English one in Cinemeta.</summary>
        private static Net Night()
        {
            return new Net { Reply = u => u.Host == Cinemeta ? (u.AbsolutePath == "/meta/movie/tt0063350.json" ? Card("tt0063350", "Night of the Living Dead") : null)
                : u.AbsolutePath.Contains("/search=") ? List(Item("tmdb:10331", "La noche de los muertos vivientes", ",\"releaseInfo\":\"1968\""))
                : u.AbsolutePath.EndsWith("/meta/movie/tmdb:10331.json") ? Card("tmdb:10331", "La noche de los muertos vivientes", ",\"imdb_id\":\"tt0063350\",\"runtime\":\"1h36min\",\"genres\":[\"Terror\",\"Kids\"]") : null };
        }

        [Fact]
        public async Task AFilmIsKnownByItsSpanishAndItsEnglishName()
        {
            var c = Cards(Night());
            Assert.Equal(10331, (await c.FindAsync("La noche de los muertos vivientes", null, false, CancellationToken.None)).Id);
            Assert.Equal(10331, (await c.FindAsync("Night of the living dead", 1969, false, CancellationToken.None)).Id);
            Assert.Null(await c.FindAsync("Night of the living dead", 1990, false, CancellationToken.None));       // the remake
            Assert.Null(await c.FindAsync("Otra", 1968, false, CancellationToken.None));
        }

        private sealed class Shelf : IMovieSource
        {
            public readonly List<string> Asked = new List<string>();
            public bool Portuguese;
            public string Name { get { return "casa"; } }
            public Task<IReadOnlyList<MovieItem>> SearchAsync(MovieQuery q, int max, CancellationToken ct)
            {
                lock (Asked) Asked.Add(q.Title);
                return Task.FromResult<IReadOnlyList<MovieItem>>(q.Title.StartsWith(Portuguese ? "A Noite" : "Night") ? new[] { new MovieItem { Id = "1", Title = q.Title, Year = 1968, Releases = new MovieRelease[0] } } : new MovieItem[0]);
            }
            public Task<IReadOnlyList<MovieRelease>> GetReleasesAsync(MovieItem i, CancellationToken ct) { return Task.FromResult(i.Releases); }
        }

        [Fact]
        public async Task TheServersAreAskedForBothNames()
        {
            var shelf = new Shelf();
            var service = new MovieService(new MovieSearch(new[] { shelf }), Cards(Night()));
            var info = Assert.Single(await service.SearchCatalogAsync("la noche de los muertos vivientes", CancellationToken.None), i => !i.IsSeries);
            var found = await service.LocateAsync(info, null, null, CancellationToken.None);
            Assert.Equal("La noche de los muertos vivientes", Assert.Single(found.Titles).Title);
            Assert.Equal(new[] { "La noche de los muertos vivientes", "Night of the Living Dead" }, shelf.Asked.OrderBy(t => t));
        }

        [Fact]
        public async Task TheServersAreAlsoAskedForItsNameInOtherLanguagesAndOneThatFailsIsLeftOut()
        {
            var n = Night(); var spanish = n.Reply;
            n.Reply = u => u.AbsoluteUri.Contains("pt-BR") ? Card("tmdb:10331", "A Noite dos Mortos-Vivos") : u.AbsoluteUri.Contains("en-US") ? null : spanish(u);
            var shelf = new Shelf { Portuguese = true };
            var service = new MovieService(new MovieSearch(new[] { shelf }), Cards(n));
            var found = await service.LocateAsync(new MovieInfo { Id = 10331, Title = "La noche de los muertos vivientes", Year = 1968 }, null, null, CancellationToken.None);
            Assert.Equal(new[] { "A Noite dos Mortos-Vivos", "La noche de los muertos vivientes", "Night of the Living Dead" }, shelf.Asked.OrderBy(t => t, StringComparer.Ordinal));      // the Mexican one is the Spanish one
            Assert.Equal("La noche de los muertos vivientes", Assert.Single(found.Titles).Title);
        }

        [Fact]
        public async Task TheNearestNameGoesFirst()
        {
            var n = new Net { Reply = u => u.AbsolutePath.Contains("/series/") ? List(Item("tmdb:3", "Dune: La profecía", ",\"releaseInfo\":\"2024-\"")) : List(Item("tmdb:1", "Dune: Parte dos", ",\"releaseInfo\":\"2024\""), Item("tmdb:2", "Dune", ",\"releaseInfo\":\"1984\""), Item("tmdb:4", "Dune", ",\"releaseInfo\":\"2021\"")) };
            var service = new MovieService(new MovieSearch(new IMovieSource[0]), Cards(n));
            Assert.Equal(new long[] { 2, 4, 1, 3 }, (await service.SearchCatalogAsync("dune", CancellationToken.None)).Select(i => i.Id));
            Assert.Equal(4, (await service.SearchCatalogAsync("dune (2021)", CancellationToken.None))[0].Id);
            Assert.Equal(new long[] { 3 }, (await service.SearchCatalogAsync("dune 1x02", CancellationToken.None)).Select(i => i.Id));       // only series have episodes
        }

        [Fact]
        public async Task TheCardOfASeriesHasTheEpisodesThatHaveBeenBroadcast()
        {
            var more = ",\"imdb_id\":\"tt0000005\",\"runtime\":\"42min\",\"releaseInfo\":\"2019-\",\"genres\":[\"Sci-Fi & Fantasy\",\"Drama\"],\"background\":\"https://image.tmdb.org/t/p/original/b.jpg\",\"videos\":["
                + "{\"season\":0,\"episode\":1,\"name\":\"Extra\"},{\"season\":2,\"episode\":1,\"name\":\"Vuelta\"},{\"season\":1,\"episode\":2,\"name\":\"Segundo\"},7,{\"season\":1,\"number\":1,\"name\":\"Piloto\",\"overview\":\"Empieza\","
                + "\"released\":\"2019-01-01T00:00:00.000Z\",\"runtime\":\"44min\"},{\"season\":2,\"episode\":2,\"name\":\"Futuro\",\"released\":\"2999-01-01T00:00:00.000Z\"}]";
            var n = new Net { Reply = u => u.AbsolutePath.EndsWith("/meta/series/tmdb:5.json") ? Card("tmdb:5", "Serie", more) : null };
            var c = Cards(n);
            var known = new MovieInfo { Id = 5, IsSeries = true, Title = "Serie", Platforms = new[] { "Filmin" } };
            var m = await c.GetDetailsAsync(known, CancellationToken.None);
            Assert.Equal("1:2 2:1", string.Join(" ", m.Seasons.Select(s => s.Key + ":" + s.Value)));
            Assert.Equal(new[] { "Ciencia ficción y fantasía", "Drama" }, m.Genres);
            Assert.Equal("42 tt0000005 /b.jpg Filmin 2019", m.RuntimeMinutes + " " + m.ImdbId + " " + m.BackdropPath + " " + m.Platforms.Single() + " " + m.Year);
            var e = await c.GetEpisodesAsync(m, 1, CancellationToken.None);
            Assert.Equal(new[] { "1 Piloto 44 Empieza", "2 Segundo 0 " }, e.Select(x => x.Number + " " + x.Title + " " + x.RuntimeMinutes + " " + x.Overview));
        }

        [Fact]
        public async Task TheLastResortIsInEnglishAndDoesNotReplaceWhatWasKnown()
        {
            var n = new Net { Reply = u => u.Host == Cinemeta ? Card("tt0111161", "The Shawshank Redemption", ",\"description\":\"In English\",\"runtime\":\"142 min\",\"background\":\"https://images.metahub.space/background/medium/tt0111161/img\"") : null };
            var known = new MovieInfo { Id = 278, ImdbId = "tt0111161", Title = "Cadena perpetua", Overview = "En español", PosterPath = "/p.jpg" };
            var m = await Cards(n).GetDetailsAsync(known, CancellationToken.None);
            Assert.Equal("278 Cadena perpetua|En español|142|/p.jpg|imdb:tt0111161", m.Id + " " + m.Title + "|" + m.Overview + "|" + m.RuntimeMinutes + "|" + m.PosterPath + "|" + m.BackdropPath);
        }

        [Fact]
        public async Task ATitleInAnotherAlphabetIsShownWithItsEnglishNameOrNotAtAll()
        {
            var n = new Net { Reply = u => u.Host == Cinemeta ? (u.AbsolutePath.EndsWith("tt0000001.json") ? Card("tt0000001", "King") : null)
                : u.AbsolutePath.Contains("/meta/") ? null : List(Item("tmdb:1", "किंग", ",\"imdb_id\":\"tt0000001\""), Item("tmdb:2", "Eşref Łódź"), Item("tmdb:3", "Ж", ",\"imdb_id\":\"tt0000003\"")) };
            Assert.Equal(new[] { "King", "Esref Lódz" }, Titles(await Cards(n).SearchAsync("king", null, false, CancellationToken.None)));
        }

        [Fact]
        public async Task PicturesOnlyComeFromTheTwoKnownPlaces()
        {
            var n = new Net { Reply = u => u.AbsolutePath.Contains("/catalog/") ? List(Item("tmdb:1", "Uno").Replace("https://image.tmdb.org/t/p/w500/p.jpg", "https://evil.example/t/p/w500/p.jpg")) : "jpeg" };
            var c = Cards(n);
            Assert.Equal("", (await c.SearchAsync("uno", null, false, CancellationToken.None)).Single().PosterPath);
            Assert.Equal("jpeg", Encoding.UTF8.GetString(await c.GetImageAsync("/p.jpg", MovieImage.Poster, CancellationToken.None)));
            Assert.Equal("https://image.tmdb.org/t/p/w342/p.jpg", n.Seen.Last().AbsoluteUri);
            await c.GetImageAsync("imdb:tt0111161", MovieImage.Backdrop, CancellationToken.None);
            Assert.Equal("https://images.metahub.space/background/medium/tt0111161/img", n.Seen.Last().AbsoluteUri);
            foreach (var bad in new[] { "/../x.jpg", "imdb:tt1/../x", "imdb:", "https://evil.example/x.jpg", "" })
                await Assert.ThrowsAsync<ArgumentException>(() => c.GetImageAsync(bad, MovieImage.Poster, CancellationToken.None));
        }
    }
}
