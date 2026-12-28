using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AceEngine.App;
using AceEngine.App.Movies;

namespace PDesktop
{
    /// <summary>The newest picture of the player, for whoever draws the screen.</summary>
    public sealed class VideoSurface
    {
        private readonly object _gate = new object();
        private object _owner;
        private byte[] _pixels = new byte[0];
        private int _width, _height;
        private long _version;

        /// <summary>Changes with every picture.</summary>
        public long Version { get { lock (_gate) return _version; } }

        internal void Put(object owner, IntPtr bgra, int width, int height)
        {
            lock (_gate)
            {
                if (_pixels.Length != width * height * 4) _pixels = new byte[width * height * 4];
                Marshal.Copy(bgra, _pixels, 0, _pixels.Length);
                _owner = owner; _width = width; _height = height; _version++;
            }
        }

        /// <summary>Only the player that drew the picture takes it away: the next one may already be drawing.</summary>
        internal void Clear(object owner) { lock (_gate) if (_owner == owner) { _owner = null; _width = _height = 0; _version++; } }

        /// <summary>BGRA pixels, width and height, only valid during the call. Not called if there is no picture.</summary>
        public void Read(Action<IntPtr, int, int> use)
        {
            lock (_gate)
            {
                if (_width == 0) return;
                var pin = GCHandle.Alloc(_pixels, GCHandleType.Pinned);
                try { use(pin.AddrOfPinnedObject(), _width, _height); }
                finally { pin.Free(); }
            }
        }
    }

    public sealed class GstPlayerFactory : IPlayerFactory, IFilmListener
    {
        private readonly VideoSurface _surface;
        public GstPlayerFactory(VideoSurface surface) { _surface = surface; }
        public IPlayerBackend Create() { return new GstPlayerBackend(_surface); }
        public Task ListenAsync(string url, long fromMs, Func<long, short[], int, bool> heard, CancellationToken ct) { return GstPlayerBackend.ListenAsync(url, fromMs, heard, ct); }
    }

    /// <summary>
    /// The player of the PC: GStreamer's playbin, with the sound to the speakers and the picture to a VideoSurface. One thread takes the pictures out and reads the messages of the pipeline;
    /// all the events come from it.
    /// </summary>
    internal sealed class GstPlayerBackend : IPlayerBackend, IFilmTracks
    {
        // small enough for the processor to draw it on every frame
        private const string Sink = "videoscale ! videoconvert ! video/x-raw,format=BGRA,width=[1,1280],height=[1,720],pixel-aspect-ratio=1/1 ! appsink name=frames max-buffers=2 drop=true";

        // What is kept ahead of the picture: the swarm of a film has gaps of many seconds. With a quarter of it, it starts
        private const int AheadSeconds = 20, AheadBytes = 48 << 20, EnoughPercent = 25;

        // The clock of the film is the one of the system, and not the one of the sound as usual: after a jump PulseAudio sometimes gives an absurd time (years ahead) and, as the clock never goes
        // back, the picture stayed still for good; it happened in one of every two jumps to a place already downloaded. Through ALSA (which ends in PulseAudio too) the sound follows that clock well
        private const string Speakers = "alsasink provide-clock=false drift-tolerance=100000";

        private readonly VideoSurface _surface;
        private readonly object _gate = new object();
        private readonly TaskCompletionSource<bool> _ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource<bool> _seek;
        private Thread _thread;
        private IntPtr _play, _bin, _frames, _texts, _speakers;     // _play only under _gate; null once closed
        private volatile bool _stop, _disposed, _started, _failed;
        private bool _blind;                                    // it only has sound
        private bool _paused, _buffering, _still, _live;        // under _gate; _still = what the pipeline was last told
        private long _position = -1, _duration = -1;
        private volatile string _info = "";
        private static readonly MediaTrack[] None = new MediaTrack[0];
        private volatile IReadOnlyList<MediaTrack> _sounds = None, _subtitles = None;
        private volatile int _sound = -1, _text = -1;
        private volatile GrowingSubtitle _cues = new GrowingSubtitle();
        private long _tracksAt;                                 // when they were last looked at

        public GstPlayerBackend(VideoSurface surface) { _surface = surface; }

        public event Action<PlayerFailure> Failed;
        public event Action Completed;
        public event Action<int> Buffering;

        public long PositionMs { get { return _disposed ? -1 : Interlocked.Read(ref _position); } }
        public long DurationMs { get { return _disposed ? -1 : Interlocked.Read(ref _duration); } }
        public string StreamInfo { get { return _info; } }

