using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using AceEngine.App.Tv;
using AceEngine.Sources;
using AceEngine.Tests.Tv2;
using Xunit;

namespace AceEngine.Tests.Tv
{
    /// <summary>The open channels in Spanish that come with the app, by categories.</summary>
    public sealed class PublicListsTests
    {
        private const string List = "#EXTM3U\n" +
            "#EXTINF:-1 tvg-id=\"Uno.mx@SD\" tvg-logo=\"\" group-title=\"News\",Noticias Uno (720p) [Not 24/7]\nhttps://a.example/1.m3u8\n" +
            "#EXTINF:-1 tvg-id=\"Dos.es@SD\" group-title=\"Animation;Kids\",Canal Dos (1080p) [Geo-blocked]\nhttps://a.example/2.m3u8\n" +
            "#EXTINF:-1 tvg-id=\"Tres.ar@SD\" group-title=\"Movies\",Canal Tres [Geo-blocked]\nhttps://a.example/3.m3u8\n" +
            "#EXTINF:-1 tvg-id=\"Cuatro.es@HD\" group-title=\"News\",Noticias Cuatro (576p)\nhttps://a.example/4.m3u8\n" +
            "#EXTINF:-1 tvg-id=\"Cinco.es\" http-referrer=\"https://b.example/\" group-title=\"News\",Canal Cinco\n#EXTVLCOPT:http-referrer=https://b.example/\nhttps://a.example/5.m3u8\n" +
            "#EXTINF:-1 tvg-id=\"\" group-title=\"Undefined\",Canal Seis\n#EXTVLCOPT:http-user-agent=X\nhttps://a.example/6.m3u8\n" +
            "#EXTINF:-1 tvg-id=\"\" group-title=\"Undefined\",Canal Siete\nhttps://a.example/7.m3u8\n" +
            "#EXTINF:-1 tvg-id=\"Ocho.us\" group-title=\"General\",English Name TV\nhttps://a.example/8.m3u8\n";

        [Fact]
        public void TheyAreInSpanishCategoriesWithThoseOfSpainFirst()
        {
            var all = PublicLists.Arrange(M3uParser.Parse(List), "es");
            Assert.Equal(new[] { "General: English Name TV", "Noticias: Noticias Cuatro 576p", "Noticias: Noticias Uno 720p", "Infantil: Canal Dos 1080p", "Otros: Canal Siete" }, all.Select(e => e.Group + ": " + e.Name));
            Assert.All(all, e => Assert.Equal("es", e.Language));
        }

        [Fact]
        public void ThoseOfSpainKeepTheirRegionAndTheForeignOnesAreLeftOut()
        {
            Func<string, string, string> of = (group, name) => "#EXTINF:-1 group-title=\"" + group + "\"," + name + "\nhttp://tv.test/" + Uri.EscapeDataString(name) + ".m3u8\n";
            var all = PublicLists.Arrange(M3uParser.Parse("#EXTM3U\n" + of("Eventuales", "Uno (RTVE)") + of("C. Valenciana", "Dos") + of("Generalistas", "Tres GEO") + of("Cataluña", "Cuatro GEO CAT") + of("Musicales", "Cinco Italia IT")
                + of("Musicales", "Seis España") + of("Musicales", "Siete Croacia") + of("Int. América", "Ocho México") + of("Int. América", "Nueve USA EN") + of("Int. Asia", "Diez India")
                + of("Int. Asia", "TVE Internacional Asia") + of("Galicia", "Once PT") + of("Deportivos", "Doceavo.tv")), "es");
            Assert.Equal(new[] { "General: Tres", "General: Ocho México", "General: TVE Internacional Asia", "Deportes: Doceavo tv", "Música: Seis España", "Cataluña: Cuatro", "Comunidad Valenciana: Dos", "Galicia: Once PT", "Eventuales: Uno (RTVE)" },
                all.Select(e => e.Group + ": " + e.Name));
        }

