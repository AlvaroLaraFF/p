using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using AceEngine.Util;

namespace PDesktop
{
    /// <summary>
    /// What the app does, in a file, to find out later why something was not found or stopped. Nothing in it says where or what: addresses, names of servers, hashes and quoted texts are
    /// covered before they are written.
    /// </summary>
    internal static class DiagnosticLog
    {
        private const long MaxBytes = 4 << 20;
        private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
        private static readonly Regex Link = new Regex(@"\b(?:https?|udp|wss?|magnet|acestream|file):\S+", Options);
        private static readonly Regex Ip = new Regex(@"\b[0-9]{1,3}(?:\.[0-9]{1,3}){3}(?::[0-9]+)?\b|\[[0-9a-f:]*:[0-9a-f:]*\](?::[0-9]+)?", Options);
        private static readonly Regex Domain = new Regex(@"\b(?:[a-z0-9_-]+\.)+[a-z][a-z0-9-]+\b(?::[0-9]+)?", Options);
        private static readonly Regex Hash = new Regex(@"\b[0-9a-f]{16,}\b", Options);
        private static readonly Regex Quoted = new Regex("'[^']*'|\"[^\"]*\"|«[^»]*»", Options);

        public static string Cover(string text)
        {
            text = Link.Replace(text.Replace('\r', ' ').Replace('\n', ' '), "<link>");
            text = Hash.Replace(Quoted.Replace(text, "<text>"), "<hash>");
            return Domain.Replace(Ip.Replace(text, "<ip>"), "<name>");
        }

        /// <summary>The log of the time before is kept beside it, as ".old".</summary>
        public static void Start(string path)
        {
            if (File.Exists(path)) File.Move(path, path + ".old", true);
            var file = new StreamWriter(path, false, new UTF8Encoding(false)) { AutoFlush = true };
            long left = MaxBytes;
            AceLog.Sink = (level, tag, text) =>
            {
                if (left <= 0) return;
                var line = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + level + " " + tag + ": " + Cover(text);
                left -= line.Length + 1;
                file.WriteLine(line);
            };
        }
    }
}
