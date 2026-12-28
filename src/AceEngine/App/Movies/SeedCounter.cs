using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Tv;
using AceEngine.Links;
using AceEngine.Probe;
using AceEngine.Util;

namespace AceEngine.App.Movies
{
    /// <summary>
    /// How many seeds each version has now, asked to the trackers of its magnet: what a server says may be old, or it may say nothing. One request per tracker with all the versions,
    /// and a short deadline: whoever opens a film does not wait for a tracker that is down. A version nobody knows about, or a .torrent that has not been read, keeps what its server said.
    /// </summary>
    internal sealed class SeedCounter
    {
        private const string Tag = "movies";
        private const int MaxTrackers = 8;
        private readonly IScrapeTransport _net;
        internal TimeSpan Deadline = TimeSpan.FromSeconds(3);

        public SeedCounter(IScrapeTransport net = null) { _net = net ?? new NetScrapeTransport(RemoteHttp.Shared, new ProbeOptions()); }

        public async Task FillAsync(IEnumerable<MovieRelease> releases, CancellationToken ct)
        {
            var byHash = new Dictionary<string, List<MovieRelease>>(StringComparer.Ordinal);
            var byTracker = new Dictionary<string, Dictionary<string, byte[]>>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in releases)
            {
                MagnetLink m = null;
                string error;
                if (r.Hash == null && !MagnetLink.TryParse(r.Link, out m, out error)) continue;
                var hash = r.Hash ?? m.InfoHash;
                var hex = Hex.ToHex(hash);
                List<MovieRelease> same;
                if (!byHash.TryGetValue(hex, out same)) byHash[hex] = same = new List<MovieRelease>();
                same.Add(r);
                foreach (var t in r.Hash != null ? r.Trackers : m.Trackers)
                {
                    Dictionary<string, byte[]> hashes;
                    if (!byTracker.TryGetValue(t, out hashes)) byTracker[t] = hashes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                    hashes[hex] = hash;
                }
            }
            if (byTracker.Count == 0) return;

            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var asks = byTracker.OrderByDescending(t => t.Value.Count).Take(MaxTrackers).Select(t => Task.Run(() => AskAsync(t.Key, t.Value.ToList(), counts, cts.Token))).ToList();
                await Task.WhenAny(Task.WhenAll(asks), Task.Delay(Deadline, cts.Token)).ConfigureAwait(false);
                cts.Cancel();
            }
            ct.ThrowIfCancellationRequested();
            lock (counts)
                foreach (var c in counts)
                    foreach (var r in byHash[c.Key]) r.Seeds = c.Value;
        }

        private async Task AskAsync(string tracker, List<KeyValuePair<string, byte[]>> hashes, Dictionary<string, int> counts, CancellationToken ct)
        {
            try
            {
                while (hashes.Count > 0)
                {
                    var all = hashes.Select(h => h.Value).ToList();
                    int n = Math.Max(1, Math.Min(hashes.Count, _net.FitCount(tracker, all)));
                    var res = await _net.ScrapeAsync(tracker, all.Take(n).ToList(), ct).ConfigureAwait(false);
                    lock (counts)
                        for (int i = 0; i < n && i < res.Count; i++)
                        {
                            int have;
                            if (res[i].Status == ScrapeStatus.Ok && (!counts.TryGetValue(hashes[i].Key, out have) || res[i].Seeders > have)) counts[hashes[i].Key] = res[i].Seeders;
                        }
                    hashes.RemoveRange(0, n);
                }
            }
            catch (OperationCanceledException) { }                                            // out of time: what has arrived is used
            catch (Exception ex) { AceLog.Info(Tag, "seeds: " + ex.Message); }
        }
    }
}
