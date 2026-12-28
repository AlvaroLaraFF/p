using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Movies;

namespace PUi.Demo
{
    /// <summary>Films for the demo and the tests: titles in the public domain or with a free licence, invented versions and plain colour pictures.</summary>
    public sealed class FakeMovies : IMovieService
    {
        public sealed class Film { public string Title, Overview, Genres; public int Year, Minutes; public double Rating; }

        public static readonly Film[] Films =
        {
            F("La noche de los muertos vivientes", 1968, 96, 7.6, "Terror", "Las radiaciones de un satélite devuelven la vida a los muertos, que atacan a los vivos para alimentarse. Siete desconocidos se refugian en una granja aislada y tratan de pasar la noche, mientras fuera cada vez son más y dentro nadie se pone de acuerdo sobre qué hacer."),
            F("Nosferatu", 1922, 94, 7.7, "Terror, Fantasía", "Un agente inmobiliario viaja a los Cárpatos para cerrar la venta de una casa con el conde Orlok, un cliente de costumbres extrañas."),
            F("Metrópolis", 1927, 153, 8.1, "Drama, Ciencia ficción", "En una ciudad del futuro, los obreros viven bajo tierra y los privilegiados en la superficie. El hijo del dueño baja a conocer lo que nadie le había contado."),
            F("El maquinista de La General", 1926, 79, 7.9, "Comedia, Acción, Bélica", "Un maquinista persigue, solo y en territorio enemigo, a los espías que le han robado la locomotora."),
            F("El gabinete del doctor Caligari", 1920, 77, 7.9, "Terror, Misterio", "Un hipnotizador recorre las ferias con un sonámbulo que adivina el futuro. Después de cada función aparece un muerto."),
            F("Charada", 1963, 113, 7.6, "Comedia, Misterio, Romance", "Una viuda descubre que su marido no era quien decía y que tres hombres buscan el dinero que escondió."),
            F("El fantasma de la ópera", 1925, 107, 7.1, "Terror, Drama", "Una sombra vive en los sótanos de la Ópera de París y quiere que su protegida sea la estrella."),
            F("Viaje a la Luna", 1902, 15, 7.9, "Aventura, Ciencia ficción", "Un grupo de astrónomos se hace disparar a la Luna con un cañón."),
            F("Luna nueva", 1940, 92, 7.4, "Comedia, Romance", "El director de un periódico hace lo que sea para que su mejor redactora, y exmujer, no lo deje."),
            F("Sita Sings the Blues", 2008, 82, 7.3, "Animación, Música", "El Ramayana contado con canciones de jazz de los años veinte."),
            F("Sintel", 2010, 15, 7.4, "Animación, Fantasía", "Una joven recorre el mundo buscando a la cría de dragón que le arrebataron."),
            F("Big Buck Bunny", 2008, 10, 6.5, "Animación, Comedia", "Un conejo enorme y tranquilo pierde la paciencia.")
        };

        /// <summary>Series that do not exist.</summary>
        public static readonly Film[] Series =
        {
            F("El faro de los relojes", 2021, 48, 8.2, "Misterio, Drama", "La farera de una isla sin turistas descubre que cada reloj del faro marca la hora de una persona del pueblo."),
            F("Los archivos del Nautilus", 2023, 52, 7.8, "Aventura, Ciencia ficción", "Un equipo de archiveros reconstruye los viajes de un submarino que nadie admite haber visto."),
            F("Turno de noche en Marte", 2019, 27, 7.1, "Comedia", "Cuatro técnicos mantienen encendida la única cafetería del planeta.")
        };
        private const int SeriesId = 100;

        private static Film F(string title, int year, int minutes, double rating, string genres, string overview) { return new Film { Title = title, Year = year, Minutes = minutes, Rating = rating, Genres = genres, Overview = overview }; }

