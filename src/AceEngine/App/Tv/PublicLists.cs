using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using AceEngine.Sources;

namespace AceEngine.App.Tv
{
    /// <summary>
    /// The channels that come with the app: the ones that the channels of Spain broadcast openly, gathered by the TDTChannels project (https://github.com/LaQuay/TDTChannels), and the open ones that the
    /// iptv-org project (https://github.com/iptv-org/iptv) gathers and classifies by language, only those in Spanish. They go after the configured lists, under the same categories.
    /// </summary>
    internal static class PublicLists
    {
/// <summary>The first one that has a channel gives it: of the ones that both have, the addresses of TDTChannels worked as often or more.</summary>
        public static readonly ListSource[] Spanish =
        {
            new ListSource("https://www.tdtchannels.com/lists/tv.m3u8", "TDTChannels") { Language = "es" },
            new ListSource("https://iptv-org.github.io/iptv/languages/spa.m3u", "iptv-org") { Language = "es" }
        };

        /// <summary>Their categories, in the order they are shown.</summary>
        private static readonly string[,] Groups =
        {
            { "General", "General" }, { "News", "Noticias" }, { "Sports", "Deportes" }, { "Movies", "Cine" }, { "Series", "Series" }, { "Entertainment", "Entretenimiento" }, { "Kids", "Infantil" },
            { "Animation", "Infantil" }, { "Documentary", "Documentales" }, { "Music", "Música" }, { "Culture", "Cultura" }, { "Comedy", "Comedia" }, { "Family", "Familia" }, { "Classic", "Clásicos" },
            { "Lifestyle", "Estilo de vida" }, { "Cooking", "Cocina" }, { "Travel", "Viajes" }, { "Outdoor", "Naturaleza" }, { "Science", "Ciencia" }, { "Education", "Educación" }, { "Auto", "Motor" },
            { "Business", "Economía" }, { "Weather", "El tiempo" }, { "Public", "Instituciones" }, { "Legislative", "Instituciones" }, { "Religious", "Religión" }, { "Relax", "Relax" }, { "Shop", "Compras" },
            // those of TDTChannels
            { "Generalistas", "General" }, { "Informativos", "Noticias" }, { "Deportivos", "Deportes" }, { "Deportivos Int.", "Deportes" }, { "Infantiles", "Infantil" }, { "Musicales", "Música" },
            { "Religiosos", "Religión" }, { "Int. Europa", "General" }, { "Int. América", "General" }, { "Int. Asia", "General" }, { "Int. África", "General" }, { "Int. Otros", "General" },
            { "Andalucía", "Andalucía" }, { "Aragón", "Aragón" }, { "P. de Asturias", "Asturias" }, { "Illes Balears", "Baleares" }, { "Canarias", "Canarias" }, { "Cantabria", "Cantabria" },
            { "Castilla-La Mancha", "Castilla-La Mancha" }, { "Castilla y León", "Castilla y León" }, { "Cataluña", "Cataluña" }, { "Ceuta", "Ceuta" }, { "C. Valenciana", "Comunidad Valenciana" },
            { "Extremadura", "Extremadura" }, { "Galicia", "Galicia" }, { "La Rioja", "La Rioja" }, { "C. de Madrid", "Madrid" }, { "Melilla", "Melilla" }, { "R. de Murcia", "Murcia" },
            { "C. Foral de Navarra", "Navarra" }, { "País Vasco", "País Vasco" }, { "Eventuales", "Eventuales" }
        };
        private static readonly Dictionary<string, int> Places = Enumerable.Range(0, Groups.GetLength(0)).ToDictionary(i => Groups[i, 0], i => i, StringComparer.OrdinalIgnoreCase);

        private static readonly KeyValuePair<int, string>[] Kinds =
        {
            new KeyValuePair<int, string>(ExploreRules.FootballBit | ExploreRules.BasketballBit | ExploreRules.MotorsportBit | ExploreRules.TennisBit | ExploreRules.SportsBit, "Sports"),
            new KeyValuePair<int, string>(ExploreRules.NewsBit, "News"), new KeyValuePair<int, string>(ExploreRules.KidsBit, "Kids"), new KeyValuePair<int, string>(ExploreRules.MusicBit, "Music"),
            new KeyValuePair<int, string>(ExploreRules.DocumentariesBit, "Documentary"), new KeyValuePair<int, string>(ExploreRules.CinemaBit, "Movies"), new KeyValuePair<int, string>(ExploreRules.SeriesBit, "Series")
        };

