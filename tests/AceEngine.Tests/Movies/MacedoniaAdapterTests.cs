using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using AceEngine.App.Movies;
using AceEngine.App.Tv;
using AceEngine.Sources;
using AceEngine.Tests.Tv2;
using AceEngine.Util;
using Xunit;

namespace AceEngine.Tests.Movies
{
    public sealed class MacedoniaAdapterTests
    {
        // ---- Movie parsing (torrent) ----

        [Fact]
        public void ParsesNativeJsonFormat()
        {
            var json = @"{""results"":[{""title"":""Sintel"",""year"":2010,""releases"":[{""magnet"":""magnet:?xt=urn:btih:08ada5a7a6183aae1e09d831df6748d566095a10&dn=Sintel"",""quality"":""1080p"",""size"":129000000}]}]}";
            var items = MacedoniaMovieSource.ParseMovies(json, 50);
            Assert.Single(items);
            Assert.Equal("Sintel", items[0].Title);
            Assert.Equal(2010, items[0].Year);
            Assert.Single(items[0].Releases);
            Assert.Contains("magnet:", items[0].Releases[0].Link);
            Assert.Equal("1080p", items[0].Releases[0].Quality);
        }

        [Fact]
        public void ParsesGenericJsonWithMagnetLinks()
        {
            var json = @"[{""title"":""Big Buck Bunny"",""magnet"":""magnet:?xt=urn:btih:dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c""},{""title"":""Elephants Dream"",""link"":""http://example.test/file.torrent""}]";
            var items = MacedoniaMovieSource.ParseMovies(json, 50);
            Assert.Equal(2, items.Count);
            Assert.Contains("magnet:", items[0].Releases[0].Link);
            Assert.Contains(".torrent", items[1].Releases[0].Link);
        }

        [Fact]
        public void ParsesGenericJsonWithNestedArray()
        {
            var json = @"{""data"":[{""name"":""Test"",""url"":""magnet:?xt=urn:btih:0000000000000000000000000000000000000001""}]}";
            var items = MacedoniaMovieSource.ParseMovies(json, 50);
            Assert.Single(items);
        }

        [Fact]
        public void ParsesHtmlWithTorrentLinks()
        {
            var html = @"<html><body>
                <a href=""http://example.test/movie1.torrent"">Movie 1</a>
                <a href=""magnet:?xt=urn:btih:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa&dn=Movie+2"">Movie 2</a>
                <a href=""http://example.test/page"">Not a torrent</a>
            </body></html>";
            var items = MacedoniaMovieSource.ParseMovies(html, 50);
            Assert.Equal(2, items.Count);
        }

        [Fact]
        public void ParsesHtmlWithMagnetsInDataAttributes()
        {
            var html = @"<html><body>
                <a data-href=""magnet:?xt=urn:btih:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb&dn=Film+A"">Film A</a>
                <button data-magnet=""magnet:?xt=urn:btih:cccccccccccccccccccccccccccccccccccccccc&dn=Film+B"">Download</button>
            </body></html>";
            var items = MacedoniaMovieSource.ParseMovies(html, 50);
            Assert.Equal(2, items.Count);
            Assert.Equal("Film A", items[0].Title);
            Assert.Equal("Film B", items[1].Title);
        }

        [Fact]
        public void ParsesHtmlWithMagnetsInJavaScript()
        {
            var html = @"<html><head><script>var link = 'magnet:?xt=urn:btih:dddddddddddddddddddddddddddddddddddddddd';</script></head><body></body></html>";
            var items = MacedoniaMovieSource.ParseMovies(html, 50);
            Assert.Single(items);
            Assert.Contains("magnet:", items[0].Releases[0].Link);
        }

        [Fact]
        public void ParsesHtmlDetailLinks()
        {
            var html = @"<html><body>
                <a href=""/torrent/12345/sintel-1080p"">Sintel 1080p</a> 1.4 GB
                <a href=""/download/67890/big-buck-bunny"">Big Buck Bunny 720p</a>
                <a href=""/about"">About</a>
            </body></html>";
            var items = MacedoniaMovieSource.ParseMovies(html, 50);
            Assert.Equal(2, items.Count);
            Assert.Equal("Sintel", items[0].Title);
            Assert.Equal("1080p", items[0].Releases[0].Quality);
            Assert.Equal("/torrent/12345/sintel-1080p", items[0].Releases[0].Link);
            Assert.Equal("Big Buck Bunny", items[1].Title);
        }

