using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AceEngine.Cast;

namespace AceEngine.Streaming
{
    /// <summary>
    /// Makes one MPEG-TS stream out of the pieces of a channel: always with the same PIDs, with the times one after another even if the pieces come from different places (the advertisements start
    /// counting again), and with the sound inside when it comes in pieces of its own.
    /// </summary>
    internal sealed class TsJoiner
    {
        private const int Pkt = 188, PmtPid = 0x1000, VideoPid = 0x100, SoundPid = 0x110, TextPid = 0x120, ClockPid = 0x1F0, MaxHeld = 6;
        private const long Second = 90000, Wrap = 1L << 33, Gap = 2 * Second, Early = Second / 5, PsiEvery = Second / 2, Frame = Second / 25;

        /// <summary>A packet that starts something with a time, and the ones that follow it.</summary>
        private struct Unit { public byte[] Data; public List<int> At; public long Time; public int Part; public Dictionary<int, int> Pids; }

        private readonly Dictionary<int, int> _counters = new Dictionary<int, int>();
        private readonly Queue<Unit> _sound = new Queue<Unit>();
        private ProgramInfo _picture, _voice;
        private byte[] _pmt; private int _version = -1;
        private long _offset, _clock = -1, _lastPsi = -1, _lastSound = -1, _lastHeld = -1;
        private int _part, _lastHeldPart;
        private bool _trustParts = true;

        /// <summary>The program that a piece says it has, or null.</summary>
        public static ProgramInfo ProgramOf(byte[] data)
        {
            var p = new TsProgramParser();
            foreach (int at in Packets(data))
            {
                if (p.Wants(Pid(data, at))) p.FeedPacket(data, at);
                if (p.Program != null) return p.Program;
            }
            return null;
        }

        // ---------------------------------------------------------------- the sound that comes apart
        /// <summary>A piece of sound, that will be put where it goes in the picture. part: number of the stretch without cuts it is of.</summary>
        public void AddSound(byte[] data, int part)
        {
            _voice = ProgramOf(data) ?? _voice;
            var es = _voice == null ? null : _voice.AudioStreams.FirstOrDefault();
            if (es == null) return;
            var pids = new Dictionary<int, int> { { es.Pid, SoundPid } };
            var unit = new Unit();
            foreach (int at in Packets(data))
            {
                if (Pid(data, at) != es.Pid) continue;
                long time = Starts(data, at) ? TimeOf(data, at) : -1;
                if (time >= 0) { if (unit.At != null) _sound.Enqueue(unit); unit = new Unit { Data = data, At = new List<int>(), Time = time, Part = part, Pids = pids }; _lastHeld = time; _lastHeldPart = part; }
                if (unit.At != null) unit.At.Add(at);
            }
            if (unit.At != null) _sound.Enqueue(unit);
        }

        /// <summary>false: there is not enough sound yet for this piece of picture.</summary>
        public bool HasSoundFor(byte[] picture, int part)
        {
            if (_sound.Count == 0) return false;
            if (_trustParts && _lastHeldPart != part) return _lastHeldPart > part;
            long last = -1; var es = Main(ProgramOf(picture) ?? _picture);
            if (es == null) return true;
            foreach (int at in Packets(picture)) if (Pid(picture, at) == es.Pid && Starts(picture, at)) { long t = TimeOf(picture, at); if (t >= 0) last = t; }
            return last < 0 || Diff(_lastHeld, last) >= 0;
        }

