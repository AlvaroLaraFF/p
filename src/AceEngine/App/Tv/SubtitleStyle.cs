using System;
using System.Collections.Generic;
using System.Linq;

namespace AceEngine.App.Tv
{
    public enum SubtitleColor { White, Yellow, Red, Blue, Black }

    /// <summary>What goes behind the text. SoftBlack lets the picture be seen.</summary>
    public enum SubtitleBack { None, SoftBlack, Black, White, Yellow, Red, Blue }

    /// <summary>How the user wants the subtitles to look: the same for all the films. In settings.json, "subtitleStyle".</summary>
    public sealed class SubtitleStyle
    {
        /// <summary>Per cent of the usual size.</summary>
        public static readonly int[] Sizes = { 75, 100, 130, 160 };
        /// <summary>Steps up from the usual place (one step down: it is near the edge already).</summary>
        public const int LowestPosition = -1, HighestPosition = 8;

        public SubtitleColor Color;
        public SubtitleBack Back;
        public int Size = 100;
        public int Position;

        public bool IsUsual { get { return Color == SubtitleColor.White && Back == SubtitleBack.None && Size == 100 && Position == 0; } }
        public void Reset() { Color = SubtitleColor.White; Back = SubtitleBack.None; Size = 100; Position = 0; }

        /// <summary>The next one or the one before; after the last one, the first.</summary>
        public void StepColor(int dir) { Color = (SubtitleColor)Around((int)Color + dir, Enum.GetValues(typeof(SubtitleColor)).Length); }
        public void StepBack(int dir) { Back = (SubtitleBack)Around((int)Back + dir, Enum.GetValues(typeof(SubtitleBack)).Length); }
        /// <summary>These two end where they end.</summary>
        public void StepSize(int dir) { Size = Sizes[Math.Max(0, Math.Min(Sizes.Length - 1, Array.IndexOf(Sizes, NearestSize(Size)) + dir))]; }
        public void StepPosition(int dir) { Position = Math.Max(LowestPosition, Math.Min(HighestPosition, Position + dir)); }

        private static int Around(int i, int n) { return (i % n + n) % n; }
        private static int NearestSize(double percent) { return Sizes.OrderBy(s => Math.Abs(s - percent)).First(); }

        internal Dictionary<string, object> ToJson()
        {
            return new Dictionary<string, object> { { "color", Color.ToString().ToLowerInvariant() }, { "back", Back.ToString().ToLowerInvariant() }, { "size", (long)NearestSize(Size) }, { "position", (long)Position } };
        }

        /// <summary>Whatever is not understood stays as it was.</summary>
        internal void Read(string color, string back, double? size, double? position)
        {
            Color = Named(color, Color); Back = Named(back, Back);
            if (size.HasValue) Size = NearestSize(Math.Max(0, Math.Min(1000, size.Value)));
            if (position.HasValue) Position = (int)Math.Max(LowestPosition, Math.Min(HighestPosition, position.Value));
        }

        private static T Named<T>(string name, T otherwise) where T : struct
        {
            T v;
            return name != null && name.Length > 0 && name.All(char.IsLetter) && Enum.TryParse(name, true, out v) ? v : otherwise;      // TryParse also takes any number
        }
    }
}
