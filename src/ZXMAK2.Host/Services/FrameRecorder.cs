using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using ZXMAK2.Host.Interfaces;

namespace ZXMAK2.Host.Services
{
    /// <summary>
    /// Receives one original guest frame with its exact stereo sample block.
    /// No screen capture, wall clock, display cadence or Windows loopback.
    /// The two consumers own independent, bounded queues so that FFmpeg's
    /// demuxers can probe or read ahead without starving one another.
    /// </summary>
    public sealed class FrameRecorder : IMediaRecorder
    {
        private const int BitmapHeader = 54;
        private const int MaxVideoBytes = 80 * 1024 * 1024;
        private const int MaxPendingFrames = 100;
        private readonly object gate = new object();
        private readonly Queue<BufferSlot> images = new Queue<BufferSlot>();
        private readonly Queue<BufferSlot> audio = new Queue<BufferSlot>();
        private readonly Stack<BufferSlot> imagePool = new Stack<BufferSlot>();
        private readonly Stack<BufferSlot> audioPool = new Stack<BufferSlot>();
        private readonly Thread writer;
        private readonly string ffmpeg;
        private readonly string extension;
        private readonly int height;
        private readonly bool preferNvenc;
        private readonly bool video;
        private readonly string extraPath;
        private int rate, samples, initialWidth, initialHeight;
        private int videoBytes;
        private long frames;
        private long encoded;
        private volatile string encoder = "";
        private volatile string error;
        private volatile bool stopping;
        private volatile Process child;
        private readonly StringBuilder messages = new StringBuilder();

        private sealed class BufferSlot
        {
            public byte[] Bytes;
            public int Length;
        }

        public string OutputPath { get; private set; }
        public string Encoder { get { return encoder; } }
        public string Error { get { return error; } }
        public bool IsRecording { get { return !stopping; } }
        public long Frames { get { return Interlocked.Read(ref frames); } }

        public FrameRecorder(string ffmpegPath, string outputPath, int height,
            string extraAudio, bool preferNvenc)
        {
            ffmpeg = Path.GetFullPath(ffmpegPath);
            if (!File.Exists(ffmpeg)) throw new FileNotFoundException("FFmpeg was not found.", ffmpeg);
            OutputPath = Path.GetFullPath(outputPath);
            extension = Path.GetExtension(OutputPath).ToLowerInvariant();
            video = extension == ".mkv" || extension == ".mp4";
            if (!video && extension != ".flac" && extension != ".wav")
                throw new ArgumentException("Choose MKV, MP4, WAV or FLAC.");
            if (height != 0 && height != 720 && height != 1080)
                throw new ArgumentException("Choose original size, 720p or 1080p.");
            if (!String.IsNullOrEmpty(extraAudio))
            {
                string ext = extraAudio.TrimStart('.').ToLowerInvariant();
                if (!video || (ext != "wav" && ext != "flac"))
                    throw new ArgumentException("Choose WAV or FLAC as an extra audio file for a video.");
                extraPath = Path.ChangeExtension(OutputPath, ext);
                CheckNew(extraPath);
            }
            CheckNew(OutputPath);
            this.height = height;
            this.preferNvenc = preferNvenc;
            writer = new Thread(WriteSession) { Name = "ZXMAK2 recording", IsBackground = true };
            writer.Start();
        }

        private static void CheckNew(string path)
        {
            if (File.Exists(path) || Directory.Exists(path))
                throw new IOException("File already exists. Choose a new recording name.\n" + path);
            if (!Directory.Exists(Path.GetDirectoryName(path)))
                throw new DirectoryNotFoundException(Path.GetDirectoryName(path));
        }

        public void PushFrame(IFrameInfo info, IFrameVideo frame, IFrameSound sound)
        {
            if (info != null && !info.IsRefresh && sound != null) Push(frame, sound);
        }

        public void Push(IFrameVideo frame, IFrameSound sound)
        {
            if (stopping) return;
            try
            {
                lock (gate)
                {
                    if (stopping) return;
                    uint[] mix = sound.GetBuffer();
                    if (mix == null || mix.Length == 0 || sound.SampleRate <= 0)
                        throw new InvalidDataException("Missing stereo samples.");
                    if (frames == 0)
                    {
                        rate = sound.SampleRate;
                        samples = mix.Length;
                    }
                    if (mix.Length != samples || sound.SampleRate != rate)
                        throw new InvalidDataException("Audio format changed. Start a new recording.");
                    // Keep the 32-bit emulator bounded. If the disk or encoder
                    // cannot keep up, drain the complete prefix and notify the
                    // caller instead of skipping samples or blocking the VM.
                    if (audio.Count >= MaxPendingFrames || images.Count >= MaxPendingFrames)
                        throw Overload();
                    BufferSlot picture = video ? Snapshot(frame) : null;
                    BufferSlot block = Rent(audioPool, checked(samples * 4));
                    Buffer.BlockCopy(mix, 0, block.Bytes, 0, block.Length);
                    audio.Enqueue(block);
                    if (video)
                    {
                        images.Enqueue(picture);
                        videoBytes += picture.Bytes.Length;
                    }
                    Interlocked.Increment(ref frames);
                    Monitor.PulseAll(gate);
                }
            }
            catch (Exception ex) { Fail(ex.Message); }
        }

