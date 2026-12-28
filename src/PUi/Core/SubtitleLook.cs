using System;
using AceEngine.App.Tv;
using PUi.Theme;
using SkiaSharp;

namespace PUi.Core
{
    /// <summary>The colors and the names of SubtitleStyle. The colors are lighter as text than as a background, so that the text of any of them can be read over a dark picture.</summary>
    public static class SubtitleLook
    {
        public static SKColor Text(SubtitleColor c)
        {
            switch (c)
            {
                case SubtitleColor.Yellow: return new SKColor(0xFF, 0xE1, 0x3D);
                case SubtitleColor.Red: return new SKColor(0xFF, 0x4A, 0x3D);
                case SubtitleColor.Blue: return new SKColor(0x4D, 0x9B, 0xFF);
                case SubtitleColor.Black: return SKColors.Black;
                default: return SKColors.White;
            }
        }

        public static SKColor Back(SubtitleBack b)
        {
            switch (b)
            {
                case SubtitleBack.SoftBlack: return new SKColor(0, 0, 0, 150);
                case SubtitleBack.Black: return SKColors.Black;
                case SubtitleBack.White: return SKColors.White;
                case SubtitleBack.Yellow: return new SKColor(0xFF, 0xD9, 0x2E);
                case SubtitleBack.Red: return new SKColor(0xB3, 0x1B, 0x1B);
                case SubtitleBack.Blue: return new SKColor(0x1B, 0x3F, 0x9E);
                default: return SKColors.Transparent;
            }
        }

        /// <summary>The line around the letters: white for the black ones.</summary>
        public static SKColor Edge(SubtitleColor c) { return c == SubtitleColor.Black ? Tokens.White(0.9f) : Tokens.C(0, 0, 0, 0.85f); }

        /// <summary>Over the picture it is always needed; over a plain background, only if the text could not be told from it: yellow on yellow can be chosen, and it has to be readable.</summary>
        public static bool NeedsEdge(SubtitleColor c, SubtitleBack b) { return b == SubtitleBack.None || b == SubtitleBack.SoftBlack || Contrast(Text(c), Back(b)) < 4.5; }

        /// <summary>That of the WCAG: from 1 (the same) to 21 (black and white).</summary>
        public static double Contrast(SKColor a, SKColor b)
        {
            double x = Light(a), y = Light(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        private static double Light(SKColor c)
        {
            Func<byte, double> f = v => { double s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); };
            return 0.2126 * f(c.Red) + 0.7152 * f(c.Green) + 0.0722 * f(c.Blue);
        }

        public static string Name(SubtitleColor c)
        {
            switch (c)
            {
                case SubtitleColor.Yellow: return "Amarillo"; case SubtitleColor.Red: return "Rojo"; case SubtitleColor.Blue: return "Azul"; case SubtitleColor.Black: return "Negro";
                default: return "Blanco";
            }
        }

        public static string Name(SubtitleBack b)
        {
            switch (b)
            {
                case SubtitleBack.SoftBlack: return "Negro suave"; case SubtitleBack.Black: return "Negro"; case SubtitleBack.White: return "Blanco"; case SubtitleBack.Yellow: return "Amarillo";
                case SubtitleBack.Red: return "Rojo"; case SubtitleBack.Blue: return "Azul";
                default: return "Sin fondo";
            }
        }

        public static string SizeName(int percent) { return percent <= 75 ? "Pequeño" : percent >= 160 ? "Muy grande" : percent >= 130 ? "Grande" : "Normal"; }

        public static string PositionName(int steps) { return steps == 0 ? "Normal" : (steps < 0 ? "−" : "+") + Math.Abs(steps); }
    }
}
