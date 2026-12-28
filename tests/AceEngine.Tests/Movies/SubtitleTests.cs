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
using AceEngine.Tests.Streaming;
using Xunit;

namespace AceEngine.Tests.Movies
{
    public class SubtitleTests
    {
        private const string Key = "00000000000000000000000000000000";
        private static SubtitleTrack Parse(string s) { return SubtitleTrack.Parse(Encoding.UTF8.GetBytes(s)); }

        // ---------------------------------------------------------------- the file
        [Fact]
        public void SubRipWithEverythingThatComesInThem()
        {
            var t = Parse("\uFEFF1\r\n00:00:01,000 --> 00:00:02,500\r\n<i>Hola</i>\r\n{\\an8}¿Qué tal?\r\n\r\n2\r\nbasura\r\n\r\n3\r\n00:00:05,000 --> 00:00:04,000\r\nal revés\r\n\r\n"
                + "4\r\n01:00:03,5 --> 01:00:04,000 X1:0\r\nFin\r\n");
            Assert.Equal(new[] { "Hola\n¿Qué tal?", "Fin" }, t.Cues.Select(c => c.Text));
            Assert.Null(t.At(999)); Assert.Equal("Hola\n¿Qué tal?", t.At(1000)); Assert.Equal("Hola\n¿Qué tal?", t.At(2499)); Assert.Null(t.At(2500));
            Assert.Equal("Fin", t.At(3603500));
        }

        [Fact]
        public void WebVttAndOldEncodings()
        {
            Assert.Equal("Dos", Parse("WEBVTT\n\nNOTE nada\n\n00:01.000 --> 00:02.000 align:start\nUno\n\nid\n00:00:03.000 --> 00:00:04.000\n<v Ana>Dos\n").At(3000));
            Assert.Equal("Añó", SubtitleTrack.Parse(Encoding.GetEncoding("iso-8859-1").GetBytes("1\n00:00:01,000 --> 00:00:02,000\nAñó\n")).At(1000));
        }

        [Theory]
        [InlineData("")]
        [InlineData("<html>not found</html>")]
        [InlineData("1\n00:00:01,000 --> 00:00:02,000\n\n")]
        [InlineData("99999999999999999999:00:01,000 --> 00:00:02,000\nx")]
        public void WhatIsNotASubtitleIsAnError(string s) { Assert.Throws<FormatException>(() => Parse(s)); }

        [Fact]
        public void TextsAreBounded()
        {
            var t = Parse("1\n00:00:01,000 --> 00:00:02,000\n" + string.Join("\n", Enumerable.Repeat(new string('x', 5000), 50)) + "\n");
            Assert.True(t.Cues[0].Text.Length <= 4 * 201);
            Assert.Throws<FormatException>(() => SubtitleTrack.Parse(new byte[SubtitleTrack.MaxBytes + 1]));
        }

        // ---------------------------------------------------------------- the synchronization
        /// <summary>A film of n sentences at irregular intervals.</summary>
        private static SubtitleTrack Film(int n, int seed)
        {
            var rnd = new Random(seed); long at = 40000;
            return new SubtitleTrack(Enumerable.Range(0, n).Select(i => { at += 1500 + rnd.Next(7000); return new SubtitleCue { StartMs = at, EndMs = at + 1200, Text = "t" + i }; }).ToList());
        }

        /// <summary>The same film by another translator: some sentences missing and the times a little different.</summary>
        private static SubtitleTrack Translation(SubtitleTrack t, int seed)
        {
            var rnd = new Random(seed);
            return new SubtitleTrack(t.Cues.Where(c => rnd.Next(4) > 0).Select(c => { long d = rnd.Next(-150, 150); return new SubtitleCue { StartMs = c.StartMs + d, EndMs = c.EndMs + d, Text = c.Text }; }).ToList());
        }