        public async Task PrepareAndStartAsync(string url, bool isLive, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Run(() => Open(url, isLive)).ConfigureAwait(false);
            using (ct.Register(() => Task.Run(() => Close()))) await _ready.Task.ConfigureAwait(false);
        }

        private void Open(string url, bool isLive)
        {
            string missing = Gst.Init();
            if (missing != null) throw new PlayerFailure(missing, true);
            lock (_gate)
            {
                if (_stop) return;
                _live = isLive;
                if (isLive && url.StartsWith("http://127.0.0.1:", StringComparison.Ordinal) && !Gst.Has("tsdemux")) url += (url.IndexOf('?') < 0 ? "?" : "&") + AceEngine.Streaming.TsToMatroska.Query;
                IntPtr error;
                _bin = Gst.gst_parse_bin_from_description(Sink, true, out error);
                _play = Gst.gst_element_factory_make("playbin", null);
                if (_bin == IntPtr.Zero || _play == IntPtr.Zero) throw new PlayerFailure("a GStreamer le faltan los complementos básicos", true);
                _frames = Gst.gst_bin_get_by_name(_bin, "frames");
                Gst.gst_util_set_object_arg(_play, "uri", url);
                Gst.gst_util_set_object_arg(_play, "flags", "video+audio+soft-volume+deinterlace+buffering" + (isLive ? "" : "+text"));
                if (!isLive)
                {
                    // the texts of the film come out here, as soon as they are read, and the app draws them. It takes any kind, also the ones that are pictures (discs): refusing them stops the film
                    _texts = Gst.gst_object_ref_sink(Gst.gst_element_factory_make("appsink", null));
                    Gst.SetObject(_play, "text-sink", _texts);
                    Gst.gst_util_set_object_arg(_play, "buffer-duration", (AheadSeconds * 1000L * Gst.Ms).ToString(CultureInfo.InvariantCulture));
                    Gst.gst_util_set_object_arg(_play, "buffer-size", AheadBytes.ToString(CultureInfo.InvariantCulture));
                    Gst.WaitForTheSource(_play);
                }
                Gst.SetObject(_play, "video-sink", _bin);
                _speakers = Gst.gst_parse_bin_from_description(Speakers, true, out error);
                if (_speakers != IntPtr.Zero) Gst.SetObject(_play, "audio-sink", _speakers);                              // without ALSA, whatever playbin chooses
                Gst.gst_element_set_state(_play, Gst.Playing);
                _thread = new Thread(Run) { IsBackground = true, Name = "gst" };
                _thread.Start(_play);
            }
        }

        // ---------------------------------------------------------------- the thread
        private void Run(object play)
        {
            var pipeline = (IntPtr)play;
            var bus = Gst.gst_element_get_bus(pipeline);
            while (!_stop)
            {
                // the first picture, and the one after a seek in pause, do not come out as samples
                bool moving = false;
                var s = Gst.gst_app_sink_try_pull_preroll(_frames, 0);
                if (s == IntPtr.Zero) { s = Gst.gst_app_sink_try_pull_sample(_frames, 10 * Gst.Ms); moving = s != IntPtr.Zero; }
                if (s != IntPtr.Zero) { Show(s); Gst.gst_mini_object_unref(s); }
                else Thread.Sleep(5);

                while (_texts != IntPtr.Zero && !_stop && (s = Gst.gst_app_sink_try_pull_sample(_texts, 0)) != IntPtr.Zero) { Keep(s); Gst.gst_mini_object_unref(s); }

                IntPtr m;
                while (!_stop && (m = Gst.gst_bus_pop(bus)) != IntPtr.Zero) { Read(pipeline, m); Gst.gst_mini_object_unref(m); }
                if (_stop || _failed) continue;
                if (!_started && (moving || PlaysWithoutPicture(pipeline))) Started(pipeline);
                if (_started && Volatile.Read(ref _seek) == null) Advance(pipeline);
                if (_started && !_live && Environment.TickCount64 - _tracksAt > 1000) { _tracksAt = Environment.TickCount64; LookAtTracks(pipeline); }
            }
            if (_texts != IntPtr.Zero) Gst.gst_object_unref(_texts);
            Gst.gst_object_unref(bus);
            Gst.gst_object_unref(_frames);
            Gst.gst_object_unref(pipeline);
        }

        private void Show(IntPtr sample)
        {
            int w, h;
            var st = Gst.gst_caps_get_structure(Gst.gst_sample_get_caps(sample), 0);
            var buffer = Gst.gst_sample_get_buffer(sample);
            Gst.MapInfo map;
            if (!Gst.gst_structure_get_int(st, "width", out w) || !Gst.gst_structure_get_int(st, "height", out h) || !Gst.gst_buffer_map(buffer, out map, 1)) return;
            if (!_stop && (long)map.Size >= (long)w * h * 4) _surface.Put(this, map.Data, w, h);
            Gst.gst_buffer_unmap(buffer, ref map);
        }