        [Fact]
        public void ParsesHtmlSizeFromContext()
        {
            var html = @"<html><body><a href=""/torrent/1/test"">Test File</a> 2.5 GB</body></html>";
            var items = MacedoniaMovieSource.ParseMovies(html, 50);
            Assert.Single(items);
            Assert.True(items[0].Releases[0].SizeBytes > 2000000000L);
        }

        [Fact]
        public void ParsesHtmlHeuristicLinksNearTorrentKeyword()
        {
            var html = @"<html><body>
                <h1>Torrent Search</h1>
                <div class=""results"">
                    <div class=""row""><a href=""/12345-sintel-1080p.html"">Sintel 1080p BluRay x264</a> 1.4 GB</div>
                    <div class=""row""><a href=""/67890-bunny-720.html"">Big Buck Bunny 720p DTS</a> 800 MB</div>
                </div>
            </body></html>";
            var items = MacedoniaMovieSource.ParseMovies(html, 50);
            Assert.Equal(2, items.Count);
            Assert.Equal("Sintel", items[0].Title);
            Assert.Equal("bluray", items[0].Releases[0].Tag);
            Assert.Equal("/12345-sintel-1080p.html", items[0].Releases[0].Link);
            Assert.Equal("Big Buck Bunny", items[1].Title);
        }

        [Fact]
        public void HeuristicIgnoresNavigationLinks()
        {
            var html = @"<html><body>
                <h1>Torrent results</h1>
                <a href=""/css/style.css"">Styles link</a>
                <a href=""/category/movies"">Movies Category</a>
                <a href=""/tag/action"">Action Tag</a>
                <a href=""/forum/thread"">Forum Thread</a>
                <div><a href=""/12345-movie-dvd.html"">A Movie Rip DVDRip</a> 700 MB</div>
            </body></html>";
            var items = MacedoniaMovieSource.ParseMovies(html, 50);
            Assert.Single(items);
            Assert.Equal("A Movie Rip", items[0].Title);
        }

        [Fact]
        public void HeuristicRequiresQualityOrMediaExtInTitle()
        {
            var html = @"<html><body>
                <a href=""/!abc"">EROTYKA navigation link</a>
                <a href=""/!def"">Muzyka site section</a>
                <a href=""/!ghi"">Dune.Part.Two.2024.1080p.WEBRip.x265.mkv</a>
                <a href=""/!jkl"">Sintel.2010.BluRay.720p.DTS.x264</a>
            </body></html>";
            var items = MacedoniaMovieSource.ParseMovies(html, 50);
            Assert.Equal(2, items.Count);
            Assert.Contains("Dune", items[0].Title);
            Assert.Contains("Sintel", items[1].Title);
        }

        [Fact]
        public void ReturnsEmptyForUnrecognizedFormat()
        {
            var items = MacedoniaMovieSource.ParseMovies("just some plain text\nwith lines", 50);
            Assert.Empty(items);
        }

        [Fact]
        public void ReturnsEmptyForNull()
        {
            Assert.Empty(MacedoniaMovieSource.ParseMovies(null, 50));
            Assert.Empty(MacedoniaMovieSource.ParseMovies("", 50));
        }

        // ---- From the name of a file to a film ----