        [Theory]
        [InlineData(1.0, 0)]
        [InlineData(1.0, 14300)]
        [InlineData(1.0, -61000)]
        [InlineData(25 / 23.976, 0)]                                                      // made for the PAL version
        [InlineData(23.976 / 25, 2500)]
        public void ATrackIsMovedToTheTimesOfTheOneThatFits(double scale, long shift)
        {
            var fits = Film(900, 1);
            var other = Translation(fits, 2).Retimed(scale, shift);
            var fixedUp = other.AlignedTo(fits);
            Assert.NotNull(fixedUp);
            var right = fits.Cues.ToDictionary(c => c.Text, c => c.StartMs);
            var errors = fixedUp.Cues.Select(c => Math.Abs(c.StartMs - right[c.Text])).OrderBy(e => e).ToList();
            Assert.InRange(errors[errors.Count * 9 / 10], 0, 450);
        }

        [Fact]
        public void AnotherFilmDoesNotSynchronize()
        {
            for (int seed = 10; seed < 20; seed++) Assert.Null(Film(900, seed).AlignedTo(Film(900, seed + 100)));
            Assert.Null(Film(10, 1).AlignedTo(Film(10, 1)));                               // too little to be sure
        }

        // ---------------------------------------------------------------- the server
        private sealed class Server : HttpMessageHandler
        {
            public readonly List<string> Seen = new List<string>();
            public Func<string, string, HttpResponseMessage> Reply;
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
            {
                string body = r.Content == null ? "" : await r.Content.ReadAsStringAsync();
                IEnumerable<string> key;
                lock (Seen) Seen.Add(r.Method + " " + r.RequestUri.AbsoluteUri + (body.Length > 0 ? " " + body : "") + (r.Headers.TryGetValues("Api-Key", out key) ? " key" : ""));
                return Reply(r.RequestUri.ToString(), body);
            }
        }

        private static HttpResponseMessage Ok(string s) { return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(s) }; }
        private static string Item(long id, string lang, string release, long downloads, string more = "", string files = null)
        {
            return "{\"attributes\":{\"language\":\"" + lang + "\",\"release\":\"" + release + "\",\"download_count\":" + downloads + more + ",\"files\":" + (files ?? "[{\"file_id\":" + id + "}]") + "}}";
        }
        private static string Data(params string[] items) { return "{\"data\":[" + string.Join(",", items) + "]}"; }
        private static SubtitleService Service(Server s, params string[] langs) { return new SubtitleService(null, new OpenSubtitlesClient(Key, new HttpClient(s)), langs.Length > 0 ? langs : new[] { "es", "en" }); }
        private static string Srt(SubtitleTrack t) { return string.Join("\n", t.Cues.Select((c, i) => (i + 1) + "\n" + Time(c.StartMs) + " --> " + Time(c.EndMs) + "\n" + c.Text + "\n")); }
        private static string Time(long ms) { return TimeSpan.FromMilliseconds(ms).ToString(@"hh\:mm\:ss\,fff"); }