        /// <summary>Only sound: two seconds of it have gone by and no picture has come out.</summary>
        private bool PlaysWithoutPicture(IntPtr pipeline)
        {
            long p;
            return _blind = Gst.gst_element_query_position(_speakers != IntPtr.Zero ? _speakers : pipeline, Gst.Time, out p) && p > 2000 * Gst.Ms;
        }

        private void Started(IntPtr pipeline)
        {
            long d;
            if (!_live && Gst.gst_element_query_duration(pipeline, Gst.Time, out d) && d > 0) Interlocked.Exchange(ref _duration, d / Gst.Ms);
            _info = Describe();
            if (!_live) LookAtTracks(pipeline);
            Interlocked.Exchange(ref _position, 0);
            _started = true;
            Advance(pipeline);
            _ready.TrySetResult(true);
        }

        private void Advance(IntPtr pipeline)
        {
            // asked to the picture, or to the sound if there is none: the texts go ahead, and the pipeline would answer with theirs
            long p;
            if (Gst.gst_element_query_position(!_blind ? _bin : _speakers != IntPtr.Zero ? _speakers : pipeline, Gst.Time, out p) && p / Gst.Ms > Interlocked.Read(ref _position)) Interlocked.Exchange(ref _position, p / Gst.Ms);
        }

        // ---------------------------------------------------------------- the sounds and the texts of the film
        public IReadOnlyList<MediaTrack> Sounds { get { return _sounds; } }
        public IReadOnlyList<MediaTrack> Texts { get { return _subtitles; } }
        public int Sound { get { return _sound; } }
        public int Text { get { return _text; } }
        public string TextAt(long ms) { return _text < 0 ? null : _cues.At(ms); }

        public void SelectSound(int index)
        {
            lock (_gate)
            {
                if (_play == IntPtr.Zero || index < 0 || index >= _sounds.Count) return;
                Gst.SetInt(_play, "current-audio", index);
                _sound = index;
            }
        }

        public void SelectText(int index)
        {
            lock (_gate)
            {
                if (_play == IntPtr.Zero || index >= 0 && !_subtitles.Any(t => t.Index == index)) return;
                if (index >= 0 && index != Gst.GetInt(_play, "current-text")) { _cues = new GrowingSubtitle(); Gst.SetInt(_play, "current-text", index); }
                _text = Math.Max(-1, index);
            }
        }

        private void Keep(IntPtr sample)
        {
            long from, length;
            var buffer = Gst.gst_sample_get_buffer(sample);
            Gst.Times(buffer, out from, out length);
            var caps = Gst.gst_sample_get_caps(sample);
            Gst.MapInfo map;
            if (from < 0 || length <= 0 || caps == IntPtr.Zero || !Gst.gst_buffer_map(buffer, out map, 1)) return;
            var st = Gst.gst_caps_get_structure(caps, 0);
            string kind = Gst.NameOf(st), text = IsText(kind) ? Marshal.PtrToStringUTF8(map.Data, (int)Math.Min((long)map.Size, 4096)).TrimEnd('\0') : null;
            Gst.gst_buffer_unmap(buffer, ref map);
            if (text == null) return;
            if (kind == "text/x-raw") _cues.Add(from / Gst.Ms, (from + length) / Gst.Ms, text, Gst.TextOf(st, "format") == "pango-markup");
            else _cues.AddStyled(from / Gst.Ms, (from + length) / Gst.Ms, text);
        }

        private static bool IsText(string kind) { return kind == "text/x-raw" || kind == "application/x-ass" || kind == "application/x-ssa"; }

        private void LookAtTracks(IntPtr pipeline)
        {
            int sounds = Gst.GetInt(pipeline, "n-audio"), texts = Gst.GetInt(pipeline, "n-text");
            _sounds = Enumerable.Range(0, sounds).Select(i => Gst.Track(pipeline, "audio", i)).ToArray();
            _subtitles = Enumerable.Range(0, texts).Where(i => IsText(Gst.KindOf(pipeline, i))).Select(i => Gst.Track(pipeline, "text", i)).ToArray();
            _sound = sounds == 0 ? -1 : Math.Max(0, Gst.GetInt(pipeline, "current-audio"));
            // playbin makes it wait for the moment of each text when it builds the output: without that they come as they are read, and can be brought forward
            if (texts > 0) Gst.gst_util_set_object_arg(_texts, "sync", "false");
        }

