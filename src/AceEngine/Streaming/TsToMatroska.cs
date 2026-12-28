using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AceEngine.Cast;

namespace AceEngine.Streaming
{
    /// <summary>
    /// Turns a live MPEG-TS into Matroska while it goes by, without touching picture or sound: the player of a computer may open the second and not the first (in Ubuntu the first is in a package that is
    /// not installed by default). Asked for with ?as=matroska.
    /// </summary>
    public sealed class TsToMatroska
    {
        public const string ContentType = "video/x-matroska", Query = "as=matroska";
        private const int Pkt = 188, MaxPes = 8 * 1024 * 1024;
        private const long Second = 90000, Wrap = 1L << 33, ClusterTime = Second / 5, WaitForSounds = 3 * Second / 2, Jump = 10 * Second;

        private sealed class Track
        {
            public int Number; public EsInfo Es; public string Codec; public byte[] Private;
            public int Rate, Channels, Width, Height;
            public bool Known;
            public MemoryStream Pes; public byte[] Rest = new byte[0]; public long Next;
        }

        private struct Block { public int Track; public long Time; public bool Key; public byte[] Data; }

        private readonly TsProgramParser _program = new TsProgramParser();
        private readonly byte[] _carry = new byte[Pkt];
        private readonly Dictionary<int, Track> _byPid = new Dictionary<int, Track>();
        private readonly List<Block> _blocks = new List<Block>();
        private List<Track> _tracks;
        private string _signature;
        private int _carried;
        private long _base = -1, _last;                      // _last: time of the main track, without the turns at 2^33
        private bool _written;

        /// <summary>What comes out of these bytes; it may be nothing.</summary>
        public byte[] Feed(byte[] d, int offset, int count)
        {
            var output = new MemoryStream();
            int end = offset + count;
            while (offset < end)
            {
                if (_carried > 0 || end - offset < Pkt)
                {
                    int n = Math.Min(Pkt - _carried, end - offset);
                    Buffer.BlockCopy(d, offset, _carry, _carried, n);
                    _carried += n; offset += n;
                    if (_carried < Pkt) break;
                    _carried = 0;
                    if (_carry[0] == 0x47) Packet(_carry, 0, output);
                    else { int next = Array.IndexOf(_carry, (byte)0x47, 1); if (next > 0) { _carried = Pkt - next; Buffer.BlockCopy(_carry, next, _carry, 0, _carried); } }
                }
                else if (d[offset] != 0x47) offset++;
                else { Packet(d, offset, output); offset += Pkt; }
            }
            return output.ToArray();
        }

        private void Packet(byte[] d, int p, MemoryStream output)
        {
            int pid = ((d[p + 1] & 0x1F) << 8) | d[p + 2];
            if (_program.Wants(pid)) { _program.FeedPacket(d, p); if (_program.Program != null && _program.Program.Signature != _signature) Tracks(_program.Program); return; }
            Track t;
            if (!_byPid.TryGetValue(pid, out t) || (d[p + 3] & 0x10) == 0) return;
            int at = p + 4 + ((d[p + 3] & 0x20) != 0 ? 1 + d[p + 4] : 0);
            if (at >= p + Pkt) return;
            if ((d[p + 1] & 0x40) != 0)
            {
                if (t.Pes != null) Deliver(t, t.Pes.ToArray(), output);
                t.Pes = new MemoryStream();
            }
            if (t.Pes != null && t.Pes.Length < MaxPes) t.Pes.Write(d, at, p + Pkt - at);
        }

        /// <summary>The PIDs may change on the way (another programme): the tracks go on being the same if they are of the same kind.</summary>
        private void Tracks(ProgramInfo program)
        {
            _signature = program.Signature;
            var streams = new List<EsInfo>();
            if (program.Video != null) streams.Add(program.Video);
            streams.AddRange(program.AudioStreams);
            _byPid.Clear();
            if (_tracks == null || !_written)
            {
                _tracks = new List<Track>(); _blocks.Clear(); _base = -1;
                foreach (var s in streams)
                {
                    string codec = s.Kind == EsKind.H264 ? "V_MPEG4/ISO/AVC" : s.Kind == EsKind.Hevc ? "V_MPEGH/ISO/HEVC" : s.Kind == EsKind.Mpeg2Video ? "V_MPEG2" : s.Kind == EsKind.Mpeg1Video ? "V_MPEG1"
                        : s.Kind == EsKind.AacAdts ? "A_AAC" : s.Kind == EsKind.MpegAudio ? "A_MPEG/L2" : s.Kind == EsKind.Ac3 ? "A_AC3" : s.Kind == EsKind.Eac3 ? "A_EAC3" : null;
                    if (codec != null) _tracks.Add(new Track { Number = _tracks.Count + 1, Es = s, Codec = codec });
                }
            }
            var free = _tracks.ToList();
            foreach (var s in streams)
            {
                var t = free.FirstOrDefault(x => x.Es.Kind == s.Kind);
                if (t == null || _byPid.ContainsKey(s.Pid)) continue;
                free.Remove(t); t.Pes = null; t.Rest = new byte[0]; _byPid[s.Pid] = t;
            }
        }

