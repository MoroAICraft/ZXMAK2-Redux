// Latency of the recorder hook itself, independent from drawing or device playback.
// Run: stress.exe ffmpeg.exe NEW_FILENAME.mkv 200 [pressure | invalid]
using System;
using System.IO;
using System.Drawing;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Host.Services;

internal class CaptureLoad : IFrameVideo, IFrameSound
{
    readonly uint[] pcm = new uint[882];
    readonly int[] pixels = new int[1366*768];
    public int SampleRate { get {return 44100;} }
    public void Refresh() {}
    public uint[] GetBuffer() { return pcm; }
    public int[] Buffer { get {return pixels;} }
    public Size Size { get {return new Size(1366,768);} }
    public Rectangle ActiveArea { get {return new Rectangle(171,0,1024,768);} }
    public float Ratio { get {return 1f;} }

    void Fill(int f)
    {
        for(int i=0;i<pcm.Length;i++)
        {
            ushort a = (ushort)((f * pcm.Length + i) * 137 + 11);
            pcm[i] = (uint)a | (uint)(ushort)(~a) << 16;
        }
        // 64-pixel blocks scroll at one pixel per frame, overlaid with single-pixel lines.
        for(int y=0;y<768;y++)
        {
            int k = y*1366 + 171;
            for(int x=0;x<1024;x++)
                pixels[k+x] = ((x+f) % 64 == 0 || (y+f) % 64 == 0)
                    ? 0xeeeeee : ((((x+f)>>6) ^ ((y+f)>>6)) * 0x834591) & 0x00ffffff;
        }
    }

    static int Main(string[] args)
    {
        var scene = new CaptureLoad();
        bool pressure = args.Length>3 && args[3]=="pressure";
        bool invalid = args.Length>3 && args[3]=="invalid";
        int n = int.Parse(args[2]);
        var probe = new FrameRecorder(args[0],args[1],1080,"flac",true);
        var times = new List<double>();
        var sw = Stopwatch.StartNew();
        for(int f=0;f<n;f++)
        {
            if (!pressure) scene.Fill(f);
            long start = Stopwatch.GetTimestamp();
            probe.Push(scene,scene);
            times.Add(1000d*(Stopwatch.GetTimestamp()-start)/Stopwatch.Frequency);
            if(!probe.IsRecording) break;
            if(!pressure) while(sw.ElapsedMilliseconds < (f+1)*20) Thread.Sleep(1);
        }
        long drain = sw.ElapsedMilliseconds;
        // Exact same lifetime as HostService.Dispose, without a separate Stop call.
        ((IDisposable)probe).Dispose();
        probe.Dispose();
        drain = sw.ElapsedMilliseconds-drain;
        times.Sort();
        double sum=0;
        foreach(double x in times) sum += x;
        Console.WriteLine("1366x768 active 1024x768 to 1920x1080 codec={0} frames={1} time_ms={2} close_ms={3} push_mean_ms={4:F3} p95={5:F3} p99={6:F3} max={7:F3} error={8}",
            probe.Encoder,probe.Frames,sw.ElapsedMilliseconds,drain,sum/times.Count,times[(times.Count-1)*95/100],times[(times.Count-1)*99/100],times[times.Count-1],probe.Error);
        if(pressure || invalid) return probe.Error!=null ? 0 : 1;
        return probe.Frames == n && probe.Error==null && !probe.IsRecording ? 0 : 1;
    }
}