        [Fact]
        public async Task TheOnesForThisFileGoFirstThenTheMostSimilarAndTheKeyOnlyGoesToTheApi()
        {
            var film = Film(300, 5);
            var s = new Server
            {
                Reply = (u, body) => u.Contains("moviehash=") ? Ok(Data(Item(50, "fr", "Exact.FR", 10), Item(51, "es", "Exact.ES", 1)))
                    : u.Contains("/subtitles?") ? Ok(Data(Item(1, "es", "Pelicula 720p WEB", 900), Item(2, "es", "Pelicula.1080p.BluRay", 5), Item(51, "es", "Exact.ES", 1), Item(3, "es", "Dos partes", 99, "", "[{\"file_id\":8},{\"file_id\":9}]"),
                        Item(4, "en", "Movie", 7), Item(5, "es", "Pelicula 1080p BluRay", 9999, ",\"ai_translated\":true"), "null", "{\"attributes\":{\"files\":[{}]}}"))
                    : u.EndsWith("/download") ? Ok("{\"link\":\"https://files.example/x.srt\",\"remaining\":4}") : Ok(Srt(film))
            };
            var service = Service(s);
            var video = new MemorySession(new byte[200000]);
            var list = await service.FindAsync(new SubtitleRequest { Title = new MovieTitle { Title = "Película (1968)", Year = 1968 }, FileName = "pelicula.1080p.bluray.mkv", Fingerprint = MovieHash.ComputeAsync(video, CancellationToken.None) }, CancellationToken.None);
            Assert.Equal(new long[] { 51, 2, 1, 5, 4 }, list.Choices.Select(c => c.FileId));
            Assert.True(list.Choices[0].Exact); Assert.True(list.Choices[3].Machine);
            Assert.Equal(50, list.Reference.FileId);
            Assert.Contains("GET https://api.opensubtitles.com/api/v1/subtitles?moviehash=0000000000030d40&moviehash_match=only key", s.Seen);      // all zeros: only its size
            Assert.Contains("GET https://api.opensubtitles.com/api/v1/subtitles?languages=en%2Ces&query=pel%C3%ADcula&type=movie&year=1968 key", s.Seen);

            s.Seen.Clear();
            Assert.Equal(SubtitleSync.Exact, (await service.LoadAsync(list, list.Choices[0], CancellationToken.None)).Sync);
            Assert.Equal(new[] { "POST https://api.opensubtitles.com/api/v1/download {\"file_id\":51,\"sub_format\":\"srt\"} key", "GET https://files.example/x.srt" }, s.Seen);
            await service.LoadAsync(list, list.Choices[0], CancellationToken.None);
            Assert.Equal(2, s.Seen.Count);                                                 // the quota is not spent twice
        }

        [Fact]
        public async Task OneThatIsNotForThisFileIsSynchronizedWithOneThatIs()
        {
            var fits = Film(600, 7);
            var other = Translation(fits, 8).Retimed(1, 9000);
            var s = new Server { Reply = (u, body) => u.EndsWith("/download") ? Ok("{\"link\":\"https://files.example/" + (body.Contains(":1,") ? "other" : "fits") + "\"}") : Ok(Srt(u.EndsWith("other") ? other : fits)) };
            var list = new SubtitleList { Reference = new SubtitleChoice { FileId = 2, Exact = true } };
            var got = await Service(s).LoadAsync(list, new SubtitleChoice { FileId = 1 }, CancellationToken.None);
            Assert.Equal(SubtitleSync.Aligned, got.Sync);
            Assert.InRange(got.Track.Cues[0].StartMs - (other.Cues[0].StartMs - 9000), -200, 200);
            list.Reference = null;
            Assert.Equal(SubtitleSync.Unknown, (await Service(s).LoadAsync(list, new SubtitleChoice { FileId = 1 }, CancellationToken.None)).Sync);
        }

        [Fact]
        public async Task EpisodesAndCardsAreAskedForByTheirNumber()
        {
            var s = new Server { Reply = (u, b) => Ok(Data()) };
            await Service(s, "es").FindAsync(new SubtitleRequest { Title = new MovieTitle { Title = "Serie", Season = 1, Episode = 2 }, Info = new MovieInfo { Id = 77 } }, CancellationToken.None);
            await Service(s, "es").FindAsync(new SubtitleRequest { Title = new MovieTitle { Title = "X" }, Info = new MovieInfo { Id = 78 } }, CancellationToken.None);
            await Service(s, "es").FindAsync(new SubtitleRequest { Title = new MovieTitle { Title = "X" }, Info = new MovieInfo { ImdbId = "tt0063350" } }, CancellationToken.None);
            await Service(s, "es").FindAsync(new SubtitleRequest { Title = new MovieTitle { Title = "X" }, Info = new MovieInfo() }, CancellationToken.None);
            Assert.Equal(new[] { "GET https://api.opensubtitles.com/api/v1/subtitles?episode_number=2&languages=es&parent_tmdb_id=77&season_number=1 key",
                "GET https://api.opensubtitles.com/api/v1/subtitles?languages=es&tmdb_id=78 key",
                "GET https://api.opensubtitles.com/api/v1/subtitles?imdb_id=63350&languages=es key",
                "GET https://api.opensubtitles.com/api/v1/subtitles?languages=es&query=x&type=movie key" }, s.Seen);
        }

