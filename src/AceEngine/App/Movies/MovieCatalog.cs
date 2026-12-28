using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.Util;

namespace AceEngine.App.Movies
{
    /// <summary>A row of the catalogue ("Películas populares", "Netflix"...). Its titles are asked for by pages with IMovieService.GetCatalogPageAsync.</summary>
    public sealed class CatalogRow
    {
        public string Id = "", Title = "";
        /// <summary>With TmdbClient, what is asked for: films, series, or a list with both. With films and series, the page takes one of each in turn.</summary>
        internal string Films, Series, Both;
    }

    /// <summary>A title of the catalogue: its card. Found = where it is, when the row comes from a source and it is already known (null = it has to be looked for).</summary>
    public sealed class CatalogItem
    {
        public MovieInfo Info;
        public MovieTitle Found;
        /// <summary>It was left half way.</summary>
        public WatchedTitle Watched;
    }

    /// <summary>
    /// The rows of TmdbClient (AddonCards has its own). They say what exists and what people look at, not what can be played: that is only known when the servers are asked for a title.
    /// The platform of each title is JustWatch's data, which TMDB asks to be named.
    /// </summary>
    internal static class MovieCatalog
    {
        public const string Region = "ES";
        /// <summary>The languages, besides the Spanish of Spain, in which a server may keep a film.</summary>
        public static readonly string[] OtherLanguages = { "es-MX", "pt-BR", "en-US" };
        public const string ArchiveId = "archive";

        /// <summary>The name shown and the ones TMDB may have for it, best first (they change: "HBO Max" was "Max" for a while).</summary>
        private static readonly string[][] Platforms =
        {
            new[] { "Netflix", "netflix" }, new[] { "Prime Video", "amazon prime video", "prime video" }, new[] { "Disney+", "disney plus" }, new[] { "HBO Max", "hbo max", "max" },
            new[] { "Apple TV", "apple tv plus", "apple tv" }, new[] { "Movistar Plus+", "movistar plus plus", "movistar plus" }, new[] { "SkyShowtime", "skyshowtime" }, new[] { "Filmin", "filmin" }
        };

        // the genre ids of TMDB (genre/movie/list)
        private static readonly KeyValuePair<int, string>[] Genres =
        {
            Genre(28, "Acción"), Genre(35, "Comedia"), Genre(53, "Suspense"), Genre(878, "Ciencia ficción"), Genre(27, "Terror"), Genre(18, "Drama"), Genre(16, "Animación"), Genre(99, "Documentales")
        };

        private static KeyValuePair<int, string> Genre(int id, string name) { return new KeyValuePair<int, string>(id, name); }

        /// <param name="providers">The platforms TMDB knows in the country: name and id.</param>
        public static List<CatalogRow> Rows(IReadOnlyList<KeyValuePair<string, long>> providers)
        {
            var rows = new List<CatalogRow>
            {
                new CatalogRow { Id = "trending", Title = "Lo más visitado de la semana", Both = "trending/all/week?" },
                new CatalogRow { Id = "films", Title = "Películas populares", Films = "movie/popular?region=" + Region },
                new CatalogRow { Id = "series", Title = "Series populares", Series = "trending/tv/week?" },
                new CatalogRow { Id = "cinemas", Title = "En cines", Films = "movie/now_playing?region=" + Region }
            };
            foreach (var p in Platforms)
            {
                var id = p.Skip(1).Select(name => providers.Where(x => PlatformKey(x.Key) == name).Select(x => x.Value).FirstOrDefault()).FirstOrDefault(x => x > 0);
                if (id <= 0) continue;
                var q = "?include_adult=false&sort_by=popularity.desc&watch_region=" + Region + "&with_watch_monetization_types=flatrate&with_watch_providers=" + id;
                rows.Add(new CatalogRow { Id = "platform:" + id, Title = p[0], Films = "discover/movie" + q, Series = "discover/tv" + q });
            }
            rows.Add(new CatalogRow { Id = "top-films", Title = "Las películas mejor valoradas", Films = "movie/top_rated?region=" + Region });
            rows.Add(new CatalogRow { Id = "top-series", Title = "Las series mejor valoradas", Series = "tv/top_rated?" });
            foreach (var g in Genres)
                rows.Add(new CatalogRow { Id = "genre:" + g.Key, Title = g.Value, Films = "discover/movie?include_adult=false&sort_by=popularity.desc&with_genres=" + g.Key });
            return rows;
        }

        private static string PlatformKey(string name) { return MovieText.Key(name.Replace("+", " plus ")); }

        /// <summary>TMDB does not translate the genres of the series.</summary>
        public static string GenreName(string name)
        {
            switch (name)
            {
                case "Action & Adventure": return "Acción y aventura";
                case "Sci-Fi & Fantasy": return "Ciencia ficción y fantasía";
                case "War & Politics": return "Guerra y política";
                case "Kids": return "Infantil";
                case "News": return "Noticias";
                case "Reality": return "Telerrealidad";
                case "Soap": return "Telenovela";
                case "Talk": return "Entrevistas";
                default: return name;
            }
        }

        /// <summary>One film, one series, one film... (null = that half is not asked for). If only one of them fails, the other one is enough.</summary>
        public static async Task<IReadOnlyList<MovieInfo>> AlternateAsync(Task<IReadOnlyList<MovieInfo>> films, Task<IReadOnlyList<MovieInfo>> series)
        {
            var halves = new List<IReadOnlyList<MovieInfo>>();
            Exception error = null;
            foreach (var half in new[] { films, series }.Where(h => h != null).ToList())
            {
                try { halves.Add(await half.ConfigureAwait(false)); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { error = ex; AceLog.Info("movies", "half of a list: " + ex.Message); }
            }
            if (halves.Count == 0 && error != null) ExceptionDispatchInfo.Capture(error).Throw();
            var res = new List<MovieInfo>();
            for (int i = 0; i < halves.Select(h => h.Count).DefaultIfEmpty(0).Max(); i++) res.AddRange(halves.Where(h => i < h.Count).Select(h => h[i]));
            return res;
        }
    }
}
