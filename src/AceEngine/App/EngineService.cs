using System;
using System.Threading.Tasks;
using AceEngine.P2P;
using AceEngine.Util;

namespace AceEngine.App
{
    /// <summary>Owns the AceEngineHost (local HTTP server, DHT, listener). Created on first use and released when the app pauses.
    /// Creating it and closing it take from tenths of a second to seconds (the router, the ports): Host is not for the interface thread, and Suspend does not wait.</summary>
    public sealed class EngineService : IDisposable
    {
        private readonly object _gate = new object();
        private readonly Func<EngineOptions> _build;
        private readonly Action<AceEngineHost> _started;
        private AceEngineHost _host;
        private bool _suspended;                                 // under _gate
        private Task _closing = Task.CompletedTask;              // under _gate: the previous engine, that still has the port and the nodes file

        public EngineService(Func<AppConfig> config, string dataDir) : this(() => EngineOptionsFactory.Build(config(), dataDir)) { }

        /// <param name="build">Builds the engine options each time it has to be created (with the user's current settings).</param>
        /// <param name="started">Called with the freshly started engine (to hook UPnP, etc. to it).</param>
        public EngineService(Func<EngineOptions> build, Action<AceEngineHost> started = null) { _build = build; _started = started; }

        /// <summary>Throws InvalidOperationException while the app is in the background: whoever was still searching when it left would start another engine that nobody stops.</summary>
        public AceEngineHost Host
        {
            get
            {
                lock (_gate)
                {
                    if (_host == null)
                    {
                        if (_suspended) throw new InvalidOperationException("the app is in the background");
                        try { _closing.Wait(TimeSpan.FromSeconds(6)); } catch (AggregateException) { }
                        var opt = _build();
                        _host = new AceEngineHost(opt);
                        _host.Start();
                        if (_started != null) { try { _started(_host); } catch (Exception ex) { AceLog.Warn("engine", "on start: " + ex.Message); } }
                        AceLog.Info("engine", "engine started: local server on 127.0.0.1:" + _host.Server.Port + ", P2P listening on " + _host.ListenPort
                            + ", VOD buffer " + (opt.MaxBufferBytes >> 20) + " MiB, live " + (opt.Live.MaxBufferBytes >> 20) + " MiB, upload " + opt.Live.UploadSlots + " slots / " + opt.UploadMaxBytesPerSec + " B/s");
                    }
                    return _host;
                }
            }
        }

        public bool IsRunning { get { lock (_gate) return _host != null; } }

        /// <summary>The app goes to the background: the engine is closed on another thread and there is no other until Resume.</summary>
        public void Suspend() { lock (_gate) _suspended = true; Close(); }

        public void Resume() { lock (_gate) _suspended = false; }

        private Task Close()
        {
            lock (_gate)
            {
                var h = _host; _host = null;
                if (h == null) return _closing;
                var before = _closing;
                return _closing = Task.Run(async () =>
                {
                    await before.ConfigureAwait(false);
                    try { h.Dispose(); } catch (Exception ex) { AceLog.Warn("engine", "Dispose: " + ex.Message); }
                    AceLog.Info("engine", "engine stopped");
                });
            }
        }

        /// <summary>Closes it and waits: on exit, the port of the router has to be given back before the process ends.</summary>
        public void Shutdown() { Close().Wait(); }

        public void Dispose() { Shutdown(); }
    }
}
