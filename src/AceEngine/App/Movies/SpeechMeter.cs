using System;
using System.Collections.Generic;

namespace AceEngine.App.Movies
{
    /// <summary>
    /// Says when somebody talks in a film, from its sound. Every 20 ms it measures two things that go together only in a voice: how much the spectrum changes (syllables; music holds its notes) and
    /// how much of a tone there is (a noise has none). Not for several threads at once.
    /// </summary>
    public sealed class SpeechMeter
    {
        /// <summary>Samples per second of the sound it takes.</summary>
        public const int Rate = 16000;
        internal const int FrameMs = 20;
        private const int Hop = Rate / 1000 * FrameMs, Window = 2 * Hop, Size = 1024;
        private const int FluxFrames = 25, ToneFrames = 15, Around = 1500;              // half a second, a third and half a minute
        /// <summary>Hz: where the consonants and the vowels are told apart.</summary>
        private static readonly int[] Bands = { 300, 500, 750, 1000, 1400, 1900, 2500, 3300 };
        private static readonly double[] Hann = MakeHann(), Cos = MakeTurn(Math.Cos), Sin = MakeTurn(Math.Sin);

        private readonly short[] _pending = new short[Window];
        private readonly double[] _re = new double[Size], _im = new double[Size];
        private readonly List<float> _flux = new List<float>(), _tone = new List<float>();
        private readonly double[][] _last = { new double[Bands.Length - 1], new double[Bands.Length - 1] };
        private int _count;

        /// <summary>Instant of the film where it began to listen; -1 = not yet.</summary>
        public long StartMs { get; private set; } = -1;
        public int HeardMs { get { return _flux.Count * FrameMs; } }

        /// <summary>The next piece of sound, which has to follow the one before it: a gap of a few samples does not matter, and a jump is another meter.</summary>
        public void Add(long atMs, short[] samples, int count)
        {
            if (StartMs < 0) StartMs = atMs;
            for (int i = 0; i < count; )
            {
                int n = Math.Min(count - i, Window - _count);
                Array.Copy(samples, i, _pending, _count, n);
                i += n; _count += n;
                if (_count < Window) return;
                Measure();
                Array.Copy(_pending, Hop, _pending, 0, Window - Hop);
                _count = Window - Hop;
            }
        }

        private void Measure()
        {
            for (int i = 0; i < Size; i++) { _re[i] = i < Window ? _pending[i] / 32768.0 * Hann[i] : 0; _im[i] = 0; }
            Transform(_re, _im);
            var now = new double[Bands.Length - 1];
            double hz = Rate / (double)Size;
            for (int k = 1; k < Size / 2; k++)
            {
                double f = k * hz, power = _re[k] * _re[k] + _im[k] * _im[k];
                for (int b = 0; b < now.Length; b++) if (f >= Bands[b] && f < Bands[b + 1]) now[b] += power;
                _re[k] = _re[Size - k] = f > 70 && f < 1200 ? power : 0;
                _im[k] = _im[Size - k] = 0;
            }
            _re[0] = _re[Size / 2] = _im[0] = _im[Size / 2] = 0;
            Transform(_re, _im);                                                          // of the power: how much it looks like itself a moment later, which is what a tone does
            double tone = 0;
            for (int lag = Rate / 400; lag < Rate / 70; lag++) if (_re[lag] > _re[lag - 1] && _re[lag] >= _re[lag + 1]) tone = Math.Max(tone, _re[lag] / (_re[0] + 1e-9));
            double change = 0;
            for (int b = 0; b < now.Length; b++)
            {
                now[b] = Math.Log10(now[b] + 1e-7);
                if (_flux.Count >= 2) change += Math.Abs(now[b] - _last[0][b]) / now.Length;
            }
            _last[0] = _last[1]; _last[1] = now;
            _flux.Add((float)change); _tone.Add((float)Math.Min(1, tone));
        }

        /// <summary>For every 20 ms since StartMs: above 0 there is more voice than usual around there, and below 0, less (from -3 to 3).</summary>
        public double[] Voice()
        {
            var flux = Smooth(_flux.ConvertAll(x => (double)x).ToArray(), FluxFrames); var tone = Smooth(_tone.ConvertAll(x => (double)x).ToArray(), ToneFrames);
            var x2 = new double[flux.Length];
            for (int i = 0; i < flux.Length; i++) flux[i] *= tone[i];
            var mean = Smooth(flux, Around);
            for (int i = 0; i < flux.Length; i++) { flux[i] -= mean[i]; x2[i] = flux[i] * flux[i]; }
            var power = Smooth(x2, Around);
            for (int i = 0; i < flux.Length; i++) flux[i] = Math.Max(-3, Math.Min(3, flux[i] / Math.Max(Math.Sqrt(power[i]), 1e-6)));
            return Smooth(flux, 5);
        }

        private static double[] Smooth(double[] x, int width)
        {
            var sum = new double[x.Length + 1];
            for (int i = 0; i < x.Length; i++) sum[i + 1] = sum[i] + x[i];
            var y = new double[x.Length];
            for (int i = 0; i < x.Length; i++) { int a = Math.Max(0, i - width / 2), b = Math.Min(x.Length, i + width / 2 + 1); y[i] = (sum[b] - sum[a]) / (b - a); }
            return y;
        }

        private static double[] MakeHann() { var w = new double[Window]; for (int i = 0; i < Window; i++) w[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Window - 1)); return w; }
        private static double[] MakeTurn(Func<double, double> f) { var t = new double[Size / 2]; for (int i = 0; i < t.Length; i++) t[i] = f(-2 * Math.PI * i / Size); return t; }

        /// <summary>FFT of Size points, in place.</summary>
        private static void Transform(double[] re, double[] im)
        {
            for (int i = 1, j = 0; i < Size; i++)
            {
                int bit = Size >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j) { double t = re[i]; re[i] = re[j]; re[j] = t; t = im[i]; im[i] = im[j]; im[j] = t; }
            }
            for (int half = 1; half < Size; half <<= 1)
                for (int from = 0, step = Size / 2 / half; from < Size; from += 2 * half)
                    for (int k = 0; k < half; k++)
                    {
                        int a = from + k, b = a + half;
                        double c = Cos[k * step], s = Sin[k * step], r = re[b] * c - im[b] * s, q = re[b] * s + im[b] * c;
                        re[b] = re[a] - r; im[b] = im[a] - q; re[a] += r; im[a] += q;
                    }
        }
    }
}