        private static Exception Overload()
        {
            return new IOException("Recording stopped before dropping frames. Try a lower resolution or a faster disk.");
        }

        private static BufferSlot Rent(Stack<BufferSlot> pool, int len)
        {
            var slot = pool.Count > 0 ? pool.Pop() : new BufferSlot();
            if (slot.Bytes == null || slot.Bytes.Length < len) slot.Bytes = new byte[len];
            slot.Length = len;
            return slot;
        }

        private static void StoreInt(byte[] bytes, int offset, int n)
        {
            bytes[offset] = (byte)n;
            bytes[offset + 1] = (byte)(n >> 8);
            bytes[offset + 2] = (byte)(n >> 16);
            bytes[offset + 3] = (byte)(n >> 24);
        }

        private BufferSlot Snapshot(IFrameVideo frame)
        {
            Rectangle active = frame.ActiveArea;
            Size size = frame.Size;
            if (active.IsEmpty) active = new Rectangle(Point.Empty, size);
            if (active.Width <= 0 || active.Height <= 0 || active.Left < 0 || active.Top < 0 ||
                active.Right > size.Width || active.Bottom > size.Height)
                throw new InvalidDataException("Invalid video area.");
            // Every current renderer publishes square pixels or double-height
            // scan lines. Expand lines losslessly before the single HD scale.
            int repeat = frame.Ratio == 2f ? 2 : 1;
            if (frame.Ratio != repeat) throw new InvalidDataException("Unsupported pixel aspect ratio.");
            int width = active.Width;
            int lines = checked(active.Height * repeat);
            if (frames == 0) { initialWidth = width; initialHeight = lines; }
            int stride = checked(width * 4);
            int length = checked(BitmapHeader + stride * lines);
            if (videoBytes + (long)length > MaxVideoBytes) throw Overload();
            var slot = Rent(imagePool, length);
            if (videoBytes + (long)slot.Bytes.Length > MaxVideoBytes) throw Overload();
            // The uncompressed top-down BMP header signals resolution changes
            // to image2pipe. The encoded frame canvas remains constant.
            byte[] dst = slot.Bytes;
            dst[0] = 66; dst[1] = 77;
            StoreInt(dst, 2, length);
            StoreInt(dst, 10, BitmapHeader);
            StoreInt(dst, 14, 40);
            StoreInt(dst, 18, width);
            StoreInt(dst, 22, -lines);
            dst[26] = 1; dst[28] = 32;
            StoreInt(dst, 34, length - BitmapHeader);
            int[] src = frame.Buffer;
            int srcOffset = checked((active.Top * size.Width + active.Left) * 4);
            if (repeat == 1 && width == size.Width)
            {
                Buffer.BlockCopy(src, srcOffset, dst, BitmapHeader, length - BitmapHeader);
                return slot;
            }
            int pos = BitmapHeader;
            for (int line = 0; line < active.Height; ++line, srcOffset += size.Width * 4)
                for (int i = 0; i < repeat; ++i, pos += stride)
                    Buffer.BlockCopy(src, srcOffset, dst, pos, stride);
            return slot;
        }

        private void Finish()
        {
            lock (gate)
            {
                stopping = true;
                Monitor.PulseAll(gate);
            }
        }

        private void Fail(string message)
        {
            lock (gate)
            {
                if (error == null) error = message;
                stopping = true;
                Monitor.PulseAll(gate);
            }
        }

        private void Pump(Stream pipe, bool picture)
        {
            Queue<BufferSlot> queue = picture ? images : audio;
            Stack<BufferSlot> pool = picture ? imagePool : audioPool;
            for (;;)
            {
                BufferSlot slot;
                lock (gate)
                {
                    while (queue.Count == 0 && !stopping) Monitor.Wait(gate);
                    if (queue.Count == 0) break;
                    slot = queue.Dequeue();
                    if (picture) videoBytes -= slot.Bytes.Length;
                }
                pipe.Write(slot.Bytes, 0, slot.Length);
                lock (gate)
                {
                    // Limit retention after short bursts in heavy VDAC modes.
                    if (pool.Count < 3) pool.Push(slot);
                }
            }
        }

