using System;
using System.Linq;
using System.Collections.Generic;
using ZXMAK2.Host.Interfaces;


namespace ZXMAK2.Host.Entities
{
    public class FrameSound : IFrameSound
    {
        private readonly uint[] _mixBuffer;
        private readonly bool _rejectDc;
        private int _masterVolume;
        public void SetMasterVolume(int value)
        { _masterVolume = Math.Max(0, Math.Min(200, value)); }
        private readonly int[] _sourceGains;
        private readonly bool _hasSourceGain;
        private readonly double[] _scales;
        private readonly bool _useModernMix;
        private readonly double _dcPole;
        private double _wideInputLeft, _wideInputRight;
        private double _wideOutputLeft, _wideOutputRight;
        private bool _widePrimed;
        private uint[] _buffer;
        private readonly uint[][] _sources;
        private uint[][] _withAux;
        public delegate uint[] AuxiliaryReader(out int gainPercent);
        private AuxiliaryReader _auxiliary;

        // A removable PCM stream is absent on silent frames. It must not
        // change the legacy averaging divisor or add a silent mixer lane.
        public void BindAuxiliary(Func<uint[]> source)
        {
            BindAuxiliaryWithGain(delegate(out int gain) {
                gain = 100;
                return source == null ? null : source();
            });
        }

        public void BindAuxiliaryWithGain(AuxiliaryReader source)
        {
            _auxiliary = source;
            _withAux = new uint[_sources.Length + 1][];
            Array.Copy(_sources, _withAux, _sources.Length);
        }
        private short _dcPreviousInputLeft;
        private short _dcPreviousInputRight;
        private float _dcPreviousOutputLeft;
        private float _dcPreviousOutputRight;
        private bool _dcPrimed;

        public FrameSound(int sampleRate, IEnumerable<uint[]> sources)
            : this(sampleRate, sources, false)
        {
        }

        public FrameSound(
            int sampleRate,
            IEnumerable<uint[]> sources,
            bool rejectDc)
            : this(sampleRate, sources, rejectDc, 100)
        {
        }

        public FrameSound(
            int sampleRate,
            IEnumerable<uint[]> sources,
            bool rejectDc,
            int masterVolume)
            : this(sampleRate, sources, rejectDc, masterVolume, null)
        {
        }

        public FrameSound(
            int sampleRate,
            IEnumerable<uint[]> sources,
            bool rejectDc,
            int masterVolume,
            IEnumerable<int> sourceGains)
            : this(sampleRate, sources, rejectDc, masterVolume, sourceGains, false)
        {
        }

        public FrameSound(
            int sampleRate,
            IEnumerable<uint[]> sources,
            bool rejectDc,
            int masterVolume,
            IEnumerable<int> sourceGains,
            bool useModernMix)
        {
            _mixBuffer = new uint[(int)(sampleRate / 50D + 0.5D)];
            SampleRate = sampleRate;
            _sources = sources.ToArray();
            _rejectDc = rejectDc;
            _masterVolume = Math.Max(0, Math.Min(200, masterVolume));
            _sourceGains = sourceGains != null
                ? sourceGains.Select(gain => Math.Max(0, Math.Min(200, gain))).ToArray()
                : Enumerable.Repeat(100, _sources.Length).ToArray();
            if (_sourceGains.Length != _sources.Length)
                throw new ArgumentException("One gain is required for each source", "sourceGains");
            _hasSourceGain = _sourceGains.Any(gain => gain != 100);
            _sourceGains = _sourceGains.Concat(new[] { 100 }).ToArray();
            _scales = _sourceGains.Select(g => g / 100.0).ToArray();
            _useModernMix = useModernMix;
            _dcPole = Math.Exp(-2.0 * Math.PI * 5.0 / sampleRate);
        }

        #region ISoundFrame

        public int SampleRate { get; private set; }

        public void Refresh()
        {
            // An unavailable/full host backend may discard a frame without
            // reading it. Its samples must not later be joined to stale DC
            // history as if no emulated time had passed. Re-prime on recovery
            // instead of mixing inaudible frames (notably in fast-forward).
            if (_buffer == null)
            {
                _widePrimed = false;
                _wideOutputLeft = _wideOutputRight = 0;
                _dcPrimed = false;
                _dcPreviousOutputLeft = _dcPreviousOutputRight = 0;
            }
            _buffer = null;
        }