        // ---------------------------------------------------------------- the picture
        /// <summary>The next stretch of the stream; empty if the piece has nothing that is understood.</summary>
        public byte[] Join(byte[] data, int part, bool soundApart)
        {
            _picture = ProgramOf(data) ?? _picture;
            var main = Main(_picture);
            if (main == null) return new byte[0];
            var pids = new Dictionary<int, int>(); int sounds = 0, texts = 0;
            var listed = new List<KeyValuePair<int, EsInfo>>();
            foreach (var s in _picture.Streams)
            {
                int to = s.IsVideo ? (s == _picture.Video ? VideoPid : -1) : s.IsAudio ? (soundApart || sounds > 7 ? -1 : SoundPid + sounds++) : s.Kind == EsKind.Subtitle || s.Kind == EsKind.Teletext ? (texts > 7 ? -1 : TextPid + texts++) : -1;
                if (to < 0 || pids.ContainsKey(s.Pid)) continue;
                pids[s.Pid] = to; listed.Add(new KeyValuePair<int, EsInfo>(to, s));
            }
            if (soundApart && _voice != null && _voice.AudioStreams.Any()) listed.Add(new KeyValuePair<int, EsInfo>(SoundPid, _voice.AudioStreams.First()));
            if (!pids.ContainsKey(_picture.PcrPid) && _picture.PcrPid != 0x1FFF) pids[_picture.PcrPid] = ClockPid;
            Describe(listed, pids.ContainsKey(_picture.PcrPid) ? pids[_picture.PcrPid] : pids[main.Pid]);

            var output = new MemoryStream(data.Length + data.Length / 8);
            var packets = Packets(data).ToList();
            long first = -1;
            foreach (int at in packets) if (Pid(data, at) == main.Pid && Starts(data, at) && (first = TimeOf(data, at)) >= 0) break;
            if (first >= 0)
            {
                if (_clock < 0) _clock = first;                                                                     // the beginning
                else { long jump = Diff(Add(first, _offset), _clock); if (jump <= 0 || jump > Gap) _offset = Diff(Add(_clock, Frame), first); }
            }
            _part = part; _lastPsi = -1;
            foreach (int at in packets)
            {
                int pid = Pid(data, at), to;
                if (!pids.TryGetValue(pid, out to)) continue;
                if (pid == main.Pid && Starts(data, at))
                {
                    long t = TimeOf(data, at);
                    if (t >= 0) _clock = Add(t, _offset);
                    if (soundApart) PutSound(output);
                }
                if (_lastPsi < 0 || Diff(_clock, _lastPsi) > PsiEvery) { Psi(output); _lastPsi = _clock; }
                Put(output, data, at, to, _offset);
            }
            return output.ToArray();
        }

        /// <summary>The sound whose time has come.</summary>
        private void PutSound(MemoryStream output)
        {
            if (_trustParts && _sound.Count > 0 && _sound.Peek().Part > _part && _sound.Select(u => u.Data).Distinct().Count() > MaxHeld) _trustParts = false;      // the two lists do not count the cuts in the same way
            while (_sound.Count > 0)
            {
                var u = _sound.Peek();
                if (_trustParts && u.Part > _part) return;
                long time = Add(u.Time, _offset), ahead = Diff(time, _clock);
                bool old = _trustParts && u.Part < _part || ahead < -Gap || _lastSound >= 0 && Diff(time, _lastSound) <= 0 && ahead < Gap;
                if (!old && ahead > Early) return;
                _sound.Dequeue();
                if (old) continue;
                if (_lastPsi < 0) { Psi(output); _lastPsi = _clock; }
                foreach (int at in u.At) Put(output, u.Data, at, SoundPid, _offset);
                _lastSound = time;
            }
        }

        // ---------------------------------------------------------------- packets
        private void Put(MemoryStream output, byte[] data, int at, int pid, long offset)
        {
            var p = new byte[Pkt];
            Buffer.BlockCopy(data, at, p, 0, Pkt);
            p[1] = (byte)((p[1] & 0xE0) | (pid >> 8)); p[2] = (byte)pid;
            Count(p, pid);
            if ((p[3] & 0x20) != 0 && p[4] >= 7 && (p[5] & 0x10) != 0)                                               // PCR
            {
                long b = ((long)p[6] << 25) | ((long)p[7] << 17) | ((long)p[8] << 9) | ((long)p[9] << 1) | (long)(p[10] >> 7);
                b = Add(b, offset);
                p[6] = (byte)(b >> 25); p[7] = (byte)(b >> 17); p[8] = (byte)(b >> 9); p[9] = (byte)(b >> 1); p[10] = (byte)((p[10] & 0x7F) | (int)((b & 1) << 7));
            }
            int h = Header(p, 0);
            if (offset != 0 && h > 0)
            {
                int which = p[h + 7] >> 6;
                if (which >= 2 && h + 14 <= Pkt) Write(p, h + 9, Add(Read(p, h + 9), offset));
                if (which == 3 && h + 19 <= Pkt) Write(p, h + 14, Add(Read(p, h + 14), offset));
            }
            output.Write(p, 0, Pkt);
        }

        private void Count(byte[] p, int pid)
        {
            int c; if (!_counters.TryGetValue(pid, out c)) c = 15;
            if ((p[3] & 0x10) != 0) c = (c + 1) & 15;                                                                // only the ones that carry something count
            _counters[pid] = c;
            p[3] = (byte)((p[3] & 0xF0) | c);
        }

        private static IEnumerable<int> Packets(byte[] d)
        {
            int at = TsAligner.FindSync(d, Math.Min(d.Length, 65536));
            if (at < 0) yield break;
            for (; at + Pkt <= d.Length; at += Pkt)
            {
                while (at + Pkt <= d.Length && d[at] != 0x47) at++;
                if (at + Pkt <= d.Length) yield return at;
            }
        }

