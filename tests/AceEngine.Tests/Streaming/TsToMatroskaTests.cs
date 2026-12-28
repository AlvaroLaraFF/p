using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AceEngine.Streaming;
using Xunit;

namespace AceEngine.Tests.Streaming
{
    /// <summary>Live MPEG-TS as Matroska, for the players that only open the second. The stream is made by hand: H.264 at 25 pictures a second and AAC.</summary>
    public class TsToMatroskaTests
    {
        private static readonly byte[] Sps = { 0x67, 0x64, 0x00, 0x1f, 0xac, 0xd9, 0x40, 0x50, 0x05, 0xbb, 0x01, 0x10, 0x00, 0x00, 0x03, 0x00, 0x10, 0x00, 0x00, 0x03, 0x03, 0x20, 0xf1, 0x83, 0x19, 0x60 }, Pps = { 0x68, 0xeb, 0xe3, 0xcb, 0x22, 0xc0 };

        private sealed class Maker
        {
            public readonly MemoryStream Out = new MemoryStream();
            private readonly Dictionary<int, int> _cc = new Dictionary<int, int>();
            private void Packets(int pid, byte[] body)
            {
                for (int at = 0; at < body.Length;)
                {
                    int c, n = Math.Min(184, body.Length - at), pad = 184 - n; _cc.TryGetValue(pid, out c); _cc[pid] = c + 1;
                    var p = Enumerable.Repeat((byte)0xff, 188).ToArray();
                    p[0] = 0x47; p[1] = (byte)((at == 0 ? 0x40 : 0) | pid >> 8); p[2] = (byte)pid; p[3] = (byte)((pad > 0 ? 0x30 : 0x10) | c & 15);
                    if (pad > 0) { p[4] = (byte)(pad - 1); if (pad > 1) p[5] = 0; }
                    Array.Copy(body, at, p, 4 + pad, n); Out.Write(p, 0, 188); at += n;
                }
            }
            private void Section(int pid, byte[] x) { x[2] = (byte)(x.Length + 1); uint k = AceEngine.Cast.TsCrc.Compute(x, 0, x.Length); Packets(pid, new byte[] { 0 }.Concat(x).Concat(new[] { (byte)(k >> 24), (byte)(k >> 16), (byte)(k >> 8), (byte)k }).Concat(Enumerable.Repeat((byte)0xff, 200)).Take(184).ToArray()); }
            public void Program(int video, int audio, byte version = 0)
            {
                Section(0, new byte[] { 0, 0xb0, 0, 0, 1, 0xc1, 0, 0, 0, 7, 0xe0, 0x20 });
                Section(0x20, new byte[] { 2, 0xb0, 0, 0, 7, (byte)(0xc1 | version << 1), 0, 0, (byte)(0xe0 | video >> 8), (byte)video, 0xf0, 0, 0x1b, (byte)(0xe0 | video >> 8), (byte)video, 0xf0, 0, 0x0f, (byte)(0xe0 | audio >> 8), (byte)audio, 0xf0, 6, 0x0a, 4, (byte)'s', (byte)'p', (byte)'a', 0 });
            }
            private void Pes(int pid, byte id, long t, byte[] body) { Packets(pid, new byte[] { 0, 0, 1, id, 0, 0, 0x80, 0x80, 5, (byte)(0x21 | (t >> 30 & 7) << 1), (byte)(t >> 22), (byte)(t >> 14 & 0xfe | 1), (byte)(t >> 7), (byte)(t << 1 & 0xfe | 1) }.Concat(body).ToArray()); }
            public void Picture(int pid, double at, bool key, byte mark)
            {
                var start = new byte[] { 0, 0, 0, 1 };
                var slice = new[] { (byte)(key ? 0x65 : 0x41) }.Concat(Enumerable.Repeat(mark, 300)).ToArray();
                Pes(pid, 0xe0, (long)(at * 90000), start.Concat(new byte[] { 9, 0xf0 }).Concat(key ? start.Concat(Sps).Concat(start).Concat(Pps) : new byte[0]).Concat(start).Concat(slice).ToArray());
            }
            /// <summary>Two frames of AAC of 1024 samples at 48 kHz.</summary>
            public void Sound(int pid, double at, byte mark)
            {
                int n = 7 + 50; var f = new byte[] { 0xff, 0xf1, 0x4c, 0x80, (byte)(n >> 3), (byte)(n << 5 | 0x1f), 0xfc }.Concat(Enumerable.Repeat(mark, 50)).ToArray();
                Pes(pid, 0xc0, (long)(at * 90000), f.Concat(f).ToArray());
            }
        }

