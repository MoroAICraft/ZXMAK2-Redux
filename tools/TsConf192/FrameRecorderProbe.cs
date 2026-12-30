// Standalone .NET Framework integration test against the extracted ZXMAK2.Host.dll.
using System;
using System.IO;
using System.Drawing;
using System.Threading;
using System.Diagnostics;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Host.Services;

internal class FrameRecorderProbe
{
    class Info : IFrameInfo
    {
        public IIconDescriptor[] Icons { get { return null; } }
        public int StartTact { get { return 0; } }
        public double UpdateTime { get { return 0.02; } }
        public bool IsRefresh { get; set; }
        public int SampleRate { get { return 44100; } }
    }

    class Source : IFrameSound, IFrameVideo
    {
        public int SampleRate { get; set; }
        public uint[] Sound = new uint[882];
        public void Refresh() {}
        public uint[] GetBuffer() { return Sound; }
        public int[] Buffer { get; private set; }
        public Size Size { get; private set; }
        public Rectangle ActiveArea { get; private set; }
        public float Ratio { get; private set; }
        public Source()
        {
            SampleRate = 44100;
            Buffer = new int[1366 * 768];
        }
        public void Fill(int f, string option)
        {
            bool single = option == "fixed" || option == "raw";
            switch (single ? 0 : option == "wide" ? 2 : (f / 15) % 4)
            {
                case 0:
                    Size = new Size(352, 288);
                    ActiveArea = new Rectangle(48, 48, 256, 192);
                    Ratio = 1; break;
                case 1:
                    Size = new Size(720, 288);
                    ActiveArea = new Rectangle(40, 24, 640, 240);
                    Ratio = 2; break;
                case 2:
                    Size = new Size(1366, 768);
                    ActiveArea = new Rectangle(171, 0, 1024, 768);
                    Ratio = 1; break;
                default:
                    Size = new Size(1280, 720);
                    ActiveArea = new Rectangle(0, 0, 1280, 720);
                    Ratio = 1; break;
            }
            int[] row = new int[Size.Width];
            for (int x = 0; x < row.Length; x++)
                row[x] = x < ActiveArea.Left || x >= ActiveArea.Right ? 0x00ff00 : (0x003080c0 ^ ((f & 0x7f) << 16));
            for (int y = 0; y < Size.Height; y++)
                Array.Copy(row, 0, Buffer, Size.Width * y, row.Length);
            if (option == "raw")
            {
                for (int y = 0; y < ActiveArea.Height; y++)
                    for (int x = 0; x < ActiveArea.Width; x++)
                        Buffer[(y + ActiveArea.Y) * Size.Width + x + ActiveArea.X] = x | y << 8 | (f & 255) << 16;
            }
            for (int i = 0; i < Sound.Length; i++)
            {
                ushort a = (ushort)((f * Sound.Length + i) * 137 + 11);
                Sound[i] = (uint)a | (uint)(ushort)(~a) << 16;
            }
        }
    }

    static int Main(string[] a)
    {
        try { return Run(a); }
        catch (IOException ex) { Console.WriteLine("I/O " + ex.Message); return 2; }
    }

    static int Run(string[] a)
    {
        // ffmpeg.exe absolute / output path / height / extra audio or - / nvenc 0 or 1 / count / wall pacing ms / fixed, raw, wide, modes, pause or rate
        var info = new Info();
        var source = new Source();
        int n = int.Parse(a[5]), pacing = int.Parse(a[6]);
        string option = a[7];
        var clock = Stopwatch.StartNew();
        using (var rec = new FrameRecorder(a[0], a[1], int.Parse(a[2]), a[3] == "-" ? "" : a[3], a[4] == "1"))
        {
            long cost = 0, max = 0, paused = 0;
            for (int f = 0; f < n; f++)
            {
                if (f == 2 && option == "rate") source.SampleRate = 48000;
                source.Fill(f, option);
                info.IsRefresh = true;
                rec.PushFrame(info, source, null);
                rec.PushFrame(info, source, source);
                info.IsRefresh = false;
                long tic = Stopwatch.GetTimestamp();
                rec.PushFrame(info, source, source);
                long elapsed = Stopwatch.GetTimestamp() - tic;
                cost += elapsed;
                max = Math.Max(elapsed, max);
                if (rec.Error != null) break;
                if (f == 18 && option == "pause")
                {
                    long startPause = clock.ElapsedMilliseconds;
                    Thread.Sleep(1500);
                    paused = clock.ElapsedMilliseconds - startPause;
                }
                if (pacing > 0)
                {
                    long target = (f + 1L) * pacing + paused;
                    while (clock.ElapsedMilliseconds < target) Thread.Sleep(1);
                }
            }
            rec.Stop();
            Console.WriteLine("frames={0} codec={1} time={2} ms avg_push={3:F3} max_push={4:F3}",
                rec.Frames, rec.Encoder, clock.ElapsedMilliseconds, 1000.0 * cost / Stopwatch.Frequency / Math.Max(1,rec.Frames),
                1000.0 * max / Stopwatch.Frequency);
            if (rec.Error != null) Console.WriteLine("ERROR " + rec.Error);
            return rec.Error != null || rec.Frames != n ? 1 : 0;
        }
    }
}