        private string Describe()
        {
            var pad = Gst.gst_element_get_static_pad(_bin, "sink");
            if (pad == IntPtr.Zero) return "";
            var caps = Gst.gst_pad_get_current_caps(pad);
            Gst.gst_object_unref(pad);
            if (caps == IntPtr.Zero) return "";
            int w, h, n, d;
            var st = Gst.gst_caps_get_structure(caps, 0);
            var text = Gst.gst_structure_get_int(st, "width", out w) && Gst.gst_structure_get_int(st, "height", out h) ? w + "x" + h : "";
            if (Gst.gst_structure_get_fraction(st, "framerate", out n, out d) && n > 0 && d > 0) text += " " + Math.Round((double)n / d) + " fps";
            Gst.gst_mini_object_unref(caps);
            return text;
        }

        private void Read(IntPtr pipeline, IntPtr message)
        {
            switch (Gst.TypeOf(message))
            {
                case Gst.Error: Fail(Gst.Failure(message)); break;
                case Gst.Eos:
                    if (!_started) Fail(new PlayerFailure("no hay imagen que reproducir"));
                    else RaiseCompleted();
                    break;
                case Gst.AsyncDone:
                    var seek = Volatile.Read(ref _seek);
                    if (seek != null) { Interlocked.Exchange(ref _position, (long)seek.Task.AsyncState); EndSeek(seek); }
                    break;
                case Gst.BufferingMessage:
                    int percent;
                    Gst.gst_message_parse_buffering(message, out percent);
                    bool was;
                    int enough = _live ? 100 : EnoughPercent;
                    lock (_gate)
                    {
                        // playbin leaves this to the application: without it the film would go on with gaps. It stops when there is nothing left, not when there is less than it could
                        was = _buffering;
                        _buffering = _live || was || !_started ? percent < enough : percent <= 1;
                        Move();
                    }
                    if (_started && (was || _buffering)) RaiseBuffering(_buffering ? Math.Min(99, percent * 100 / enough) : 100);
                    break;
            }
        }

        private void Fail(PlayerFailure f)
        {
            if (_failed) return;
            _failed = true;
            var seek = Volatile.Read(ref _seek);
            if (seek != null) EndSeek(seek);
            if (!_ready.TrySetException(f) && _started) RaiseFailure(f);
        }

        private void EndSeek(TaskCompletionSource<bool> seek) { Interlocked.CompareExchange(ref _seek, null, seek); seek.TrySetResult(true); }

        // ---------------------------------------------------------------- control
        public void Pause() { SetPaused(true); }
        public void Resume() { SetPaused(false); }

        private void SetPaused(bool paused)
        {
            lock (_gate)
            {
                if (_play == IntPtr.Zero || !_started) return;
                _paused = paused;
                Move();
            }
        }

        /// <summary>Tells the pipeline whether it has to be playing or still, if it is not already. With _gate taken.</summary>
        private void Move()
        {
            bool still = _paused || _buffering;
            if (_play == IntPtr.Zero || still == _still) return;
            _still = still;
            Gst.gst_element_set_state(_play, still ? Gst.Paused : Gst.Playing);
        }

        public async Task SeekAsync(long positionMs, CancellationToken ct)
        {
            TaskCompletionSource<bool> seek;
            lock (_gate)
            {
                long d = DurationMs;
                if (_play == IntPtr.Zero || !_started || _failed || d <= 0) return;
                positionMs = Math.Max(0, Math.Min(positionMs, d));
                seek = new TaskCompletionSource<bool>(positionMs, TaskCreationOptions.RunContinuationsAsynchronously);
                var before = Interlocked.Exchange(ref _seek, seek);
                if (before != null) before.TrySetResult(true);
                if (!Gst.gst_element_seek_simple(_play, Gst.Time, Gst.FlushAccurate, positionMs * Gst.Ms)) { EndSeek(seek); return; }
            }
            using (ct.Register(() => { Interlocked.CompareExchange(ref _seek, null, seek); seek.TrySetCanceled(); })) await seek.Task.ConfigureAwait(false);
        }

        /// <summary>Stops everything; the thread releases the pipeline when it leaves.</summary>
        private void Close()
        {
            lock (_gate)
            {
                if (_play != IntPtr.Zero) Gst.gst_element_set_state(_play, Gst.Null);
                _play = IntPtr.Zero;
                _stop = true;
            }
            _ready.TrySetCanceled();
            var seek = Volatile.Read(ref _seek);
            if (seek != null) EndSeek(seek);
        }

        public void Dispose()
        {
            _disposed = true;
            Close();
            var t = _thread;
            if (t != null && t != Thread.CurrentThread) t.Join(5000);
            _surface.Clear(this);
        }

