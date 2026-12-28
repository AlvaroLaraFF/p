using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace AceEngine.Tests.App
{
    /// <summary>Writes a Matroska film of 60 seconds with several sounds and subtitles inside: one JPEG as picture, silence as sound and a text every three seconds (from 1.1 s, for two seconds).</summary>
    internal static class FilmWithTracks
    {
        private const string Styles = "[Script Info]\nScriptType: v4.00+\n\n[V4+ Styles]\nFormat: Name, Fontname, Fontsize\nStyle: Default,Arial,20\n\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n";

        private static byte[] Cat(params byte[][] parts) { return parts.SelectMany(p => p).ToArray(); }
        private static byte[] Big(ulong v, int size) { var b = new byte[size]; for (int i = size - 1; i >= 0; i--, v >>= 8) b[i] = (byte)v; return b; }
        private static byte[] El(string id, byte[] data) { return Cat(Enumerable.Range(0, id.Length / 2).Select(i => Convert.ToByte(id.Substring(2 * i, 2), 16)).ToArray(), Big((ulong)data.Length | 1UL << 56, 8), data); }
        private static byte[] El(string id, int v) { return El(id, Big((ulong)v, 4)); }
        private static byte[] El(string id, string v) { return El(id, Encoding.UTF8.GetBytes(v)); }
        private static byte[] El(string id, double v) { return El(id, Big((ulong)BitConverter.DoubleToInt64Bits(v), 8)); }
        private static byte[] Head(int track, int type, string codec, string language) { return Cat(El("d7", track), El("73c5", track), El("83", type), El("86", codec), El("22b59c", language)); }

        /// <param name="sounds">Their languages.</param>
        /// <param name="texts">srt:spa, ass:eng, pgs:spa...</param>
        public static void Write(string path, byte[] jpeg, string[] sounds, string[] texts)
        {
            var tracks = new List<byte[]> { El("ae", Cat(Head(1, 1, "V_MJPEG", "und"), El("23e383", 100000000), El("e0", Cat(El("b0", 160), El("ba", 90))))) };
            for (int i = 0; i < sounds.Length; i++) tracks.Add(El("ae", Cat(Head(2 + i, 2, "A_PCM/INT/LIT", sounds[i]), El("e1", Cat(El("b5", 8000.0), El("9f", 1), El("6264", 16))))));
            int first = 2 + sounds.Length;
            for (int i = 0; i < texts.Length; i++)
            {
                var t = texts[i].Split(':');
                var head = Cat(Head(first + i, 0x11, t[0] == "srt" ? "S_TEXT/UTF8" : t[0] == "ass" ? "S_TEXT/ASS" : "S_HDMV/PGS", t[1]), El("536e", t[0] + " " + t[1]));
                tracks.Add(El("ae", t[0] == "ass" ? Cat(head, El("63a2", Styles)) : head));
            }
            var start = Cat(El("1549a966", Cat(El("2ad7b1", 1000000), El("4489", 60000.0), El("4d80", "test"), El("5741", "test"))), El("1654ae6b", Cat(tracks.ToArray())));
            var clusters = new List<byte[]>();
            for (int sec = 0; sec < 60; sec++)
            {
                var b = new List<byte[]> { El("e7", sec * 1000) };
                for (int f = 0; f < 10; f++)
                {
                    var time = Big((ulong)(f * 100), 2);
                    b.Add(El("a3", Cat(new byte[] { 0x81 }, time, new byte[] { 0x80 }, jpeg)));
                    for (int i = 0; i < sounds.Length; i++) b.Add(El("a3", Cat(new[] { (byte)(0x82 + i) }, time, new byte[] { 0x80 }, new byte[1600])));
                    if (f != 0 || sec % 3 != 1) continue;
                    for (int i = 0; i < texts.Length; i++)
                    {
                        string n = texts[i] + " " + sec / 3;
                        var data = texts[i].StartsWith("pgs") ? new byte[] { 0x16, 0, 11, 0, 160, 0, 90, 16, 0, 0, 0x80, 0, 0, 0, 0x80, 0, 0 } : Encoding.UTF8.GetBytes(texts[i].StartsWith("ass") ? sec + ",0,Default,,0,0,0,,{\\an8}" + n + "\\Nmás" : "<i>" + n + "</i>");
                        b.Add(El("a0", Cat(El("a1", Cat(new[] { (byte)(0x80 + first + i) }, Big(100, 2), new byte[] { 0 }, data)), El("9b", 2000))));
                    }
                }
                clusters.Add(El("1f43b675", Cat(b.ToArray())));
            }
            Func<int, byte[]> seek = at => El("114d9b74", El("4dbb", Cat(El("53ab", new byte[] { 0x1c, 0x53, 0xbb, 0x6b }), El("53ac", at))));
            int pos = seek(0).Length + start.Length;
            var cues = new List<byte[]>();
            for (int sec = 0; sec < 60; sec++) { cues.Add(El("bb", Cat(El("b3", sec * 1000), El("b7", Cat(El("f7", 1), El("f1", pos)))))); pos += clusters[sec].Length; }
            File.WriteAllBytes(path, Cat(El("1a45dfa3", Cat(El("4286", 1), El("42f7", 1), El("42f2", 4), El("42f3", 8), El("4282", "matroska"), El("4287", 4), El("4285", 2))),
                El("18538067", Cat(seek(pos), start, Cat(clusters.ToArray()), El("1c53bb6b", Cat(cues.ToArray()))))));
        }
    }
}
