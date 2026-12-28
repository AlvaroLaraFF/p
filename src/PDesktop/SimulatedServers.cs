using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Movies;

namespace PDesktop
{
    /// <summary>
    /// The user's servers, for the preview with the real catalogue: each one has some of the titles that exist, always the same ones, with invented versions (their torrents do
    /// not exist). One title in eight is nowhere, some servers are down and the rest take from a tenth of a second to one. Everything else (asking them all, merging, ordering) is the engine's.
    /// </summary>
    internal sealed class SimulatedServers
    {
        private readonly ICardSource _cards;
        private readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlyList<MovieInfo>>>> _titles = new ConcurrentDictionary<string, Lazy<Task<IReadOnlyList<MovieInfo>>>>();

        private SimulatedServers(ICardSource cards) { _cards = cards; }

        public static List<IMovieSource> Create(ICardSource cards, int count, params int[] down)
        {
            var all = new SimulatedServers(cards);
            return Enumerable.Range(1, count).Select(i => (IMovieSource)new Server(all, "Servidor " + i, down.Contains(i))).ToList();
        }

        /// <summary>What the catalogue finds with that text, asked once for all the servers.</summary>
        private Task<IReadOnlyList<MovieInfo>> TitlesAsync(string text, bool series)
        {
            var key = series + "|" + MovieText.Key(text);
            var asked = _titles.GetOrAdd(key, k => new Lazy<Task<IReadOnlyList<MovieInfo>>>(() => _cards.SearchAsync(text, null, series, CancellationToken.None))).Value;
            if (asked.IsFaulted) { Lazy<Task<IReadOnlyList<MovieInfo>>> ignored; _titles.TryRemove(key, out ignored); }                      // the next time it is asked again
            return asked;
        }

        /// <summary>The same number for the same text in every run.</summary>
        private static uint Number(string text)
        {
            uint h = 2166136261;
            foreach (var b in Encoding.UTF8.GetBytes(text)) h = (h ^ b) * 16777619;
            h ^= h >> 15; h *= 2246822519; h ^= h >> 13;
            return h;
        }

        private sealed class Server : IMovieSource
        {
            private static readonly string[] Qualities = { "1080p", "720p", "2160p", "1080p", "480p" }, Languages = { "Español", "Español", "Inglés", "Español, inglés" };
            private readonly SimulatedServers _all;
            private readonly bool _down;
            public string Name { get; private set; }

            public Server(SimulatedServers all, string name, bool down) { _all = all; Name = name; _down = down; }

            public async Task<IReadOnlyList<MovieItem>> SearchAsync(MovieQuery q, int max, CancellationToken ct)
            {
                await Task.Delay(100 + (int)(Number(Name + q.Title) % 900), ct).ConfigureAwait(false);
                if (_down) throw new InvalidOperationException("no responde");
                var known = await _all.TitlesAsync(q.Title, q.Season.HasValue).ConfigureAwait(false);
                return known.Where(Has).Take(max).Select(i => Item(i, q)).ToList();
            }

            private bool Has(MovieInfo i) { string id = i.IsSeries + "|" + i.Id; return Number(id) % 8 != 0 && Number(Name + id) % 100 < 22; }

            private MovieItem Item(MovieInfo i, MovieQuery q)
            {
                string episode = q.Season.HasValue ? "S" + q.Season.Value.ToString("00") + "E" + (q.Episode ?? 1).ToString("00") : "", id = Name + "|" + i.IsSeries + "|" + i.Id + "|" + episode;
                uint n = Number(id);
                var releases = Enumerable.Range(0, 1 + (int)(n % 2)).Select(k =>
                {
                    uint r = Number(id + k);
                    string quality = Qualities[r % 5], container = r % 3 == 0 ? "mkv" : "mp4", name = i.Title.Replace(' ', '.') + "." + (episode.Length > 0 ? episode : i.Year.ToString()) + "." + quality + "." + container;
                    long mb = (quality == "2160p" ? 12000 : quality == "1080p" ? 2600 : quality == "720p" ? 1300 : 650) + r % 900;
                    return new MovieRelease
                    {
                        Link = "magnet:?xt=urn:btih:" + string.Concat(Enumerable.Range(0, 5).Select(x => Number(id + k + "/" + x).ToString("x8"))), FilePath = name, Quality = quality, Container = container,
                        Language = Languages[r / 7 % 4], SizeBytes = mb << 20, Seeds = (int)(r / 31 % 240), Source = Name
                    };
                }).ToList();
                return new MovieItem { Id = id, Title = i.Title, Year = q.Season.HasValue ? null : i.Year, Season = q.Season, Episode = q.Episode, Description = i.Overview, Releases = releases };
            }

            public Task<IReadOnlyList<MovieRelease>> GetReleasesAsync(MovieItem item, CancellationToken ct) { return Task.FromResult(item.Releases); }
        }
    }
}