        public List<string> Names = new List<string> { "Internet Archive", "Casa" };
        /// <summary>Sources that do not answer.</summary>
        public readonly HashSet<string> Down = new HashSet<string>();
        public bool HasInfo { get; set; } = true;
        public string InfoNotice { get { return TmdbClient.Notice + " " + TmdbClient.PlatformsNotice; } }
        /// <summary>Titles that the servers have and the catalogue does not know.</summary>
        public readonly HashSet<string> Unknown = new HashSet<string>();
        /// <summary>The search in the catalogue fails.</summary>
        public bool NoCatalog;
        /// <summary>What the search and the versions fail with, if anything.</summary>
        public string Error;
        /// <summary>The search waits for this before answering.</summary>
        public Task Gate = Task.FromResult(0);
        /// <summary>The search in the servers (not the one in the catalogue) waits for this too.</summary>
        public Task ServersGate = Task.FromResult(0);
        /// <summary>With the first version already found, the others wait for this.</summary>
        public Task Rest = Task.FromResult(0);
        public readonly List<string> Searches = new List<string>();
        public int ReleaseCalls;
        /// <summary>Titles of the catalogue that nobody has.</summary>
        public readonly HashSet<string> Missing = new HashSet<string>();
        /// <summary>Rows of the catalogue that cannot be loaded, and what has been asked for ("netflix 1").</summary>
        public readonly HashSet<string> BrokenRows = new HashSet<string>();
        public readonly List<string> Pages = new List<string>();
        public const int CatalogPages = 3;

        public IReadOnlyList<string> SourceNames { get { return Names; } }

        /// <summary>"cine" finds everything; anything else, the titles that contain it.</summary>
        public async Task<MovieSearchResult> SearchAsync(string text, CancellationToken ct)
        {
            lock (Searches) Searches.Add(text);
            await Gate.ConfigureAwait(false);
            await ServersGate.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (Error != null) throw new InvalidOperationException(Error);
            var res = new MovieSearchResult();
            foreach (var f in Films)
                if (text == "cine" || f.Title.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0) res.Titles.Add(new MovieTitle { Title = f.Title, Year = f.Year });
            foreach (var n in Names) res.Sources.Add(new MovieSourceStatus { Name = n, Count = Down.Contains(n) ? 0 : res.Titles.Count, Error = Down.Contains(n) ? "no responde" : null });
            return res;
        }

        /// <summary>The same, among the films and the series that exist.</summary>
        public async Task<IReadOnlyList<MovieInfo>> SearchCatalogAsync(string text, CancellationToken ct)
        {
            await Gate.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (Error != null || NoCatalog) throw new InvalidOperationException(Error ?? "sin catálogo");
            Func<Film, bool> wanted = f => (text == "cine" || f.Title.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0) && !Unknown.Contains(f.Title);
            if (!HasInfo) return new MovieInfo[0];
            return Enumerable.Range(0, Films.Length).Where(i => wanted(Films[i])).Select(Info).Concat(Enumerable.Range(0, Series.Length).Where(i => text != "cine" && wanted(Series[i])).Select(SeriesInfo)).ToList();
        }

        public Task<List<MovieRelease>> GetReleasesAsync(MovieTitle title, CancellationToken ct)
        {
            Interlocked.Increment(ref ReleaseCalls);
            if (Error != null) throw new InvalidOperationException(Error);
            var up = Names.Where(n => !Down.Contains(n) && n != "Internet Archive").ToList();
            Func<int, string> who = i => up.Count == 0 ? "" : up[(i * 7 + title.Title.Length) % up.Count];
            var list = new List<MovieRelease>
            {
                Release(title, 1, "1080p", "mkv", "Español", 4724464025, 41, who(1)),
                Release(title, 2, "720p", "mp4", "Español", 1503238553, 128, who(2)),
                Release(title, 3, "480p", "mp4", "", 734003200, null, "Internet Archive")
            };
            list[0].Traits = ReleaseTraits.In("X 1968 BluRay HEVC HDR 5.1 Castellano Inglés Subs Español Inglés"); list[1].Traits = ReleaseTraits.In("X 1968 WEB-DL x264 Dual Subs");
            return Task.FromResult(list);
        }

        // ---------------------------------------------------------------- the catalogue: always the same titles, in another order in each row
        private static readonly string[] Rows =
        {
            "trending", "Lo más visitado de la semana", "films", "Películas populares", "series", "Series populares", "cinemas", "En cines", "netflix", "Netflix", "prime", "Prime Video", "disney", "Disney+",
            "hbo", "HBO Max", "apple", "Apple TV", "movistar", "Movistar Plus+", "filmin", "Filmin", "top", "Las películas mejor valoradas", "action", "Acción", "comedy", "Comedia", "horror", "Terror",
            "empty", "Vacía", "archive", "Cine libre: lo más descargado del Internet Archive"
        };

