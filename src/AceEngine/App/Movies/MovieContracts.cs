using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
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
        /// <summary>File inside the torrent; null = the engine chooses the first video.</summary>
        public string FilePath;
        /// <summary>"2160p", "1080p", "720p", "480p", "SD" or empty if unknown.</summary>
        public string Quality = "";
        /// <summary>Extension of the file ("mp4", "mkv"...) or empty.</summary>
        public string Container = "";
        public string Language = "";
        public long? SizeBytes;
        public int? Seeds;
        public string Source = "";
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

        /// <summary>Lines of a quality name, to sort (0 = unknown).</summary>
        public static int Lines(string quality)
        {
            if (string.IsNullOrEmpty(quality)) return 0;
            if (quality.Equals("4K", StringComparison.OrdinalIgnoreCase)) return 2160;
            if (quality.Equals("SD", StringComparison.OrdinalIgnoreCase)) return 240;
            int n;
            return int.TryParse(new string(quality.TakeWhile(char.IsDigit).ToArray()), NumberStyles.None, CultureInfo.InvariantCulture, out n) ? n : 0;
        }

        /// <summary>Best first: what the players open without trouble, then more quality, more seeds and smaller size.</summary>
        public static List<MovieRelease> Sort(IEnumerable<MovieRelease> releases)
        {
            return releases.OrderBy(r => ContainerRank(r.Container)).ThenByDescending(r => Lines(r.Quality))
                .ThenByDescending(r => r.Seeds ?? 0).ThenBy(r => r.SizeBytes ?? long.MaxValue).ToList();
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
    }
}