        // ---------------------------------------------------------------- pictures and sounds
        private void Deliver(Track t, byte[] pes, MemoryStream output)
        {
            if (pes.Length < 14 || pes[0] != 0 || pes[1] != 0 || pes[2] != 1 || (pes[6] & 0xC0) != 0x80 || (pes[7] & 0x80) == 0) return;
            int from = 9 + pes[8];
            if (from >= pes.Length) return;
            int length = (pes[4] << 8 | pes[5]) + 6, end = length > 6 && length < pes.Length ? length : pes.Length;
            long pts = ((long)(pes[9] >> 1 & 7) << 30) | ((long)pes[10] << 22) | ((long)(pes[11] >> 1) << 15) | ((long)pes[12] << 7) | (long)(pes[13] >> 1);
            bool main = t == _tracks[0], key = !t.Es.IsVideo || Key(t, pes, from, end);
            if (_base < 0)
            {
                if (!main || !key) return;                                                                          // nothing can be seen before the first whole picture
                _base = _last = pts;
            }
            long ahead = ((pts - _last) % Wrap + Wrap) % Wrap;
            if (ahead >= Wrap / 2) ahead -= Wrap;
            if (Math.Abs(ahead) > Jump)
            {
                if (!main) return;
                _base += ahead - Second / 25;                                                                        // the times jump: what comes next goes right after
            }
            long time = _last + ahead;
            if (main) _last = time;
            time -= _base;

            if (t.Es.Kind == EsKind.AacAdts) Aac(t, pes, from, end, time);
            else
            {
                if (!t.Known) Look(t, pes, from, end);
                if (t.Known && time >= 0) _blocks.Add(new Block { Track = t.Number, Time = time, Key = key, Data = t.Es.Kind == EsKind.H264 || t.Es.Kind == EsKind.Hevc ? Measured(pes, from, end) : Cut(pes, from, end) });
            }
            Write(output);
        }

        private static byte[] Cut(byte[] d, int from, int end) { var r = new byte[end - from]; Buffer.BlockCopy(d, from, r, 0, r.Length); return r; }

        /// <summary>The units (NAL) of a picture of H.264 or HEVC: where each one starts and what it takes, without the 00 00 01 that goes in between.</summary>
        private static IEnumerable<KeyValuePair<int, int>> Units(byte[] d, int from, int end)
        {
            int start = -1;
            for (int i = from; i + 2 < end; i++)
            {
                if (d[i + 2] > 1) { i += 2; continue; }
                if (d[i] != 0 || d[i + 1] != 0 || d[i + 2] != 1) continue;
                if (start >= 0) yield return new KeyValuePair<int, int>(start, Trim(d, start, i));
                start = i + 3; i += 2;
            }
            if (start >= 0 && start < end) yield return new KeyValuePair<int, int>(start, Trim(d, start, end));
        }

        private static int Trim(byte[] d, int start, int end) { while (end > start && d[end - 1] == 0) end--; return end - start; }

        /// <summary>With the size in front of each unit, as Matroska wants them.</summary>
        private static byte[] Measured(byte[] d, int from, int end)
        {
            var o = new MemoryStream(end - from + 64);
            foreach (var u in Units(d, from, end)) { if (u.Value == 0) continue; Four(o, u.Value); o.Write(d, u.Key, u.Value); }
            return o.ToArray();
        }

        private static void Four(Stream o, int n) { o.WriteByte((byte)(n >> 24)); o.WriteByte((byte)(n >> 16)); o.WriteByte((byte)(n >> 8)); o.WriteByte((byte)n); }

        /// <summary>Whether the picture can be seen by itself, together with what was already known. The first one describes the track.</summary>
        private static bool Key(Track t, byte[] d, int from, int end)
        {
            if (t.Es.Kind != EsKind.H264 && t.Es.Kind != EsKind.Hevc)
            {
                for (int i = from; i + 3 < end; i++) if (d[i] == 0 && d[i + 1] == 0 && d[i + 2] == 1) { if (d[i + 3] == 0xB3) return true; if (d[i + 3] == 0) return false; }
                return false;
            }
            bool avc = t.Es.Kind == EsKind.H264, whole = false;
            var sets = new List<byte[]>();
            foreach (var u in Units(d, from, end))
            {
                if (u.Value < 4) continue;
                int nal = avc ? d[u.Key] & 31 : d[u.Key] >> 1 & 63;
                if (avc ? nal == 7 || nal == 8 : nal >= 32 && nal <= 34) sets.Add(Cut(d, u.Key, u.Key + u.Value));
                else if (avc ? nal >= 1 && nal <= 5 : nal < 32) { whole = avc ? nal == 5 : nal >= 16; break; }
            }
            if (t.Private == null) t.Private = avc ? Avc(t, sets) : Hevc(sets);
            return t.Private != null && (whole || sets.Any(x => avc ? (x[0] & 31) == 7 : (x[0] >> 1 & 63) == 33));
        }