        [Theory]
        [InlineData("Night.of.the.Living.Dead.1968.1080p.BluRay.x264-GRP.mkv", "Night of the Living Dead", 1968, null, null)]
        [InlineData("Night of the Living Dead (1968) [2160p] [HDR] [5.1, 7.1] [eng]", "Night of the Living Dead", 1968, null, null)]
        [InlineData("La noche de los muertos vivientes [BluRay 1080p][Castellano][1968]", "La noche de los muertos vivientes", 1968, null, null)]
        [InlineData("[GRP] Sintel Bluray Remux", "Sintel", null, null, null)]
        [InlineData("Sintel", "Sintel", null, null, null)]
        [InlineData("Dr. Strangelove 1964 720p", "Dr. Strangelove", 1964, null, null)]
        [InlineData("Blade.Runner.2049.2017.1080p.WEB-DL", "Blade Runner 2049", 2017, null, null)]
        [InlineData("Blade.Runner.2049.1080p.WEB-DL", "Blade Runner 2049", null, null, null)]
        [InlineData("1917.2019.2160p.UHD.BluRay", "1917", 2019, null, null)]
        [InlineData("2012.1080p.BluRay", "2012", null, null, null)]
        [InlineData("The.Spanish.Prisoner.1997.DVDRip", "The Spanish Prisoner", 1997, null, null)]
        [InlineData("Saga.2001-2012.BluRay.1080p", "Saga", null, null, null)]
        [InlineData("Serie.S01E02.720p.HDTV", "Serie", null, 1, 2)]
        [InlineData("Serie 3x04 HDTV", "Serie", null, 3, 4)]
        [InlineData("Serie.2015.S02.1080p.WEB-DL", "Serie", 2015, 2, null)]
        [InlineData("Nosferatu Legendado Torrent (1922)", "Nosferatu", 1922, null, null)]
        [InlineData("Nosferatu - Dual Áudio [Dublado] 1922 1080p", "Nosferatu", 1922, null, null)]
        [InlineData("Dual 2022 1080p", "Dual", 2022, null, null)]
        [InlineData("Castellano", "Castellano", null, null, null)]
        [InlineData("1080p", "1080p", null, null, null)]
        [InlineData("", "", null, null, null)]
        public void ReadsTheTitleInTheNameOfARelease(string name, string title, int? year, int? season, int? episode)
        {
            int? y; EpisodeMark m;
            Assert.Equal(title, MovieText.FromReleaseName(name, out y, out m));
            Assert.Equal(new[] { year, season, episode }, new[] { y, m == null ? null : m.OneSeason, m == null ? null : m.OneEpisode });
        }

        [Theory]
        [InlineData("Serie - Temporada 1 [HDTV 720p][Cap.102][AC3 5.1 Castellano]", "Serie", "1-1 2-2")]
        [InlineData("Serie - Temporada 1 [HDTV][Cap.101_108]", "Serie", "1-1 1-8")]
        [InlineData("Serie - Temporada 10 [HDTV][Cap.1002]", "Serie", "10-10 2-2")]
        [InlineData("Serie Temporada 1 Capítulo 2", "Serie", "1-1 2-2")]
        [InlineData("Serie 1ª Temporada Completa Dual Áudio 1080p", "Serie", "1-1")]
        [InlineData("Serie 2a Temporada Torrent (2016)", "Serie", "2-2")]
        [InlineData("Serie Season 1 Complete 720p", "Serie", "1-1")]
        [InlineData("Serie Season 1 Episode 2 720p", "Serie", "1-1 2-2")]
        [InlineData("Serie.S01-S03.1080p.BluRay", "Serie", "1-3")]
        [InlineData("Serie Temporadas 1 a 3", "Serie", "1-3")]
        [InlineData("Serie.S01E01-E08.1080p", "Serie", "1-1 1-8")]
        [InlineData("Serie S01E02-720p", "Serie", "1-1 2-2")]
        [InlineData("Serie 1x01-08", "Serie", "1-1 1-8")]
        [InlineData("24 Season 3 720p", "24", "3-3")]
        [InlineData("Open Season 2 2008 1080p", "Open Season 2", "")]
        [InlineData("T2 Trainspotting 2017 1080p", "T2 Trainspotting", "")]
        [InlineData("Temporada de patos 2004 720p", "Temporada de patos", "")]
        public void ReadsTheSeasonsAndEpisodesOfAName(string name, string title, string part)
        {
            int? y; EpisodeMark m;
            Assert.Equal(title, MovieText.FromReleaseName(name, out y, out m));
            Assert.Equal(part, m == null ? "" : m.FirstSeason + "-" + m.LastSeason + (m.FirstEpisode.HasValue ? " " + m.FirstEpisode + "-" + m.LastEpisode : ""));
        }

