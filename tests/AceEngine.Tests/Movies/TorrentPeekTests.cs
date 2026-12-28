using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using AceEngine.App.Movies;
using AceEngine.Tests.P2P;
using AceEngine.Tests.Tv2;
using Xunit;

namespace AceEngine.Tests.Movies
{
    public class TorrentPeekTests
    {
        private static Tv2Response Torrent(string announce, params string[] files)
        {
            var t = TestTorrent.Create(0, 16384, "Serie.S01.1080p.WEB-DL", announce, 1, files.Select((f, i) => new KeyValuePair<string, byte[]>(f, new byte[f.EndsWith("srt") ? 50 : 40000 + i])).ToList());
            return new Tv2Response { Body = t.TorrentBytes, ContentType = "application/x-bittorrent" };
        }
        private static string Row(string link, string name) { return "<a href=\"/dl/" + link + "\">" + name + "</a> "; }

        private static async Task<List<MovieRelease>> Find(Func<string, Tv2Response> answer)
        {
            using (var server = new Tv2HttpServer(answer))
            {
                var source = new MacedoniaMovieSource(new MacedoniaEntry
                {
                    Domain = server.Url, Status = "alive", Categories = new[] { "torrent" },
                    Recipes = new[] { new Recipe { Type = "search", Method = "GET", Path = "/search", QueryParam = "q", Params = new[] { "q" } } }
                });
                var service = new MovieService(new MovieSearch(new[] { source }), null);
                return (await service.FindReleasesAsync(new MovieInfo { IsSeries = true, Title = "Serie", OriginalTitle = "Serie" }, 1, 2, _ => { }, CancellationToken.None)).Releases;
            }
        }

        [Fact]
        public async Task OnlyTheTorrentsWithTheEpisodeAreOfferedAndItIsSaidHowTheyHaveIt()
        {
            var found = await Find(path =>
            {
                switch (path)
                {
                    case "/dl/Serie.S01E02.720p.torrent": return Torrent(null, "Serie.S01E02.720p.Castellano.mkv");
                    case "/dl/Serie.S01.1080p.torrent": return Torrent(null, "Serie.S01E01.mkv", "Serie.S01E02.HEVC.mkv", "Subs/Serie.S01E02.es.srt");
                    case "/dl/Serie.S01.480p.torrent": return Torrent(null, "Serie.S01E01.mkv", "Serie.S01E03.mkv");
                    case "/dl/Serie.S01E02.2160p.torrent": return Tv2Response.Text("<html>log in</html>", "text/html");
                    case "/dl/Serie.S01E02.SD.torrent": return new Tv2Response { Status = 404 };
                    case "/dl/Serie.S01E02.HDTV.torrent": return new Tv2Response { Status = 503 };
                }
                return Tv2Response.Text("<html><body>" + Row("Serie.S01E02.720p.torrent", "a") + Row("Serie.S01.1080p.torrent", "b") + Row("Serie.S01.480p.torrent", "c") + Row("Serie.S01E02.2160p.torrent", "d")
                    + Row("Serie.S01E02.SD.torrent", "e") + Row("Serie.S01E02.HDTV.torrent", "f") + "</body></html>", "text/html");
            });

            Assert.Equal(new[] { "1080p", "", "720p" }, found.Select(r => r.Quality));                 // the Spanish voices after the original ones; neither the season without it, nor the page, nor the one that is not there
            Assert.Equal(new[] { EpisodeFit.Inside, EpisodeFit.Exact, EpisodeFit.Exact }, found.Select(r => r.Fit));
            Assert.Equal(new[] { true, false, true }, found.Select(r => r.Checked));                   // the server that fails now may not later
            Assert.Equal(40001, found[0].SizeBytes); Assert.Equal("mkv", found[0].Container);          // of the episode, not of the season
            Assert.Equal("HEVC", found[0].Traits.Codec); Assert.Equal("WEB-DL", found[0].Traits.Recording); Assert.Equal(new[] { "Español" }, found[0].Traits.Subtitles);
            Assert.Equal(new[] { "Castellano" }, found[2].Traits.Audio);
        }

        [Fact]
        public async Task TheSameTorrentInTwoAddressesIsOneVersion()
        {
            var same = Torrent(null, "Serie.S01E02.mkv");
            var found = await Find(path => path.StartsWith("/dl/") ? same : Tv2Response.Text("<html><body>" + Row("1/Serie.S01E02.torrent", "a") + Row("2/Serie.S01E02.torrent", "b") + "</body></html>", "text/html"));
            Assert.Single(found);
        }

        [Fact]
        public void AMagnetSaysItOnlyWithItsName()
        {
            var r = new MovieRelease { Link = "magnet:?xt=urn:btih:" + new string('a', 40), Season = 1, Episode = 2 };
            Assert.True(new TorrentPeek().LookAsync(r, CancellationToken.None).Result); Assert.False(r.Checked);
        }

        [Fact]
        public void TheOnesThatDoNotSayTheEpisodeGoAfterTheOnesThatDo()
        {
            var unsure = new MovieRelease { Link = "a", Quality = "2160p", Seeds = 9, Fit = EpisodeFit.Unsure };
            var sure = new MovieRelease { Link = "b", Quality = "720p", Seeds = 1, Fit = EpisodeFit.Exact };
            Assert.Equal(new[] { "b", "a" }, MovieText.Sort(new[] { unsure, sure }).Select(r => r.Link));
        }
    }
}
