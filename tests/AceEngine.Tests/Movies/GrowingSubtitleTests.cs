using AceEngine.App.Movies;
using Xunit;

namespace AceEngine.Tests.Movies
{
    public class GrowingSubtitleTests
    {
        [Fact]
        public void TheTextsAreKeptAsTheyComeInAnyOrder()
        {
            var s = new GrowingSubtitle();
            s.Add(9000, 11000, "tercera", false);
            s.Add(1000, 3000, "<i>primera</i>\n &amp; segunda ", true);
            s.Add(1000, 3000, "<i>primera</i>\n &amp; segunda ", true);              // the same one after a seek
            Assert.Equal(2, s.Count);
            Assert.Null(s.At(999)); Assert.Equal("primera\n& segunda", s.At(1000)); Assert.Null(s.At(3000)); Assert.Equal("tercera", s.At(10999));
            s.Add(9000, 12000, "CARTEL", false);                                    // two at the same moment
            Assert.Equal("tercera\nCARTEL", s.At(11500));
            s.Add(20000, 20000, "nada", false); s.Add(21000, 22000, "<b></b> \n", true); s.Add(23000, 24000, null, false);
            Assert.Equal(2, s.Count);
        }

        [Theory]
        [InlineData("12,0,Default,,0,0,0,,{\\an8}Hola, ¿qué tal?\\NBien", "Hola, ¿qué tal?\nBien")]
        [InlineData("12,0,Default,,0,0,0,,{\\p1}m 0 0 l 100 0{\\p0}", null)]
        [InlineData("12,0,Default", null)]
        [InlineData("", null)]
        public void OfAStyledLineOnlyTheTextIsShown(string line, string expected)
        {
            var s = new GrowingSubtitle();
            s.AddStyled(0, 1000, line);
            Assert.Equal(expected, s.At(500));
        }

        [Theory]
        [InlineData("spa", "es")] [InlineData("es-419", "es")] [InlineData("ES", "es")] [InlineData("eng", "en")] [InlineData("ger", "de")] [InlineData("deu", "de")] [InlineData("und", "")] [InlineData(null, "")] [InlineData("xyz", "xyz")]
        public void EveryPlaceWritesTheLanguagesItsOwnWay(string code, string expected) { Assert.Equal(expected, Languages.Short(code)); }
    }
}