        public uint[] GetBuffer()
        {
            if (_buffer != null)
            {
                return _buffer;
            }
            _buffer = _mixBuffer;
            int auxGain = 100;
            var extra = _auxiliary == null ? null : _auxiliary(out auxGain);
            if (extra != null) auxGain = Math.Max(0, Math.Min(200, auxGain));
            if (_useModernMix)
            {
                if (extra != null)
                {
                    _withAux[_sources.Length] = extra;
                    _scales[_sources.Length] = auxGain / 100.0;
                }
                MixModern(_buffer, extra == null ? _sources : _withAux,
                    !_hasSourceGain && (extra == null || auxGain == 100));
                return _buffer;
            }
            Mix(_buffer, _sources);
            if (extra != null)
            {
                for (int i = 0; i < _buffer.Length; i++)
                {
                    int l = (short)_buffer[i] + (short)extra[i] * auxGain / 100;
                    int r = (short)(_buffer[i] >> 16) + (short)(extra[i] >> 16) * auxGain / 100;
                    _buffer[i] = (uint)(ushort)SoftLimit(l) | ((uint)(ushort)SoftLimit(r) << 16);
                }
            }
            if (_rejectDc)
            {
                RejectDc(_buffer);
            }
            if (_masterVolume != 100)
            {
                ApplyMasterVolume(_buffer);
            }
            return _buffer;
        }

        #endregion ISoundFrame


        #region Private

        private void MixModern(uint[] dst, uint[][] sources, bool unity)
        {
            // Fixed -6 dB headroom, not a divisor dependent on installed chips.
            // Sum and reject DC before narrowing: an idle PSG can emit -32768.
            // One sample-rate-aware 5 Hz blocker preserves musical bass. Its
            // state spans frames; the first input primes the DC offset quietly.
            var dcFeed = (1.0 + _dcPole) / 2.0;
            var outputGain = 0.5 * _masterVolume / 100.0;
            // A signed 32-bit sum holds 65536 signed 16-bit samples exactly.
            // Non-unit gains (including a live auxiliary lane) keep the original
            // floating-point order and precision. DC state advances in both paths.
            unity = unity && sources.Length <= 65536;
            for (var i = 0; i < dst.Length; i++)
            {
                double left, right;
                if (unity)
                {
                    int lsum = 0, rsum = 0;
                    for (int j = 0; j < sources.Length; j++)
                    {
                        var packed = sources[j][i];
                        lsum += unchecked((short)packed);
                        rsum += unchecked((short)(packed >> 16));
                    }
                    left = lsum;
                    right = rsum;
                }
                else
                {
                    left = right = 0;
                    for (var j = 0; j < sources.Length; j++)
                    {
                        var packed = sources[j][i];
                        var gain = _scales[j];
                        left += unchecked((short)packed) * gain;
                        right += unchecked((short)(packed >> 16)) * gain;
                    }
                }
                if (!_widePrimed)
                {
                    _wideInputLeft = left;
                    _wideInputRight = right;
                    _widePrimed = true;
                }
                var filteredLeft = dcFeed * (left - _wideInputLeft) + _dcPole * _wideOutputLeft;
                var filteredRight = dcFeed * (right - _wideInputRight) + _dcPole * _wideOutputRight;
                _wideInputLeft = left;
                _wideInputRight = right;
                _wideOutputLeft = filteredLeft;
                _wideOutputRight = filteredRight;
                // Master gain and limiting happen once, at final PCM output.
                var l = LimitWide(filteredLeft * outputGain);
                var r = LimitWide(filteredRight * outputGain);
                dst[i] = (uint)(ushort)l | ((uint)(ushort)r << 16);
            }
            // An inaudible IIR tail can round to a nonzero subnormal forever.
            // Flush only far-sub-LSB history, once per frame, not the signal.
            // This avoids expensive denormal arithmetic on x86 after silence.
            if (Math.Abs(_wideOutputLeft) < 1e-20) _wideOutputLeft = 0;
            if (Math.Abs(_wideOutputRight) < 1e-20) _wideOutputRight = 0;
        }

