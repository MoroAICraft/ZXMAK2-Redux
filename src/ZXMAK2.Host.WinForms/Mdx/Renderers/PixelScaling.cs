using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using ZXMAK2.DirectX.Direct3D;

namespace ZXMAK2.Host.WinForms.Mdx.Renderers
{
    // One pass over the already uploaded texture. Only the presentation thread
    // touches these resources. No intermediate surface, readback or GPU fence.
    internal sealed class PixelScaling : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateShader(IntPtr device, byte[] program, out IntPtr shader);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetShader(IntPtr device, IntPtr shader);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetConstants(IntPtr device, int first, float[] values, int count);

        private static T Method<T>(IntPtr obj, int slot) where T : class
        {
            var ptr = Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(ptr, typeof(T));
        }

        // Built from tools/TsConf191/PixelScaling.hlsl by compile.py.
        // The emulator never loads a shader compiler on the user's PC.
        private static readonly byte[][] Programs =
        {
            // BEGIN GENERATED SHADERS
            Convert.FromBase64String(
                "AAP///7/PwBDVEFCHAAAANAAAAAAA///BQAAABwAAAAAAQAAyQAAAIAAAAACAAEAAQAGAIgAAAAAAAAAmAAAAAIAAAABAAIA" +
                "iAAAAAAAAACjAAAAAwAAAAEAAgCsAAAAAAAAALwAAAACAAMAAQAOAIgAAAAAAAAAwwAAAAIAAgABAAoAiAAAAAAAAABib3Vu" +
                "ZHMAqwEAAwABAAQAAQAAAAAAAABkaW1lbnNpb25zAGltYWdlAKurqwQADAABAAEAAQAAAAAAAABvcmlnaW4Ac2NhbGUAcHNf" +
                "M18wAE1pY3Jvc29mdCAoUikgSExTTCBTaGFkZXIgQ29tcGlsZXIgMTAuMQBRAAAFBAAPoAAAAD8AAAC/AAAAAAAAAAAfAAAC" +
                "AAAAgAAQA5AfAAACAAAAkAAID6ACAAADAAADgAMA5KEAEOSQAQAAAgAADIAAAOSgBAAABAAAA4AAAOSAAADugAMA7qABAAAC" +
                "AQABgAQAAKAEAAAEAAADgAIA5KABAACAAADkgAIAAAMAAAyAAABEgAQAAKATAAACAQADgAAA7oACAAADAAAMgAAA5IABAESB" +
                "AgAAAwAAA4AAAO6BAADkgAUAAAMAAAOAAADkgAIA7qALAAADAQADgAAA5IAEAFWgCgAAAwAAA4ABAOSABAAAoAIAAAMAAAOA" +
                "AADkgAAA7oALAAADAQADgAAA5IABAOSgCgAAAwAAA4ABAO6gAQDkgAUAAAMAAAOAAADkgAAAVaBCAAADAAgPgAAA5IAACOSg" +
                "//8AAA=="),
            Convert.FromBase64String(
                "AAP///7/PwBDVEFCHAAAANAAAAAAA///BQAAABwAAAAAAQAAyQAAAIAAAAACAAEAAQAGAIgAAAAAAAAAmAAAAAIAAAABAAIA" +
                "iAAAAAAAAACjAAAAAwAAAAEAAgCsAAAAAAAAALwAAAACAAMAAQAOAIgAAAAAAAAAwwAAAAIAAgABAAoAiAAAAAAAAABib3Vu" +
                "ZHMAqwEAAwABAAQAAQAAAAAAAABkaW1lbnNpb25zAGltYWdlAKurqwQADAABAAEAAQAAAAAAAABvcmlnaW4Ac2NhbGUAcHNf" +
                "M18wAE1pY3Jvc29mdCAoUikgSExTTCBTaGFkZXIgQ29tcGlsZXIgMTAuMQBRAAAFBAAPoAAAAD8AAMA/AAAAvwAAgD4fAAAC" +
                "AAAAgAAQA5AfAAACAAAAkAAID6ACAAADAAAPgAMARKEAEESQAQAAAgEADIAAAOSgBAAABAAAD4AAAOSAAQDugAMA7qABAAAC" +
                "AQADgAQA5KAEAAAEAgAPgAIARKABABCAAADugAQAAAQAAA+AAgBEoAEAVIAAAOSAAgAAAwEAD4ACAOSABAAAoBMAAAIDAA+A" +
                "AQDkgAIAAAMBAA+AAQDkgAMA5IECAAADAgAPgAEA5IECAOSABQAAAwIAD4ACAOSAAgDuoAsAAAMDAA+AAgDkgAQAqqAKAAAD" +
                "AgAPgAMA5IAEAACgAgAAAwEAD4ABAOSAAgDkgAsAAAMCAA+AAQDkgAEARKAKAAADAQAPgAEA7qACAOSABQAAAwEAD4ABAOSA" +
                "AABVoEIAAAMCAA+AAQDkgAAI5KBCAAADAQAPgAEA7oAACOSgAgAAAwEAD4ABAOSAAgDkgAIAAAMCAA+AAADkgAQAAKATAAAC" +
                "AwAPgAIA5IACAAADAgAPgAIA5IADAOSBAgAAAwAAD4AAAOSAAgDkgQUAAAMAAA+AAADkgAIA7qALAAADAwAPgAAA5IAEAKqg" +
                "CgAAAwAAD4ADAOSABAAAoAIAAAMAAA+AAADkgAIA5IALAAADAgAPgAAA5IABAESgCgAAAwAAD4ABAO6gAgDkgAUAAAMAAA+A" +
                "AADkgAAAVaBCAAADAgAPgAAA5IAACOSgQgAAAwAAD4AAAO6AAAjkoAIAAAMBAA+AAQDkgAIA5IACAAADAAAPgAAA5IABAOSA" +
                "BQAAAwAID4AAAOSABAD/oP//AAA="),
            Convert.FromBase64String(
                "AAP///7/PwBDVEFCHAAAANAAAAAAA///BQAAABwAAAAAAQAAyQAAAIAAAAACAAEAAQAGAIgAAAAAAAAAmAAAAAIAAAABAAIA" +
                "iAAAAAAAAACjAAAAAwAAAAEAAgCsAAAAAAAAALwAAAACAAMAAQAOAIgAAAAAAAAAwwAAAAIAAgABAAoAiAAAAAAAAABib3Vu" +
                "ZHMAqwEAAwABAAQAAQAAAAAAAABkaW1lbnNpb25zAGltYWdlAKurqwQADAABAAEAAQAAAAAAAABvcmlnaW4Ac2NhbGUAcHNf" +
                "M18wAE1pY3Jvc29mdCAoUikgSExTTCBTaGFkZXIgQ29tcGlsZXIgMTAuMQBRAAAFBAAPoAAAgD0AAAAAAAAAAAAAAABRAAAF" +
                "BQAPoAAAAD8AAMA/AAAAvwAAIEBRAAAFBgAPoAAAIEAAAAA/AABgQAAAwD8fAAACAAAAgAAQA5AfAAACAAAAkAAID6ACAAAD" +
                "AAAPgAMARKEAEESQAQAAAgEADIAAAOSgBAAABAAAD4AAAOSAAQDugAMA7qABAAACAQALgAUA5KAEAAAEAgAPgAIARKABABCA" +
                "AADugAIAAAMDAA+AAgDkgAUAAKATAAACBAAPgAMA5IACAAADAwAPgAMA5IAEAOSBAgAAAwIAD4ACAOSAAwDkgQUAAAMCAA+A" +
                "AgDkgAIA7qALAAADBAAPgAIA5IAFAKqgCgAAAwIAD4AEAOSABQAAoAIAAAMCAA+AAgDkgAMA5IALAAADAwAPgAIA5IABAESg" +
                "CgAAAwIAD4ABAO6gAwDkgAUAAAMCAA+AAgDkgAAAVaBCAAADAwAPgAIA5IAACOSgQgAAAwIAD4ACAO6AAAjkoAIAAAMCAA+A" +
                "AgDkgAMA5IABAAACAwADgAIA5KAEAAAEBAAPgAMARIAGAGSgAADugAIAAAMFAA+ABADkgAUAAKATAAACBgAPgAUA5IACAAAD" +
                "BQAPgAUA5IAGAOSBAgAAAwQAD4AEAOSABQDkgQUAAAMEAA+ABADkgAIA7qALAAADBgAPgAQA5IAFAKqgCgAAAwQAD4AGAOSA" +
                "BQAAoAIAAAMEAA+ABADkgAUA5IALAAADBQAPgAQA5IABAESgCgAAAwQAD4ABAO6gBQDkgAUAAAMEAA+ABADkgAAAVaBCAAAD" +
                "BQAPgAQA5IAACOSgQgAAAwQAD4AEAO6AAAjkoAIAAAMCAA+AAgDkgAUA5IACAAADAgAPgAQA5IACAOSABAAABAQAD4ACAESg" +
                "AQBUgAAA7oACAAADBQAPgAQA5IAFAACgEwAAAgYAD4AFAOSAAgAAAwUAD4AFAOSABgDkgQIAAAMEAA+ABADkgAUA5IEFAAAD" +
                "BAAPgAQA5IACAO6gCwAAAwYAD4AEAOSABQCqoAoAAAMEAA+ABgDkgAUAAKACAAADBAAPgAQA5IAFAOSACwAAAwUAD4AEAOSA" +
                "AQBEoAoAAAMEAA+AAQDuoAUA5IAFAAADBAAPgAQA5IAAAFWgQgAAAwUAD4AEAOSAAAjkoEIAAAMEAA+ABADugAAI5KACAAAD" +
                "AgAPgAIA5IAFAOSAAgAAAwIAD4AEAOSAAgDkgAQAAAQEAA+AAwBEgAYA7KAAAO6AAgAAAwUAD4AEAOSABQAAoBMAAAIGAA+A" +
                "BQDkgAIAAAMFAA+ABQDkgAYA5IECAAADBAAPgAQA5IAFAOSBBQAAAwQAD4AEAOSAAgDuoAsAAAMGAA+ABADkgAUAqqAKAAAD" +
                "BAAPgAYA5IAFAACgAgAAAwQAD4AEAOSABQDkgAsAAAMFAA+ABADkgAEARKAKAAADBAAPgAEA7qAFAOSABQAAAwQAD4AEAOSA" +
                "AABVoEIAAAMFAA+ABADkgAAI5KBCAAADBAAPgAQA7oAACOSgAgAAAwIAD4ACAOSABQDkgAIAAAMCAA+ABADkgAIA5IAEAAAE" +
                "AQAPgAIARKABANyAAADugAIAAAMEAA+AAQDkgAUAAKATAAACBQAPgAQA5IACAAADBAAPgAQA5IAFAOSBAgAAAwEAD4ABAOSA" +
                "BADkgQUAAAMBAA+AAQDkgAIA7qALAAADBQAPgAEA5IAFAKqgCgAAAwEAD4AFAOSABQAAoAIAAAMBAA+AAQDkgAQA5IALAAAD" +
                "BAAPgAEA5IABAESgCgAAAwEAD4ABAO6gBADkgAUAAAMBAA+AAQDkgAAAVaBCAAADBAAPgAEA5IAACOSgQgAAAwEAD4ABAO6A" +
                "AAjkoAIAAAMCAA+AAgDkgAQA5IACAAADAQAPgAEA5IACAOSABAAABAIAD4ADAESABgAgoAAA7oACAAADBAAPgAIA5IAFAACg" +
                "EwAAAgUAD4AEAOSAAgAAAwQAD4AEAOSABQDkgQIAAAMCAA+AAgDkgAQA5IEFAAADAgAPgAIA5IACAO6gCwAAAwUAD4ACAOSA" +
                "BQCqoAoAAAMCAA+ABQDkgAUAAKACAAADAgAPgAIA5IAEAOSACwAAAwQAD4ACAOSAAQBEoAoAAAMCAA+AAQDuoAQA5IAFAAAD" +
                "AgAPgAIA5IAAAFWgQgAAAwQAD4ACAOSAAAjkoEIAAAMCAA+AAgDugAAI5KACAAADAQAPgAEA5IAEAOSAAgAAAwEAD4ACAOSA" +
                "AQDkgAQAAAQCAA+AAwBEgAYAuaAAAO6ABAAABAAAD4ADAESABgCooAAA5IACAAADAwAPgAIA5IAFAACgEwAAAgQAD4ADAOSA" +
                "AgAAAwMAD4ADAOSABADkgQIAAAMCAA+AAgDkgAMA5IEFAAADAgAPgAIA5IACAO6gCwAAAwQAD4ACAOSABQCqoAoAAAMCAA+A" +
                "BADkgAUAAKACAAADAgAPgAIA5IADAOSACwAAAwMAD4ACAOSAAQBEoAoAAAMCAA+AAQDuoAMA5IAFAAADAgAPgAIA5IAAAFWg" +
                "QgAAAwMAD4ACAOSAAAjkoEIAAAMCAA+AAgDugAAI5KACAAADAQAPgAEA5IADAOSAAgAAAwEAD4ACAOSAAQDkgAIAAAMCAA+A" +
                "AADkgAUAAKATAAACAwAPgAIA5IACAAADAgAPgAIA5IADAOSBAgAAAwAAD4AAAOSAAgDkgQUAAAMAAA+AAADkgAIA7qALAAAD" +
                "AwAPgAAA5IAFAKqgCgAAAwAAD4ADAOSABQAAoAIAAAMAAA+AAADkgAIA5IALAAADAgAPgAAA5IABAESgCgAAAwAAD4ABAO6g" +
                "AgDkgAUAAAMAAA+AAADkgAAAVaBCAAADAgAPgAAA5IAACOSgQgAAAwAAD4AAAO6AAAjkoAIAAAMBAA+AAQDkgAIA5IACAAAD" +
                "AAAPgAAA5IABAOSABQAAAwAID4AAAOSABAAAoP//AAA="),
            // END GENERATED SHADERS
        };