        [Theory]
        [InlineData(401, "clave")]
        [InlineData(406, "agotado")]
        [InlineData(500, "error (500)")]
        public async Task TheReasonOfAFailureIsForTheUser(int code, string text)
        {
            var s = new Server { Reply = (u, b) => new HttpResponseMessage((HttpStatusCode)code) };
            var ex = await Assert.ThrowsAsync<SubtitleException>(() => new OpenSubtitlesClient(Key, new HttpClient(s)).DownloadAsync(1, CancellationToken.None));
            Assert.Contains(text, ex.Message);
        }

        [Fact]
        public async Task TheLinkCannotGoAnywhere()
        {
            foreach (var link in new[] { "file:///etc/passwd", "", "x" })
            {
                var s = new Server { Reply = (u, b) => Ok("{\"link\":\"" + link + "\"}") };
                await Assert.ThrowsAsync<SubtitleException>(() => new OpenSubtitlesClient(Key, new HttpClient(s)).DownloadAsync(1, CancellationToken.None));
            }
        }

        [Fact]
        public async Task FingerprintOfAFile()
        {
            var data = new byte[200000];
            data[0] = 1; data[9] = 2; data[70000] = 77; data[199999] = 0x80;               // the byte in the middle does not count
            Assert.Equal("8000000000030f41", await MovieHash.ComputeAsync(new MemorySession(data), CancellationToken.None));
            Assert.Null(await MovieHash.ComputeAsync(new MemorySession(new byte[1000]), CancellationToken.None));
        }

        [Fact]
        public async Task IfTheEndOfTheFilmDoesNotArriveItSearchesByName()
        {
            var s = new Server { Reply = (u, b) => Ok(Data(Item(1, "es", "X", 1))) };
            var service = Service(s); service.HashTimeout = TimeSpan.FromMilliseconds(100);
            var list = await service.FindAsync(new SubtitleRequest { Title = new MovieTitle { Title = "X" }, Fingerprint = MovieHash.ComputeAsync(new MemorySession(new byte[200000]) { ReaderDelayMs = -1 }, CancellationToken.None) }, CancellationToken.None);
            Assert.Single(list.Choices); Assert.Single(s.Seen); Assert.Null(list.Reference);
        }

        // ---------------------------------------------------------------- the add-on that needs no key
        private static string Offer(long id, string lang, string release, string more = "", string url = null) { return "{\"id\":\"" + id + "\",\"lang\":\"" + lang + "\",\"movieReleaseName\":\"" + release + "\",\"url\":\"" + (url ?? "https://subs5.strem.io/file/" + id) + "\"" + more + "}"; }
        private static string Offers(params string[] items) { return "{\"subtitles\":[" + string.Join(",", items) + "]}"; }

