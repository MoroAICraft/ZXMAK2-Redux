using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Host.Services;

internal static class HostInstrumentationProbe
{
    private static int _assertions;

    private static void Check(bool condition, string message)
    {
        _assertions++;
        if (!condition) throw new InvalidOperationException(message);
    }

    public static int Main()
    {
        try
        {
            var off = Exercise(false);
            var on = Exercise(true);
            Check(off == on, "diagnostics does not change PCM/host dispatch ordering");
            TimePublication();
            foreach (bool enabled in new[] { false, true })
            {
                Failure(enabled, "video");
                Failure(enabled, "sound");
                Failure(enabled, "recorder");
                MissingDevicesAndFrames(enabled);
            }
            Console.WriteLine("PASS HostInstrumentationProbe assertions=" + _assertions);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL HostInstrumentationProbe " + ex);
            return 1;
        }
        finally
        {
            AudioDiagnostics.End(AudioDiagnostics.Current);
        }
    }

    private static void TimePublication()
    {
        var trace = new List<string>();
        var sound = new Sound(trace);
        var pcm = new SoundFrame(trace);
        var video = new VideoFrame();
        var recorder = new Recorder(trace);
        using(var host = new HostService(new Video(trace), sound, null, null, null))
        {
            host.SyncSource = SyncSource.Time;
            host.MediaRecorder = recorder;
            Check(!sound.IsSynchronized, "Time output is asynchronous");
            host.PushFrame(new Info(), video, pcm);
            Check(String.Join(",", trace.ToArray()) == "video,sound,buffer,recorder", "Time preserves original video/PCM/recorder ordering");
            Check(pcm.Requests == 1 && ReferenceEquals(recorder.LastSound, pcm), "Time preserves one original PCM frame and recorder input");
            host.PushFrame(new Info { IsRefresh = true }, video, pcm);
            Check(pcm.Requests == 1 && trace[trace.Count-1] == "video", "Time refresh remains video only");
        }
    }

