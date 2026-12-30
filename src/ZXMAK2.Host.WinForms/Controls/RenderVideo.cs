using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Diagnostics;
using ZXMAK2.Host.Services;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Host.Presentation.Interfaces;
using ZXMAK2.Host.WinForms.Mdx;
using ZXMAK2.Host.WinForms.Mdx.Renderers;
using ZXMAK2.Host.WinForms.Tools;

namespace ZXMAK2.Host.WinForms.Controls
{
    public class RenderVideo : Control, IHostVideo
    {
        private readonly IAllocatorPresenter _allocator;
        private readonly VideoRenderer _videoLayer;
        private readonly OsdRenderer _osdLayer;
        private readonly IconRenderer _iconLayer;
        private readonly FrameResampler _frameResampler = new FrameResampler(50);
        private readonly AutoResetEvent _frameEvent = new AutoResetEvent(false);
        private readonly AutoResetEvent _cancelEvent = new AutoResetEvent(false);
        private readonly WaitHandle[] _videoWait;
        private volatile int _presentRate;
        private volatile int _timelyScans;
        private long _lastPresent;
        private long _fallbackDue;
        private long _nextVideoTick;
        private Bitmap _slowSurface;
        private Rectangle _slowActiveArea;
        private float _slowFrameRatio = 1F;

        #region .ctor

        public RenderVideo()
        {
            SetStyle(
                ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint, 
                true);

            var allocator = new AllocatorPresenter();
            _allocator = allocator;
            _videoLayer = new VideoRenderer(allocator);
            _osdLayer = new OsdRenderer(allocator);
            _iconLayer = new IconRenderer(allocator);
            _videoLayer.IsVisible = true;

            _allocator.Register(_videoLayer);
            _allocator.Register(_osdLayer);
            _allocator.Register(_iconLayer);

            _allocator.PresentCompleted += AllocatorPresenter_OnPresentCompleted;

            _videoWait = new WaitHandle[] { _cancelEvent, _frameEvent };
            IsSyncSupported = true;
            VideoFilter = VideoFilter.None;
            ScaleMode = ScaleMode.FixedPixelSize;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _allocator.Dispose();
                _frameEvent.Dispose();
                _cancelEvent.Dispose();
                lock (_slowRenderSync)
                {
                    if (_slowSurface != null) _slowSurface.Dispose();
                    _slowSurface = null;
                }
            }
            base.Dispose(disposing);
        }

        #endregion .ctor


