using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AceEngine.App.Movies
{
    /// <summary>What is being looked for. Season and Episode only for series.</summary>
    public sealed class MovieQuery
    {
        public string Title = "";
        public int? Year;
        public int? Season;
        public int? Episode;
    }

    /// <summary>One way of watching a title: a torrent (magnet or .torrent URL), the file inside it and its quality.</summary>
    public sealed class MovieRelease
    {
        /// <summary>magnet: or http(s) URL of a .torrent: what AceLink.Parse takes.</summary>
        public string Link = "";
        /// <summary>File inside the torrent; null = the engine chooses: the video of Season and Episode if they are given, or the first one.</summary>
        public string FilePath;
        /// <summary>The episode that is wanted, when the torrent can have the whole season.</summary>
        public int? Season, Episode;
        /// <summary>Whether it is that episode, by its name or, if Checked, by the files it has.</summary>
        public EpisodeFit Fit;
        /// <summary>Its .torrent has been read: what is asked for is inside.</summary>
        public bool Checked;
        /// <summary>From its .torrent, to count its seeds. Null = those of the magnet.</summary>
        internal byte[] Hash;
        internal string[] Trackers;
        /// <summary>Its .torrent or its magnet says a web server that has it: it can be watched without anybody sharing it.</summary>
        internal bool OnTheWeb;
        /// <summary>Whether somebody shares it now: see ReleaseChecks.</summary>
        public ReleaseAnswer Answer;
        /// <summary>"2160p", "1080p", "720p", "480p", "SD" or empty if unknown.</summary>
        public string Quality = "";
        /// <summary>"bluray", "web", "cam", "dvd", "tv", "remux" or empty.</summary>
        public string Tag = "";
        /// <summary>Extension of the file ("mp4", "mkv"...) or empty.</summary>
        public string Container = "";
        public string Language = "";
        /// <summary>What its name says of how it was recorded, its languages and its subtitles.</summary>
        public ReleaseTraits Traits = ReleaseTraits.None;
        public long? SizeBytes;
        public int? Seeds;
        public string Source = "";
    }

    public enum EpisodeFit
    {
        /// <summary>No episode was asked for.</summary>
        NotAsked,
        Exact,
        /// <summary>A season, or several episodes, with it inside.</summary>
        Inside,
        /// <summary>Nothing says which episode it is.</summary>
        Unsure
    }

    /// <summary>A title as one source gives it.</summary>
    public sealed class MovieItem
    {
        public string Id = "";
        public string Title = "";
        public int? Year;
        public int? Season;
        public int? Episode;
        public string Description = "";
        /// <summary>What its name says of the part of the series it is; null = nothing.</summary>
        internal EpisodeMark Mark;
        /// <summary>0 = it is what was asked for, 1 = it has it inside, 2 = it may have it.</summary>
        internal int Certainty;
        /// <summary>null = they have to be asked for with IMovieSource.GetReleasesAsync.</summary>
        public IReadOnlyList<MovieRelease> Releases;
    }

    /// <summary>
    /// A place to look for titles. This is the layer to implement to add another kind of server: the search, the merge and the playback do not know what is behind.
    /// Errors are thrown; MovieSearch catches them and keeps going with the other sources.
    /// </summary>
    public interface IMovieSource
    {
        string Name { get; }
        Task<IReadOnlyList<MovieItem>> SearchAsync(MovieQuery query, int max, CancellationToken ct);
        Task<IReadOnlyList<MovieRelease>> GetReleasesAsync(MovieItem item, CancellationToken ct);
    }

    public static class MovieText
    {
        /// <summary>To compare titles: no accents, case, punctuation or a final "(1922)".</summary>
        public static string Key(string title)
        {
            int year;
            title = SplitYear(title ?? "", out year);
            var sb = new StringBuilder(title.Length);
            bool gap = false;
            foreach (char c in title.Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark || c == '\'' || c == '’') continue;
                if (!char.IsLetterOrDigit(c)) { gap = true; continue; }
                if (gap && sb.Length > 0) sb.Append(' ');
                gap = false;
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        /// <summary>The letters that the font of the app does not have, without their marks ("Eşref" -> "Esref"). Other alphabets are left as they are.</summary>
        public static string Plain(string s)
        {
            if (s.All(c => c < 256)) return s;
            var sb = new StringBuilder(s.Length);
            foreach (var c in s)
            {
                if (c == 'ı') sb.Append('i'); else if (c == 'ł') sb.Append('l'); else if (c == 'Ł') sb.Append('L'); else if (c == 'đ') sb.Append('d'); else if (c == 'Đ') sb.Append('D');
                else if (c == '\u2010' || c == '\u2011') sb.Append('-');
                else if (c >= 0x100 && c < 0x250 || c >= 0x1E00 && c < 0x1F00) sb.Append(c.ToString().Normalize(NormalizationForm.FormD)[0]);
                else sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>It has something that the font of the app can draw.</summary>
        internal static bool IsReadable(string s) { return s.Any(c => c < 128 && char.IsLetterOrDigit(c)); }

        /// <summary>"Nosferatu (1922)" -> "Nosferatu" and 1922. Without a final year in brackets, the title as it is and 0.</summary>
        public static string SplitYear(string title, out int year)
        {
            year = 0;
            var t = title.TrimEnd();
            if (t.Length < 7 || t[t.Length - 1] != ')' || t[t.Length - 6] != '(') return title;
            int y;
            if (!int.TryParse(t.Substring(t.Length - 5, 4), NumberStyles.None, CultureInfo.InvariantCulture, out y) || y < 1870 || y > 2100) return title;
            year = y;
            return t.Substring(0, t.Length - 6).TrimEnd();
        }

        private static readonly Regex VideoExt = new Regex(@"\.(?:mkv|mp4|avi|wmv|flv|mov|m4v|ts|webm|torrent)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex LeadingGroup = new Regex(@"^\s*\[[^\]]*\]\s*(?=\S)", RegexOptions.CultureInvariant);
        private static readonly Regex YearInName = new Regex(@"(?<![\p{L}\p{N}])((?:18|19|20)[0-9]{2})(\s*-\s*(?:19|20)[0-9]{2})?(?![\p{L}\p{N}])", RegexOptions.CultureInvariant);
        private static readonly char[] TitleEdges = { ' ', '-', '.', ',', ':', '|', '[', '(', '{' };
        /// <summary>What is stuck to the end of a title and is not part of it. Only words that are never the end of a title: "Dual" and "Latino" can be.</summary>
        private static readonly Regex LanguageAtTheEnd = new Regex(
            @"(?:[\s._\-\[(|]+(?:legendado|dublado|dual [aá]udio|castellano|subtitulad[oa]|vose|remasterizad[oa]|remastered)[\])]?)+$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        /// <summary>Where the technical part of a release name starts. Without languages: "The Spanish Prisoner" is a title.</summary>
        private static readonly Regex TechnicalInName = new Regex(
            @"(?<![\p{L}\p{N}])(?:[0-9]{3,4}[pi]|[0-9]{3,4}x[0-9]{3,4}|4k|uhd|hdr(?:10)?|[xh][ .]?26[45]|hevc|av1|xvid|divx|blu-?ray|b[dr]-?rip|bdremux|remux|web[ -]?dl|web-?rip|hd-?rip|hdtv|dvd(?:-?rip|scr|-?r)|cam-?rip|hdcam|hdts|telesync|torrent)(?![\p{L}\p{N}])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// <summary>
        /// The title inside the name of a release: "Night.of.the.Living.Dead.1968.1080p.BluRay.x264-GRP.mkv" -> "Night of the Living Dead" and 1968. Servers that list files have to give
        /// the title and not the name of the file, or nothing they have is ever the film of a card. What does not look like a release is left as it is.
        /// </summary>
        public static string FromReleaseName(string name, out int? year, out EpisodeMark mark)
        {
            var s = LeadingGroup.Replace(VideoExt.Replace((name ?? "").Trim(), ""), "");
            int cut = TitleEnd(s, out year, out mark);
            var title = s.Substring(0, cut).Replace('_', ' ').Trim();
            if (title.IndexOf(' ') < 0) title = title.Replace('.', ' ');
            title = LanguageAtTheEnd.Replace(title.Trim(TitleEdges), "").Trim(TitleEdges);
            return Key(title).Length == 0 ? name : title;
        }

        private static readonly Regex InBrackets = new Regex(@"[\[(]([^\])]*)[\])]", RegexOptions.CultureInvariant);

        /// <summary>The rest of the name of a release. If nothing says where its title ends, what is in brackets and the words that are never part of one.</summary>
        internal static string AfterTitle(string name)
        {
            var whole = VideoExt.Replace((name ?? "").Trim(), "");
            var group = LeadingGroup.Match(whole);
            var s = whole.Substring(group.Length);
            int? year; EpisodeMark mark;
            int cut = TitleEnd(s, out year, out mark);
            return group.Value + (cut < s.Length ? s.Substring(cut) : string.Join(" ", InBrackets.Matches(s).Cast<Match>().Select(m => m.Value)) + LanguageAtTheEnd.Match(s).Value);
        }

        /// <summary>Where what is not the title starts.</summary>
        private static int TitleEnd(string s, out int? year, out EpisodeMark mark)
        {
            year = null;
            int cut = s.Length;
            var tech = TechnicalInName.Match(s);
            if (tech.Success && tech.Index > 0) cut = tech.Index;

            var part = EpisodeMark.In(s);
            if (part != null && part.Index > 0) cut = Math.Min(cut, part.Index); else part = null;

            // the last one before the technical part: "Blade Runner 2049 2017 1080p", "2012 (2009)". A year that starts the name is the title, one still to come is not a year
            var years = YearInName.Matches(s).Cast<Match>().Where(m => m.Index > 0 && int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) <= DateTime.UtcNow.Year + 1).ToList();
            var y = years.LastOrDefault(m => m.Index < cut) ?? years.FirstOrDefault();
            if (y != null)
            {
                if (!y.Groups[2].Success) year = int.Parse(y.Groups[1].Value, CultureInfo.InvariantCulture);      // "2001-2012" is a collection
                cut = Math.Min(cut, y.Index);
            }
            mark = part;
            return cut;
        }

        /// <summary>Name of the quality from the picture size. The width counts too: a 1920 x 800 film is 1080p.</summary>
        public static string Quality(long width, long height)
        {
            if (width <= 0 && height <= 0) return "";
            if (width >= 3200 || height >= 1800) return "2160p";
            if (width >= 1800 || height >= 1000) return "1080p";
            if (width >= 1200 || height >= 700) return "720p";
            if (width >= 700 || height >= 460) return "480p";
            return "SD";
        }

        private static readonly Regex LinesInName = new Regex(@"(?<![\p{L}\p{N}])(?:([0-9]{3,4})[pi]|([0-9]{3,4})\s?[x×]\s?([0-9]{3,4})|(4k|uhd))(?![\p{L}\p{N}])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// <summary>The quality that a file name says ("Sintel.2010.1080p.mkv", "1920x1080", "4K"), or empty.</summary>
        public static string QualityFromName(string name)
        {
            var m = LinesInName.Match(name ?? "");
            if (!m.Success) return "";
            if (m.Groups[4].Success) return "2160p";
            return m.Groups[1].Success ? Quality(0, int.Parse(m.Groups[1].Value)) : Quality(int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
        }

        /// <summary>Lines of a quality name, to sort (0 = unknown).</summary>
        public static int Lines(string quality)
        {
            if (string.IsNullOrEmpty(quality)) return 0;
            if (quality.Equals("4K", StringComparison.OrdinalIgnoreCase)) return 2160;
            if (quality.Equals("SD", StringComparison.OrdinalIgnoreCase)) return 240;
            int n;
            return int.TryParse(new string(quality.TakeWhile(char.IsDigit).ToArray()), NumberStyles.None, CultureInfo.InvariantCulture, out n) ? n : 0;
        }

        /// <summary>With fewer seeds than these a film stops every now and then: whatever it is, it goes after the ones that have them.</summary>
        private const int Healthy = 5;

        private static int Health(MovieRelease r)
        {
            if (r.Seeds == 0 && r.Link.IndexOf("&ws=", StringComparison.Ordinal) < 0) return 2;
            return r.Seeds >= Healthy ? 0 : 1;
        }

        /// <summary>
        /// Best first. What cannot be watched well goes last: nobody shares it, the players do not open it, it was recorded in a cinema, it may be another episode. Of the rest, the ones with the original
        /// voices, then the ones in Spanish and then the others; and within each, the ones with more seeds.
        /// </summary>
        /// <param name="voice">null = the original language is not known.</param>
        public static List<MovieRelease> Sort(IEnumerable<MovieRelease> releases, OriginalVoice voice = null)
        {
            voice = voice ?? new OriginalVoice("");
            return releases.OrderBy(r => Health(r) == 2).ThenBy(r => ContainerRank(r.Container) == 2).ThenBy(r => r.Traits.Cinema).ThenBy(r => r.Fit == EpisodeFit.Unsure).ThenBy(Health).ThenBy(voice.Place)
                .ThenByDescending(r => r.Seeds ?? 0).ThenByDescending(r => Lines(r.Quality)).ThenBy(r => ContainerRank(r.Container)).ThenBy(r => r.SizeBytes ?? long.MaxValue).ToList();
        }

        /// <summary>
        /// The ones that answer first and the ones that nobody shares last, as they are found out; the rest keeps its order. One that answers does not go before a better one because of it if it
        /// was recorded in a cinema, may be another episode, or is in a language that is neither the original nor Spanish.
        /// </summary>
        /// <param name="sorted">As Sort leaves them.</param>
        public static List<MovieRelease> ByAnswer(IEnumerable<MovieRelease> sorted, OriginalVoice voice)
        {
            return sorted.OrderBy(r => r.Answer == ReleaseAnswer.Silent ? 2
                : r.Answer == ReleaseAnswer.Answers && !r.Traits.Cinema && r.Fit != EpisodeFit.Unsure && ContainerRank(r.Container) != 2 && voice.Place(r) < 2 ? 0 : 1).ToList();
        }

        private static int ContainerRank(string c)
        {
            switch ((c ?? "").ToLowerInvariant())
            {
                case "mp4": case "m4v": case "webm": return 0;
                case "mkv": case "": return 1;
                default: return 2;
            }
        }

        private static readonly Regex SourceTagPattern = new Regex(
            @"(?<![\p{L}\p{N}])(?:" +
            @"(?<remux>remux)|" +
            @"(?<bluray>blu-?ray|bdrip|brrip|bdremux)|" +
            @"(?<web>web[ -]?dl|webrip|web-?rip|amzn|hmax|dsnp|nf|atvp|aptv|pcok|hulu|it(?:unes))|" +
            @"(?<dvd>dvdrip|dvdscr|dvd-?r)|" +
            @"(?<tv>hdtv|pdtv|dsr|satrip|tvrip)|" +
            @"(?<ts>hdts|telesync|ts(?:rip)?)|" +
            @"(?<cam>hcam|cam(?:rip)?|hdcam)" +
            @")(?![\p{L}\p{N}])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        public static string SourceTagFromName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            var m = SourceTagPattern.Match(name);
            if (!m.Success) return "";
            if (m.Groups["remux"].Success) return "remux";
            if (m.Groups["bluray"].Success) return "bluray";
            if (m.Groups["web"].Success) return "web";
            if (m.Groups["dvd"].Success) return "dvd";
            if (m.Groups["tv"].Success) return "tv";
            if (m.Groups["ts"].Success) return "ts";
            if (m.Groups["cam"].Success) return "cam";
            return "";
        }

        public static string TagIcon(string tag)
        {
            switch (tag)
            {
                case "remux": return "[REMUX]";
                case "bluray": return "[BD]";
                case "web": return "[WEB]";
                case "dvd": return "[DVD]";
                case "tv": return "[TV]";
                case "ts": return "[TS]";
                case "cam": return "[CAM]";
                default: return "";
            }
        }
    }
}
