using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using AceEngine.App.Movies;
using AceEngine.Links;
using AceEngine.P2P;

namespace AceEngine.Cli
{
    /// <summary>`ace movie`: the film search of the app, and the playback of one of its results.</summary>
    internal static class MovieCommands
    {
        public static readonly string[] Flags = { "--no-archive", "--play" };

        public static async Task<int> RunAsync(string title, EngineOptions opt, Func<string, string, string> get, Func<string, bool> has, Func<VodSession, int, Task> ticker, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(title)) { Console.Error.WriteLine("usage: ace movie <title> [--pick N [--release N] [--play]] [--server ADDR[,ADDR...]] [--directory ADDR] [--no-archive] [--macedonia] [--config FILE]"); return 2; }
            var cfg = has("--config") ? AppConfig.Parse(File.ReadAllText(get("--config", null))) : new AppConfig();
            if (has("--no-archive")) cfg.MovieArchive = false;
            cfg.Macedonia = has("--macedonia");
            foreach (var s in (get("--server", "") ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                Uri u;
                if (!ServerMovieSource.TryParseAddress(s, out u)) { Console.Error.WriteLine("invalid server address: " + s); return 2; }
                cfg.MovieServers.Add(new MovieServerConfig { Url = s.Trim() });
            }

            if (get("--directory", null) != null) cfg.ServerDirectory = get("--directory", null);
            var directory = ServerDirectory.FromConfig(cfg);
            var macedonia = MacedoniaStore.FromConfig(cfg, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            if (macedonia != null) { Console.Error.Write("Macedonia: loading... "); macedonia.Load(); Console.Error.WriteLine(macedonia.HasCache ? macedonia.Entries.Count + " entries, " + macedonia.SearchEntries("torrent").Count + " searchable" : "no data"); }
            var search = MovieSearch.FromConfig(cfg, directory);
            search.Macedonia = macedonia;
            var query = new MovieQuery { Title = title, Year = Int(get, "--year"), Season = Int(get, "--season"), Episode = Int(get, "--episode") };
            var found = await search.SearchAsync(query, ct);
            foreach (var s in found.Sources)
                Console.WriteLine("  " + s.Name + ": " + (s.Error ?? s.Count + " results") + " (" + s.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s)");
            if (found.Titles.Count == 0) { Console.WriteLine("Nothing found."); return 1; }

            int pick = Int(get, "--pick") ?? 0;
            if (pick == 0 && has("--play")) pick = 1;
            if (pick == 0)
            {
                for (int i = 0; i < found.Titles.Count; i++) Console.WriteLine((i + 1).ToString().PadLeft(3) + ". " + Describe(found.Titles[i]));
                return 0;
            }
            if (pick < 1 || pick > found.Titles.Count) { Console.Error.WriteLine("--pick goes from 1 to " + found.Titles.Count); return 2; }
            var t = found.Titles[pick - 1];
            Console.WriteLine(Describe(t));
            var releases = await search.GetReleasesAsync(t, ct);
            if (releases.Count == 0) { Console.WriteLine("It has no versions to play."); return 1; }
            for (int i = 0; i < releases.Count; i++)
            {
                var r = releases[i];
                var tagIcon = MovieText.TagIcon(r.Tag);
                Console.WriteLine((i + 1).ToString().PadLeft(3) + ". " + (r.Quality.Length > 0 ? r.Quality : "?").PadRight(6)
                    + " " + (tagIcon.Length > 0 ? tagIcon : "").PadRight(8)
                    + (r.SizeBytes.HasValue ? (r.SizeBytes.Value / 1048576) + " MiB" : "").PadLeft(10)
                    + (r.Seeds.HasValue ? r.Seeds + " seeds" : "").PadLeft(12)
                    + "  [" + r.Source + "]");
            }
            if (!has("--play")) return 0;

            int n = Int(get, "--release") ?? 1;
            if (n < 1 || n > releases.Count) { Console.Error.WriteLine("--release goes from 1 to " + releases.Count); return 2; }
            var rel = releases[n - 1];
            foreach (var h in EngineOptionsFactory.Build(cfg, null).TrustedWebSeedHosts) opt.TrustedWebSeedHosts.Add(h);
            if (directory != null) opt.IsTrustedWebSeedHost = directory.IsServer;
            using (var host = new AceEngineHost(opt))
            {
                host.Start();
                Console.WriteLine("Opening version " + n + "...");
                var opened = await host.OpenStreamAsync(AceLink.Parse(rel.Link), new OpenOptions { FilePath = rel.FilePath, Season = rel.Season, Episode = rel.Episode }, ct);
                var vod = opened.Session as VodSession;
                if (vod == null) { Console.Error.WriteLine("the link is not a film"); return 1; }
                Console.WriteLine("URL: " + opened.Url);
                await ticker(vod, Int(get, "--seconds") ?? 0);
                vod.Dispose();
            }
            return 0;
        }

        private static string Describe(MovieTitle t)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(t.Title);
            if (t.Year.HasValue) sb.Append(" (").Append(t.Year).Append(')');
            if (t.Season.HasValue) { sb.Append(" S").Append(t.Season); if (t.Episode.HasValue) sb.Append('E').Append(t.Episode); }
            sb.Append("  [").Append(string.Join(", ", t.Sources)).Append(']');
            return sb.ToString();
        }

        private static int? Int(Func<string, string, string> get, string key)
        {
            int n;
            return int.TryParse(get(key, null), NumberStyles.None, CultureInfo.InvariantCulture, out n) ? n : (int?)null;
        }
    }
}