        #region Properties

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool MimicTv
        {
            get { return _videoLayer.MimicTv; }
            set { _videoLayer.MimicTv = value; }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool PixelScaling
        {
            get { return _videoLayer.PixelScalingEnabled; }
            set { _videoLayer.PixelScalingEnabled = value; Invalidate(); }
        }

        internal string ScalingStatus
        {
            get
            {
                if (!PixelScaling) return "Off";
                return _allocator.IsRendering ? _videoLayer.ScalingStatus : "Lite - GDI";
            }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool AntiAlias
        {
            get { return _videoLayer.AntiAlias; }
            set { _videoLayer.AntiAlias = value; }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public ScaleMode ScaleMode
        {
            get { return _videoLayer.ScaleMode; }
            set { _videoLayer.ScaleMode = value; }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool NoBorder
        {
            get { return _videoLayer.NoBorder; }
            set { _videoLayer.NoBorder = value; Invalidate(); }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public VideoFilter VideoFilter
        {
            get { return _videoLayer.VideoFilter; }
            set { _videoLayer.VideoFilter = value; }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool DebugInfo
        {
            get { return _osdLayer.IsVisible; }
            set { _osdLayer.IsVisible = value; }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool DisplayIcon 
        {
            get { return _iconLayer.IsVisible; }
            set { _iconLayer.IsVisible = value; }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool IsSyncSupported { get; private set; }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Size FrameSize
        {
            get { return _osdLayer.FrameSize; }
            private set { _osdLayer.FrameSize = value; }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool IsRunning
        {
            get { return _osdLayer.IsRunning; }
            set { _osdLayer.IsRunning = value; }
        }

        public void InitWnd()
        {
            try
            {
                _allocator.Attach(Handle);
            }
            catch (Exception ex)    // process error on Mono
            {
                Logger.Error(ex);
            }
        }

        public void FreeWnd()
        {
            _allocator.Dispose();
        }

        #endregion Properties


        #region IHostVideo

        public bool IsSynchronized { get; set; }

        public void CancelWait()
        {
            _cancelEvent.Set();
        }

        public void PushFrame(IFrameInfo info, IFrameVideo frame)
        {
            if (frame == null)
            {
                throw new ArgumentNullException("frame");
            }
            if (!IsSynchronized) _fallbackDue = _nextVideoTick = 0;
            else if (!info.IsRefresh && !WaitForVideo()) return;
            _osdLayer.FrameStartTact = info.StartTact;
            _osdLayer.SampleRate = info.SampleRate;
            var diagnosticInfo = info as IFrameDiagnosticInfo;
            _osdLayer.DiagnosticText = diagnosticInfo == null ? string.Empty : diagnosticInfo.DiagnosticText;
            if (!info.IsRefresh)
            {
                _osdLayer.UpdateFrame(info.UpdateTime);
            }
            FrameSize = new Size(
                frame.Size.Width,
                (int)(frame.Size.Height * frame.Ratio + 0.5F));
            var standard = info as ZXMAK2.Host.Entities.FrameInfo;
            // Do not replay old images after a pause or display outage.
            if (info.IsRefresh || _fallbackDue != 0) _videoLayer.Refresh(frame);
            else _videoLayer.UpdateClocked(frame, standard != null && standard.SoundSynchronized);
            _iconLayer.Update(info.Icons);
            
            // slow GDI rendering...
            if (!_allocator.IsRendering)
            {
                UpdateGdi(frame);
            }
        }

        private readonly object _slowRenderSync = new object();

        private void UpdateGdi(IFrameVideo frame)
        {
            lock (_slowRenderSync)
            {
                _slowActiveArea = frame.ActiveArea;
                _slowFrameRatio = frame.Ratio;
                if (_slowSurface == null || _slowSurface.Size != frame.Size)
                {
                    if (_slowSurface != null)
                    {
                        _slowSurface.Dispose();
                        _slowSurface = null;
                    }
                    _slowSurface = new Bitmap(frame.Size.Width, frame.Size.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                }
                //var im = new Bitmap(columns, rows, stride,
                //                            PixelFormat.Format8bppIndexed,
                //                            Marshal.UnsafeAddrOfPinnedArrayElement(newbytes, 0));
                var data = _slowSurface.LockBits(
                    new Rectangle(0, 0, frame.Size.Width, frame.Size.Height),
                    System.Drawing.Imaging.ImageLockMode.WriteOnly,
                    System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                try
                {
                    unsafe
                    {
                        var stride = data.Stride;
                        int* pDst = (int*)data.Scan0;
                        fixed (int* pSrc = frame.Buffer)
                        {
                            for (var y = 0; y < frame.Size.Height; y++)
                            {
                                var offsetSrc = y * frame.Size.Width;
                                var offsetDst = y * frame.Size.Width;
                                for (var x = 0; x < frame.Size.Width; x++)
                                {
                                    pDst[offsetDst + x] = pSrc[offsetSrc + x];
                                }
                            }
                        }
                    }
                }
                finally
                {
                    _slowSurface.UnlockBits(data);
                }
            }
            Invalidate();
        }

        private void RenderGdi(Graphics g, Rectangle rect)
        {
            lock (_slowRenderSync)
            {
                if (_slowSurface != null)
                {
                    
                    var sourceRect = NoBorder ? _slowActiveArea : new Rectangle(Point.Empty, _slowSurface.Size);
                    var sourceSize = new SizeF(sourceRect.Width, sourceRect.Height * _slowFrameRatio);
                    var drawRect = Rectangle.Round(ScaleHelper.GetVideoRect(ScaleMode, rect.Size, sourceSize, PixelScaling));
                    drawRect = new Rectangle(
                        drawRect.Left + rect.Left, 
                        drawRect.Top + rect.Top, 
                        drawRect.Width, 
                        drawRect.Height);
                    bool linear = AntiAlias;
                    if (PixelScaling)
                    {
                        linear = Mdx.Renderers.PixelScaling.Variant(sourceRect.Width, sourceRect.Height, drawRect) >= 0;
                        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    }
                    g.InterpolationMode = linear ? System.Drawing.Drawing2D.InterpolationMode.Bilinear :
                        System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                    g.DrawImage(_slowSurface, drawRect, sourceRect, GraphicsUnit.Pixel);
                    
                    using (var region = new Region(rect))
                    {
                        region.Exclude(drawRect);
                        g.FillRegion(Brushes.Black, region);
                    }
                }
            }
        }

        #endregion IHostVideo

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_allocator.IsRendering)
            {
                return;
            }
            var padding = 5;
            var textHeight = 0;
            using (var font = new System.Drawing.Font(Font.FontFamily, 10))
            {
                var iconWidth = SystemIcons.Warning.Width;
                var iconHeight = SystemIcons.Warning.Height;
                var width = ClientSize.Width - (padding + iconWidth + padding);
                var height = ClientSize.Height - (padding + padding);
                width = width < padding ? padding : width;
                height = height < padding ? padding : height;
                var text = _allocator.ErrorMessage ?? "Loading...";
                var size = e.Graphics.MeasureString(
                    text,
                    font,
                    width);
                textHeight = (int)(size.Height + 0.5F);
                textHeight = textHeight < iconHeight ? iconHeight : textHeight;
                textHeight += padding * 2;
                var fillRect = new Rectangle(0, 0, ClientSize.Width, textHeight);
                var textRect = new Rectangle(
                    padding + iconWidth + padding,
                    padding, 
                    width, 
                    textHeight);
                e.Graphics.FillRectangle(Brushes.Black, fillRect);
                e.Graphics.DrawIconUnstretched(SystemIcons.Warning, new Rectangle(padding, padding, iconWidth, iconHeight));
                e.Graphics.DrawString(
                    text,
                    font,
                    Brushes.White,
                    textRect);
            }
            var spaceRect = new Rectangle(new Point(0, textHeight), new Size(ClientSize.Width, ClientSize.Height-textHeight));
            if (spaceRect.Width > 0 && spaceRect.Height > 0) RenderGdi(e.Graphics, spaceRect);
        }

        private static int MillisecondsUntil(long deadline)
        {
            long ticks = deadline - Stopwatch.GetTimestamp();
            return ticks <= 0 ? 0 : (int)((ticks * 1000 + Stopwatch.Frequency - 1) / Stopwatch.Frequency);
        }

        // Video sync only. A minimized window or a lost D3D device can stop
        // Present callbacks completely. Never wait indefinitely for a scan.
        private bool WaitForVideo()
        {
            long period = Stopwatch.Frequency / 50;
            var diagnostic = AudioDiagnostics.Current;
            if (_fallbackDue != 0 && _timelyScans < 3)
            {
                if (_cancelEvent.WaitOne(MillisecondsUntil(_fallbackDue))) return false;
                long now = Stopwatch.GetTimestamp();
                // Account for guest work, but never replay a long pause.
                _fallbackDue = (now - _fallbackDue >= period ? now : _fallbackDue) + period;
            }
            else
            {
                _fallbackDue = 0;
                long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 20;
                do
                {
                    // Cancellation wins even if a stale presentation is pending.
                    int result = WaitHandle.WaitAny(_videoWait, MillisecondsUntil(deadline));
                    if (result == 0) return false;
                    if (result == WaitHandle.WaitTimeout) break;
                    int rate = _presentRate;
                    if (rate > 0)
                    {
                        // Only the consumer of the event touches resampler state.
                        _frameResampler.SourceRate = rate;
                        if (!_frameResampler.Next()) continue;
                        // Present may run faster than the advertised refresh
                        // rate. Keep a one-frame jitter allowance, with no
                        // credit accumulated while paused or off screen.
                        long now = Stopwatch.GetTimestamp();
                        if (_nextVideoTick - now > period) continue;
                        if (now - _nextVideoTick >= period) _nextVideoTick = now;
                        _nextVideoTick += period;
                        return true;
                    }
                } while (Stopwatch.GetTimestamp() < deadline);

                _timelyScans = 0;
                _nextVideoTick = 0;
                _fallbackDue = Stopwatch.GetTimestamp() + period;
                if (diagnostic != null) diagnostic.Add(DiagnosticMetric.VideoSyncTimeouts);
            }
            if (diagnostic != null) diagnostic.Add(DiagnosticMetric.VideoFallbackFrames);
            return true;
        }

        private void AllocatorPresenter_OnPresentCompleted(object sender, EventArgs e)
        {
            _osdLayer.UpdatePresent();
            bool changed = _videoLayer.CompletePresent();
            int hz = _allocator.RefreshRate;
            long now = Stopwatch.GetTimestamp();
            long gap = now - _lastPresent;
            if (_lastPresent == 0 || hz != _presentRate || hz <= 0 || gap > Stopwatch.Frequency * 3 / (2L * hz))
                _timelyScans = 0;
            else if (_timelyScans < 3)
                ++_timelyScans;
            _presentRate = hz;
            _frameEvent.Set();
            var diagnostic = AudioDiagnostics.Current;
            if (diagnostic != null) diagnostic.RecordPresentation(now, hz, changed);
            _lastPresent = now;
        }
    }
}
