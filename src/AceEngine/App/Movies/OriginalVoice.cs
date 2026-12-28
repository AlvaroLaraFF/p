using System;
using System.Collections.Generic;
using System.Linq;

namespace AceEngine.App.Movies
{
    /// <summary>The language a title was made in, to tell which versions have its own voices, which ones are in Spanish and which ones are of no use to the user.</summary>
    public sealed class OriginalVoice
    {
        private static readonly string[] Spanish = { "Castellano", "Español", "Latino" };
        /// <summary>The names of ReleaseTraits.</summary>
        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "en", "Inglés" }, { "fr", "Francés" }, { "it", "Italiano" }, { "de", "Alemán" }, { "pt", "Portugués" }, { "ca", "Catalán" }, { "eu", "Euskera" }, { "gl", "Gallego" }, { "ru", "Ruso" }, { "ja", "Japonés" },
            { "ko", "Coreano" }, { "zh", "Chino" }, { "hi", "Hindi" }, { "ta", "Tamil" }, { "te", "Telugu" }, { "pl", "Polaco" }, { "tr", "Turco" }, { "ar", "Árabe" }, { "uk", "Ucraniano" }, { "cs", "Checo" },
            { "hu", "Húngaro" }, { "nl", "Neerlandés" }, { "sv", "Sueco" }
        };
        /// <summary>Only the countries that make their films in one language.</summary>
        private static readonly Dictionary<string, string> Countries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "United States", "en" }, { "USA", "en" }, { "US", "en" }, { "United Kingdom", "en" }, { "UK", "en" }, { "GB", "en" }, { "Canada", "en" }, { "CA", "en" }, { "Australia", "en" }, { "AU", "en" }, { "New Zealand", "en" },
            { "NZ", "en" }, { "Ireland", "en" }, { "IE", "en" }, { "Spain", "es" }, { "ES", "es" }, { "Mexico", "es" }, { "MX", "es" }, { "Argentina", "es" }, { "AR", "es" }, { "Colombia", "es" }, { "CO", "es" },
            { "Chile", "es" }, { "CL", "es" }, { "Peru", "es" }, { "PE", "es" }, { "Uruguay", "es" }, { "UY", "es" }, { "Venezuela", "es" }, { "VE", "es" }, { "Cuba", "es" }, { "France", "fr" }, { "FR", "fr" }, { "Italy", "it" },
            { "IT", "it" }, { "Germany", "de" }, { "DE", "de" }, { "West Germany", "de" }, { "Austria", "de" }, { "AT", "de" }, { "Portugal", "pt" }, { "PT", "pt" }, { "Brazil", "pt" }, { "BR", "pt" }, { "Russia", "ru" },
            { "RU", "ru" }, { "Soviet Union", "ru" }, { "Japan", "ja" }, { "JP", "ja" }, { "South Korea", "ko" }, { "KR", "ko" }, { "China", "zh" }, { "CN", "zh" }, { "Hong Kong", "zh" }, { "HK", "zh" }, { "Taiwan", "zh" },
            { "TW", "zh" }, { "Poland", "pl" }, { "PL", "pl" }, { "Turkey", "tr" }, { "TR", "tr" }, { "Czech Republic", "cs" }, { "CZ", "cs" }, { "Hungary", "hu" }, { "HU", "hu" }, { "Netherlands", "nl" }, { "NL", "nl" },
            { "Sweden", "sv" }, { "SE", "sv" }, { "Denmark", "da" }, { "DK", "da" }, { "Norway", "no" }, { "NO", "no" }, { "Ukraine", "uk" }, { "UA", "uk" }
        };

        /// <summary>Two letters; empty = it is not known.</summary>
        public readonly string Language;
        private readonly string _original, _spanish;

        /// <param name="original">Its title in its own language, or in English; empty if it is not known.</param>
        public OriginalVoice(string language, string original = "", string spanish = "")
        {
            Language = language ?? "";
            _original = MovieText.Key(original); _spanish = MovieText.Key(spanish);
        }

        /// <summary>"Germany, France" -> "de"; empty if it cannot be told.</summary>
        public static string OfCountries(string countries)
        {
            string l;
            return Countries.TryGetValue((countries ?? "").Split(',')[0].Trim(), out l) ? l : "";
        }

        /// <summary>0 = it has the original voices, 1 = it is in Spanish, 2 = in some other language.</summary>
        internal int Place(MovieRelease r)
        {
            string name;
            bool mine = r.Traits.Audio.Any(Spanish.Contains);
            if (Language == "es") return mine || r.Traits.Audio.Count == 0 ? 0 : 2;
            Names.TryGetValue(Language.Length > 0 ? Language : "en", out name);                      // most of what is looked for is in English
            if (r.Traits.Audio.Contains(name) || r.Traits.Voices.Length > 0) return 0;              // "dual" and "multi" are the original voices and some more
            if (mine || r.Language.StartsWith("es", StringComparison.OrdinalIgnoreCase)) return 1;
            if (r.Traits.Audio.Count > 0) return name == null ? 0 : 2;
            // Whoever changes the voices says it. The exception is the one that only has the Spanish title: it is of a Spanish site
            var key = " " + MovieText.Key(MacedoniaMovieSource.NameOf(r.Link)) + " ";
            return _spanish.Length > 0 && _original.Length > 0 && _spanish != _original && key.Contains(" " + _spanish + " ") && !key.Contains(" " + _original + " ") ? 1 : 0;
        }

        /// <summary>Both would be heard in the same language, as far as it is known.</summary>
        public bool Alike(MovieRelease a, MovieRelease b) { return Place(a) == Place(b); }

        /// <summary>The language that is most likely heard, for when the file does not say it; empty if it cannot be told.</summary>
        public string Heard(MovieRelease r) { int p = Place(r); return p == 0 ? Language : p == 1 ? "es" : ""; }
    }
}