        private sealed class Node { public uint Id; public byte[] Body; }
        private static List<Node> Nodes(byte[] d, bool top = false)
        {
            var all = new List<Node>(); int i = 0;
            while (i < d.Length)
            {
                int n = d[i] >= 0x80 ? 1 : d[i] >= 0x40 ? 2 : d[i] >= 0x20 ? 3 : 4; uint id = 0; for (int k = 0; k < n; k++) id = id << 8 | d[i++];
                if (id == 0x18538067) { i += 8; continue; }                                    // the segment has no end: what it has inside comes next
                Assert.Equal(0x10, d[i] & 0xf0); int size = (d[i] & 15) << 24 | d[i + 1] << 16 | d[i + 2] << 8 | d[i + 3]; i += 4;
                all.Add(new Node { Id = id, Body = d.Skip(i).Take(size).ToArray() }); Assert.Equal(size, all[all.Count - 1].Body.Length); i += size;
            }
            return all;
        }
        private static byte[] One(List<Node> l, uint id) { return l.Single(x => x.Id == id).Body; }
        private static long Num(byte[] b) { long n = 0; foreach (var x in b) n = n << 8 | x; return n; }

        private sealed class Frame { public int Track; public long Ms; public bool Key; public byte[] Data; }
        private static List<Frame> Frames(List<Node> all)
        {
            var r = new List<Frame>();
            foreach (var c in all.Where(x => x.Id == 0x1F43B675))
            {
                var inside = Nodes(c.Body); long start = Num(One(inside, 0xE7));
                r.AddRange(inside.Where(x => x.Id == 0xA3).Select(x => new Frame { Track = x.Body[0] & 127, Ms = start + (short)(x.Body[1] << 8 | x.Body[2]), Key = x.Body[3] == 0x80, Data = x.Body.Skip(4).ToArray() }));
            }
            return r;
        }

        private static byte[] Convert(byte[] ts, int step)
        {
            var m = new TsToMatroska(); var o = new MemoryStream();
            for (int i = 0; i < ts.Length; i += step) { var x = m.Feed(ts, i, Math.Min(step, ts.Length - i)); o.Write(x, 0, x.Length); }
            return o.ToArray();
        }

        private static void Seconds(Maker m, double from, int pictures, int video = 0x100, int audio = 0x101)
        {
            for (int i = 0; i < pictures; i++) { m.Picture(video, from + i * 0.04, i % 25 == 0, (byte)(i + 1)); m.Sound(audio, from + i * 0.04, (byte)(100 + i)); }
        }

