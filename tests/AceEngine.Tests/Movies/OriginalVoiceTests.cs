using System.Linq;
using AceEngine.App.Movies;
using Xunit;

namespace AceEngine.Tests.Movies
{
    /// <summary>The versions with the original voices first, then the Spanish ones; and among those, the ones with more seeds.</summary>
    public sealed class OriginalVoiceTests
    {
        private static MovieRelease R(string name, int? seeds = 50, string quality = "1080p")
        {
            return new MovieRelease { Link = "magnet:?xt=urn:btih:" + new string('a', 40) + "&dn=" + System.Uri.EscapeDataString(name), Quality = quality, Container = "mkv", Seeds = seeds, Traits = ReleaseTraits.In(name) };
        }

        [Fact]
        public void TheOriginalVoicesThenTheSpanishOnesThenTheRest()
        {
            var spanish = R("The Film 1968 1080p Castellano", 900); var original = R("The Film 1968 1080p WEB-DL English", 40); var dual = R("The Film 1968 1080p Dual", 60);
            var french = R("The Film 1968 1080p TRUEFRENCH", 5000); var plain = R("The Film 1968 1080p BluRay x264", 80); var less = R("The Film 1968 1080p Castellano WEB", 30);
            Assert.Equal(new[] { plain, dual, original, spanish, less, french }, MovieText.Sort(new[] { less, french, spanish, original, dual, plain }, new OriginalVoice("en", "The Film", "La película")));
        }

        [Fact]
        public void OneThatHardlyMovesDoesNotGoBeforeAHealthyOne()
        {
            var weak = R("The Film 1968 1080p English", 2); var spanish = R("The Film 1968 1080p Castellano", 40); var dead = R("The Film 1968 2160p English", 0);
            Assert.Equal(new[] { spanish, weak, dead }, MovieText.Sort(new[] { dead, weak, spanish }, new OriginalVoice("en")));
        }

        [Fact]
        public void ForAFilmInSpanishTheSpanishVoicesAreTheOriginalOnes()
        {
            var v = new OriginalVoice("es", "La película", "La película");
            var english = R("La pelicula 1968 1080p English", 900); var plain = R("La pelicula 1968 1080p", 20); var spanish = R("La pelicula 1968 1080p Castellano", 30);
            Assert.Equal(new[] { spanish, plain, english }, MovieText.Sort(new[] { english, plain, spanish }, v));
            Assert.Equal("es", v.Heard(plain));
        }

        [Theory]
        [InlineData("The Film 1968 1080p BluRay", "en")]
        [InlineData("La pelicula 1968 1080p", "es")]
        [InlineData("La pelicula (The Film) 1968 1080p", "en")]
        [InlineData("The Film 1968 1080p Castellano", "es")]
        [InlineData("The Film 1968 1080p TRUEFRENCH", "")]
        public void WhatIsHeardIsWorkedOutWhenTheFileDoesNotSayIt(string name, string language) { Assert.Equal(language, new OriginalVoice("en", "The Film", "La película").Heard(R(name))); }

        [Theory]
        [InlineData("Germany, France", "de")]
        [InlineData("United States", "en")]
        [InlineData("Belgium", "")]
        [InlineData("", "")]
        [InlineData(null, "")]
        public void TheCountryTellsTheLanguage(string countries, string language) { Assert.Equal(language, OriginalVoice.OfCountries(countries)); }
    }
}