    private static string Exercise(bool enabled)
    {
        var trace = new List<string>();
        var video = new Video(trace);
        var sound = new Sound(trace);
        var recorder = new Recorder(trace);
        var soundFrame = new SoundFrame(trace);
        var videoFrame = new VideoFrame();
        var info = new Info();
        var capture = enabled ? AudioDiagnostics.Begin() : null;
        using (var host = new HostService(video, sound, null, null, null))
        {
            host.SyncSource = SyncSource.None;
            host.MediaRecorder = recorder;
            Check(!sound.IsSynchronized && !video.IsSynchronized, "None changes no device to synchronous");
            Check(host.SampleRate == 48000, "host sample rate unchanged");
            host.PushFrame(info, videoFrame, soundFrame);
            Check(String.Join(",", trace.ToArray()) == "video,sound,buffer,recorder", "normal dispatch order");
            Check(ReferenceEquals(sound.LastFrame, soundFrame), "sound receives original frame object");
            Check(ReferenceEquals(sound.LastBuffer, soundFrame.Buffer), "sound receives original packed PCM");
            Check(soundFrame.Buffer[0] == 0x80007FFFU && soundFrame.Buffer[1] == 0x1234FEDCU,
                "packed signed channel values unchanged");
            Check(soundFrame.Requests == 1, "no additional PCM reads from instrumentation");
            Check(ReferenceEquals(video.LastFrame, videoFrame), "video receives original frame");
            Check(ReferenceEquals(recorder.LastSound, soundFrame), "recorder receives original sound frame");
            Check(ReferenceEquals(recorder.LastVideo, videoFrame), "recorder receives original video frame");

            DiagnosticSnapshot beforeRefresh = null;
            if (capture != null)
            {
                beforeRefresh = capture.Snapshot();
                Check(beforeRefresh.Metrics[(int)DiagnosticMetric.VideoPushTicks] > 0, "video timing measured");
                Check(beforeRefresh.Metrics[(int)DiagnosticMetric.SoundPushTicks] > 0, "sound timing measured");
                Check(beforeRefresh.Metrics[(int)DiagnosticMetric.TimeWaitTicks] == 0, "None mode has no time wait");
                Check(beforeRefresh.Metrics[(int)DiagnosticMetric.Frames] == 0, "host does not double-count guest frames");
                Check(beforeRefresh.GaugeObserved[(int)DiagnosticGauge.SampleRate], "sample rate observed");
                Check(beforeRefresh.GaugeLast[(int)DiagnosticGauge.SampleRate] == 48000, "sample rate exact");
                Check(beforeRefresh.GaugeLast[(int)DiagnosticGauge.SyncSource] == (int)SyncSource.None,
                    "sync source observed");
            }

            // UI refresh must bypass both time/sound pacing and the recorder,
            // even when time synchronization is selected.
            host.SyncSource = SyncSource.Time;
            info.IsRefresh = true;
            trace.Add("refresh");
            host.PushFrame(info, videoFrame, soundFrame);
            Check(String.Join(",", trace.ToArray()) == "video,sound,buffer,recorder,refresh,video",
                "refresh remains video-only");
            Check(soundFrame.Requests == 1, "refresh does not mix sound");
            if (capture != null)
            {
                var afterRefresh = capture.Snapshot();
                Check(afterRefresh.Metrics[(int)DiagnosticMetric.FrameRefreshes] == 1, "refresh count measured");
                Check(afterRefresh.Metrics[(int)DiagnosticMetric.TimeWaitTicks] == 0, "refresh bypasses time wait");
                Check(afterRefresh.Metrics[(int)DiagnosticMetric.SoundPushTicks] ==
                    beforeRefresh.Metrics[(int)DiagnosticMetric.SoundPushTicks], "refresh adds no sound duration");
                Check(afterRefresh.Metrics[(int)DiagnosticMetric.VideoPushTicks] ==
                    beforeRefresh.Metrics[(int)DiagnosticMetric.VideoPushTicks], "refresh excluded from normal video timing");
            }

            host.SyncSource = SyncSource.Sound;
            Check(sound.IsSynchronized && !video.IsSynchronized, "sound synchronization flags unchanged");
            host.SyncSource = SyncSource.Video;
            Check(!sound.IsSynchronized && video.IsSynchronized, "video synchronization flags unchanged");
            host.SyncSource = SyncSource.None;
            host.CancelPush();
            Check(trace[trace.Count - 2] == "video-cancel" && trace[trace.Count - 1] == "sound-cancel",
                "cancel fanout preserved");
        }
        Check(sound.Disposed && recorder.Disposed, "owned devices disposed");
        AudioDiagnostics.End(capture);
        Check(AudioDiagnostics.Current == null, "capture stopped after exercise");
        return String.Join(",", trace.ToArray());
    }

    private static void Failure(bool enabled, string failingDevice)
    {
        var trace = new List<string>();
        var video = new Video(trace);
        var sound = new Sound(trace);
        var recorder = new Recorder(trace);
        var expected = new InvalidOperationException("fixture-" + failingDevice);
        if (failingDevice == "video") video.Failure = expected;
        if (failingDevice == "sound") sound.Failure = expected;
        if (failingDevice == "recorder") recorder.Failure = expected;
        var capture = enabled ? AudioDiagnostics.Begin() : null;
        using (var host = new HostService(video, sound, null, null, null))
        {
            host.SyncSource = SyncSource.None;
            host.MediaRecorder = recorder;
            Exception actual = null;
            try { host.PushFrame(new Info(), new VideoFrame(), new SoundFrame(trace)); }
            catch (Exception ex) { actual = ex; }
            Check(ReferenceEquals(expected, actual), "original " + failingDevice + " exception propagated unchanged");
            var expectedOrder = failingDevice == "video" ? "video" :
                failingDevice == "sound" ? "video,sound" : "video,sound,buffer,recorder";
            Check(String.Join(",", trace.ToArray()) == expectedOrder,
                "failure does not dispatch later consumers: " + failingDevice);
        }
        AudioDiagnostics.End(capture);
    }