        private static byte[] Avc(Track t, List<byte[]> sets)
        {
            var sps = sets.Where(x => (x[0] & 31) == 7).ToList(); var pps = sets.Where(x => (x[0] & 31) == 8).ToList();
            if (sps.Count == 0 || pps.Count == 0) return null;
            H264Sps size;
            if (H264Sps.TryParse(sps[0], 0, sps[0].Length, out size)) { t.Width = size.Width; t.Height = size.Height; }
            var o = new MemoryStream();
            o.Write(new byte[] { 1, sps[0][1], sps[0][2], sps[0][3], 0xFF, (byte)(0xE0 | Math.Min(31, sps.Count)) }, 0, 6);
            foreach (var x in sps.Take(31)) Set(o, x);
            o.WriteByte((byte)Math.Min(255, pps.Count));
            foreach (var x in pps.Take(255)) Set(o, x);
            return o.ToArray();
        }

        private static byte[] Hevc(List<byte[]> sets)
        {
            var sps = sets.FirstOrDefault(x => (x[0] >> 1 & 63) == 33);
            if (sps == null || !sets.Any(x => (x[0] >> 1 & 63) == 34)) return null;
            var plain = new List<byte>(); int zeros = 0;                                                             // the profile and the level are the twelve bytes from the third on
            for (int i = 3; i < sps.Length && plain.Count < 12; i++) { if (zeros >= 2 && sps[i] == 3) { zeros = 0; continue; } zeros = sps[i] == 0 ? zeros + 1 : 0; plain.Add(sps[i]); }
            if (plain.Count < 12) return null;
            var o = new MemoryStream();
            o.WriteByte(1); o.Write(plain.ToArray(), 0, 12);
            o.Write(new byte[] { 0xF0, 0, 0xFC, 0xFD, 0xF8, 0xF8, 0, 0, 0x0F }, 0, 9);
            var kinds = sets.GroupBy(x => x[0] >> 1 & 63).OrderBy(g => g.Key).ToList();
            o.WriteByte((byte)kinds.Count);
            foreach (var g in kinds) { o.WriteByte((byte)(0x80 | g.Key)); o.WriteByte(0); o.WriteByte((byte)g.Count()); foreach (var x in g) Set(o, x); }
            return o.ToArray();
        }

        private static void Set(Stream o, byte[] x) { o.WriteByte((byte)(x.Length >> 8)); o.WriteByte((byte)x.Length); o.Write(x, 0, x.Length); }

        private static void Look(Track t, byte[] d, int from, int end)
        {
            t.Known = true;
            if (t.Es.IsVideo) return;
            t.Rate = 48000; t.Channels = 2;
            if (t.Es.Kind != EsKind.MpegAudio) return;
            MpegAudioHeader h;
            t.Known = MpegAudioHeader.TryParse(d, from, end, out h);
            if (t.Known) { t.Rate = h.SampleRate; t.Channels = h.Channels; t.Codec = "A_MPEG/L" + h.Layer; }
        }

        /// <summary>In Matroska the frames go one by one and without their header, that is told once at the beginning.</summary>
        private void Aac(Track t, byte[] pes, int from, int end, long time)
        {
            int old = t.Rest.Length;
            var d = new byte[old + end - from];
            Buffer.BlockCopy(t.Rest, 0, d, 0, old); Buffer.BlockCopy(pes, from, d, old, end - from);
            int i = 0; bool timed = false;
            AdtsHeader h;
            while (i + 7 <= d.Length)
            {
                if (!AdtsHeader.TryParse(d, i, d.Length, out h)) { i++; continue; }
                if (i + h.FrameLength > d.Length) break;
                if (i >= old && !timed) { t.Next = time; timed = true; }                                            // the time is of the first one that starts here
                if (!t.Known)
                {
                    int rate = d[i + 2] >> 2 & 15, channels = (d[i + 2] & 1) << 2 | d[i + 3] >> 6;
                    t.Private = new[] { (byte)(h.ObjectType << 3 | rate >> 1), (byte)((rate & 1) << 7 | channels << 3) };
                    t.Rate = h.SampleRate; t.Channels = h.Channels; t.Known = true;
                }
                int head = (d[i + 1] & 1) != 0 ? 7 : 9;
                if (t.Next >= 0 && h.FrameLength > head) _blocks.Add(new Block { Track = t.Number, Time = t.Next, Key = true, Data = Cut(d, i + head, i + h.FrameLength) });
                t.Next += 1024 * Second / h.SampleRate;
                i += h.FrameLength;
            }
            t.Rest = d.Length - i < 8192 ? Cut(d, i, d.Length) : new byte[0];
        }

