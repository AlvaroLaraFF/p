using System.Linq;
using AceEngine.App.Movies;
using Xunit;

namespace AceEngine.Tests.Movies
{
    public class ReleaseTraitsTests
    {
        private static string Langs(System.Collections.Generic.IReadOnlyList<string> l) { return string.Join(",", l); }

        [Theory]
        [InlineData("Night.of.the.Living.Dead.1968.1080p.BluRay.x264-GRP.mkv", "BluRay", "H.264", "")]
        [InlineData("Sintel 2010 2160p WEB-DL HDR10+ x265", "WEB-DL", "HEVC", "HDR10+")]
        [InlineData("Sintel.2010.WEBRip.AV1", "WEBRip", "AV1", "")]
        [InlineData("Sintel 2010 UHD BluRay 2160p DV HDR HEVC REMUX", "BDRemux", "HEVC", "Dolby Vision")]
        [InlineData("Sintel (2010) [BluRay MicroHD 1080p]", "MicroHD", "", "")]
        [InlineData("Sintel.2010.HDTV.XviD", "HDTV", "XviD", "")]
        [InlineData("Sintel 2010 DVDRip", "DVDRip", "", "")]
        [InlineData("Sintel 2010 DVDScr", "Screener", "", "")]
        [InlineData("Sintel 2010", "", "", "")]
        public void HowItWasRecorded(string name, string recording, string codec, string range)
        {
            var t = ReleaseTraits.In(name);
            Assert.Equal(recording, t.Recording); Assert.Equal(codec, t.Codec); Assert.Equal(range, t.Range); Assert.False(t.Cinema);
        }

        [Theory]
        [InlineData("Sintel.2010.HDCAM.x264", "CAM")]
        [InlineData("Sintel 2010 1080p HDTS", "TS")]
        [InlineData("Sintel 2010 CAMRip", "CAM")]
        public void RecordedInACinema(string name, string recording) { var t = ReleaseTraits.In(name); Assert.True(t.Cinema); Assert.Equal(recording, t.Recording); }

        [Theory]
        [InlineData("Sintel 2010 1080p BluRay Castellano Inglés", "Castellano,Inglés", "", "")]
        [InlineData("Sintel (2010) [BDRip 1080p][Español Latino - Ingles][Subs]", "Latino,Inglés", "", "")]
        [InlineData("Sintel.2010.1080p.WEB-DL.DUAL.x264", "", "dual", "")]
        [InlineData("Sintel.2010.MULTi.1080p.BluRay", "", "varios idiomas", "")]
        [InlineData("Sintel.2010.1080p.ITA.ENG.Sub.ITA.ENG", "Italiano,Inglés", "", "Italiano,Inglés")]
        [InlineData("Sintel 2010 1080p ENG Sub ITA", "Inglés", "", "Italiano")]
        [InlineData("Sintel 2010 1080p Spanish Subs", "", "", "Español")]
        [InlineData("Sintel 2010 720p VOSE", "", "versión original", "Español")]
        [InlineData("Sintel 2010 1080p Hindi English ESubs", "Hindi,Inglés", "", "Inglés")]
        [InlineData("Sintel 2010 1080p ES-EN", "Español,Inglés", "", "")]
        [InlineData("Sintel [Castellano]", "Castellano", "", "")]
        [InlineData("[Subs Español] Sintel 2010", "", "", "Español")]
        [InlineData("The Spanish Prisoner", "", "", "")]
        [InlineData("The.Italian.Job.1969.1080p.English", "Inglés", "", "")]
        [InlineData("Sintel 2010 1080p por cat DTS-HD", "", "", "")]
        public void LanguagesOfTheSoundAndOfTheSubtitles(string name, string audio, string voices, string subs)
        {
            var t = ReleaseTraits.In(name);
            Assert.Equal(audio, Langs(t.Audio)); Assert.Equal(voices, t.Voices); Assert.Equal(subs, Langs(t.Subtitles));
        }

        [Fact]
        public void SubtitlesThatAreSaidWithoutTheirLanguageOrThatCannotBeTakenOff()
        {
            Assert.True(ReleaseTraits.In("Sintel 2010 1080p MSubs").HasSubtitles);
            var hc = ReleaseTraits.In("Sintel.2010.1080p.HC.WEBRip");
            Assert.True(hc.Burned); Assert.Equal("WEBRip", hc.Recording); Assert.False(hc.Cinema);
            Assert.Equal("web", MovieText.SourceTagFromName("Sintel.2010.1080p.HC.WEBRip"));
            Assert.False(ReleaseTraits.In("Submarine 2010 1080p").HasSubtitles);
        }

        [Theory]
        [InlineData("Sintel 2010 1080p DDP5.1", "5.1")]
        [InlineData("Sintel 2010 TrueHD Atmos 7.1", "Atmos")]
        [InlineData("Sintel 2010 1080p AAC2.0", "")]
        public void Sound(string name, string sound) { Assert.Equal(sound, ReleaseTraits.In(name).Sound); }

        [Fact]
        public void TheCardOfAPageSaysThemAfterALabel()
        {
            var t = ReleaseTraits.InPage("<script>var a='Idioma: Ruso';</script><ul><li><b>Idioma:</b> Castellano, Ingl&eacute;s</li><li><b>Subt&iacute;tulos</b>: Espa&ntilde;ol y Franc&eacute;s</li><li>Audio</li></ul><p>French cinema</p>");
            Assert.Equal("Castellano,Inglés", Langs(t.Audio)); Assert.Equal("Español,Francés", Langs(t.Subtitles));
            Assert.Empty(ReleaseTraits.InPage("<p>Language: any of the ones in the list, French or English</p>").Audio);
            Assert.Empty(ReleaseTraits.InPage(null).Audio);
        }

        [Fact]
        public void WhatOneDoesNotSayComesFromTheOther()
        {
            var t = ReleaseTraits.In("Sintel 2010 WEBRip VOSE").Or(ReleaseTraits.In("Sintel 2010 HDCAM Castellano x265"));
            Assert.Equal("WEBRip", t.Recording); Assert.False(t.Cinema); Assert.Equal("HEVC", t.Codec); Assert.Equal("Castellano", Langs(t.Audio)); Assert.Equal("Español", Langs(t.Subtitles));
        }

        [Fact]
        public void TheOnesOfACinemaGoAfterTheOthers()
        {
            var cam = new MovieRelease { Link = "a", Quality = "1080p", Seeds = 900, Traits = ReleaseTraits.In("Sintel 2010 1080p HDCAM") };
            var web = new MovieRelease { Link = "b", Quality = "720p", Seeds = 5, Traits = ReleaseTraits.In("Sintel 2010 720p WEB-DL") };
            Assert.Equal(new[] { "b", "a" }, MovieText.Sort(new[] { cam, web }).Select(r => r.Link));
        }
    }
}
