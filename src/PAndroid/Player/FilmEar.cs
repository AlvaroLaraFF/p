using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Android.Media;
using AceEngine.App;
using OperationCanceledException = System.OperationCanceledException;
using Stream = System.IO.Stream;

namespace PAndroid
{
    /// <summary>
    /// IFilmListener: the sound of a film ahead of the player, without playing it, with the system's own reader and decoder (MediaExtractor, MediaCodec). It has a thread of its own and does not touch the
    /// player nor the decoder of the picture. A sound this device has no decoder for (often AC-3 and DTS on a phone) cannot be listened to.
    /// </summary>
    internal static class FilmEar
    {
        private const string Tag = "ear";
        private const int WaitUs = 10000;

        public static Task ListenAsync(string url, long fromMs, Func<long, short[], int, bool> heard, CancellationToken ct)
        {
            return Task.Factory.StartNew(() => Listen(url, fromMs, heard, ct), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        private static void Listen(string url, long fromMs, Func<long, short[], int, bool> heard, CancellationToken ct)
        {
            // the picture goes first: this can take a little longer. The thread is only for this
            try { Android.OS.Process.SetThreadPriority(Android.OS.ThreadPriority.Background); } catch (Exception ex) { UdpLog.Info(Tag, "priority: " + ex.Message); }
            MediaCodec codec = null;
            var source = new Source(url, ct);                                                                  // never disposed: see Source
            using (var reader = new MediaExtractor())
            {
                try
                {
                    source.Open(0);
                    reader.SetDataSource(source);
                    codec = Decoder(reader);
                    if (fromMs > 0) reader.SeekTo(fromMs * 1000, MediaExtractorSeekTo.PreviousSync);
                    Decode(reader, codec, source, heard, ct);
                }
                catch (OperationCanceledException) { throw; }
                catch (PlayerFailure) { ct.ThrowIfCancellationRequested(); throw; }                          // cut short while it opened, it looks like a film without sound
                catch (Exception ex)
                {
                    ct.ThrowIfCancellationRequested();                                                         // what is cut short fails in any way
                    throw new PlayerFailure("no se puede escuchar la película: " + ex.GetType().Name + " " + ex.Message, false);
                }
                finally
                {
                    if (codec != null) { try { codec.Release(); } catch (Exception ex) { UdpLog.Warn(Tag, "release: " + ex.Message); } codec.Dispose(); }
                    source.Finish();
                    try { reader.Release(); } catch (Exception ex) { UdpLog.Warn(Tag, "release: " + ex.Message); }
                }
            }
        }

        /// <summary>The first sound that can be decoded, already chosen in the reader.</summary>
        private static MediaCodec Decoder(MediaExtractor reader)
        {
            string found = "";
            for (int i = 0; i < reader.TrackCount; i++)
            {
                var format = reader.GetTrackFormat(i);
                string mime = format.GetString(MediaFormat.KeyMime) ?? "";
                if (!mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)) continue;
                found += " " + mime;
                MediaCodec codec = null;
                try
                {
                    codec = MediaCodec.CreateDecoderByType(mime);
                    codec.Configure(format, null, null, MediaCodecConfigFlags.None);
                    codec.Start();
                    reader.SelectTrack(i);
                    UdpLog.Info(Tag, "listening to sound " + i + " (" + mime + ") with " + codec.Name);
                    return codec;
                }
                catch (Exception ex)
                {
                    UdpLog.Info(Tag, mime + " cannot be listened to: " + ex.GetType().Name + " " + ex.Message);
                    if (codec != null) { codec.Release(); codec.Dispose(); }
                }
            }
            throw new PlayerFailure("este dispositivo no puede descodificar el sonido de la película:" + (found.Length == 0 ? " no tiene" : found), true);
        }

        private static void Decode(MediaExtractor reader, MediaCodec codec, Source source, Func<long, short[], int, bool> heard, CancellationToken ct)
        {
            bool ended = false;
            byte[] pcm = new byte[0]; short[] mono = null; VoiceMixer mixer = null;
            using (var info = new MediaCodec.BufferInfo())
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    int free = ended ? -1 : codec.DequeueInputBuffer(WaitUs);
                    if (free >= 0)
                    {
                        int n;
                        using (var into = codec.GetInputBuffer(free)) n = reader.ReadSampleData(into, 0);
                        ct.ThrowIfCancellationRequested();
                        if (n < 0 && source.Failure != null) throw new PlayerFailure("no se puede leer la película: " + source.Failure, false);
                        ended = n < 0;
                        codec.QueueInputBuffer(free, 0, Math.Max(0, n), ended ? 0 : reader.SampleTime, ended ? MediaCodecBufferFlags.EndOfStream : MediaCodecBufferFlags.None);
                        if (!ended) reader.Advance();
                    }
                    int ready = codec.DequeueOutputBuffer(info, WaitUs);
                    if (ready < 0) continue;                                                                    // nothing yet, or the format, which is asked for below
                    int size = info.Size; long at = info.PresentationTimeUs / 1000; bool last = (info.Flags & MediaCodecBufferFlags.EndOfStream) != 0;
                    if (size > 0)
                    {
                        if (mixer == null) mixer = Mixer(codec);
                        if (pcm.Length < size) pcm = new byte[size];
                        using (var from = codec.GetOutputBuffer(ready)) { from.Position(info.Offset); from.Get(pcm, 0, size); }
                    }
                    codec.ReleaseOutputBuffer(ready, false);
                    int count = size > 0 ? mixer.Convert(pcm, size, ref mono) : 0;
                    if (count > 0 && !heard(at, mono, count) || last) return;
                }
        }