        private static int Pid(byte[] d, int at) { return ((d[at + 1] & 0x1F) << 8) | d[at + 2]; }
        private static bool Starts(byte[] d, int at) { return (d[at + 1] & 0x40) != 0; }
        private static EsInfo Main(ProgramInfo p) { return p == null ? null : p.Video ?? p.AudioStreams.FirstOrDefault(); }

        /// <summary>Where the header of the PES that starts in the packet is, or -1.</summary>
        private static int Header(byte[] d, int at)
        {
            if (!Starts(d, at) || (d[at + 3] & 0x10) == 0) return -1;
            int h = at + 4 + ((d[at + 3] & 0x20) != 0 ? 1 + d[at + 4] : 0);
            return h + 9 <= at + Pkt && d[h] == 0 && d[h + 1] == 0 && d[h + 2] == 1 && (d[h + 6] & 0xC0) == 0x80 ? h : -1;
        }

        /// <summary>When it is decoded (DTS, or PTS if they are the same); -1 if it does not say.</summary>
        private static long TimeOf(byte[] d, int at)
        {
            int h = Header(d, at);
            if (h < 0) return -1;
            int which = d[h + 7] >> 6, t = which == 3 ? h + 14 : h + 9;
            return which >= 2 && t + 5 <= at + Pkt ? Read(d, t) : -1;
        }

        private static long Read(byte[] d, int i) { return ((long)(d[i] >> 1 & 7) << 30) | ((long)d[i + 1] << 22) | ((long)(d[i + 2] >> 1) << 15) | ((long)d[i + 3] << 7) | (long)(d[i + 4] >> 1); }
        private static void Write(byte[] d, int i, long t)
        {
            d[i] = (byte)((d[i] & 0xF1) | (int)(t >> 30 & 7) << 1); d[i + 1] = (byte)(t >> 22); d[i + 2] = (byte)((int)(t >> 15 & 0x7F) << 1 | 1); d[i + 3] = (byte)(t >> 7); d[i + 4] = (byte)((int)(t & 0x7F) << 1 | 1);
        }

        private static long Add(long a, long b) { return ((a + b) % Wrap + Wrap) % Wrap; }
        /// <summary>a - b, knowing that the times start again at 2^33.</summary>
        private static long Diff(long a, long b) { long d = Add(a, -b); return d >= Wrap / 2 ? d - Wrap : d; }

        // ---------------------------------------------------------------- PAT and PMT
        private void Describe(List<KeyValuePair<int, EsInfo>> streams, int clock)
        {
            var s = new List<byte> { 0x02, 0xB0, 0, 0, 1, 0xC1, 0, 0, (byte)(0xE0 | clock >> 8), (byte)clock, 0xF0, 0 };
            int left = Pkt - 5 - s.Count - 4 - streams.Count * 5;
            foreach (var x in streams)
            {
                var d = x.Value.Descriptors.Length <= left ? x.Value.Descriptors : new byte[0];                      // it has to fit in one packet
                left -= d.Length;
                s.AddRange(new[] { (byte)x.Value.StreamType, (byte)(0xE0 | x.Key >> 8), (byte)x.Key, (byte)0xF0, (byte)d.Length });
                s.AddRange(d);
            }
            s[2] = (byte)(s.Count + 1);                                                                              // from here to the end, with the CRC
            var now = s.ToArray();
            if (_pmt != null && Same(_pmt, now)) return;
            _version = (_version + 1) & 31;
            now[5] = (byte)(0xC1 | _version << 1);
            _pmt = now;
        }

        private static bool Same(byte[] a, byte[] b) { if (a.Length != b.Length) return false; for (int i = 0; i < a.Length; i++) if (i != 5 && a[i] != b[i]) return false; return true; }

        private void Psi(MemoryStream output)
        {
            Section(output, 0, new byte[] { 0, 0xB0, 13, 0, 1, 0xC1, 0, 0, 0, 1, 0xE0 | PmtPid >> 8, PmtPid & 0xFF });
            Section(output, PmtPid, _pmt);
        }

        private void Section(MemoryStream output, int pid, byte[] section)
        {
            var p = new byte[Pkt];
            for (int i = 0; i < Pkt; i++) p[i] = 0xFF;
            p[0] = 0x47; p[1] = (byte)(0x40 | pid >> 8); p[2] = (byte)pid; p[3] = 0x10; p[4] = 0;
            Count(p, pid);
            Buffer.BlockCopy(section, 0, p, 5, section.Length);
            uint crc = TsCrc.Compute(section, 0, section.Length);
            for (int i = 0; i < 4; i++) p[5 + section.Length + i] = (byte)(crc >> (24 - 8 * i));
            output.Write(p, 0, Pkt);
        }
    }
}