        [Fact]
        public void AChannelOfTwoListsIsPutOnceAndTheOtherAddressIsKept()
        {
            Func<string, string, string, LinkEntry> of = (group, name, at) => LinkEntry.FromUrl(name, "http://tv.test/" + at + ".m3u8", group);
            var spare = new List<LinkEntry>();
            var all = PublicLists.Join(new[]
            {
                new[] { of("General", "Tele Uno", "a1"), of("General", "Tele Uno", "a2"), of("General", "Canal 6", "a3"), of("Galicia", "Tele Dos", "a4") },
                new[] { of("Noticias", "Tele Uno 1080p", "b1"), of("Cine", "Tele Tres", "b2"), of("General", "Canal 6", "b3"), of("Otros", "Tele Cuatro", "b4") }
            }, spare);
            Assert.Equal(new[] { "a1", "a3", "b3", "b2", "a4", "b4" }, all.Select(e => e.Url.Substring(15, 2)));
            Assert.Equal(new[] { "a2", "b1" }, spare.Select(e => e.Url.Substring(15, 2)));
        }

        [Fact]
        public async Task TheyGoAfterTheConfiguredListsAndAreKeptWithTheirLanguage()
        {
            string dir = TvTempDir.Create();
            try
            {
                var server = new Tv2HttpServer(path => Tv2Response.Text(path.StartsWith("/mine") ? "#EXTM3U\n#EXTINF:-1 group-title=\"NOTICIAS\",Mi canal\nhttps://c.example/9.m3u8\n" : List, "audio/x-mpegurl"));
                var cfg = new AppConfig(); cfg.Lists.Add(new ListSource(server.Url + "/mine.m3u"));
                var ours = new[] { new ListSource(server.Url + "/spa.m3u") { Language = "es" } };
                for (int time = 0; time < 2; time++)                                               // the second one without network: with the copy of the disk
                {
                    using (var loader = new ListLoader())
                    using (var catalog = new CatalogService(cfg, loader, dir) { Others = ours })
                    {
                        catalog.Start(); await catalog.LoadTask;
                        Assert.Equal(new[] { "Noticias", "General", "Infantil", "Otros" }, catalog.Categories.Select(c => c.Name));
                        Assert.Equal(new[] { "Mi canal", "Noticias Cuatro 576p", "Noticias Uno 720p" }, catalog.Categories[0].Channels.Select(c => c.Name));
                        Assert.Equal("es", catalog.Channels.Single(c => c.Name == "English Name TV").Language);
                    }
                    server.Dispose();
                }
            }
            finally { TvTempDir.Delete(dir); }
        }

        [Fact]
        public void AListSaysTheLanguageOfItsChannelsIfItKnowsIt()
        {
            var entries = M3uParser.Parse("#EXTM3U\n#EXTINF:-1 tvg-language=\"English\" tvg-country=\"GB\",Canal\nhttps://a.example/1.m3u8\n#EXTINF:-1,Otro\nhttps://a.example/2.m3u8\n");
            Assert.Equal("en", entries[0].Language); Assert.Equal("gb", entries[0].Country); Assert.Equal("", entries[1].Language); Assert.Equal("", entries[1].Country);
            Assert.Equal(new[] { "en", "" }, CatalogBuilder.Build(entries).Channels.Select(c => c.Language));
        }

        [Fact]
        public void TheConfigurationCanLeaveThemOut()
        {
            Assert.True(new AppConfig().PublicChannels);
            var off = AppConfig.Parse("{\"publicChannels\": false}");
            Assert.False(off.PublicChannels); Assert.False(AppConfig.Parse(off.ToJson()).PublicChannels);
        }

        [Fact]
        public void TheBuiltInListsAreAlwaysThereAndGoFirst()
        {
            Assert.Equal(2, BuiltInLists.All.Length);
            Assert.All(BuiltInLists.All, l => { string code; Assert.Equal(InputKind.Code, InputClassifier.Classify(l.Code, out code)); });
            Assert.Equal(BuiltInLists.All, BuiltInLists.With(false));
            Assert.Equal(BuiltInLists.All.Concat(PublicLists.Spanish), BuiltInLists.With(true));
        }
    }
}
