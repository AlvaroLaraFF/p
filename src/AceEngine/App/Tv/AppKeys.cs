using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App.Movies;
using AceEngine.Util;

namespace AceEngine.App.Tv
{
    /// <summary>
    /// The keys of the films (TMDB, OpenSubtitles) without the user having to know that they exist: the app downloads them from an address of whoever distributes it ("keysUrl"), when it
    /// starts and when it is used again after a while, and keeps them for the next time. To change a key only that file changes: the installed apps pick it up by themselves.
    /// It takes ONLY the two keys from there, never another part of the configuration, and nothing waits for it: until they arrive the films work without posters and subtitles.
    /// </summary>
    internal sealed class AppKeys : IDisposable
    {
        public const string FileName = "keys.json";
        private const string Tag = "keys";
        private const int MaxBytes = 16 * 1024;
        private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(15), Every = TimeSpan.FromHours(12);
        /// <summary>A TV that has just been turned on may take a while to have network. The last one is repeated.</summary>
        internal TimeSpan[] Retries = { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5) };

        private readonly AppConfig _cfg;
        private readonly string _path;
        private readonly HttpClient _http;
        private readonly Action _changed;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private int _running;
        private DateTime _last = DateTime.MinValue;

        /// <param name="changed">The configuration has other keys (called from another thread).</param>
        public AppKeys(AppConfig cfg, string dataDir, Action changed, HttpClient http = null)
        {
            _cfg = cfg; _path = Path.Combine(dataDir ?? "", FileName); _changed = changed; _http = http ?? RemoteHttp.Shared;
        }

        /// <summary>The ones of the last time, before creating the services that use them.</summary>
        public void LoadSaved()
        {
            if (_cfg.KeysUrl.Length == 0) return;
            try
            {
                var fi = new FileInfo(_path);
                if (fi.Exists && fi.Length <= MaxBytes) Take(File.ReadAllText(_path));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is FormatException) { AceLog.Warn(Tag, "saved keys: " + ex.Message); }
        }

        /// <summary>Looks for them in the background, unless it was done a short while ago.</summary>
        public void Refresh()
        {
            if (_cfg.KeysUrl.Length == 0 || _cts.IsCancellationRequested || DateTime.UtcNow - _last < Every) return;
            if (Interlocked.Exchange(ref _running, 1) != 0) return;
            Task.Run(async () =>
            {
                try { await RefreshAsync(_cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { AceLog.Warn(Tag, "keys: " + ex.Message); }
                finally { Interlocked.Exchange(ref _running, 0); }
            });
        }

        /// <summary>Tries until they can be read. The address is as private as what it holds: it is not written in the log.</summary>
        internal async Task RefreshAsync(CancellationToken ct)
        {
            for (int i = 0; ; i++)
            {
                try
                {
                    var text = await RemoteHttp.GetTextAsync(_http, new Uri(_cfg.KeysUrl), MaxBytes, HttpTimeout, 3, "application/json, text/plain", ct).ConfigureAwait(false);
                    bool changed = Take(text);
                    _last = DateTime.UtcNow;
                    AceLog.Info(Tag, changed ? "new keys" : "the keys have not changed");
                    if (changed)
                    {
                        TvFiles.WriteAtomic(_path, MiniJson.Stringify(new Dictionary<string, object> { { "tmdbKey", _cfg.TmdbKey }, { "openSubtitlesKey", _cfg.OpenSubtitlesKey } }));
                        _changed();
                    }
                    return;
                }
                catch (Exception ex) when (ex is RemoteFetchException || ex is HttpRequestException || ex is IOException || ex is FormatException) { AceLog.Warn(Tag, "the keys cannot be read: " + ex.Message); }
                await Task.Delay(Retries[Math.Min(i, Retries.Length - 1)], ct).ConfigureAwait(false);
            }
        }

        /// <summary>What is missing or is not a key leaves the one there was. true if any changes.</summary>
        private bool Take(string text)
        {
            object root;
            var o = MiniJson.TryParse(text, out root) ? MiniJson.AsObject(root) : null;
            if (o == null) throw new FormatException("it is not a JSON object");
            string tmdb = (MiniJson.GetString(o, "tmdbKey") ?? "").Trim(), subs = (MiniJson.GetString(o, "openSubtitlesKey") ?? "").Trim();
            bool changed = false;
            if (TmdbClient.IsKey(tmdb) && tmdb != _cfg.TmdbKey) { _cfg.TmdbKey = tmdb; changed = true; }
            if (TmdbClient.IsKey(subs) && subs != _cfg.OpenSubtitlesKey) { _cfg.OpenSubtitlesKey = subs; changed = true; }
            return changed;
        }

        public void Dispose() { _cts.Cancel(); }
    }
}
