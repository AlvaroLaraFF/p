using System;
using AceEngine.App.Movies;

namespace PAndroid
{
    /// <summary>
    /// The sound of a film as a decoder gives it (16 bits, channels interleaved) into what SpeechMeter takes: one channel at SpeechMeter.Rate. Of a surround sound, only the channel of the voices.
    /// Every sample is the average of the stretch it covers, which is enough for what is measured (up to 3.3 kHz). The pieces have to come in order.
    /// </summary>
    public sealed class VoiceMixer
    {
        private readonly int _channels, _voice, _rate;
        private long _phase;                                          // how much of the sample being made is done, in 1/_rate of an input sample times SpeechMeter.Rate
        private double _sum;

        public VoiceMixer(int rate, int channels)
        {
            if (rate < SpeechMeter.Rate / 4 || rate > 768000) throw new ArgumentOutOfRangeException("rate");
            if (channels < 1 || channels > 32) throw new ArgumentOutOfRangeException("channels");
            _rate = rate; _channels = channels;
            _voice = channels == 3 || channels >= 5 ? 2 : -1;          // front left, front right, centre, ...
        }

        /// <summary>How many samples are in mono, which grows if it is short.</summary>
        public int Convert(byte[] pcm, int bytes, ref short[] mono)
        {
            int frames = bytes / 2 / _channels, made = 0;
            int most = (int)((long)frames * SpeechMeter.Rate / _rate) + 2;
            if (mono == null || mono.Length < most) mono = new short[most];
            for (int f = 0; f < frames; f++)
            {
                int at = f * _channels * 2;
                double v = 0;
                if (_voice >= 0) v = Sample(pcm, at + _voice * 2);
                else { for (int c = 0; c < _channels; c++) v += Sample(pcm, at + c * 2); v /= _channels; }
                // this input sample is SpeechMeter.Rate long; an output one is _rate long
                long left = SpeechMeter.Rate;
                while (left > 0)
                {
                    long take = Math.Min(left, _rate - _phase);
                    _sum += v * take; _phase += take; left -= take;
                    if (_phase < _rate) break;
                    mono[made++] = (short)Math.Round(_sum / _rate);
                    _sum = 0; _phase = 0;
                }
            }
            return made;
        }

        private static short Sample(byte[] pcm, int at) { return (short)(pcm[at] | pcm[at + 1] << 8); }
    }
}