        private static short LimitWide(double value)
        {
            const double knee = 24576.0;
            const double headroom = short.MaxValue - knee;
            var magnitude = Math.Abs(value);
            if (magnitude > knee)
                magnitude = knee + headroom * (magnitude - knee) / (headroom + magnitude - knee);
            return (short)Math.Round(value < 0 ? -magnitude : magnitude);
        }

        private unsafe void Mix(uint[] dst, uint[][] sources)
        {
            fixed (uint* puidst = dst)
            {
                var pdst = (short*)puidst;
                for (var i = 0; i < dst.Length; i++)
                {
                    var index = i * 2;
                    var left = 0;
                    var right = 0;
                    for (var sourceIndex = 0; sourceIndex < sources.Length; sourceIndex++)
                    {
                        var src = sources[sourceIndex];
                        fixed (uint* puisrc = src)
                        {
                            var psrc = (short*)puisrc;
                            left += psrc[index] * _sourceGains[sourceIndex];
                            right += psrc[index + 1] * _sourceGains[sourceIndex];
                        }
                    }
                    var divisor = 100 * Math.Max(1, sources.Length);
                    left /= divisor;
                    right /= divisor;
                    // Limiting occurs only after the sources have been mixed.
                    // 100% sources retain the previous bit-exact arithmetic.
                    pdst[index] = _hasSourceGain ? SoftLimit(left) : (short)left;
                    pdst[index + 1] = _hasSourceGain ? SoftLimit(right) : (short)right;
                }
            }
        }

        private unsafe void RejectDc(uint[] buffer)
        {
            // UnrealSpeccy-compatible final high-pass. State intentionally
            // survives Refresh() so every host frame continues the same stream.
            fixed (uint* puiBuffer = buffer)
            {
                var samples = (short*)puiBuffer;
                for (var i = 0; i < buffer.Length; i++)
                {
                    var index = i * 2;
                    var inputLeft = samples[index];
                    var inputRight = samples[index + 1];
                    if (!_dcPrimed)
                    {
                        _dcPreviousInputLeft = inputLeft;
                        _dcPreviousInputRight = inputRight;
                        samples[index] = 0;
                        samples[index + 1] = 0;
                        _dcPrimed = true;
                        continue;
                    }
                    var outputLeft =
                        0.995F * (inputLeft - _dcPreviousInputLeft) +
                        0.99F * _dcPreviousOutputLeft;
                    var outputRight =
                        0.995F * (inputRight - _dcPreviousInputRight) +
                        0.99F * _dcPreviousOutputRight;

                    _dcPreviousInputLeft = inputLeft;
                    _dcPreviousInputRight = inputRight;
                    _dcPreviousOutputLeft = outputLeft;
                    _dcPreviousOutputRight = outputRight;
                    samples[index] = ClampToInt16(outputLeft);
                    samples[index + 1] = ClampToInt16(outputRight);
                }
            }
            if (Math.Abs(_dcPreviousOutputLeft) < 1e-20F) _dcPreviousOutputLeft = 0;
            if (Math.Abs(_dcPreviousOutputRight) < 1e-20F) _dcPreviousOutputRight = 0;
        }

        private static short ClampToInt16(float value)
        {
            if (value > short.MaxValue)
            {
                return short.MaxValue;
            }
            if (value < short.MinValue)
            {
                return short.MinValue;
            }
            return (short)value;
        }

        private unsafe void ApplyMasterVolume(uint[] buffer)
        {
            // Apply once to the final stereo mix, after DC rejection. A soft
            // knee avoids the hard clipping caused by boosting loud material.
            fixed (uint* puiBuffer = buffer)
            {
                var samples = (short*)puiBuffer;
                for (var i = 0; i < buffer.Length * 2; i++)
                {
                    var scaled = (int)Math.Round(
                        samples[i] * _masterVolume / 100.0);
                    samples[i] = _masterVolume > 100 ? SoftLimit(scaled) : (short)Math.Max(
                        short.MinValue,
                        Math.Min(short.MaxValue, scaled));
                }
            }
        }

        private static short SoftLimit(int value)
        {
            const int knee = 24576;
            var magnitude = Math.Abs(value);
            if (magnitude > knee)
            {
                var excess = magnitude - knee;
                var headroom = short.MaxValue - knee;
                magnitude = knee + (int)((long)headroom * excess /
                    (headroom + excess));
                value = value < 0 ? -magnitude : magnitude;
            }
            return (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, value));
        }

        #endregion Private
    }
}
