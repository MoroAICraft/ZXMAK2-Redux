// Compile with production Mdx/DirectSound.cs, current ZXMAK2.Host.dll, and
// tests/AudioV99/SoundRecoveryProbe99.cs (select /main:OutputCountersProbe).
// Only the native boundary is fake; no installed sound endpoint is touched.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Host.Services;
using ZXMAK2.Host.WinForms.Mdx;
using Fake = ZXMAK2.DirectX.DirectSound.SecondarySoundBuffer;
using Device = ZXMAK2.DirectX.DirectSound.DirectSound8;

static class OutputCountersProbe
{
    const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    static int checks;
    static void Check(bool condition, string description)
    { checks++; if (!condition) throw new Exception(description); }
    static object Field(DirectSound sound, string name)
    { return typeof(DirectSound).GetField(name, PrivateInstance).GetValue(sound); }
    static Thread Worker(DirectSound sound) { return (Thread)Field(sound, "_wavePlayThread"); }
    static bool Sleeping(DirectSound sound)
    { return (Worker(sound).ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0; }
    static int Queued(DirectSound sound)
    { return ((ConcurrentQueue<uint[]>)Field(sound, "_playQueue")).Count; }
    static long Metric(DiagnosticCapture capture, DiagnosticMetric metric)
    { return capture.Snapshot().Metrics[(int)metric]; }
    static void Wake(DirectSound sound)
    { ((AutoResetEvent)Field(sound, "_fillEvent")).Set(); }
    static void Advance(DirectSound sound)
    {
        int snapshots = Fake.PositionSnapshots;
        Wake(sound);
        Check(SpinWait.SpinUntil(() => Fake.PositionSnapshots > snapshots && Sleeping(sound), 750),
            "fake notification did not complete");
    }
    sealed class Samples : IFrameSound
    {
        readonly uint[] data = new uint[882];
        public Samples() { for (int i = 0; i < data.Length; i++) data[i] = (uint)(i + 1); }
        public int SampleRate { get { return 44100; } }
        public uint[] GetBuffer() { return data; }
        public void Refresh() { }
    }
    static readonly FrameInfo Info = new FrameInfo(null, 0, 0, 44100, false);
    static readonly Samples Frame = new Samples();

    [STAThread]
    static int Main()
    {
        DiagnosticCapture capture = null;
        try
        {
            Fake.Fault = ""; Fake.Faults = 0; Fake.StopThrows = false;
            Fake.Writes = Fake.BadSilence = Fake.UnsafeWrites = Fake.PositionSnapshots = 0;
            Fake.Matched = false; Fake.WriteLead = 882;
            Device.Attempts = Device.Created = Device.Disposed = 0;
            Fake.Created = Fake.Disposed = 0;
            Check(AudioDiagnostics.Current == null, "capture unexpectedly active before test");
            using (var sound = new DirectSound(null, 44100, 4))
            {
                Check(SpinWait.SpinUntil(() => sound.IsSyncSupported &&
                    Fake.PositionSnapshots > 0 && Sleeping(sound), 1500), "startup did not settle");
                // Off-state still copies exact PCM and never starts collection.
                sound.PushFrame(Info, Frame); Advance(sound);
                Check(Fake.Matched && Queued(sound) == 0, "off-state PCM changed");
                Check(AudioDiagnostics.Current == null, "off-state started capture");

                capture = AudioDiagnostics.Begin();
                Fake.Matched = false;
                sound.PushFrame(Info, Frame);
                Check(Metric(capture, DiagnosticMetric.SoundFramesQueued) == 1, "enqueue count");
                Check(Queued(sound) == 1, "capture modified queue policy");
                Advance(sound);
                Check(Metric(capture, DiagnosticMetric.SoundFramesConsumed) == 1, "consume count");
                Check(Fake.Matched && Queued(sound) == 0, "capture changed PCM");
                Check(Metric(capture, DiagnosticMetric.SoundUnderruns) == 0, "false underrun");
                Advance(sound);
                Check(Metric(capture, DiagnosticMetric.SoundUnderruns) == 1, "empty queue not counted");
                Check(Metric(capture, DiagnosticMetric.SoundWriteTicks) > 0, "native write timing absent");

                sound.IsSynchronized = true;
                sound.PushFrame(Info, Frame); // one queued frame does not wait
                Check(Metric(capture, DiagnosticMetric.SoundWaitTimeouts) == 0, "one-frame wait policy changed");
                sound.PushFrame(Info, Frame); // no fake wake: exactly one 40 ms timeout
                Check(Metric(capture, DiagnosticMetric.SoundWaitTimeouts) == 1, "wait timeout not counted");
                Check(Metric(capture, DiagnosticMetric.SoundWaitTicks) > 0, "sound wait timing absent");
                sound.IsSynchronized = false;
                sound.PushFrame(Info, Frame); sound.PushFrame(Info, Frame); sound.PushFrame(Info, Frame);
                Check(Queued(sound) == 4, "pool capacity changed");
                Check(Metric(capture, DiagnosticMetric.SoundPoolDrops) == 1, "pool drop not counted");
                while (Queued(sound) != 0) Advance(sound);

                Fake.WriteLead = 3 * 3528 + 1764;
                Fake.Matched = false;
                sound.PushFrame(Info, Frame);
                long consumed = Metric(capture, DiagnosticMetric.SoundFramesConsumed);
                long writes = Fake.Writes;
                Advance(sound);
                Check(Metric(capture, DiagnosticMetric.SoundUnsafeSkips) > 0, "unsafe skip absent");
                Check(Metric(capture, DiagnosticMetric.SoundFramesConsumed) == consumed && Queued(sound) == 1,
                    "unsafe guard consumed queued PCM");
                Check(Fake.Writes == writes && Fake.UnsafeWrites == 0, "unsafe guard wrote native PCM");
                var snapshot = capture.Snapshot();
                Check(snapshot.GaugeLast[(int)DiagnosticGauge.NativeLeadBytes] == Fake.WriteLead,
                    "native lead gauge incorrect");
                Check(snapshot.GaugeLast[(int)DiagnosticGauge.RingBytes] == 4 * 3528, "ring gauge incorrect");
                Fake.WriteLead = 882; Advance(sound);
                Check(Queued(sound) == 0 && Fake.Matched, "safe resume changed PCM");

                long timeouts = Metric(capture, DiagnosticMetric.SoundNotificationTimeouts);
                Check(SpinWait.SpinUntil(() => Metric(capture, DiagnosticMetric.SoundNotificationTimeouts) > timeouts,
                    1800), "notification timeout not counted");
                Check(SpinWait.SpinUntil(() => Sleeping(sound), 300), "notification timeout did not settle");
                Fake.Fault = "position"; Wake(sound);
                Check(SpinWait.SpinUntil(() => !sound.IsSyncSupported && Fake.Faults > 0, 1000),
                    "position failure not injected");
                Check(Metric(capture, DiagnosticMetric.SoundFailures) > 0, "failure not counted");
                sound.PushFrame(Info, Frame);
                Check(Metric(capture, DiagnosticMetric.SoundUnavailable) > 0, "unavailable drop absent");
                Fake.Fault = "";
                Check(SpinWait.SpinUntil(() => sound.IsSyncSupported &&
                    Metric(capture, DiagnosticMetric.SoundRecoveries) > 0, 2000), "recovery not counted");
                Check(Metric(capture, DiagnosticMetric.SoundNotifications) > 0, "notification count absent");
                Check(Metric(capture, DiagnosticMetric.MixerTicks) > 0, "mixer timing absent");
                Check(capture.Snapshot().GaugeLast[(int)DiagnosticGauge.SampleRate] == 44100, "sample rate gauge");
                AudioDiagnostics.End(capture);
                Check(AudioDiagnostics.Current == null, "capture did not detach");
                long endedQueued = Metric(capture, DiagnosticMetric.SoundFramesQueued);
                Fake.Matched = false;
                sound.PushFrame(Info, Frame); Advance(sound);
                Check(Fake.Matched, "PCM changed after capture ended");
                Check(Metric(capture, DiagnosticMetric.SoundFramesQueued) == endedQueued,
                    "off-state updated ended capture");
            }
            Check(Device.Created == Device.Disposed && Fake.Created == Fake.Disposed, "native boundary leaked");
            Check(Fake.BadSilence == 0 && Fake.UnsafeWrites == 0, "startup PCM or guard regressed");
            Console.WriteLine("PASS OutputCountersProbe: {0} assertions; exact fake-boundary PCM, off/on capture, queue/drop/underrun/wait/native safety/recovery counters", checks);
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally { if (capture != null) AudioDiagnostics.End(capture); Fake.Fault = ""; }
    }
}