        [Fact]
        public async Task WithoutAKeyTheAddOnIsAskedByTheImdbNumberAndTheFingerprint()
        {
            var film = Film(300, 5);
            var s = new Server
            {
                Reply = (u, body) => u.Contains("/subtitles/") ? Ok(Offers(Offer(1, "spa", "Pelicula 720p WEB"), Offer(2, "spl", "Pelicula.1080p.BluRay", ",\"m\":\"i\""), Offer(3, "spa", "Pelicula CD1"), Offer(4, "eng", "Movie SDH"),
                    Offer(5, "fra", "Exacto", ",\"m\":\"h\""), Offer(6, "spa", "Fuera", "", "https://otro.example/6"), Offer(7, "spa", "Sin cifrar", "", "http://subs5.strem.io/7"), Offer(8, "spa", "Mal", "", "https://xstrem.io/8"), "null", "{}")) : Ok(Srt(film))
            };
            var service = new SubtitleService(new AddonSubtitles(new HttpClient(s)), null, new[] { "es", "en" }, (i, ct) => Task.FromResult(new MovieInfo { Id = i.Id, ImdbId = "tt0063350" }));
            var list = await service.FindAsync(new SubtitleRequest { Title = new MovieTitle { Title = "X" }, Info = new MovieInfo { Id = 78 }, FileName = "pelicula.1080p.bluray.mkv", Fingerprint = Task.FromResult("0000000000030d40") }, CancellationToken.None);
            Assert.Equal(new long[] { 2, 1, 4 }, list.Choices.Select(c => c.FileId));
            Assert.Equal(new[] { "es", "es", "en" }, list.Choices.Select(c => c.Language)); Assert.True(list.Choices[2].HearingImpaired);
            Assert.Equal(5, list.Reference.FileId);                                          // in another language, but its times are right
            Assert.Equal(new[] { "GET https://opensubtitles-v3.strem.io/subtitles/movie/tt0063350/videoHash=0000000000030d40.json" }, s.Seen);
            var got = await service.LoadAsync(list, list.Choices[0], CancellationToken.None);
            Assert.Equal(SubtitleSync.Aligned, got.Sync);
            Assert.Equal(new[] { "GET https://subs5.strem.io/file/2", "GET https://subs5.strem.io/file/5" }, s.Seen.Skip(1));

            s.Seen.Clear();
            await service.FindAsync(new SubtitleRequest { Title = new MovieTitle { Title = "Serie", Season = 1, Episode = 2 }, Info = new MovieInfo { ImdbId = "tt1637727", IsSeries = true } }, CancellationToken.None);
            Assert.Equal(new[] { "GET https://opensubtitles-v3.strem.io/subtitles/series/tt1637727:1:2.json" }, s.Seen);
        }

        [Fact]
        public async Task TheKeyIsForWhatTheAddOnDoesNotHaveOrCannotAnswer()
        {
            foreach (var bad in new Func<HttpResponseMessage>[] { () => Ok(Offers()), () => new HttpResponseMessage((HttpStatusCode)500), () => Ok("<html>") })
            {
                var s = new Server { Reply = (u, b) => u.Contains("strem.io") ? bad() : Ok(Data(Item(1, "es", "X", 1))) };
                var request = new SubtitleRequest { Title = new MovieTitle { Title = "X" }, Info = new MovieInfo { ImdbId = "tt0063350" } };
                var both = new SubtitleService(new AddonSubtitles(new HttpClient(s)), new OpenSubtitlesClient(Key, new HttpClient(s)), new[] { "es" });
                Assert.Single((await both.FindAsync(request, CancellationToken.None)).Choices);
                Assert.DoesNotContain(s.Seen, x => x.Contains("strem.io") && x.EndsWith(" key"));
            }
            var down = new Server { Reply = (u, b) => new HttpResponseMessage((HttpStatusCode)500) };
            var alone = new SubtitleService(new AddonSubtitles(new HttpClient(down)), null, new[] { "es" });
            await Assert.ThrowsAsync<SubtitleException>(() => alone.FindAsync(new SubtitleRequest { Info = new MovieInfo { ImdbId = "tt0063350" } }, CancellationToken.None));
            Assert.Empty((await alone.FindAsync(new SubtitleRequest { Title = new MovieTitle { Title = "sin ficha" } }, CancellationToken.None)).Choices);
        }

        [Fact]
        public void Configuration()
        {
            var c = AppConfig.Parse("{\"openSubtitlesKey\":\"" + Key + "\",\"subtitleLanguages\":[\"CA\",\"es\",\"es\",\"../x\",7]}");
            Assert.Equal(Key, c.OpenSubtitlesKey);
            Assert.Equal(new[] { "ca", "es" }, c.SubtitleLanguages);
            Assert.DoesNotContain(Key, c.ToJson());
            Assert.NotNull(SubtitleService.FromConfig(new AppConfig(), null));                 // without a key too
            Assert.Equal(new[] { "es", "en" }, AppConfig.Parse("{\"subtitleLanguages\":[]}").SubtitleLanguages);
        }
    }
}
