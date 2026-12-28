using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Crawl;
using AceEngine.Sources;
using AceEngine.Util;

namespace AceEngine.App.Tv
{
    /// <summary>The channels of the IPTV servers that the app finds by itself (MacedoniaStore), for the categories. The app comes with them (BuiltInMaps); they are looked for again when the list of servers is updated, and then a copy is kept on disk.</summary>
    internal sealed class ServerChannels
    {
        private const string Tag = "macedonia", FileName = "server-channels.json";
        private const int MaxBytes = 2 * 1024 * 1024, MaxEntries = 4000;
        private const long Version = 3;

        private readonly string _path;
        private readonly ListFinder _finder;
        private volatile FoundChannels _channels = new FoundChannels();
        private string _of;                                          // when the list of servers they come from was made

        /// <param name="builtIn">Reads the ones that come with the app, or null.</param>
        public ServerChannels(string dataDir, Func<string> builtIn = null, ListFinder finder = null)
        {
            _path = string.IsNullOrEmpty(dataDir) ? null : Path.Combine(dataDir, FileName);
            _finder = finder ?? new ListFinder();
            Load(TvFiles.ReadBounded(_path, MaxBytes));
            if (builtIn != null) Load(builtIn());
        }

        public FoundChannels Channels { get { return _channels; } }

        /// <summary>Looks for them if the list of servers is another one. true if there are new ones.</summary>
        /// <param name="known">The channels in Spanish that there already are.</param>
        /// <param name="spare">Other addresses of some of them.</param>
        public async Task<bool> UpdateAsync(MacedoniaStore servers, IReadOnlyList<LinkEntry> known, IReadOnlyList<LinkEntry> spare, CancellationToken ct)
        {
            string of = servers.UpdatedAt;
            if (string.IsNullOrEmpty(of) || of == _of) return false;
            try
            {
                var from = servers.Servers("iptv");
                _finder.AtOnce = servers.Gently;
                var found = await _finder.FindAsync(from, known, spare, ct).ConfigureAwait(false);
                if (from.Count > 0 && _finder.Reached == 0) { AceLog.Warn(Tag, "no server answers: the channels are left for another time"); return false; }
                found.Entries = PublicLists.ArrangeFound(found.Entries, "es");
                AceLog.Info(Tag, found.Entries.Count + " channels in " + from.Count + " servers, " + found.Silent.Count + " of the lists replaced");
                _channels = found; _of = of;
                Save(found, of);
                return true;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException)) { AceLog.Warn(Tag, "the channels could not be looked for: " + ex.GetType().Name); return false; }
        }

        /// <summary>It does nothing if they are older than the ones there are.</summary>
        private void Load(string text)
        {
            object v;
            if (text == null || !MiniJson.TryParse(text, out v)) return;
            var root = MiniJson.AsObject(v);
            var rows = MiniJson.GetArray(root, "channels");
            string of = MiniJson.GetString(root, "of");
            if (rows == null || MiniJson.GetLong(root, "v") != Version || _of != null && string.CompareOrdinal(of, _of) <= 0) return;
            var res = new FoundChannels();
            foreach (var cols in rows.Take(MaxEntries).Select(MiniJson.AsArray))
            {
                if (cols == null || cols.Count < 3 || cols.Any(c => !(c is string))) continue;
                var e = LinkEntry.FromUrl(TvFiles.Clip((string)cols[0], M3uParser.MaxNameLength), (string)cols[1], TvFiles.Clip((string)cols[2], M3uParser.MaxNameLength));
                e.Language = "es";
                if (e.IsProbeable) res.Entries.Add(e);
            }
            res.Silent.UnionWith((MiniJson.GetArray(root, "silent") ?? new List<object>()).OfType<string>().Take(MaxEntries));
            _channels = res; _of = of;
        }

        private void Save(FoundChannels found, string of)
        {
            if (_path == null) return;
            var rows = found.Entries.Take(MaxEntries).Select(e => (object)new object[] { e.Name ?? "", e.Url ?? "", e.Group ?? "" }).ToList();
            TvFiles.WriteAtomic(_path, MiniJson.Stringify(new Dictionary<string, object> { { "v", Version }, { "of", of }, { "channels", rows }, { "silent", found.Silent.Take(MaxEntries).Cast<object>().ToList() } }));
        }
    }
}
