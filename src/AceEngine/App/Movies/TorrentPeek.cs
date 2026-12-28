using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Tv;
using AceEngine.P2P;
using AceEngine.Transport;
using AceEngine.Util;

namespace AceEngine.App.Movies
{
    /// <summary>
    /// Reads the .torrent of a version before it is offered: whether the episode is inside, the size of its file and what is needed to count its seeds. Nobody of the swarm is asked.
    /// A magnet has none of that until its swarm is joined: of those only what the name says is known.
    /// </summary>
    internal sealed class TorrentPeek
    {
        private const int MaxBytes = 4 * 1024 * 1024;
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);
        private static readonly string[] SubtitleFiles = { "srt", "ass", "ssa", "sub", "vtt" };
        private readonly SemaphoreSlim _atOnce = new SemaphoreSlim(40);

        internal int Checked, Other, Gone, Pages;

        /// <returns>false = it cannot be watched, or it is not what was asked for. Without an answer it is offered as it came.</returns>
        public async Task<bool> LookAsync(MovieRelease r, CancellationToken ct)
        {
            Uri uri;
            if (!Uri.TryCreate(r.Link, UriKind.Absolute, out uri) || !RemoteHttp.IsHttp(uri)) return true;
            byte[] data;
            await _atOnce.WaitAsync(ct).ConfigureAwait(false);
            try { data = await RemoteHttp.GetBytesAsync(RemoteHttp.Shared, uri, MaxBytes, Timeout, 6, "*/*", ct).ConfigureAwait(false); }
            catch (Exception ex) when (!ct.IsCancellationRequested && (ex is RemoteFetchException || ex is HttpRequestException))
            {
                if (ex.Message != "HTTP 404" && ex.Message != "HTTP 410") return true;
                Interlocked.Increment(ref Gone);
                return false;
            }
            finally { _atOnce.Release(); }

            TorrentMeta meta;
            try { meta = TransportLoader.Load(data).Torrent; }
            catch (Exception ex) when (ex is TransportException || ex is FormatException || ex is ArgumentException) { meta = null; }
            if (meta == null) { Interlocked.Increment(ref Pages); return false; }                    // a page instead of the file
            return Read(r, meta);
        }

        internal bool Read(MovieRelease r, TorrentMeta meta)
        {
            TorrentFileEntry file;
            try { file = r.Season.HasValue && r.Episode.HasValue ? Swarm.PickFile(meta, r.Season.Value, r.Episode.Value) : Swarm.PickFile(meta); }
            catch (NotSupportedException) { Interlocked.Increment(ref Other); return false; }
            Interlocked.Increment(ref Checked);
            var name = file.Path.Substring(file.Path.LastIndexOf('/') + 1);
            r.Checked = true;
            r.Hash = meta.InfoHash;
            r.Trackers = meta.GetTrackerTiers().SelectMany(t => t).Distinct().Take(20).ToArray();
            r.OnTheWeb = meta.GetUrlList().Count > 0;
            r.SizeBytes = file.Length;
            r.Container = MimeTypes.GetExtension(name).ToLowerInvariant();
            if (r.Quality.Length == 0) r.Quality = MovieText.QualityFromName(name);
            if (r.Quality.Length == 0) r.Quality = MovieText.QualityFromName(meta.Name);
            r.Traits = ReleaseTraits.In(name).Or(r.Traits).Or(ReleaseTraits.In(meta.Name))
                .Or(ReleaseTraits.OfSubtitleFiles(meta.Files.Select(f => f.Path).Where(p => SubtitleFiles.Contains(MimeTypes.GetExtension(p).ToLowerInvariant()))));
            if (r.Episode.HasValue) r.Fit = meta.GetFilesWithIndexes(MimeTypes.VideoExtensions).Count(f => f.Length >= file.Length / 5) > 1 ? EpisodeFit.Inside : EpisodeFit.Exact;
            return true;
        }
    }
}
