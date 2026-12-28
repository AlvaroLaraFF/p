using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Movies;

namespace PUi.Demo
{
    /// <summary>Invented subtitles: one sentence every five seconds, on screen for three.</summary>
    public sealed class FakeSubtitles : ISubtitleService
    {
        /// <summary>What everything fails with, if anything.</summary>
        public string Error;
        /// <summary>The sentences at uneven intervals, as in a film, and the second one of the list without knowing whether it fits.</summary>
        public bool Irregular;

        /// <summary>The uneven sentences.</summary>
        public static readonly List<SubtitleCue> Uneven = Talk();
        private static List<SubtitleCue> Talk()
        {
            var rnd = new Random(7); var all = new List<SubtitleCue>();
            for (long at = 5000; at < 5760000; at += rnd.Next(4) == 0 ? 3000 + rnd.Next(9000) : 200 + rnd.Next(1500))
            {
                long end = at + 900 + rnd.Next(2600);
                all.Add(new SubtitleCue { StartMs = at, EndMs = end, Text = "Frase número " + all.Count });
                at = end;
            }
            return all;
        }
        public readonly List<SubtitleRequest> Requests = new List<SubtitleRequest>();
        public readonly List<SubtitleChoice> Loaded = new List<SubtitleChoice>();

        public Task<SubtitleList> FindAsync(SubtitleRequest request, CancellationToken ct)
        {
            lock (Requests) Requests.Add(request);
            if (Error != null) throw new SubtitleException(Error);
            var list = new SubtitleList();
            list.Choices.Add(new SubtitleChoice { FileId = 1, Language = "es", Release = "Pelicula.1968.1080p.BluRay.x264", Exact = true, Downloads = 5120 });
            list.Choices.Add(new SubtitleChoice { FileId = 2, Language = "es", Release = "Pelicula.1968.720p.WEB-DL", Downloads = 2210 });
            list.Choices.Add(new SubtitleChoice { FileId = 3, Language = "es", Release = "Pelicula.1968.DVDRip", HearingImpaired = true, Downloads = 830 });
            list.Choices.Add(new SubtitleChoice { FileId = 4, Language = "es", Release = "Pelicula.1968.REMASTERED.1080p", Machine = true, Downloads = 95 });
            list.Choices.Add(new SubtitleChoice { FileId = 5, Language = "en", Release = "Movie.1968.1080p.BluRay.x264", Exact = true, Downloads = 9300 });
            list.Reference = list.Choices[4];
            return Task.FromResult(list);
        }

        public Task<LoadedSubtitle> LoadAsync(SubtitleList list, SubtitleChoice choice, CancellationToken ct)
        {
            lock (Loaded) Loaded.Add(choice);
            if (Error != null) throw new SubtitleException(Error);
            if (Irregular && !choice.Exact) return Task.FromResult(new LoadedSubtitle { Track = new SubtitleTrack(Uneven) });
            var cues = Enumerable.Range(0, 1200).Select(i => new SubtitleCue { StartMs = i * 5000L, EndMs = i * 5000L + 3000, Text = i % 2 == 0 ? "Frase número " + i : "—¿Has oído eso? (" + i + ")\n—No ha sido nada, sigue andando." });
            return Task.FromResult(new LoadedSubtitle { Track = new SubtitleTrack(cues), Sync = choice.Exact ? SubtitleSync.Exact : SubtitleSync.Aligned });
        }
    }
}