        [Theory]
        [InlineData("Serie.S01E01.mkv|Serie.S01E02.mkv", 1)]
        [InlineData("Serie S01/1x01 Uno.mkv|Serie S01/1x02 Dos.mkv", 1)]
        [InlineData("Serie/Season 2/02 - Otro.mkv|Serie/Season 1/01 - Uno.mkv|Serie/Season 1/02 - Dos.mkv", 2)]
        [InlineData("Serie Cap.101.avi|Serie Cap.102.avi", 1)]
        [InlineData("101.avi|102.avi", 1)]
        [InlineData("Serie - Ep 01.mkv|Serie - Ep 02.mkv", 1)]
        [InlineData("Serie - 01 [1080p].mkv|Serie - 02 [1080p].mkv", 1)]
        [InlineData("Serie.S01E01E02.mkv|Serie.S01E03.mkv", 0)]
        [InlineData("Serie 01 Uno.mp4|Serie 02 Dos.mp4|Serie 12 Doce.mp4", 1)]
        [InlineData("season 1/01.mp4|season 1/02.mp4", 1)]
        [InlineData("S02.mp4|S03.mp4", -1)]
        [InlineData("Lo que sea.mkv", 0)]
        [InlineData("Serie.S01E03.mkv", -1)]
        [InlineData("Serie.S01E01.mkv|Serie.S01E03.mkv", -1)]
        [InlineData("Uno.mkv|Dos.mkv", -1)]
        public void FindsTheFileOfAnEpisode(string files, int index) { Assert.Equal(index, EpisodeMark.Find(files.Split('|'), 1, 2)); }

        private static MovieService Service(Tv2HttpServer server)
        {
            return new MovieService(new MovieSearch(new[] { Source(server) }), null);
        }

        private static MacedoniaMovieSource Source(Tv2HttpServer server)
        {
            return new MacedoniaMovieSource(new MacedoniaEntry
            {
                Domain = server.Url, Status = "alive", Categories = new[] { "torrent" },
                Recipes = new[] { new Recipe { Type = "search", Method = "GET", Path = "/search", QueryParam = "q", Params = new[] { "q" } } }
            });
        }

        private static Tv2Response Html(string body) { return Tv2Response.Text("<html><body>" + body + "</body></html>", "text/html"); }