        public async Task<IReadOnlyList<CatalogRow>> GetCatalogAsync(CancellationToken ct)
        {
            await Gate.ConfigureAwait(false);
            return Enumerable.Range(0, Rows.Length / 2).Where(i => HasInfo || Rows[2 * i] == "archive").Select(i => new CatalogRow { Id = Rows[2 * i], Title = Rows[2 * i + 1] }).ToList();
        }

        public Task<IReadOnlyList<CatalogItem>> GetCatalogPageAsync(CatalogRow row, int page, CancellationToken ct)
        {
            lock (Pages) Pages.Add(row.Id + " " + page);
            if (BrokenRows.Contains(row.Id)) throw new InvalidOperationException("sin red");
            var list = new List<CatalogItem>();
            if (row.Id == "empty" || page > CatalogPages) return Task.FromResult<IReadOnlyList<CatalogItem>>(list);
            int turn = Array.IndexOf(Rows, row.Id) / 2, n = Films.Length;
            if (row.Id == "series" || row.Id != "archive" && row.Id != "films" && turn % 2 == 0) for (int i = 0; i < Series.Length; i++) list.Add(new CatalogItem { Info = SeriesInfo((i + turn) % Series.Length) });
            if (row.Id != "series") for (int i = 0; i < n; i++) list.Insert(Math.Min(list.Count, i * 2), new CatalogItem { Info = Info((i * 5 + turn * 7) % n) });
            // the following pages are the same titles again, with another number
            foreach (var it in list) it.Info.Id += (page - 1) * 1000;
            return Task.FromResult<IReadOnlyList<CatalogItem>>(list);
        }

        public async Task<MovieSearchResult> LocateAsync(MovieInfo info, int? season, int? episode, CancellationToken ct)
        {
            await Gate.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (Error != null) throw new InvalidOperationException(Error);
            var res = new MovieSearchResult();
            if (!Missing.Contains(info.Title)) res.Titles.Add(new MovieTitle { Title = info.Title, Year = info.Year, Season = season, Episode = episode });
            foreach (var n in Names) res.Sources.Add(new MovieSourceStatus { Name = n, Error = Down.Contains(n) ? "no responde" : null });
            return res;
        }

        public async Task<FoundReleases> FindReleasesAsync(MovieInfo info, int? season, int? episode, Action<List<MovieRelease>> soFar, CancellationToken ct)
        {
            var res = await LocateAsync(info, season, episode, ct).ConfigureAwait(false);
            var found = new FoundReleases { Sources = res.Sources, Known = res.Titles.Count > 0 };
            if (found.Known) found.Releases = await GetReleasesAsync(res.Titles[0], ct).ConfigureAwait(false);
            if (found.Known) { soFar(found.Releases.Take(1).ToList()); await Rest.ConfigureAwait(false); ct.ThrowIfCancellationRequested(); }
            return found;
        }

        public Task<IReadOnlyList<EpisodeInfo>> GetEpisodesAsync(MovieInfo series, int season, CancellationToken ct)
        {
            string[] names = { "Piloto", "La puerta azul", "Nadie en casa", "Marea baja", "El invitado", "Última llamada" };
            return Task.FromResult<IReadOnlyList<EpisodeInfo>>(names.Select((t, i) => new EpisodeInfo { Season = season, Number = i + 1, Title = t, RuntimeMinutes = 44 + i, Overview = "Lo que pasa en el episodio " + (i + 1) + " de la temporada " + season + "." }).ToList());
        }

        private static MovieRelease Release(MovieTitle t, int n, string quality, string container, string language, long size, int? seeds, string source)
        {
            return new MovieRelease
            {
                Link = "magnet:?xt=urn:btih:" + n.ToString("x40"), FilePath = t.Title + " (" + t.Year + ")/" + t.Title.Replace(' ', '.') + "." + t.Year + "." + quality + "." + container,
                Quality = quality, Container = container, Language = language, SizeBytes = size, Seeds = seeds, Source = source
            };
        }

        public Task<MovieInfo> GetInfoAsync(MovieTitle title, CancellationToken ct)
        {
            int i = Array.FindIndex(Films, f => f.Title == title.Title);
            return Task.FromResult(i < 0 || !HasInfo ? null : Info(i));
        }