        // ---------------------------------------------------------------- listening ahead
        /// <summary>IFilmListener: only the sound, without playing it, as fast as it can be read.</summary>
        internal static Task ListenAsync(string url, long fromMs, Func<long, short[], int, bool> heard, CancellationToken ct)
        {
            return Task.Factory.StartNew(() => Listen(url, fromMs, heard, ct), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        private static void Listen(string url, long fromMs, Func<long, short[], int, bool> heard, CancellationToken ct)
        {
            string missing = Gst.Init();
            if (missing != null) throw new PlayerFailure(missing, true);
            IntPtr error;
            var all = Gst.gst_parse_bin_from_description("uridecodebin name=film caps=audio/x-raw expose-all-streams=false ! audioconvert ! audioresample ! audio/x-raw,format=S16LE,layout=interleaved,rate="
                + SpeechMeter.Rate + " ! appsink name=out sync=false max-buffers=20", false, out error);
            if (all == IntPtr.Zero) throw new PlayerFailure("a GStreamer le faltan los complementos básicos", true);
            var line = Gst.gst_pipeline_new(null);                                                                      // owns the bin
            Gst.gst_bin_add(line, all);
            var film = Gst.gst_bin_get_by_name(all, "film"); var sink = Gst.gst_bin_get_by_name(all, "out"); var bus = Gst.gst_element_get_bus(line);
            Gst.gst_util_set_object_arg(film, "uri", url);
            Gst.WaitForTheSource(film);
            var mono = new short[0];
            try
            {
                Gst.gst_element_set_state(line, Gst.Paused);
                bool placed = fromMs <= 0;
                if (placed) Gst.gst_element_set_state(line, Gst.Playing);
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    IntPtr m;
                    while ((m = Gst.gst_bus_pop(bus)) != IntPtr.Zero)
                    {
                        int type = Gst.TypeOf(m);
                        var failure = type == Gst.Error ? Gst.Failure(m) : null;
                        Gst.gst_mini_object_unref(m);
                        if (failure != null) throw failure;
                        if (type == Gst.Eos) return;
                        if (type == Gst.AsyncDone && !placed)
                        {
                            placed = true;
                            Gst.gst_element_seek_simple(line, Gst.Time, Gst.FlushAccurate, fromMs * Gst.Ms);
                            Gst.gst_element_set_state(line, Gst.Playing);
                        }
                    }
                    var s = placed ? Gst.gst_app_sink_try_pull_sample(sink, 100 * Gst.Ms) : IntPtr.Zero;
                    if (s == IntPtr.Zero) { if (!placed) Thread.Sleep(20); continue; }
                    bool more = true;
                    try
                    {
                        int channels, voice;
                        var caps = Gst.gst_caps_get_structure(Gst.gst_sample_get_caps(s), 0);
                        if (!Gst.gst_structure_get_int(caps, "channels", out channels) || channels < 1) continue;
                        voice = channels < 3 ? -1 : Gst.VoiceChannel(caps);
                        var buffer = Gst.gst_sample_get_buffer(s);
                        long at, length;
                        Gst.Times(buffer, out at, out length);
                        Gst.MapInfo map;
                        if (at < 0 || !Gst.gst_buffer_map(buffer, out map, 1)) continue;
                        int n = (int)((long)map.Size / 2 / channels);
                        if (mono.Length < n) mono = new short[n];
                        for (int i = 0; i < n; i++)
                            mono[i] = voice >= 0 || channels == 1 ? Marshal.ReadInt16(map.Data, (i * channels + Math.Max(0, voice)) * 2) : (short)((Marshal.ReadInt16(map.Data, i * channels * 2) + Marshal.ReadInt16(map.Data, (i * channels + 1) * 2)) / 2);
                        Gst.gst_buffer_unmap(buffer, ref map);
                        more = heard(at / Gst.Ms, mono, n);
                    }
                    finally { Gst.gst_mini_object_unref(s); }
                    if (!more) return;
                }
            }
            finally
            {
                Gst.gst_element_set_state(line, Gst.Null);
                Gst.gst_object_unref(bus); Gst.gst_object_unref(film); Gst.gst_object_unref(sink); Gst.gst_object_unref(line);
            }
        }

        internal void RaiseFailure(PlayerFailure f) { var h = Failed; if (h != null && !_disposed) h(f); }
        internal void RaiseCompleted() { var h = Completed; if (h != null && !_disposed) h(); }
        internal void RaiseBuffering(int percent) { var h = Buffering; if (h != null && !_disposed) h(percent); }

        // ---------------------------------------------------------------- GStreamer
        /// <summary>What is used of the C API (GStreamer 1.x, 64 bits).</summary>
        private static class Gst
        {
            private const string Core = "libgstreamer-1.0.so.0", App = "libgstapp-1.0.so.0", Object = "libgobject-2.0.so.0", Glib = "libglib-2.0.so.0";
            public const int Null = 1, Paused = 3, Playing = 4, Time = 3, FlushAccurate = 1 | 2;
            public const int Eos = 1, Error = 2, BufferingMessage = 32, AsyncDone = 1 << 21;
            public const long Ms = 1000000;

            [StructLayout(LayoutKind.Sequential, Size = 104)]
            public struct MapInfo { public IntPtr Memory; public int Flags; public IntPtr Data; public UIntPtr Size; }
            [StructLayout(LayoutKind.Sequential)]
            private struct GError { public uint Domain; public int Code; public IntPtr Message; }
            [StructLayout(LayoutKind.Sequential)]
            private struct GValue { public IntPtr Type; public long A, B; }
            private static readonly IntPtr IntType = (IntPtr)(6 << 2);                                                // G_TYPE_INT

            private static readonly object Gate = new object();
            private static bool _ready;

            /// <summary>null = ready; otherwise, what is missing.</summary>
            public static string Init()
            {
                lock (Gate)
                {
                    if (_ready) return null;
                    try { if (!gst_init_check(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero)) return "GStreamer no arranca"; gst_app_sink_get_type(); }
                    catch (DllNotFoundException) { return "falta GStreamer (gstreamer1.0-plugins-base, gstreamer1.0-libav)"; }
                    _ready = true;
                    return null;
                }
            }

            /// <summary>The type goes after the GstMiniObject that every message starts with.</summary>
            public static int TypeOf(IntPtr message) { return Marshal.ReadInt32(message, 64); }

            public static PlayerFailure Failure(IntPtr message)
            {
                IntPtr e, debug;
                gst_message_parse_error(message, out e, out debug);
                var error = Marshal.PtrToStructure<GError>(e);
                var text = Marshal.PtrToStringUTF8(error.Message);
                // GST_CORE_ERROR_MISSING_PLUGIN, and from GST_STREAM_ERROR_TYPE_NOT_FOUND to CODEC_NOT_FOUND: trying again changes nothing
                bool fatal = error.Domain == gst_core_error_quark() && error.Code == 12 || error.Domain == gst_stream_error_quark() && error.Code >= 4 && error.Code <= 6;
                g_error_free(e); g_free(debug);
                return new PlayerFailure(string.IsNullOrEmpty(text) ? "error de reproducción" : text, fatal);
            }

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void SourceSetup(IntPtr playbin, IntPtr source, IntPtr data);
            /// <summary>Kept here for as long as there are players: GStreamer calls it.</summary>
            private static readonly SourceSetup Patient = (playbin, source, data) => gst_util_set_object_arg(source, "timeout", "0");

            /// <summary>The HTTP source gives up after four silences of 15 s. How long a film is waited for is said by PlaybackSession.</summary>
            public static void WaitForTheSource(IntPtr playbin) { g_signal_connect_data(playbin, "source-setup", Patient, IntPtr.Zero, IntPtr.Zero, 0); }

            public static void SetObject(IntPtr target, string property, IntPtr value)
            {
                var v = new GValue();
                g_value_init(ref v, gst_element_get_type());
                g_value_set_object(ref v, value);
                g_object_set_property(target, property, ref v);
                g_value_unset(ref v);
            }

            public static void SetInt(IntPtr target, string property, int value)
            {
                var v = new GValue();
                g_value_init(ref v, IntType);
                g_value_set_int(ref v, value);
                g_object_set_property(target, property, ref v);
            }

            public static int GetInt(IntPtr target, string property)
            {
                var v = new GValue();
                g_value_init(ref v, IntType);
                g_object_get_property(target, property, ref v);
                return g_value_get_int(ref v);
            }

            /// <summary>In 5.1 people talk through the one in the middle; -1 if there is none.</summary>
            public static int VoiceChannel(IntPtr structure)
            {
                var text = gst_structure_to_string(structure);
                var mask = System.Text.RegularExpressions.Regex.Match(Marshal.PtrToStringUTF8(text) ?? "", @"channel-mask=\(bitmask\)0x([0-9a-fA-F]{1,16})");
                g_free(text);
                if (!mask.Success) return -1;
                long m = long.Parse(mask.Groups[1].Value, NumberStyles.HexNumber);
                return (m & 4) == 0 ? -1 : (int)(m & 1) + (int)(m >> 1 & 1);
            }

            /// <summary>When it is shown and for how long, in ns; -1 if it does not say.</summary>
            public static void Times(IntPtr buffer, out long from, out long length) { from = Marshal.ReadInt64(buffer, 72); length = Marshal.ReadInt64(buffer, 88); }

            public static string TextOf(IntPtr structure, string field) { return Marshal.PtrToStringUTF8(gst_structure_get_string(structure, field)) ?? ""; }

            /// <summary>Whether this computer has that part of GStreamer.</summary>
            public static bool Has(string factory) { var f = gst_element_factory_find(factory); if (f != IntPtr.Zero) gst_object_unref(f); return f != IntPtr.Zero; }

            /// <summary>What playbin knows of one of its streams ("audio" or "text").</summary>
            public static MediaTrack Track(IntPtr playbin, string kind, int index)
            {
                var t = new MediaTrack { Index = index };
                var tags = Ask(playbin, "get-" + kind + "-tags", index, gst_tag_list_get_type());
                if (tags.A != 0)
                {
                    t.Language = Languages.Short(Tag((IntPtr)tags.A, "language-code"));
                    t.Title = Tag((IntPtr)tags.A, "title");
                    if (t.Title == "Audio" || t.Title == "Subtitle") t.Title = "";                       // what GStreamer puts when there is none
                }
                g_value_unset(ref tags);
                if (kind != "audio") return t;
                var pad = Ask(playbin, "get-audio-pad", index, gst_pad_get_type());
                var caps = pad.A == 0 ? IntPtr.Zero : gst_pad_get_current_caps((IntPtr)pad.A);
                g_value_unset(ref pad);
                if (caps == IntPtr.Zero) return t;
                int n;
                if (gst_structure_get_int(gst_caps_get_structure(caps, 0), "channels", out n)) t.Channels = n;
                gst_mini_object_unref(caps);
                return t;
            }

            /// <summary>What a subtitle of the film is made of ("text/x-raw", "subpicture/x-pgs"...); empty if unknown.</summary>
            public static string KindOf(IntPtr playbin, int index)
            {
                var pad = Ask(playbin, "get-text-pad", index, gst_pad_get_type());
                var caps = pad.A == 0 ? IntPtr.Zero : gst_pad_get_current_caps((IntPtr)pad.A);
                g_value_unset(ref pad);
                if (caps == IntPtr.Zero) return "";
                var kind = NameOf(gst_caps_get_structure(caps, 0));
                gst_mini_object_unref(caps);
                return kind;
            }

            public static string NameOf(IntPtr structure) { return Marshal.PtrToStringUTF8(gst_structure_get_name(structure)) ?? ""; }

            private static string Tag(IntPtr tags, string name)
            {
                IntPtr text;
                if (!gst_tag_list_get_string(tags, name, out text)) return "";
                var s = Marshal.PtrToStringUTF8(text) ?? "";
                g_free(text);
                return s.Trim();
            }

            /// <summary>One of the questions of playbin that take the number of a stream. The answer has to be released with g_value_unset.</summary>
            private static GValue Ask(IntPtr playbin, string signal, int index, IntPtr answerType)
            {
                var type = Marshal.ReadIntPtr(Marshal.ReadIntPtr(playbin));
                var args = new GValue[2];
                g_value_init(ref args[0], type); g_value_set_object(ref args[0], playbin);
                g_value_init(ref args[1], IntType); g_value_set_int(ref args[1], index);
                var answer = new GValue();
                g_value_init(ref answer, answerType);
                g_signal_emitv(args, g_signal_lookup(signal, type), 0, ref answer);
                g_value_unset(ref args[0]);
                return answer;
            }

            [DllImport(Core)] private static extern IntPtr gst_element_factory_find([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
            [DllImport(Core)] private static extern IntPtr gst_tag_list_get_type();
            [DllImport(Core)] private static extern IntPtr gst_pad_get_type();
            [DllImport(Core)] private static extern bool gst_tag_list_get_string(IntPtr list, [MarshalAs(UnmanagedType.LPUTF8Str)] string tag, out IntPtr value);
            [DllImport(Core)] private static extern IntPtr gst_structure_to_string(IntPtr structure);
            [DllImport(Core)] public static extern IntPtr gst_pipeline_new([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
            [DllImport(Core)] public static extern bool gst_bin_add(IntPtr bin, IntPtr element);
            [DllImport(Core)] private static extern IntPtr gst_structure_get_name(IntPtr structure);
            [DllImport(Core)] private static extern IntPtr gst_structure_get_string(IntPtr structure, [MarshalAs(UnmanagedType.LPUTF8Str)] string field);
            [DllImport(Core)] public static extern IntPtr gst_object_ref_sink(IntPtr o);
            [DllImport(Object)] private static extern void g_value_set_int(ref GValue value, int v);
            [DllImport(Object)] private static extern int g_value_get_int(ref GValue value);
            [DllImport(Object)] private static extern void g_object_get_property(IntPtr o, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, ref GValue value);
            [DllImport(Object)] private static extern uint g_signal_lookup([MarshalAs(UnmanagedType.LPUTF8Str)] string name, IntPtr type);
            [DllImport(Object)] private static extern void g_signal_emitv([In, Out] GValue[] instanceAndParams, uint signal, uint detail, ref GValue answer);
            [DllImport(Core)] private static extern bool gst_init_check(IntPtr argc, IntPtr argv, IntPtr error);
            [DllImport(Core)] private static extern IntPtr gst_element_get_type();
            [DllImport(Core)] private static extern uint gst_core_error_quark();
            [DllImport(Core)] private static extern uint gst_stream_error_quark();
            [DllImport(Core)] private static extern void gst_message_parse_error(IntPtr message, out IntPtr error, out IntPtr debug);
            [DllImport(Core)] public static extern void gst_message_parse_buffering(IntPtr message, out int percent);
            [DllImport(Core)] public static extern IntPtr gst_parse_bin_from_description([MarshalAs(UnmanagedType.LPUTF8Str)] string description, bool ghostPads, out IntPtr error);
            [DllImport(Core)] public static extern IntPtr gst_element_factory_make([MarshalAs(UnmanagedType.LPUTF8Str)] string factory, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
            [DllImport(Core)] public static extern IntPtr gst_bin_get_by_name(IntPtr bin, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
            [DllImport(Core)] public static extern void gst_util_set_object_arg(IntPtr o, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
            [DllImport(Core)] public static extern int gst_element_set_state(IntPtr element, int state);
            [DllImport(Core)] public static extern IntPtr gst_element_get_bus(IntPtr element);
            [DllImport(Core)] public static extern IntPtr gst_element_get_static_pad(IntPtr element, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
            [DllImport(Core)] public static extern IntPtr gst_pad_get_current_caps(IntPtr pad);
            [DllImport(Core)] public static extern IntPtr gst_bus_pop(IntPtr bus);
            [DllImport(Core)] public static extern bool gst_element_query_position(IntPtr element, int format, out long position);
            [DllImport(Core)] public static extern bool gst_element_query_duration(IntPtr element, int format, out long duration);
            [DllImport(Core)] public static extern bool gst_element_seek_simple(IntPtr element, int format, int flags, long position);
            [DllImport(Core)] public static extern IntPtr gst_sample_get_buffer(IntPtr sample);
            [DllImport(Core)] public static extern IntPtr gst_sample_get_caps(IntPtr sample);
            [DllImport(Core)] public static extern IntPtr gst_caps_get_structure(IntPtr caps, uint index);
            [DllImport(Core)] public static extern bool gst_structure_get_int(IntPtr structure, [MarshalAs(UnmanagedType.LPUTF8Str)] string field, out int value);
            [DllImport(Core)] public static extern bool gst_structure_get_fraction(IntPtr structure, [MarshalAs(UnmanagedType.LPUTF8Str)] string field, out int n, out int d);
            [DllImport(Core)] public static extern bool gst_buffer_map(IntPtr buffer, out MapInfo info, int flags);
            [DllImport(Core)] public static extern void gst_buffer_unmap(IntPtr buffer, ref MapInfo info);
            [DllImport(Core)] public static extern void gst_mini_object_unref(IntPtr o);
            [DllImport(Core)] public static extern void gst_object_unref(IntPtr o);
            [DllImport(App)] private static extern IntPtr gst_app_sink_get_type();
            [DllImport(App)] public static extern IntPtr gst_app_sink_try_pull_sample(IntPtr sink, long timeout);
            [DllImport(App)] public static extern IntPtr gst_app_sink_try_pull_preroll(IntPtr sink, long timeout);
            [DllImport(Object)] private static extern IntPtr g_value_init(ref GValue value, IntPtr type);
            [DllImport(Object)] private static extern void g_value_set_object(ref GValue value, IntPtr o);
            [DllImport(Object)] private static extern void g_value_unset(ref GValue value);
            [DllImport(Object)] private static extern void g_object_set_property(IntPtr o, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, ref GValue value);
            [DllImport(Object)] private static extern ulong g_signal_connect_data(IntPtr o, [MarshalAs(UnmanagedType.LPUTF8Str)] string signal, SourceSetup handler, IntPtr data, IntPtr destroy, int flags);
            [DllImport(Glib)] private static extern void g_error_free(IntPtr error);
            [DllImport(Glib)] private static extern void g_free(IntPtr p);
        }
    }
}