        private readonly IntPtr[] _shaders = new IntPtr[3];
        private readonly float[] _arguments = new float[16];
        private SetShader _setShader;
        private SetConstants _setConstants;
        private volatile string _state = "Auto";
        private string _fallback;
        private bool _monitor;
        private long _lastPresent;
        private int _scans;
        private int _late;
        public string State { get { return _state; } }

        public void Dispose()
        {
            for (int i = 0; i < _shaders.Length; i++)
            {
                if (_shaders[i] != IntPtr.Zero) Marshal.Release(_shaders[i]);
                _shaders[i] = IntPtr.Zero;
            }
            _setShader = null;
            _setConstants = null;
            _fallback = null;
            _state = "Auto";
            StopMonitoring();
        }

        private void StopMonitoring()
        {
            _lastPresent = 0;
            _monitor = false;
            _late = _scans = 0;
        }

        // A run of missed presentation deadlines may indicate a very slow
        // driver. Retreat to fixed-function filtering WITHOUT touching the
        // user's preference, emulator clock, video queue or audio pacing.
        internal void Presented(long now, int refresh)
        {
            if (!_monitor) return;
            long gap = now - _lastPresent;
            _lastPresent = now;
            if (refresh < 30 || gap <= 0 || gap > Stopwatch.Frequency / 5)
            {
                _late = _scans = 0;
                return;
            }
            if (gap > Math.Max(Stopwatch.Frequency / 50, Stopwatch.Frequency * 3 / (2L * refresh))) _late++;
            if (++_scans < 60) return;
            if (_late >= 40) _fallback = "Lite - slow display";
            _late = _scans = 0;
        }