        private static VoiceMixer Mixer(MediaCodec codec)
        {
            using (var f = codec.OutputFormat)
            {
                if (f.ContainsKey(MediaFormat.KeyPcmEncoding) && f.GetInteger(MediaFormat.KeyPcmEncoding) != (int)Encoding.Pcm16bit) throw new PlayerFailure("el sonido no viene en 16 bits", true);
                return new VoiceMixer(f.GetInteger(MediaFormat.KeySampleRate), f.GetInteger(MediaFormat.KeyChannelCount));
            }
        }

        /// <summary>
        /// The film for the reader, through our own requests and not those of the system: they can be cut short at any time, and they wait as long as it takes for what has not been downloaded yet. The reader
        /// calls from a thread of its own, one call at a time; an exception must not get to it. It goes back and forth in tiny steps (to recognize the file, and between the index of an MP4 and its sound),
        /// so the last blocks are kept: without them every step was a request.
        /// The system lets go of it when it likes, also seconds after the reader was released, and then calls Close: if it had been disposed that call would end the app, so it is left to the garbage collector.
        /// </summary>
        private sealed class Source : MediaDataSource
        {
            private const int Skip = 512 * 1024;                                                               // up to here it is quicker to read on than to ask again
            private const int Block = 64 * 1024, Kept = 24;
            private static readonly HttpClient Http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
            private readonly string _url;
            private readonly CancellationToken _ct;
            private readonly CancellationTokenSource _life;
            private readonly object _gate = new object();
            private HttpResponseMessage _answer;
            private Stream _stream;
            private long _at, _size = -1;
            private readonly LinkedList<KeyValuePair<long, byte[]>> _blocks = new LinkedList<KeyValuePair<long, byte[]>>();      // the last one used goes first

            public volatile string Failure;

            public Source(string url, CancellationToken ct) { _url = url; _life = CancellationTokenSource.CreateLinkedTokenSource(ct); _ct = _life.Token; }

            public override long Size { get { return _size; } }

            public void Open(long from)
            {
                CloseStream();
                using (var ask = new HttpRequestMessage(HttpMethod.Get, _url))
                {
                    ask.Headers.Range = new RangeHeaderValue(from, null);
                    _answer = Http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, _ct).GetAwaiter().GetResult();
                }
                _answer.EnsureSuccessStatusCode();
                var range = _answer.Content.Headers.ContentRange;
                if (range == null && from > 0) throw new HttpRequestException("without ranges");
                if (_size < 0) _size = range != null && range.Length.HasValue ? range.Length.Value : _answer.Content.Headers.ContentLength ?? -1;
                if (_size < 0) throw new HttpRequestException("without a length");
                _stream = _answer.Content.ReadAsStreamAsync(_ct).GetAwaiter().GetResult();
                _at = from;
            }

            public override int ReadAt(long position, byte[] buffer, int offset, int size)
            {
                lock (_gate) return Get(position, buffer, offset, size);
            }

            private int Get(long position, byte[] buffer, int offset, int size)
            {
                try
                {
                    _ct.ThrowIfCancellationRequested();
                    if (size == 0) return 0;
                    if (position < 0 || position >= _size) return -1;
                    size = (int)Math.Min(size, _size - position);
                    for (int n = 0; n < size; )
                    {
                        long at = position + n; int within = (int)(at % Block);
                        var block = Get(at / Block);
                        int k = Math.Min(size - n, block.Length - within);
                        Array.Copy(block, within, buffer, offset + n, k);
                        n += k;
                    }
                    return size;
                }
                catch (Exception ex) { if (!_ct.IsCancellationRequested) Failure = ex.GetType().Name + " " + ex.Message; CloseStream(); return -1; }
            }

            private byte[] Get(long index)
            {
                for (var b = _blocks.First; b != null; b = b.Next)
                    if (b.Value.Key == index) { _blocks.Remove(b); _blocks.AddFirst(b); return b.Value.Value; }
                long from = index * Block;
                var data = new byte[(int)Math.Min(Block, _size - from)];
                if (_stream == null || from < _at || from > _at + Skip) Open(from);
                while (_at < from) Read(data, 0, (int)Math.Min(data.Length, from - _at));
                for (int n = 0; n < data.Length; ) n += Read(data, n, data.Length - n);
                if (_blocks.Count >= Kept) _blocks.RemoveLast();
                _blocks.AddFirst(new KeyValuePair<long, byte[]>(index, data));
                return data;
            }

            private int Read(byte[] buffer, int offset, int count)
            {
                int n = _stream.ReadAsync(buffer, offset, count, _ct).GetAwaiter().GetResult();
                if (n <= 0) throw new System.IO.EndOfStreamException();
                _at += n;
                return n;
            }

            private void CloseStream()
            {
                var s = _stream; _stream = null; if (s != null) s.Dispose();
                var a = _answer; _answer = null; if (a != null) a.Dispose();
            }

            /// <summary>Nothing is read from now on, whoever asks.</summary>
            public void Finish()
            {
                _life.Cancel();                                                                                // lets go of whoever is reading
                lock (_gate) { CloseStream(); _blocks.Clear(); }
                _life.Dispose();
            }

            public override void Close()
            {
                try { lock (_gate) CloseStream(); } catch (Exception ex) { UdpLog.Info(Tag, "close: " + ex.Message); }
            }
        }
    }
}