        [Fact]
        public async Task AFilmOfTheCatalogueIsFoundAmongTheFilesOfAServerAndCanBePlayed()
        {
            using (var server = new Tv2HttpServer(path =>
            {
                if (path.StartsWith("/search")) return Html(@"<a href=""/!a"">Night.of.the.Living.Dead.1968.1080p.BluRay.x264-GRP.mkv</a>
                    <a href=""/!b""><mark>Night of the Living Dead</mark> (1968) [2160p] [HDR] [eng]</a> <a href=""/!c"">Night.of.the.Living.Dead.1990.720p.WEB-DL</a> <a href=""/!d"">Night.of.the.Living.Dead.1968.480p.DVDRip</a>");
                if (path == "/!a") return Html(@"<a href=""magnet:?xt=urn:btih:" + new string('a', 40) + @"&amp;dn=x&amp;tr=udp%3A%2F%2Ftracker.test%3A80"">magnet</a> Seeds: 12");
                if (path == "/!b") return Tv2Response.Redirect("/moved/b");
                if (path == "/moved/b") return Html(@"<a href=""files/b.torrent?a=1&amp;b=2"">torrent</a>");
                return new Tv2Response { Status = 500 };
            }))
            {
                var service = Service(server);
                var found = await service.LocateAsync(new MovieInfo { Title = "La noche de los muertos vivientes", OriginalTitle = "Night of the Living Dead", Year = 1968 }, null, null, CancellationToken.None);
                var releases = await service.GetReleasesAsync(Assert.Single(found.Titles), CancellationToken.None);

                Assert.Equal(new[] { "1080p", "2160p" }, releases.Select(r => r.Quality));                        // the one with seeds first; neither the remake nor the page that fails
                Assert.EndsWith("/files/b.torrent?a=1&b=2", releases[1].Link);
                Assert.Equal("magnet:?xt=urn:btih:" + new string('a', 40) + "&dn=x&tr=udp%3A%2F%2Ftracker.test%3A80", releases[0].Link);
                Assert.Equal(12, releases[0].Seeds);
                Assert.All(releases, r => Assert.Equal(LinkKind.Torrent, LinkEntry.FromTorrent("", r.Link, r.FilePath).Kind));
            }
        }

        [Fact]
        public async Task AnEpisodeOfTheCatalogueIsAskedForWithItsNumber()
        {
            using (var server = new Tv2HttpServer(path => Html(@"<a href=""/dl/Serie.S01E02.1080p.torrent"">x</a> <a href=""/dl/Serie.S01E03.1080p.torrent"">y</a>")))
            {
                var service = Service(server);
                var found = await service.LocateAsync(new MovieInfo { IsSeries = true, Title = "Serie", OriginalTitle = "Serie" }, 1, 2, CancellationToken.None);
                var release = Assert.Single(await service.GetReleasesAsync(Assert.Single(found.Titles), CancellationToken.None));
                Assert.Equal(server.Url + "/dl/Serie.S01E02.1080p.torrent", release.Link);
                Assert.Equal(new[] { "/search?q=Serie", "/search?q=Serie%20S01", "/search?q=Serie%20S01E02" }, server.Requests.OrderBy(r => r));
            }
        }

        [Fact]
        public async Task AQuestionThatIsNotAnsweredDoesNotLoseTheOthers()
        {
            var never = new ManualResetEventSlim();
            using (var server = new Tv2HttpServer(path => { if (path == "/search?q=Serie") never.Wait(5000); return Html(@"<a href=""/dl/Serie.S01E02.1080p.torrent"">x</a>"); }))
            {
                var source = Source(server);
                source.Patience = TimeSpan.FromMilliseconds(500);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                Assert.Single(await source.SearchAsync(new MovieQuery { Title = "Serie", Season = 1, Episode = 2 }, 40, CancellationToken.None));
                Assert.InRange(clock.ElapsedMilliseconds, 0, 3000);
                never.Set();
            }
        }

        [Fact]
        public async Task AnEpisodeIsAlsoInItsSeasonAndInThePageOfTheSeries()
        {
            Func<int, string, string> magnet = (n, name) => @"<a href=""magnet:?xt=urn:btih:" + n.ToString("x40") + "&amp;dn=" + name + @""">x</a> ";
            var pages = new Dictionary<string, string>
            {
                { "/search?q=Serie", @"<a href=""/serie-1a-temporada/"">Serie 1ª Temporada</a> <a href=""/serie-2a-temporada/"">Serie 2ª Temporada</a> <a href=""/serie/"">Serie</a> <a href=""/otra/"">Otra Serie S01</a>" },
                { "/search?q=Serie%20S01", magnet(1, "Serie.S01.1080p") + magnet(2, "Serie.S02.1080p") + magnet(3, "Serie.S01-S03.720p") },
                { "/serie-1a-temporada/", magnet(4, "Serie.S01E01") + magnet(5, "Serie.S01E02.720p") + magnet(6, "Completa") },
                { "/serie/", magnet(7, "Serie.S01E02.480p") + magnet(8, "Serie.S03E02") + magnet(9, "Otra+cosa") }
            };
            using (var server = new Tv2HttpServer(path => { string page; return Html(pages.TryGetValue(path, out page) ? page : "<p>Nada</p>"); }))
            {
                var service = Service(server);
                var steps = new List<int>();
                var found = await service.FindReleasesAsync(new MovieInfo { IsSeries = true, Title = "Serie", OriginalTitle = "Serie" }, 1, 2, r => { lock (steps) steps.Add(r.Count); }, CancellationToken.None);
                Assert.Equal(new[] { 1, 3, 5, 6, 7 }.Select(n => n.ToString("x40")), found.Releases.Select(r => r.Link.Substring(20, 40)).OrderBy(h => h));
                Assert.All(found.Releases, r => Assert.Equal("1x2", r.Season + "x" + r.Episode));
                Assert.Equal(found.Releases.Count, steps.Max());
                Assert.DoesNotContain("/serie-2a-temporada/", server.Requests);
            }
        }

        [Fact]
        public async Task APageThatDoesNotAnswerIsAnErrorAndNotALinkThatCannotBePlayed()
        {
            using (var server = new Tv2HttpServer(path => path.StartsWith("/search") ? Html(@"<a href=""/!a"">Sintel.2010.1080p.BluRay</a>") : new Tv2Response { Status = 503 }))
            {
                var service = Service(server);
                var found = await service.SearchAsync("Sintel", CancellationToken.None);
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetReleasesAsync(Assert.Single(found.Titles), CancellationToken.None));
                Assert.Contains("503", error.Message);
            }
        }

        [Fact]
        public void ALinkWithTheNameThatWasSearchedIsAResultAndTheRestOfThePageIsNot()
        {
            var html = @"<html><a href=""/sintel-torrent/"" title=""Sintel torrent""><img src=""a.jpg""></a> <a href=""/sintel-torrent/"">Sintel<br> Torrent Dual (Durian 2010)</a>
                <a href=""/movie/7/sintel/"">Sintel</a> <a href=""/sintel-2010-web-dl-1080p/"">Sintel torrent (20...</a>
                <a href=""/browse/?page=2&q=Sintel"">Sintel page 2</a> <a href=""/other/9"">Another.Film.2010.1080p.BluRay</a> <a href=""/torrent/9/other"">Another film 1080p</a></html>";
            var items = MacedoniaMovieSource.ParseMovies(html, 50, "Sintel");
            Assert.Equal(new[] { "/sintel-torrent/", "/movie/7/sintel/", "/sintel-2010-web-dl-1080p/" }, items.Select(i => i.Id));
            Assert.All(items, i => Assert.Equal("Sintel", i.Title));
            Assert.Equal(new int?[] { 2010, null, 2010 }, items.Select(i => i.Year));
            Assert.Equal("1080p web", items[2].Releases[0].Quality + " " + items[2].Releases[0].Tag);
        }

        [Fact]
        public async Task ThePageSaysWhichFilmItIsAndEachMagnetItsQuality()
        {
            using (var server = new Tv2HttpServer(path =>
            {
                if (path.StartsWith("/search")) return Html(@"<a href=""/1/"">Nosferatu</a> <a href=""/2/"">Nosferatu</a> <a href=""/3/"">Murnau Eine Symphonie Nosferatu 1922</a>");
                if (path == "/1/") return Tv2Response.Text(@"<title>Nosferatu (1922) | x</title><a href=""magnet:?xt=urn:btih:" + new string('a', 40) + @"&amp;dn=Nosferatu.1922.720p.BluRay"">a</a><a href=""magnet:?xt=urn:btih:" + new string('b', 40) + @"&amp;dn=Nosferatu.1922.1080p.WEB-DL"">b</a>", "text/html");
                return Tv2Response.Text(@"<title>Nosferatu (1979) | x</title><a href=""magnet:?xt=urn:btih:" + new string('c', 40) + @""">c</a>", "text/html");
            }))
            {
                var service = Service(server);
                var found = await service.LocateAsync(new MovieInfo { Title = "Nosferatu", OriginalTitle = "Nosferatu", Year = 1922 }, null, null, CancellationToken.None);
                var releases = await service.GetReleasesAsync(Assert.Single(found.Titles), CancellationToken.None);
                Assert.Equal(new[] { "1080p web b", "720p bluray a" }, releases.Select(r => r.Quality + " " + r.Tag + " " + r.Link["magnet:?xt=urn:btih:".Length]));
            }
        }

        [Fact]
        public async Task ANameWithTheTwoTitlesIsTheFilmAndOneWithMoreWordsIsNot()
        {
            using (var server = new Tv2HttpServer(path => Html(@"<a href=""/a/Luna.nueva.His.Girl.Friday.1940.1080p.torrent"">x</a><a href=""/b/His.Girl.Friday.Again.1960.1080p.torrent"">x</a><a href=""/c/Making.of.His.Girl.Friday.1080p.torrent"">x</a>")))
            {
                var service = Service(server);
                var found = await service.LocateAsync(new MovieInfo { Title = "Luna nueva", OriginalTitle = "His Girl Friday", Year = 1940 }, null, null, CancellationToken.None);
                Assert.Contains("/a/", Assert.Single(await service.GetReleasesAsync(Assert.Single(found.Titles), CancellationToken.None)).Link);
            }
        }

        [Fact]
        public void AYearInTheTitleIsNotTheNumberOfSeeds()
        {
            var items = MacedoniaMovieSource.ParseMovies(@"<html><a href=""/!a"">The House 1977 1080p BluRay</a></html>", 50);
            Assert.Null(Assert.Single(items).Releases[0].Seeds);
        }

        // ---- Channel parsing (IPTV) ----

        [Fact]
        public void ParsesM3uChannels()
        {
            var m3u = "#EXTM3U\n#EXTINF:-1,Channel 1\nhttp://example.test/stream1.m3u8\n#EXTINF:-1,Channel 2\nhttp://example.test/stream2.m3u8\n";
            var results = MacedoniaChannelProvider.ParseChannels(m3u, 100);
            Assert.Equal(2, results.Count);
        }

        [Fact]
        public void ParsesNativeJsonChannels()
        {
            var json = @"{""results"":[{""name"":""Group"",""items"":[{""name"":""Channel 1"",""url"":""http://example.test/stream.m3u8""}]}]}";
            var results = MacedoniaChannelProvider.ParseChannels(json, 100);
            Assert.True(results.Count >= 1);
        }

        [Fact]
        public void ParsesGenericJsonChannels()
        {
            var json = @"[{""name"":""TV1"",""url"":""http://example.test/live.m3u8""},{""name"":""TV2"",""url"":""http://example.test/live2.m3u8""}]";
            var results = MacedoniaChannelProvider.ParseChannels(json, 100);
            Assert.True(results.Count >= 1);
        }

        [Fact]
        public void ParsesHtmlChannels()
        {
            var html = @"<html><a href=""http://example.test/ch1.m3u8"">Ch1</a><a href=""http://example.test/ch2.m3u"">Ch2</a></html>";
            var results = MacedoniaChannelProvider.ParseChannels(html, 100);
            Assert.Equal(2, results.Count);
        }

        [Fact]
        public void ParsesHtmlChannelsFromJavaScript()
        {
            var html = @"<html><script>var src = 'http://example.test/live/stream.m3u8?token=abc';</script></html>";
            var results = MacedoniaChannelProvider.ParseChannels(html, 100);
            Assert.True(results.Count >= 1);
            Assert.Contains(".m3u8", results[0].Url);
        }

        [Fact]
        public void ParsesHtmlAcestreamLinks()
        {
            var html = @"<html><a href=""acestream://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"">La1</a></html>";
            var results = MacedoniaChannelProvider.ParseChannels(html, 100);
            Assert.Single(results);
            Assert.StartsWith("acestream://", results[0].Url);
        }

        [Fact]
        public void ParsesHtmlChannelDetailLinks()
        {
            var html = @"<html><a href=""/channel/la1-hd"">La 1 HD</a><a href=""/live/telecinco"">Telecinco</a></html>";
            var results = MacedoniaChannelProvider.ParseChannels(html, 100);
            Assert.Equal(2, results.Count);
            Assert.Equal("La 1 HD", results[0].Name);
            Assert.Equal("Telecinco", results[1].Name);
        }

        [Fact]
        public void ReturnsEmptyChannelsForBadInput()
        {
            Assert.Empty(MacedoniaChannelProvider.ParseChannels(null, 100));
            Assert.Empty(MacedoniaChannelProvider.ParseChannels("", 100));
            Assert.Empty(MacedoniaChannelProvider.ParseChannels("plain text", 100));
        }

        // ---- Constructor / ComposeUrl ----

        [Fact]
        public void MovieSourceUsesRecipeCorrectly()
        {
            var entry = new MacedoniaEntry
            {
                Domain = "example.test:8090", Status = "alive",
                Categories = new[] { "torrent" },
                Recipes = new[] { new Recipe { Type = "search", Method = "GET", Path = "/buscar", QueryParam = "q", Params = new[] { "q" } } }
            };
            var src = new MacedoniaMovieSource(entry);
            Assert.Equal("example.test:8090", src.Name);
        }

        [Fact]
        public void ChannelProviderUsesRecipeCorrectly()
        {
            var entry = new MacedoniaEntry
            {
                Domain = "example.test:8090", Status = "alive",
                Categories = new[] { "iptv" },
                Recipes = new[] { new Recipe { Type = "search", Method = "GET", Path = "/search", QueryParam = "texto", Params = new[] { "texto" } } }
            };
            var prov = new MacedoniaChannelProvider(entry);
            Assert.Equal("example.test:8090", prov.Name);
        }

        // ---- FindJsonArray / FindName internals ----

        [Fact]
        public void FindJsonArrayFindsTopLevelArray()
        {
            var json = "[1, 2, 3]";
            object root;
            MiniJson.TryParse(json, out root);
            var arr = MacedoniaMovieSource.FindJsonArray(root);
            Assert.Equal(3, arr.Count);
        }

        [Fact]
        public void FindJsonArrayFindsNestedResults()
        {
            var json = @"{""results"":[{""a"":1}]}";
            object root;
            MiniJson.TryParse(json, out root);
            var arr = MacedoniaMovieSource.FindJsonArray(root);
            Assert.Single(arr);
        }

        [Fact]
        public void FindNameTriesMultipleKeys()
        {
            var d1 = new Dictionary<string, object> { { "title", "A" } };
            Assert.Equal("A", MacedoniaMovieSource.FindName(d1));

            var d2 = new Dictionary<string, object> { { "name", "B" } };
            Assert.Equal("B", MacedoniaMovieSource.FindName(d2));

            var d3 = new Dictionary<string, object> { { "filename", "C.mkv" } };
            Assert.Equal("C.mkv", MacedoniaMovieSource.FindName(d3));
        }
    }
}