        internal void Disable()
        {
            StopMonitoring();
            if (_fallback == "Lite - slow display") _fallback = null;
        }

        internal static int Variant(int width, int height, RectangleF dest)
        {
            if (dest.Width <= 0 || dest.Height <= 0 || width <= 0 || height <= 0) return -1;
            if (dest.Width % width == 0 && dest.Height % height == 0 &&
                dest.Left == (int)dest.Left && dest.Top == (int)dest.Top) return -1;
            float footprint = Math.Max(width / dest.Width, height / dest.Height);
            return footprint <= 1 ? 0 : footprint <= 2 ? 1 : 2;
        }

        // Return true for bilinear sampling, false for the integer fast path.
        // Begin/End on the caller's D3DXSprite saves and restores pipeline
        // state, so the TV mask and overlays never pass through this shader.
        internal bool Apply(Direct3DDevice9 device, int edge, Rectangle src, RectangleF dest)
        {
            int variant = Variant(src.Width, src.Height, dest);
            if (variant < 0)
            {
                _state = "Integer";
                StopMonitoring();
                return false;
            }
            if (_fallback == null)
            {
                try
                {
                    IntPtr d = device.NativePointer;
                    if (_shaders[variant] == IntPtr.Zero)
                    {
                        // IDirect3DDevice9::CreatePixelShader, SetPixelShader,
                        // SetPixelShaderConstantF. Cache all dispatch stubs.
                        var create = Method<CreateShader>(d, 106);
                        _setShader = Method<SetShader>(d, 107);
                        _setConstants = Method<SetConstants>(d, 109);
                        IntPtr shader;
                        Marshal.ThrowExceptionForHR(create(d, Programs[variant], out shader));
                        _shaders[variant] = shader;
                    }
                    int grid = 1 << variant;
                    var a = _arguments;
                    a[0] = edge;
                    a[1] = 1f / edge;
                    a[2] = src.Width / dest.Width;
                    a[3] = src.Height / dest.Height;
                    a[4] = src.Left + 0.5f;
                    a[5] = src.Top + 0.5f;
                    a[6] = src.Right - 0.5f;
                    a[7] = src.Bottom - 0.5f;
                    // Down to 1/4 scale each subsample covers at most one
                    // source pixel in each axis. Very small thumbnails use
                    // bounded 4x4 bilinear sampling instead of a CPU loop.
                    a[8] = a[2] / grid;
                    a[9] = a[3] / grid;
                    a[10] = Math.Max(1f, 1f / a[8]);
                    a[11] = Math.Max(1f, 1f / a[9]);
                    a[12] = dest.Left;
                    a[13] = dest.Top;
                    a[14] = src.Left;
                    a[15] = src.Top;
                    Marshal.ThrowExceptionForHR(_setConstants(d, 0, a, 4));
                    Marshal.ThrowExceptionForHR(_setShader(d, _shaders[variant]));
                    _state = "GPU";
                    _monitor = true;
                    return true;
                }
                catch (Exception ex)
                {
                    _fallback = "Lite - shader unavailable";
                    Logger.Warn("Pixel scaling switched to bilinear filtering: {0}", ex.Message);
                }
            }
            StopMonitoring();
            _state = _fallback;
            return true;
        }
    }
}