        public void Stop()
        {
            Finish();
            if (writer.Join(30000)) return;
            Fail("FFmpeg did not finish in time. The recording may be incomplete.");
            Kill(child);
            writer.Join(3000);
        }

        public void Dispose() { Stop(); }

        private static void Kill(Process process)
        {
            if (process == null) return;
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        private ProcessStartInfo Command(string args)
        {
            return new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = "-nostdin -hide_banner -loglevel error " + args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                WorkingDirectory = Path.GetDirectoryName(ffmpeg)
            };
        }

        private string VideoCodec(int width, int lines)
        {
            if (extension == ".mkv")
            {
                encoder = "FFV1 + FLAC";
                return "-c:v ffv1 -level 3 -slices 16 -slicecrc 1 -pix_fmt bgr0 -threads:v 6";
            }
            string[] candidates = {
                "h264_nvenc -preset p4 -rc vbr -cq 16 -b:v 0 -bf 0",
                "libx264 -preset veryfast -crf 16 -threads:v 4",
                "libopenh264 -b:v " + (lines > 720 ? "20M" : "10M") +
                    " -profile:v high -allow_skip_frames 0 -threads:v 4"
            };
            // Enumerating encoders alone cannot detect an absent GPU, an
            // incompatible driver, an unavailable session or a missing DLL.
            for (int i = preferNvenc ? 0 : 1; i < candidates.Length; ++i)
            {
                string args = "-c:v " + candidates[i] + " -pix_fmt yuv420p";
                string input = "-f lavfi -i color=black:s=" + width + "x" + lines + ":r=50 -frames:v 1 ";
                using (var test = new Process { StartInfo = Command(input + args + " -f null -") })
                {
                    if (!test.Start()) continue;
                    test.BeginErrorReadLine();
                    test.BeginOutputReadLine();
                    if (!test.WaitForExit(5000)) { Kill(test); continue; }
                    if (test.ExitCode != 0) continue;
                }
                encoder = candidates[i].Split(' ')[0] + " + AAC";
                return args;
            }
            throw new InvalidOperationException("No available H.264 encoder. Choose MKV or check FFmpeg.");
        }

        private static string AudioArgs(string path)
        {
            string codec = String.Equals(Path.GetExtension(path), ".wav", StringComparison.OrdinalIgnoreCase)
                ? "-c:a pcm_s16le -rf64 auto" : "-c:a flac -compression_level 3";
            return codec + " " + Quote(path);
        }

        private static string Quote(string value)
        {
            if (value.IndexOf('"') >= 0) throw new ArgumentException("Invalid filename.");
            return "\"" + value + "\"";
        }

        private string Arguments(string pipe)
        {
            string args = "-n -xerror -nostats -progress pipe:1 -filter_threads 4 ";
            string pcm = "-f s16le -ar " + rate + " -ac 2 -probesize 32 -analyzeduration 1 ";
            if (!video)
            {
                encoder = extension.Substring(1).ToUpperInvariant();
                return args + pcm + "-i pipe:0 -map 0:a:0 " + AudioArgs(OutputPath);
            }
            int width = height == 0 ? (initialWidth + 1) & ~1 : height * 16 / 9;
            int lines = height == 0 ? (initialHeight + 1) & ~1 : height;
            string box = width + ":" + lines;
            string codec = VideoCodec(width, lines);
            // Exact input times are i*samples/rate. The mixer uses a fixed
            // number of stereo pairs per frame. Never resample audio to catch
            // up to wall-clock time, a pause, or a repeated host repaint.
            args += "-thread_queue_size 128 " + pcm + "-seekable 0 -i " + Quote(pipe) +
                " -thread_queue_size 4 -f image2pipe -c:v bmp -threads:v 1 -probesize 32 -analyzeduration 1" +
                " -framerate " + rate + "/" + samples + " -i pipe:0 -map 1:v:0 -map 0:a:0" +
                " -vf scale=" + box + ":force_original_aspect_ratio=decrease:force_divisible_by=2" +
                ":flags=lanczos+accurate_rnd,setsar=1,pad=" + box + ":(ow-iw)/2:(oh-ih)/2" +
                " -fps_mode passthrough " + codec +
                (extension == ".mp4" ? " -c:a aac -b:a 320k" : " -c:a flac -compression_level 3") +
                " " + Quote(OutputPath);
            if (extraPath != null) args += " -map 0:a:0 " + AudioArgs(extraPath);
            return args;
        }

