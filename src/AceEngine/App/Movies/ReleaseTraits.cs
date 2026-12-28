using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace AceEngine.App.Movies
{
    /// <summary>
    /// What a version says of itself in its name, or in its page: how it was recorded, the codec, the languages of the sound and the subtitles. It is what its author wrote, not what the file
    /// has. Languages are only looked for after the title: "The Spanish Prisoner" is one.
    /// </summary>
    public sealed class ReleaseTraits
    {
        private const RegexOptions Any = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, Exact = RegexOptions.CultureInvariant;
        private const string From = @"(?<![\p{L}\p{N}])(?:", To = @")(?![\p{L}\p{N}])";
        private static readonly string[] Nothing = new string[0];

        public static readonly ReleaseTraits None = new ReleaseTraits();

        /// <summary>"WEB-DL", "BluRay", "BDRemux", "CAM"... or empty.</summary>
        public string Recording { get; private set; } = "";
        /// <summary>Recorded in a cinema.</summary>
        public bool Cinema { get; private set; }
        /// <summary>"HEVC", "H.264"... or empty.</summary>
        public string Codec { get; private set; } = "";
        /// <summary>"HDR10+", "Dolby Vision"... or empty.</summary>
        public string Range { get; private set; } = "";
        /// <summary>"5.1", "Atmos"... or empty.</summary>
        public string Sound { get; private set; } = "";
        /// <summary>Languages of the sound, in the order they are named.</summary>
        public IReadOnlyList<string> Audio { get; private set; } = Nothing;
        /// <summary>"dual", "varios idiomas" or "versión original", said without naming the languages; or empty.</summary>
        public string Voices { get; private set; } = "";
        public bool HasSubtitles { get; private set; }
        /// <summary>They are part of the picture and cannot be taken off.</summary>
        public bool Burned { get; private set; }
        public IReadOnlyList<string> Subtitles { get; private set; } = Nothing;

        private sealed class Tongue { public string Name; public Regex Words; }

        /// <summary>The compound ones first. The codes that are also a word ("por", "cat") only count in capitals.</summary>
        private static readonly string[][] Languages =
        {
            new[] { "Latino", @"(?:espa[nñ]ol|spanish)[ -]+lat(?:in[oa]?|am)?|latino|lat" },
            new[] { "Castellano", @"(?:espa[nñ]ol|spanish)[ -]+(?:castellano|castilian|de espa[nñ]a)|castellano|castilian|cast" },
            new[] { "Español", "espa[nñ]ol|spanish|esp|spa" }, new[] { "Inglés", "ingl[eé]s|english|eng|(?-i:ING)" }, new[] { "Francés", "franc[eé]s|(?:true)?french|vff|vfq|vf2|(?-i:VF|FRE|FRA)" },
            new[] { "Italiano", "italiano?|ita" }, new[] { "Alemán", "alem[aá]n|german|deutsch|(?-i:GER|DEU)" }, new[] { "Portugués", "portugu[eéê]s|portuguese|pt-?br|dublado|(?-i:POR)" },
            new[] { "Catalán", "catal[aà]n?|(?-i:CAT)" }, new[] { "Euskera", "euskera|basque" }, new[] { "Gallego", "gallego|galego" }, new[] { "Ruso", "ruso|russian|rus" },
            new[] { "Japonés", "japon[eé]s|japanese|jpn|(?-i:JAP)" }, new[] { "Coreano", "coreano|korean|(?-i:KOR)" }, new[] { "Chino", "chino|chinese|mandarin|(?-i:CHI|CHS|CHT)" },
            new[] { "Hindi", "hindi|(?-i:HIN)" }, new[] { "Tamil", "tamil|(?-i:TAM)" }, new[] { "Telugu", "telugu|(?-i:TEL)" }, new[] { "Polaco", "polaco|polish|(?-i:POL)" },
            new[] { "Turco", "turco|turkish|(?-i:TUR)" }, new[] { "Árabe", "[aá]rabe|arabic|(?-i:ARA)" }, new[] { "Ucraniano", "ucraniano|ukrainian|ukr" }, new[] { "Checo", "checo|czech|(?-i:CZE)" },
            new[] { "Húngaro", "h[uú]ngaro|hungarian|(?-i:HUN)" }, new[] { "Neerlandés", "neerland[eé]s|dutch" }, new[] { "Sueco", "sueco|swedish|(?-i:SWE)" }
        };
        private static readonly string AnyLanguage = string.Join("|", Languages.Select(l => l[1]));
        private static readonly List<Tongue> Tongues = Languages.Select(l => new Tongue { Name = l[0], Words = new Regex(From + l[1] + To, Any) }).ToList();

        private static readonly Dictionary<string, string> TwoLetters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "ES", "Español" }, { "EN", "Inglés" }, { "FR", "Francés" }, { "IT", "Italiano" }, { "DE", "Alemán" }, { "PT", "Portugués" }, { "CA", "Catalán" }, { "RU", "Ruso" }, { "JP", "Japonés" }, { "JA", "Japonés" }, { "KO", "Coreano" }
        };
        /// <summary>"ES-EN": alone they could be anything.</summary>
        private static readonly Regex Pair = new Regex(@"(?<![\p{L}\p{N}])[A-Z]{2}(?:\s?[-+&/,]\s?[A-Z]{2})+(?![\p{L}\p{N}])", Exact);

        private static readonly Regex SubtitleWords = new Regex(
            @"(?:" + From + @"(?<before>" + AnyLanguage + @")" + To + @"[ -]+)?" + From
            + @"(?<vose>vose)|(?<vos>vost?)|(?<vostfr>vostfr)|(?<esub>e-?subs?)|(?<port>legendad[oa]s?)|(?<es>subtitulad[oa]s?)|(?<burned>hc|hard-?(?:coded )?subs?)|(?:multi|m)[ -]?subs?|sub(?:s|bed|t[ií]tulos?|titles?)?"
            + To + @"(?<after>(?:(?:[ :+,/&-]|" + From + "e|y|and|en|in" + To + ")+" + From + AnyLanguage + To + ")*)", Any);
        private static readonly Regex VoicesWords = new Regex(From + @"(?<dual>dual(?:[ -]?(?:audio|lat(?:ino)?))?)|(?<multi>multi(?:[ -]?(?:audio|lang(?:uages?)?))?)|(?<vo>v\.?o\.?)" + To, Any);

        private sealed class Kind { public string Name; public Regex Words; public Kind(string name, string words, RegexOptions o = Any) { Name = name; Words = new Regex(From + words + To, o); } }

        /// <summary>The first that is found, so the ones that say more go first: "BluRay MicroHD" is a MicroHD.</summary>
        private static readonly Kind[] Recordings =
        {
            new Kind("CAM", @"(?:hd|hq)?-?cam(?:-?rip)?"), new Kind("TS", @"(?:hd|hq)-?ts|telesync|ts-?rip|(?-i:TS)"), new Kind("TC", @"(?:hd|hq)-?tc|telecine|(?-i:TC)"),
            new Kind("Screener", @"(?:dvd|web|bd|br|hd)?-?scr(?:eener)?"), new Kind("BDRemux", @"(?:bd|uhd)-?remux|blu-?ray.*remux|remux.*blu-?ray"), new Kind("Remux", "remux"), new Kind("MicroHD", @"micro-?hd"),
            new Kind("BDRip", @"b[dr]-?rip"), new Kind("WEB-DL", @"web[ -]?dl"), new Kind("WEBRip", @"web-?rip"), new Kind("HDRip", @"hd-?rip"), new Kind("DVDRip", @"dvd-?rip"),
            new Kind("BluRay", @"blu-?ray|bdmv|bd(?:25|50|66|100)"), new Kind("HDTV", @"hdtv(?:-?rip)?"), new Kind("TV", @"pdtv|dsr|sat-?rip|tv-?rip|dvb(?:-?rip)?"), new Kind("DVD", @"dvd(?:-?[r59])?"),
            new Kind("VHS", @"vhs(?:-?rip)?"), new Kind("WEB", @"web|amzn|hmax|dsnp|atvp|pcok|(?-i:NF)")
        };
        private static readonly string[] Cinemas = { "CAM", "TS", "TC" };
        private static readonly Kind[] Codecs = { new Kind("AV1", "av1"), new Kind("HEVC", @"[xh][ .]?265|hevc"), new Kind("H.264", @"[xh][ .]?264|avc"), new Kind("XviD", "xvid|divx") };
        private static readonly Kind[] Ranges = { new Kind("Dolby Vision", @"dolby[ .-]?vision|dovi|(?-i:DV)"), new Kind("HDR10+", @"hdr10(?:\+|plus)"), new Kind("HDR", @"hdr(?:10)?") };
        private static readonly Regex Atmos = new Regex(From + "atmos" + To, Any), Channels = new Regex(@"(?<![0-9.])([57])[. ]1(?![0-9])", Exact);

        private static readonly Regex Dots = new Regex("[._]+", Exact), Brackets = new Regex(@"[\[\](){}|]+", Exact);

        /// <summary>What the names say; the first that says something of each thing is the one that counts.</summary>
        public static ReleaseTraits In(params string[] names)
        {
            var res = None;
            foreach (var n in names) if (!string.IsNullOrWhiteSpace(n)) res = res.Or(Read(MovieText.AfterTitle(n)));
            return res;
        }

        private static ReleaseTraits Read(string text)
        {
            if (text.Length == 0) return None;
            var t = new ReleaseTraits { Recording = First(Recordings, text), Codec = First(Codecs, text), Range = First(Ranges, text) };
            t.Cinema = Cinemas.Contains(t.Recording);
            var ch = Channels.Match(text);
            t.Sound = Atmos.IsMatch(text) ? "Atmos" : ch.Success ? ch.Groups[1].Value + ".1" : "";
            t.ReadLanguages(Brackets.Replace(Dots.Replace(text, " "), " | "));                      // in "[Inglés][Subs]" one has nothing to do with the other
            return t;
        }

        private static string First(Kind[] kinds, string text) { var k = kinds.FirstOrDefault(x => x.Words.IsMatch(text)); return k == null ? "" : k.Name; }

        private void ReadLanguages(string text)
        {
            var subs = new List<string>();
            text = SubtitleWords.Replace(text, m =>
            {
                HasSubtitles = true;
                var after = Named(m.Groups["after"].Value);
                if (m.Groups["vose"].Success) { Voices = "versión original"; after = after.Count > 0 ? after : new List<string> { "Español" }; }
                else if (m.Groups["vostfr"].Success) { Voices = "versión original"; after = new List<string> { "Francés" }; }
                else if (m.Groups["vos"].Success) Voices = "versión original";
                else if (m.Groups["esub"].Success && after.Count == 0) after.Add("Inglés");
                else if (m.Groups["port"].Success && after.Count == 0) after.Add("Portugués");
                else if (m.Groups["es"].Success && after.Count == 0) after.Add("Español");
                if (m.Groups["burned"].Success) Burned = true;
                bool own = after.Count == 0;                                                       // "Spanish Subs"; in "ENG Sub ITA" the first one is the sound
                subs.AddRange(own ? Named(m.Groups["before"].Value) : after);
                return own ? " " : " " + m.Groups["before"].Value + " ";
            });
            Subtitles = subs.Distinct().ToList();
            Audio = Named(text);
            var v = VoicesWords.Match(text);
            if (v.Success && Voices.Length == 0) Voices = v.Groups["dual"].Success ? "dual" : v.Groups["multi"].Success ? "varios idiomas" : "versión original";
        }

        private static List<string> Named(string text)
        {
            var found = new List<KeyValuePair<int, string>>();
            foreach (var l in Tongues)
                text = l.Words.Replace(text, m => { found.Add(new KeyValuePair<int, string>(m.Index, l.Name)); return new string(' ', m.Length); });
            foreach (Match m in Pair.Matches(text))
            {
                var codes = Regex.Matches(m.Value, "[A-Z]{2}").Cast<Match>().Select(c => c.Value).ToList();
                if (codes.All(TwoLetters.ContainsKey)) found.AddRange(codes.Select((c, i) => new KeyValuePair<int, string>(m.Index + i, TwoLetters[c])));
            }
            return found.OrderBy(f => f.Key).Select(f => f.Value).Distinct().ToList();
        }

        private static readonly Regex Hidden = new Regex(@"<(script|style)\b.*?</\1\s*>|<[^>]*>", Any | RegexOptions.Singleline), Spaces = new Regex(@"\s+", Exact);
        private static readonly Regex AudioLabel = new Regex(From + "idiomas?|audios?|languages?" + To + @"\s*:\s*([^:]{2,80})", Any), SubtitleLabel = new Regex(From + @"subt[ií]tulos?|subtitles?|subs?" + To + @"\s*:\s*([^:]{2,80})", Any);

        /// <summary>What the card of a page says: "Idioma: Castellano, Inglés", "Subtitles: English".</summary>
        public static ReleaseTraits InPage(string html)
        {
            var text = Spaces.Replace(WebUtility.HtmlDecode(Hidden.Replace(html ?? "", " ")), " ");
            var t = new ReleaseTraits { Audio = Labelled(AudioLabel, text), Subtitles = Labelled(SubtitleLabel, text) };
            t.HasSubtitles = t.Subtitles.Count > 0;
            return t;
        }

        /// <summary>Only the languages that follow the label one after the other: farther there may be the ones of something else.</summary>
        private static IReadOnlyList<string> Labelled(Regex label, string text)
        {
            foreach (Match m in label.Matches(text))
            {
                var run = Run.Match(m.Groups[1].Value);
                if (run.Success) { var l = Named(run.Value); if (l.Count > 0) return l; }
            }
            return Nothing;
        }
        private static readonly Regex Run = new Regex("^(?:" + From + AnyLanguage + To + @"(?:[ ,;/|+&()-]|" + From + "y|e|and" + To + ")*)+", Any);

        /// <summary>The subtitles that come as files next to the video: "Film.es.srt", "Subs/English.srt".</summary>
        internal static ReleaseTraits OfSubtitleFiles(IEnumerable<string> paths)
        {
            var names = paths.Select(p => Dots.Replace(p.Substring(p.LastIndexOf('/') + 1), " ")).ToList();
            if (names.Count == 0) return None;
            return new ReleaseTraits { HasSubtitles = true, Subtitles = names.SelectMany(n =>
            {
                var words = n.Split(' ');                                                          // the language is the last word before the extension
                string two;
                return words.Length > 2 && TwoLetters.TryGetValue(words[words.Length - 2].ToUpperInvariant(), out two) ? new List<string> { two } : Named(words.Length > 1 ? words[words.Length - 2] : n);
            }).Distinct().ToList() };
        }

        /// <summary>This, and what it does not say, from the other.</summary>
        public ReleaseTraits Or(ReleaseTraits o)
        {
            if (o == null || o == None) return this;
            if (this == None) return o;
            bool sound = Audio.Count > 0 || Voices.Length > 0 && o.Audio.Count == 0;
            return new ReleaseTraits
            {
                Recording = Recording.Length > 0 ? Recording : o.Recording, Cinema = Recording.Length > 0 ? Cinema : o.Cinema, Codec = Codec.Length > 0 ? Codec : o.Codec, Range = Range.Length > 0 ? Range : o.Range,
                Sound = Sound.Length > 0 ? Sound : o.Sound, Audio = sound ? Audio : o.Audio, Voices = Voices.Length > 0 ? Voices : o.Voices,
                HasSubtitles = HasSubtitles || o.HasSubtitles, Burned = Burned || o.Burned, Subtitles = Subtitles.Count > 0 ? Subtitles : o.Subtitles
            };
        }
    }
}
