using System;
using System.Linq;

namespace PAndroid
{
    /// <summary>What ExoPlayer says about the tracks of a film, for the menu of the player.</summary>
    public static class FilmTracks
    {
        private static readonly string[] Pictures = { "application/pgs", "application/vobsub", "application/dvbsubs" };

        /// <summary>A subtitle made of pictures (discs, broadcasts): it has no text to give. ExoPlayer names as "cues" everything it has already read, and then the codec says what it was.</summary>
        public static bool IsPicture(string mime, string codecs)
        {
            return new[] { mime, codecs }.Any(s => s != null && Pictures.Any(p => s.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0));
        }

        /// <summary>The name that whoever made the file gave to the track, for one line.</summary>
        public static string Title(string label)
        {
            var clean = new string((label ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
            return clean.Length <= 60 ? clean : clean.Substring(0, 60);
        }
    }
}
