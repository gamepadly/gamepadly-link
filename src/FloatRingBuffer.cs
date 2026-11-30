using System;

namespace GamepadlyLink
{
    /// <summary>
    /// Thread-safe 4-channel interleaved Float32 PCM ring buffer with hard backlog cap (70ms)
    /// and NaN/Inf/amplitude clamp [-0.95f, +0.95f] to protect DualSense voice-coil actuators.
    /// </summary>
    internal sealed class FloatRingBuffer
    {
        private readonly float[] _buf;
        private readonly object _lock = new object();
        private int _readPos;
        private int _writePos;
        private int _count;

        public FloatRingBuffer(int capacityFloats)
        {
            _buf = new float[capacityFloats];
        }

        public void Write(float[] data, int floatCount, int maxBacklogFloats)
        {
            lock (_lock)
            {
                if (_count + floatCount > maxBacklogFloats)
                {
                    int drop = ((_count + floatCount - (maxBacklogFloats / 2)) / 4) * 4;
                    if (drop > _count) drop = _count;
                    if (drop > 0)
                    {
                        _readPos = (_readPos + drop) % _buf.Length;
                        _count -= drop;
                    }
                }

                for (int i = 0; i < floatCount; i++)
                {
                    if (_count >= _buf.Length)
                    {
                        _readPos = (_readPos + 1) % _buf.Length;
                        _count--;
                    }
                    _buf[_writePos] = data[i];
                    _writePos = (_writePos + 1) % _buf.Length;
                    _count++;
                }
            }
        }

        private static float SafeClamp(float v)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) return 0f;
            if (v > 0.95f) return 0.95f;
            if (v < -0.95f) return -0.95f;
            return v;
        }

        public void ReadFrames(float[] dest, int framesRequested, int outChannels)
        {
            lock (_lock)
            {
                int availFrames = _count / 4;
                int toRead = Math.Min(framesRequested, availFrames);

                for (int f = 0; f < toRead; f++)
                {
                    float c0 = SafeClamp(_buf[_readPos]); _readPos = (_readPos + 1) % _buf.Length;
                    float c1 = SafeClamp(_buf[_readPos]); _readPos = (_readPos + 1) % _buf.Length;
                    float c2 = SafeClamp(_buf[_readPos]); _readPos = (_readPos + 1) % _buf.Length;
                    float c3 = SafeClamp(_buf[_readPos]); _readPos = (_readPos + 1) % _buf.Length;
                    _count -= 4;

                    int b = f * outChannels;
                    if (outChannels >= 4)
                    {
                        dest[b + 0] = c0;
                        dest[b + 1] = c1;
                        dest[b + 2] = c2;
                        dest[b + 3] = c3;
                        for (int k = 4; k < outChannels; k++) dest[b + k] = 0f;
                    }
                    else if (outChannels == 2)
                    {
                        dest[b + 0] = c0;
                        dest[b + 1] = c1;
                    }
                    else if (outChannels == 1)
                    {
                        dest[b + 0] = (c0 + c1) * 0.5f;
                    }
                }

                int zeroStart = toRead * outChannels;
                int total = framesRequested * outChannels;
                for (int i = zeroStart; i < total; i++) dest[i] = 0f;
            }
        }
    }
}