    private static void MissingDevicesAndFrames(bool enabled)
    {
        var capture = enabled ? AudioDiagnostics.Begin() : null;
        using (var host = new HostService(null, null, null, null, null))
        {
            host.SyncSource = SyncSource.None;
            host.PushFrame(new Info(), null, null);
            host.PushFrame(new Info { IsRefresh = true }, null, null);
            Check(host.SampleRate == 22050, "no-sound fallback sample rate preserved");
            host.CancelPush();
        }
        var trace = new List<string>();
        using (var host = new HostService(new Video(trace), new Sound(trace), null, null, null))
        {
            host.SyncSource = SyncSource.None;
            host.MediaRecorder = new Recorder(trace);
            host.PushFrame(new Info(), null, null);
            Check(trace.Count == 0, "null frames do not invoke any consumer");
        }
        if (capture != null)
        {
            var snapshot = capture.Snapshot();
            Check(snapshot.Metrics[(int)DiagnosticMetric.VideoPushTicks] == 0, "absent video not timed");
            Check(snapshot.Metrics[(int)DiagnosticMetric.SoundPushTicks] == 0, "absent sound not timed");
            Check(snapshot.Metrics[(int)DiagnosticMetric.FrameRefreshes] == 1, "empty refresh counted once");
            Check(snapshot.Metrics[(int)DiagnosticMetric.Frames] == 0, "empty host calls not guest frames");
        }
        AudioDiagnostics.End(capture);
    }

    private sealed class Info : IFrameInfo
    {
        public IIconDescriptor[] Icons { get { return new IIconDescriptor[0]; } }
        public int StartTact { get { return 0; } }
        public double UpdateTime { get { return 20; } }
        public bool IsRefresh { get; set; }
        public int SampleRate { get { return 48000; } }
    }

    private sealed class VideoFrame : IFrameVideo
    {
        private readonly int[] _buffer = new int[4];
        public int[] Buffer { get { return _buffer; } }
        public Size Size { get { return new Size(2, 2); } }
        public Rectangle ActiveArea { get { return new Rectangle(0, 0, 2, 2); } }
        public float Ratio { get { return 1; } }
    }

    private sealed class SoundFrame : IFrameSound
    {
        private readonly List<string> _trace;
        public readonly uint[] Buffer = { 0x80007FFFU, 0x1234FEDCU, 0U };
        public int Requests;
        public SoundFrame(List<string> trace) { _trace = trace; }
        public int SampleRate { get { return 48000; } }
        public void Refresh() { throw new InvalidOperationException("host unexpectedly refreshed PCM"); }
        public uint[] GetBuffer() { _trace.Add("buffer"); Requests++; return Buffer; }
    }

    private sealed class Video : IHostVideo
    {
        private readonly List<string> _trace;
        public Exception Failure;
        public IFrameVideo LastFrame;
        public Video(List<string> trace) { _trace = trace; }
        public bool IsSyncSupported { get { return true; } }
        public bool IsSynchronized { get; set; }
        public void PushFrame(IFrameInfo info, IFrameVideo frame)
        {
            _trace.Add("video");
            if (Failure != null) throw Failure;
            LastFrame = frame;
            Thread.Sleep(2);
        }
        public void CancelWait() { _trace.Add("video-cancel"); }
        public void Dispose() { }
    }

    private sealed class Sound : IHostSound
    {
        private readonly List<string> _trace;
        public Exception Failure;
        public IFrameSound LastFrame;
        public uint[] LastBuffer;
        public bool Disposed;
        public Sound(List<string> trace) { _trace = trace; }
        public int SampleRate { get { return 48000; } }
        public bool IsSyncSupported { get { return true; } }
        public bool IsSynchronized { get; set; }
        public void PushFrame(IFrameInfo info, IFrameSound frame)
        {
            _trace.Add("sound");
            if (Failure != null) throw Failure;
            LastFrame = frame;
            LastBuffer = frame.GetBuffer();
            Thread.Sleep(3);
        }
        public void CancelWait() { _trace.Add("sound-cancel"); }
        public void Dispose() { Disposed = true; }
    }

    private sealed class Recorder : IMediaRecorder
    {
        private readonly List<string> _trace;
        public Exception Failure;
        public IFrameVideo LastVideo;
        public IFrameSound LastSound;
        public bool Disposed;
        public Recorder(List<string> trace) { _trace = trace; }
        public void PushFrame(IFrameInfo info, IFrameVideo video, IFrameSound sound)
        {
            _trace.Add("recorder");
            if (Failure != null) throw Failure;
            LastVideo = video;
            LastSound = sound;
        }
        public void Dispose() { Disposed = true; }
    }
}

