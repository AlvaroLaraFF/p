using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace AceEngine.App.Movies
{
    /// <summary>
    /// What a name says of the part of a series it is: "S01E02", "1x02", "Temporada 1 [Cap.102]", "S01", "1ª Temporada", "S01-S03", "S01E01-E08"... Without episodes it is the whole season.
    /// </summary>
    public sealed class EpisodeMark
    {
        private const string NoWordBefore = @"(?<![\p{L}\p{N}])", NoWordAfter = @"(?![\p{L}\p{N}])";
        private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
        private const string SeasonWord = "(?:temporadas?|seasons?|temp|saison|stagione)", EpisodeWord = @"(?:(?:cap[ií]tulos?|caps?|epis[oó]dios?|episodes?|eps?)[\s._\-]*|e)";

        /// <summary>S01E02, S01E01-E08, S01E01E02.</summary>
        private static readonly Regex Scene = new Regex(NoWordBefore + @"[st](?<s>[0-9]{1,2})[\s._\-]?e(?<e>[0-9]{1,3})(?:(?:-e?|[\s._]?-[\s._]?e|e)(?<e2>[0-9]{1,3}))?" + NoWordAfter, Options);
        /// <summary>1x02, 1x01-08, 1x01-1x08.</summary>
        private static readonly Regex Cross = new Regex(NoWordBefore + @"(?<s>[0-9]{1,2})x(?<e>[0-9]{2,3})(?:-(?:[0-9]{1,2}x)?(?<e2>[0-9]{2,3}))?" + NoWordAfter, Options);
        /// <summary>Cap.102, Cap.101_108: the season and the episode together.</summary>
        private static readonly Regex Chapter = new Regex(NoWordBefore + @"cap(?:[ií]tulos?)?[\s._]*(?<s>[0-9]{1,2})(?<e>[0-9]{2})(?:[_\-](?<s2>[0-9]{1,2})(?<e2>[0-9]{2}))?" + NoWordAfter, Options);
        /// <summary>Temporada 1, Season 1, Temporadas 1-3, 1ª Temporada. "Open Season 2" is a film.</summary>
        private static readonly Regex Season = new Regex(NoWordBefore + "(?:(?<!open[\\s._])" + SeasonWord + @"[\s._]*(?<s>[0-9]{1,2})(?:\s?(?:-|a|y|to)\s?(?<s2>[1-9][0-9]?))?|(?<s>[0-9]{1,2})\s?(?:ª|º|°|a|st|nd|rd|th)?[\s._]?(?:temporada|season)(?![\s._]*[0-9]))" + NoWordAfter, Options);
        /// <summary>S01, S01-S03. "T2" is a film: here two figures are needed.</summary>
        private static readonly Regex Short = new Regex(NoWordBefore + @"(?:s(?<s>[0-9]{1,2})|t(?<s>[0-9]{2}))(?:(?:-[st]?|\s-\s[st])(?<s2>[0-9]{1,2}))?" + NoWordAfter, Options);
        /// <summary>Episodio 2, Ep.02, E02. Only next to a season, or in a file of a torrent.</summary>
        private static readonly Regex Episode = new Regex(NoWordBefore + EpisodeWord + "(?<e>[0-9]{1,3})(?:(?:[_\\-](?:" + EpisodeWord + @")?|\s?-\s?" + EpisodeWord + ")(?<e2>[0-9]{1,3}))?" + NoWordAfter, Options);
        /// <summary>The number that starts the name of a file, or goes between dashes: "02 - The Man From Mars", "102.avi", "Pioneer One - 02".</summary>
        private static readonly Regex Alone = new Regex(@"(?:^|\s-\s)\s*(?<e>[0-9]{1,3})" + NoWordAfter, Options);

        /// <summary>Where it starts in the name.</summary>
        public int Index;
        public int FirstSeason, LastSeason;
        /// <summary>null = the whole season.</summary>
        public int? FirstEpisode, LastEpisode;

        /// <summary>The mark of a name, or null if it has none.</summary>
        public static EpisodeMark In(string name)
        {
            name = name ?? "";
            foreach (var r in new[] { Scene, Cross })
            {
                var m = r.Match(name);
                if (m.Success) return new EpisodeMark { Index = m.Index, FirstSeason = Number(m, "s").Value, LastSeason = Number(m, "s").Value }.With(m);
            }
            var season = Season.Match(name);
            var chapter = Chapter.Match(name);
            if (chapter.Success && Number(chapter, "s") > 0)
            {
                int s = Number(chapter, "s").Value;
                var mark = new EpisodeMark { Index = season.Success && season.Index < chapter.Index ? season.Index : chapter.Index, FirstSeason = s, LastSeason = s };
                if (Number(chapter, "s2") > s) { mark.LastSeason = Number(chapter, "s2").Value; return mark; }        // several seasons: all of it
                return mark.With(chapter);
            }
            if (!season.Success) season = Short.Match(name);
            if (!season.Success) return null;
            int first = Number(season, "s").Value;
            var res = new EpisodeMark { Index = season.Index, FirstSeason = first, LastSeason = System.Math.Max(first, Number(season, "s2") ?? first) };
            var episode = Episode.Match(name, season.Index + season.Length);
            return episode.Success && res.LastSeason == first ? res.With(episode) : res;
        }

        private EpisodeMark With(Match m)
        {
            FirstEpisode = Number(m, "e");
            LastEpisode = System.Math.Max(FirstEpisode.Value, Number(m, "e2") ?? 0);
            return this;
        }

        private static int? Number(Match m, string group)
        {
            var g = m.Groups[group];
            return g.Success ? int.Parse(g.Value, NumberStyles.None, CultureInfo.InvariantCulture) : (int?)null;
        }

        /// <summary>It has that episode: it is that one, or a season (or some episodes) with it inside.</summary>
        public bool Has(int season, int? episode)
        {
            return season >= FirstSeason && season <= LastSeason && (!episode.HasValue || !FirstEpisode.HasValue || episode >= FirstEpisode && episode <= LastEpisode);
        }

        /// <summary>Season, if it is only one, and episode, if it is only one.</summary>
        public int? OneSeason { get { return FirstSeason == LastSeason ? FirstSeason : (int?)null; } }
        public int? OneEpisode { get { return FirstEpisode == LastEpisode ? FirstEpisode : null; } }

        /// <summary>
        /// Which of the videos of a torrent is that episode, by their names: -1 if none is, or it is not known which. With one video only, it is that one unless its name says it is another.
        /// </summary>
        public static int Find(string[] paths, int season, int episode)
        {
            var names = paths.Select(p => p.Substring(p.LastIndexOf('/') + 1)).ToArray();
            var marks = names.Select(In).ToArray();
            int exact = System.Array.FindIndex(marks, m => m != null && m.FirstEpisode.HasValue && m.Has(season, episode));
            if (exact >= 0) return exact;
            // "Season 1/02 - Title.mkv", "Title - Ep 02.mkv", "Title 02 Another.mkv": the season is the one of the folder, if it says it, and the number goes after what all the names start with
            int same = names.Length < 2 ? 0 : Enumerable.Range(0, names.Min(n => n.Length)).TakeWhile(c => names.All(n => n[c] == names[0][c])).Count();
            while (same > 0 && char.IsDigit(names[0][same - 1])) same--;
            for (int i = 0; i < paths.Length; i++)
            {
                if (marks[i] != null && marks[i].FirstEpisode.HasValue) continue;
                var of = marks[i] ?? In(paths[i].Substring(0, paths[i].Length - names[i].Length));
                if (of != null && of.OneSeason != season) continue;
                var m = Episode.Match(names[i]);
                if (!m.Success) m = Alone.Match(names[i].Substring(same));
                if (!m.Success) m = Alone.Match(names[i]);
                int? n = Number(m, "e");
                if (n == episode || n == season * 100 + episode) return i;
            }
            return paths.Length == 1 && (marks[0] == null || marks[0].Has(season, episode)) ? 0 : -1;
        }
    }
}