        private static MovieInfo SeriesInfo(int i)
        {
            var s = Series[i];
            return new MovieInfo { Id = SeriesId + i, IsSeries = true, Title = s.Title, OriginalTitle = s.Title, Overview = s.Overview, Year = s.Year, Rating = s.Rating, PosterPath = "/" + (20 + i) + ".jpg", BackdropPath = "/" + (20 + i) + ".jpg" };
        }

        private static MovieInfo Info(int i)
        {
            // the last one has no pictures, as happens
            bool pics = i < Films.Length - 1;
            return new MovieInfo { Id = i + 1, Title = Films[i].Title, OriginalTitle = Films[i].Title, Overview = Films[i].Overview, Year = Films[i].Year, Rating = Films[i].Rating, PosterPath = pics ? "/" + i + ".jpg" : "", BackdropPath = pics ? "/" + i + ".jpg" : "" };
        }

        public Task<MovieInfo> GetDetailsAsync(MovieInfo info, CancellationToken ct)
        {
            int id = (int)(info.Id % 1000);
            var f = info.IsSeries ? Series[id - SeriesId] : Films[id - 1];
            return Task.FromResult(new MovieInfo
            {
                Id = info.Id, IsSeries = info.IsSeries, Title = info.Title, OriginalTitle = info.OriginalTitle, Overview = info.Overview, Year = info.Year, Rating = info.Rating, PosterPath = info.PosterPath,
                BackdropPath = info.BackdropPath, RuntimeMinutes = f.Minutes, Genres = f.Genres.Split(new[] { ", " }, StringSplitOptions.None),
                Platforms = id % 3 == 0 ? new string[0] : new[] { id % 2 == 0 ? "Netflix" : "Filmin" },
                Seasons = info.IsSeries ? Enumerable.Range(1, 1 + (id - SeriesId + 2) % 3).Select(n => new KeyValuePair<int, int>(n, 6)).ToArray() : new KeyValuePair<int, int>[0]
            });
        }

        public Task<byte[]> GetImageAsync(string path, MovieImage kind, CancellationToken ct)
        {
            int i;
            if (!int.TryParse(path.Trim('/').Replace(".jpg", ""), out i)) return Task.FromResult<byte[]>(null);
            return Task.FromResult(kind == MovieImage.Poster ? Picture(8, 12, i) : Picture(16, 9, i));
        }

        /// <summary>A few pixels of a gradient as a BMP: scaled up they look like a coloured poster.</summary>
        private static byte[] Picture(int w, int h, int seed)
        {
            int stride = (w * 3 + 3) & ~3, size = 54 + stride * h;
            var b = new byte[size];
            b[0] = (byte)'B'; b[1] = (byte)'M'; Put(b, 2, size); Put(b, 10, 54); Put(b, 14, 40); Put(b, 18, w); Put(b, 22, h); b[26] = 1; b[28] = 24; Put(b, 34, stride * h);
            double hue = seed * 0.47;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    double light = 0.25 + 0.6 * y / h, a = hue + 1.2 * x / w;
                    int o = 54 + y * stride + x * 3;
                    for (int c = 0; c < 3; c++) b[o + c] = (byte)(255 * light * (0.5 + 0.5 * Math.Sin(a + c * 2.1)));
                }
            return b;
        }

        private static void Put(byte[] b, int at, int v) { for (int i = 0; i < 4; i++) b[at + i] = (byte)(v >> (8 * i)); }
    }
}

namespace PUi.Demo
{
    /// <summary>Who shares each version. Without Now, a question waits until Answer.</summary>
    public sealed class FakeReleaseProbe : IReleaseProbe
    {
        public readonly System.Collections.Concurrent.ConcurrentDictionary<MovieRelease, TaskCompletionSource<bool?>> Asked = new System.Collections.Concurrent.ConcurrentDictionary<MovieRelease, TaskCompletionSource<bool?>>();
        /// <summary>Not null = the answer to all, at once.</summary>
        public Func<MovieRelease, bool?> Now;

        public void Answer(Func<MovieRelease, bool?> who) { foreach (var a in Asked) a.Value.TrySetResult(who(a.Key)); }

        public async Task<bool?> AnswersAsync(MovieRelease r, CancellationToken ct)
        {
            if (Now != null) return Now(r);
            var t = Asked.GetOrAdd(r, _ => new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously));
            using (ct.Register(() => t.TrySetCanceled())) return await t.Task.ConfigureAwait(false);
        }
    }
}