        private void OnProgress(object sender, DataReceivedEventArgs e)
        {
            long count;
            if (e.Data != null && e.Data.StartsWith("frame=", StringComparison.Ordinal) &&
                long.TryParse(e.Data.Substring(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out count))
                Interlocked.Exchange(ref encoded, count);
        }

        private void OnMessage(object sender, DataReceivedEventArgs e)
        {
            if (!String.IsNullOrEmpty(e.Data))
                lock (messages)
                    if (messages.Length < 1000) messages.AppendLine(e.Data);
        }

        private void SendAudio(NamedPipeServerStream server, Process proc)
        {
            try
            {
                using (server)
                {
                    // Do not dispose IAsyncResult.AsyncWaitHandle when FFmpeg
                    // fails before connecting. The .NET Framework completion
                    // callback may still be about to signal that native handle.
                    using (var connected = new ManualResetEvent(false))
                    {
                        Exception connectError = null;
                        server.BeginWaitForConnection(delegate(IAsyncResult result)
                        {
                            try { server.EndWaitForConnection(result); }
                            catch (Exception ex) { connectError = ex; }
                            try { connected.Set(); } catch (ObjectDisposedException) { }
                        }, null);
                        if (WaitHandle.WaitAny(new WaitHandle[] { connected, procExited }, 10000) != 0)
                            throw new IOException("FFmpeg did not open the audio pipe.");
                        if (connectError != null)
                            throw new IOException("Could not connect the audio pipe.", connectError);
                    }
                    Pump(server, false);
                }
            }
            catch (Exception ex)
            {
                Fail("Audio recording failed. " + ex.Message);
                Kill(proc);
            }
        }

        private ManualResetEvent procExited;
        private void WriteSession()
        {
            try
            {
                lock (gate)
                {
                    while (frames == 0 && !stopping) Monitor.Wait(gate);
                    if (frames == 0)
                    {
                        Fail("No frames recorded. Start the machine and try again.");
                        return;
                    }
                }
                string id = "ZXMAK2-" + Guid.NewGuid().ToString("N");
                string args = Arguments(@"\\.\pipe\" + id);
                using (procExited = new ManualResetEvent(false))
                using (var proc = new Process { StartInfo = Command(args), EnableRaisingEvents = true })
                using (var server = !video ? null : new NamedPipeServerStream(id, PipeDirection.Out,
                    1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 262144))
                {
                    proc.OutputDataReceived += OnProgress;
                    proc.ErrorDataReceived += OnMessage;
                    proc.Exited += delegate
                    {
                        try { procExited.Set(); } catch (ObjectDisposedException) { }
                        if (!stopping) Fail("FFmpeg exited before recording finished.");
                    };
                    if (!proc.Start()) throw new IOException("FFmpeg failed to start.");
                    child = proc;
                    Thread audioThread = null;
                    try
                    {
                        proc.BeginOutputReadLine();
                        proc.BeginErrorReadLine();
                        if (video)
                        {
                            audioThread = new Thread(delegate() { SendAudio(server, proc); })
                                { IsBackground = true, Name = "ZXMAK2 recording audio" };
                            audioThread.Start();
                        }
                        using (Stream input = proc.StandardInput.BaseStream)
                            Pump(input, video);
                        if (!proc.WaitForExit(20000))
                            throw new IOException("FFmpeg did not finish writing the file.");
                        proc.WaitForExit(); // drain final frame count and diagnostics
                        if (proc.ExitCode != 0) throw new IOException("FFmpeg failed, exit code " + proc.ExitCode + ".");
                        if (video && Interlocked.Read(ref encoded) != Frames)
                            throw new IOException("Incomplete video. Expected " + Frames + " frames, encoded " + encoded + ".");
                        if (!File.Exists(OutputPath) || new FileInfo(OutputPath).Length == 0 ||
                            (extraPath != null && (!File.Exists(extraPath) || new FileInfo(extraPath).Length == 0)))
                            throw new IOException("Missing or empty recording.");
                    }
                    finally
                    {
                        Kill(proc);
                        procExited.Set();
                        if (audioThread != null && audioThread.IsAlive) audioThread.Join(3000);
                        child = null;
                    }
                }
            }
            catch (Exception ex) { Fail(ex.Message); }
            finally
            {
                Finish();
                lock (gate)
                {
                    images.Clear();
                    audio.Clear();
                    imagePool.Clear();
                    audioPool.Clear();
                    lock (messages)
                        if (error != null && messages.Length != 0)
                            error += "\n" + messages.ToString().Trim();
                }
            }
        }
    }
}