        private static readonly Regex Notes = new Regex(@"\s*\[(?:Geo-blocked|Not 24/7)\]", RegexOptions.IgnoreCase), Size = new Regex(@"\((\d{3,4}[pi])\)"),
            Marks = new Regex(@"(?: GEO| CAT)+$"),                               // TDTChannels: only from Spain, in Catalan
            // TDTChannels also has channels of other countries: with the language at the end of the name or, some of them, only the country
            Abroad = new Regex(@"^(?:Int\. |Musicales|Religiosos|Informativos|Deportivos|Infantiles)"), FarAway = new Regex(@"^Int\. (?!América)"),
            Foreign = new Regex(@"\b(?:EN|DE|FR|IT|PT|AR|RO|NL|PL|RU|TR)(?: HD| SD| GEO)*$|\b(?:Chequia|Turquía|Grecia|Croacia|Macedonia del Norte|Bielorrusia|Estonia)\b"),
            Ours = new Regex(@"\bTVE\b|\bTV3\b|Español|Canaria|HispanTV|Guinea Ecuatorial|Agrotendencia");

        /// <summary>
        /// In Spanish, category by category and those of Spain first. Without the ones that this app cannot play: those that want to be asked by a certain program, and those that other countries keep to
        /// themselves.
        /// </summary>
        public static List<LinkEntry> Arrange(IEnumerable<LinkEntry> entries, string language)
        {
            var res = new List<KeyValuePair<int, LinkEntry>>();
            foreach (var e in entries)
            {
                bool home = e.Country == "es";
                string from = e.Group ?? "";
                if (Abroad.IsMatch(from) && (Foreign.IsMatch(e.Name) || FarAway.IsMatch(from) && !Ours.IsMatch(e.Name))) continue;
                if (e.Picky || !home && e.Name.IndexOf("[Geo-blocked]", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                int place = (e.Group ?? "").Split(';').Select(PlaceOf).Min();
                e.Group = place == int.MaxValue ? CategoryNames.OthersName : Groups[place, 1];
                e.Name = Marks.Replace(Size.Replace(Notes.Replace(e.Name, ""), "$1").Trim(), "");
                if (ChannelNames.Clean(e.Name).Length == 0) e.Name = e.Name.Replace('.', ' ');          // "Something.tv" is the name of a channel here, not advertising
                e.Language = language;
                res.Add(new KeyValuePair<int, LinkEntry>(place, e));
            }
            return res.OrderBy(x => x.Key).ThenBy(x => x.Value.Country != "es").Select(x => x.Value).ToList();
        }

        /// <summary>
        /// Several of these lists as one, by categories. A channel that an earlier list has, or that is twice in the same one, is only put once: the others go to spare, in case the one that is shown stops
        /// sending.
        /// </summary>
        public static List<LinkEntry> Join(IEnumerable<IReadOnlyList<LinkEntry>> lists, List<LinkEntry> spare)
        {
            var res = new List<LinkEntry>();
            var before = new HashSet<string>(StringComparer.Ordinal);
            foreach (var list in lists)
            {
                var twice = new HashSet<string>(StringComparer.Ordinal);
                var keys = list.Select(e => ChannelNames.Key(e.Name)).ToList();
                for (int i = 0; i < list.Count; i++) (!ChannelNames.IsCommon(keys[i]) && before.Contains(keys[i]) || !twice.Add(list[i].Group + "\n" + list[i].Name) ? spare : res).Add(list[i]);
                before.UnionWith(keys);
            }
            return res.OrderBy(e => PlaceOf(e.Group ?? "")).ToList();
        }

        /// <summary>The same with channels of any other list, whose groups can be anything: those that are not one of the categories go by what the name says.</summary>
        public static List<LinkEntry> ArrangeFound(IEnumerable<LinkEntry> entries, string language)
        {
            var all = entries.ToList();
            foreach (var e in all) if (!(e.Group ?? "").Split(';').Any(g => PlaceOf(g) != int.MaxValue)) e.Group = GroupOf(e);
            return Arrange(all, language);
        }

        /// <summary>By the name they give it or by ours.</summary>
        private static int PlaceOf(string group)
        {
            int p;
            string label = Places.TryGetValue(group.Trim(), out p) ? Groups[p, 1] : group.Trim();
            for (int i = 0; i < Groups.GetLength(0); i++) if (string.Equals(Groups[i, 1], label, StringComparison.OrdinalIgnoreCase)) return i;
            return int.MaxValue;
        }

        private static string GroupOf(LinkEntry e)
        {
            int kinds = ExploreRules.Classify(new Channel { Name = ChannelNames.Clean(e.Name), CategoryName = e.Group ?? "" });
            for (int i = 0; i < Kinds.Length; i++) if ((kinds & Kinds[i].Key) != 0) return Kinds[i].Value;
            return "";
        }
    }
}