        // ---------------------------------------------------------------- Matroska
        private void Write(MemoryStream output)
        {
            if (_blocks.Count == 0) return;
            long first = _blocks[0].Time, last = _blocks[_blocks.Count - 1].Time;
            if (!_written)
            {
                if (_tracks.Any(t => !t.Known) && last - first < WaitForSounds) return;                             // one that is announced and does not come is left out
                Header(output, _tracks.Where(t => t.Known));
                _written = true;
            }
            if (last - first < ClusterTime) return;
            var cluster = new MemoryStream();
            long start = first / 90;
            Number(cluster, 0xE7, start);
            foreach (var b in _blocks)
            {
                long at = b.Time / 90 - start;
                if (at > short.MaxValue || at < short.MinValue) continue;
                Id(cluster, 0xA3); Size(cluster, b.Data.Length + 4);
                cluster.WriteByte((byte)(0x80 | b.Track)); cluster.WriteByte((byte)(at >> 8)); cluster.WriteByte((byte)at); cluster.WriteByte((byte)(b.Key ? 0x80 : 0));
                cluster.Write(b.Data, 0, b.Data.Length);
            }
            _blocks.Clear();
            Element(output, 0x1F43B675, cluster);
        }

        private static void Header(MemoryStream output, IEnumerable<Track> tracks)
        {
            var e = new MemoryStream();
            Number(e, 0x4286, 1); Number(e, 0x42F7, 1); Number(e, 0x42F2, 4); Number(e, 0x42F3, 8); Text(e, 0x4282, "matroska"); Number(e, 0x4287, 4); Number(e, 0x4285, 2);
            Element(output, 0x1A45DFA3, e);
            Id(output, 0x18538067); output.Write(new byte[] { 1, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }, 0, 8);     // without end
            e = new MemoryStream();
            Number(e, 0x2AD7B1, 1000000); Text(e, 0x4D80, "P"); Text(e, 0x5741, "P");
            Element(output, 0x1549A966, e);
            var all = new MemoryStream();
            foreach (var t in tracks)
            {
                e = new MemoryStream();
                Number(e, 0xD7, t.Number); Number(e, 0x73C5, t.Number); Number(e, 0x83, t.Es.IsVideo ? 1 : 2); Number(e, 0x9C, 0);
                Text(e, 0x22B59C, t.Es.Language.Length == 3 ? t.Es.Language : "und"); Text(e, 0x86, t.Codec);
                if (t.Private != null) Element(e, 0x63A2, new MemoryStream(t.Private));
                var x = new MemoryStream();
                if (t.Es.IsVideo) { if (t.Width > 0 && t.Height > 0) { Number(x, 0xB0, t.Width); Number(x, 0xBA, t.Height); Element(e, 0xE0, x); } }
                else
                {
                    var rate = BitConverter.GetBytes((double)t.Rate); if (BitConverter.IsLittleEndian) Array.Reverse(rate);
                    Element(x, 0xB5, new MemoryStream(rate)); Number(x, 0x9F, Math.Max(1, t.Channels)); Element(e, 0xE1, x);
                }
                Element(all, 0xAE, e);
            }
            Element(output, 0x1654AE6B, all);
        }

        private static void Id(Stream o, uint id) { for (int s = 24; s >= 0; s -= 8) if (id >> s != 0) o.WriteByte((byte)(id >> s)); }
        private static void Size(Stream o, long n) { o.WriteByte((byte)(0x10 | n >> 24)); o.WriteByte((byte)(n >> 16)); o.WriteByte((byte)(n >> 8)); o.WriteByte((byte)n); }
        private static void Element(Stream o, uint id, MemoryStream content) { Id(o, id); Size(o, content.Length); content.Position = 0; content.CopyTo(o); }
        private static void Text(Stream o, uint id, string s) { Element(o, id, new MemoryStream(Encoding.ASCII.GetBytes(s))); }
        private static void Number(Stream o, uint id, long n)
        {
            int bytes = 1; while (bytes < 8 && n >> (8 * bytes) != 0) bytes++;
            Id(o, id); Size(o, bytes);
            for (int i = bytes - 1; i >= 0; i--) o.WriteByte((byte)(n >> (8 * i)));
        }
    }
}