        [Theory, InlineData(188), InlineData(1), InlineData(1000), InlineData(100000)]
        public void PictureAndSoundComeOutAsTheyWereWithTheirTimes(int step)
        {
            var m = new Maker(); m.Program(0x100, 0x101);
            m.Picture(0x100, 99.96, false, 7);                                                 // nothing can be seen until the first whole picture
            Seconds(m, 100, 50);
            var all = Nodes(Convert(m.Out.ToArray(), step));
            Assert.Equal(new uint[] { 0x1A45DFA3, 0x1549A966, 0x1654AE6B }, all.Take(3).Select(x => x.Id));
            var tracks = Nodes(all[2].Body).Select(x => Nodes(x.Body)).ToList();
            Assert.Equal(new[] { "V_MPEG4/ISO/AVC", "A_AAC" }, tracks.Select(t => Encoding.ASCII.GetString(One(t, 0x86))));
            Assert.Equal("spa", Encoding.ASCII.GetString(One(tracks[1], 0x22B59C)));
            var size = Nodes(One(tracks[0], 0xE0)); Assert.Equal(1280, Num(One(size, 0xB0))); Assert.Equal(720, Num(One(size, 0xBA)));
            var avc = One(tracks[0], 0x63A2);
            Assert.Equal(new byte[] { 1, 0x64, 0, 0x1f, 0xff, 0xe1, 0, (byte)Sps.Length }.Concat(Sps).Concat(new byte[] { 1, 0, (byte)Pps.Length }).Concat(Pps), avc);
            Assert.Equal(new byte[] { 0x11, 0x90 }, One(tracks[1], 0x63A2));                   // AAC-LC, 48 kHz, stereo

            var frames = Frames(all); var video = frames.Where(f => f.Track == 1).ToList(); var sound = frames.Where(f => f.Track == 2).ToList();
            Assert.InRange(video.Count, 40, 50); Assert.InRange(sound.Count, 80, 100);
            for (int i = 0; i < video.Count; i++) { Assert.Equal(i * 40, video[i].Ms); Assert.Equal(i % 25 == 0, video[i].Key); Assert.Equal(i + 1, video[i].Data[video[i].Data.Length - 1]); }
            for (int i = 0; i < video[1].Data.Length;) { int n = (int)Num(video[1].Data.Skip(i).Take(4).ToArray()); i += 4 + n; Assert.True(n > 0 && i <= video[1].Data.Length); }
            Assert.All(sound, f => Assert.Equal(50, f.Data.Length));
            Assert.Equal(new long[] { 0, 21, 40, 61 }, sound.Take(4).Select(f => f.Ms));
        }

        [Fact]
        public void ItGoesOnThroughAJumpOfTheClockAndAChangeOfPids()
        {
            var m = new Maker(); m.Program(0x100, 0x101); Seconds(m, (1L << 33) / 90000.0 - 1, 50);                                        // the clock starts again at 2^33
            m.Program(0x200, 0x201, 1); Seconds(m, 5000, 50, 0x200, 0x201);
            var frames = Frames(Nodes(Convert(m.Out.ToArray(), 1316)));
            Assert.Equal(new[] { 1, 2 }, frames.Select(f => f.Track).Distinct().OrderBy(x => x));
            var video = frames.Where(f => f.Track == 1).ToList();
            Assert.InRange(video.Count, 88, 100);
            for (int i = 1; i < video.Count; i++) Assert.InRange(video[i].Ms - video[i - 1].Ms, 39, 90);
        }

        [Fact]
        public void ASoundThatIsAnnouncedAndDoesNotComeIsLeftOut()
        {
            var m = new Maker(); m.Program(0x100, 0x101); for (int i = 0; i < 60; i++) m.Picture(0x100, 10 + i * 0.04, i % 25 == 0, 1);
            var all = Nodes(Convert(m.Out.ToArray(), 1316));
            Assert.Single(Nodes(all[2].Body)); Assert.True(Frames(all).Count > 40);
        }

        [Fact]
        public void GarbageDoesNotBreakIt()
        {
            var r = new Random(4); var m = new Maker(); m.Program(0x100, 0x101); Seconds(m, 1, 40); var ts = m.Out.ToArray();
            for (int round = 0; round < 60; round++) { var b = (byte[])ts.Clone(); for (int k = 0; k < 200; k++) b[r.Next(b.Length)] = (byte)r.Next(256); Convert(b, 1 + r.Next(3000)); new TsJoiner().Join(b, 0, false); }
        }
    }
}
