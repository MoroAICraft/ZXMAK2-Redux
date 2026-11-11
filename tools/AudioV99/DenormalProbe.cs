using System;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using ZXMAK2.Host.Entities;

// Offline only: no audio endpoint, emulated CPU, media, configuration or registry.
internal static class DenormalProbe
{
    static int Main()
    {
        System.Threading.Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        foreach (bool modern in new[] { true, false })
        {
            var source = new uint[882];
            var mixer = new FrameSound(44100, new[] { source }, true, 100, null, modern);
            mixer.GetBuffer();
            source[0] = 0x40004000;
            mixer.Refresh(); mixer.GetBuffer(); source[0] = 0;
            var field = typeof(FrameSound).GetField(modern ? "_wideOutputLeft" : "_dcPreviousOutputLeft", BindingFlags.Instance | BindingFlags.NonPublic);
            for (int second = 0; second < 40; second++)
            {
                var timer = Stopwatch.StartNew();
                uint sink = 0;
                for (int frame = 0; frame < 50; frame++)
                { mixer.Refresh(); sink ^= mixer.GetBuffer()[0]; }
                timer.Stop();
                Console.WriteLine("modern={0} second={1} ms={2:F3} state={3:E8} sink={4}", modern, second + 1, timer.Elapsed.TotalMilliseconds, field.GetValue(mixer), sink);
            }
        }
        return 0;
    }
}
