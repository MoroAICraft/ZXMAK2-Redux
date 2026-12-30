/* 
 *  Copyright 2008, 2015 Alex Makeev
 * 
 *  This file is part of ZXMAK2 (ZX Spectrum virtual machine).
 *
 *  ZXMAK2 is free software: you can redistribute it and/or modify
 *  it under the terms of the GNU General Public License as published by
 *  the Free Software Foundation, either version 3 of the License, or
 *  (at your option) any later version.
 *
 *  ZXMAK2 is distributed in the hope that it will be useful,
 *  but WITHOUT ANY WARRANTY; without even the implied warranty of
 *  MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 *  GNU General Public License for more details.
 *
 *  You should have received a copy of the GNU General Public License
 *  along with ZXMAK2.  If not, see <http://www.gnu.org/licenses/>.
 *
 */
using System;
using System.Linq;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Drawing;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Services;
using ZXMAK2.Host.WinForms.Controls;
using ZXMAK2.Host.WinForms.Tools;
using ZXMAK2.Host.Presentation.Interfaces;
using ZXMAK2.DirectX;
using ZXMAK2.DirectX.Direct3D;
using ZXMAK2.DirectX.Vectors;


namespace ZXMAK2.Host.WinForms.Mdx.Renderers
{
    public class VideoRenderer : RendererBase
    {
        #region Constants

        private const byte MimicTvRatio = 4;      // mask size 1/x of pixel
        private const byte MimicTvAlpha = 0x90;   // mask alpha

        #endregion Constants


        #region Fields

        private readonly ConcurrentQueue<IFrameVideo> _showQueue = new ConcurrentQueue<IFrameVideo>();
        private readonly ConcurrentQueue<IFrameVideo> _updateQueue = new ConcurrentQueue<IFrameVideo>();
        private IFrameVideo _lastVideoData;
        private int[] _lastBuffer = new int[0];    // noflick
        private Size _historySize;
        private Rectangle _historyArea;
        private float _historyRatio;
        private bool _newImage;


        private Size _frameSize;
        private SizeF _frameSizeNormalized;
        private bool _uploadPending;
        private sealed class BufferedFrame : FrameVideo
        {
            public long Arrived;
            public BufferedFrame() : base(1, 1, 1) { }
            public BufferedFrame(IFrameVideo frame)
                : base(frame.Size, frame.Ratio, frame.ActiveArea) { }
        }

        private int _scans;
        private long _lastUpload;
        private int _lastRefresh;
        private long _lateAt, _alignUntil;

        private readonly PixelScaling _scaling = new PixelScaling();
        private int _textureEdge;
        private D3DXSprite _sprite;
        private D3DXSprite _spriteTv;
        private Direct3DTexture9 _texture0;
        private Direct3DTexture9 _textureMaskTv;

        #endregion Fields


        #region .ctor

        public VideoRenderer(AllocatorPresenter allocator)
            : base(allocator)
        {
            for (int i = 0; i < 3; i++)
                _updateQueue.Enqueue(new BufferedFrame());
        }

        #endregion .ctor


        #region RenderBase

        protected override void LoadSynchronized()
        {
            base.LoadSynchronized();
            _sprite = D3DX9.CreateSprite(Allocator.Device);
            _spriteTv = D3DX9.CreateSprite(Allocator.Device);
        }

        protected override void UnloadSynchronized()
        {
            base.UnloadSynchronized();
            _scaling.Dispose();
            if (_texture0 != null)
            {
                _texture0.Dispose();
                _texture0 = null;
            }
            if (_textureMaskTv != null)
            {
                _textureMaskTv.Dispose();
                _textureMaskTv = null;
            }
            if (_sprite != null)
            {
                _sprite.Dispose();
                _sprite = null;
            }
            if (_spriteTv != null)
            {
                _spriteTv.Dispose();
                _spriteTv = null;
            }
        }

        protected override void RenderSynchronized(int width, int height)
        {
            base.RenderSynchronized(width, height);
            IFrameVideo videoData;
            if (TakeNext(out videoData))
            {
                long now = Stopwatch.GetTimestamp();
                int hz = Allocator.RefreshRate;
                ObserveTiming(videoData as BufferedFrame, hz, now);
                _scans = 1;
                _lastRefresh = hz;
                _lastUpload = now;
                if (_lastVideoData != null)
                {
                    _updateQueue.Enqueue(_lastVideoData);
                }
                _lastVideoData = videoData;
                _newImage = true;
                _uploadPending = true;
            }
            videoData = _lastVideoData;
            if (videoData == null)
            {
                return;
            }
            if (_frameSize != videoData.Size || _texture0 == null)
            {
                _uploadPending = true;
                UpdateTextureSize(videoData.Size);
            }
            var sourceRect = NoBorder ? videoData.ActiveArea : new Rectangle(Point.Empty, _frameSize);
            _frameSizeNormalized = new SizeF(sourceRect.Width, sourceRect.Height * videoData.Ratio);
            // Present may run faster than the emulated machine. A managed
            // texture retains its contents until replaced or recreated.
            // Keep drawing sprites and overlays on every presentation.
            if (_uploadPending)
            {
                UpdateTextureData(videoData);
                _uploadPending = false;
            }

            var size = new Size(width, height);
            var dstRect = ScaleHelper.GetVideoRect(ScaleMode, size, _frameSizeNormalized, PixelScalingEnabled);
            RenderSprite(_sprite, _texture0, sourceRect, dstRect, AntiAlias);
            if (MimicTv)
            {
                var tvSourceRect = new Rectangle(
                    sourceRect.Left,
                    sourceRect.Top * MimicTvRatio,
                    sourceRect.Width,
                    sourceRect.Height * MimicTvRatio);
                RenderSprite(_spriteTv, _textureMaskTv, tvSourceRect, dstRect, true);
            }
        }

        #endregion RenderBase


        #region Public

        internal volatile bool PixelScalingEnabled;
        internal string ScalingStatus { get { return _scaling.State; } }
        public bool AntiAlias { get; set; }
        public bool MimicTv { get; set; }
        public ScaleMode ScaleMode { get; set; }
        public bool NoBorder { get; set; }
        public VideoFilter VideoFilter { get; set; }

        public void Update(IFrameVideo videoData)
        {
            UpdateClocked(videoData, false);
        }

        // Called on the presentation thread, after a successful D3D Present.
        internal bool CompletePresent()
        {
            if (PixelScalingEnabled) _scaling.Presented(Stopwatch.GetTimestamp(), Allocator.RefreshRate);
            bool changed = _newImage;
            _newImage = false;
            return changed;
        }

        private bool TakeNext(out IFrameVideo next)
        {
            // Protect RepeatScan's peek from reuse of that pending buffer.
            // Neither texture upload nor Present is inside this critical section.
            lock (_showQueue)
            {
                next = null;
                return !RepeatScan() && _showQueue.TryDequeue(out next);
            }
        }

        internal void UpdateClocked(IFrameVideo videoData, bool soundSync)
        {
            Enqueue(videoData, soundSync, false);
        }

        internal void Refresh(IFrameVideo videoData)
        {
            Enqueue(videoData, false, true);
        }

        private IFrameVideo ReserveBuffer(bool replaceOldest, bool refresh)
        {
            IFrameVideo buffer;
            if (!refresh && _updateQueue.TryDequeue(out buffer)) return buffer;
            buffer = null;
            if (refresh || replaceOldest)
            {
                lock (_showQueue)
                {
                    if (refresh)
                    {
                        // This may be the only frame sent while paused.
                        while (_showQueue.TryDequeue(out buffer)) _updateQueue.Enqueue(buffer);
                    }
                    if (_updateQueue.TryDequeue(out buffer)) return buffer;
                    // Reuse only an unpresented frame. The consumer owns the
                    // displayed image until it hands it back to _updateQueue.
                    _showQueue.TryDequeue(out buffer);
                }
            }
            var diagnostic = AudioDiagnostics.Current;
            if (diagnostic != null) diagnostic.Add(DiagnosticMetric.VideoQueueDrops);
            return buffer;
        }

        private void Enqueue(IFrameVideo videoData, bool soundSync, bool refresh)
        {
            var source = videoData as FrameVideo;
            int rate = soundSync && source != null ? source.CadenceHz : 0;
            var clone = ReserveBuffer(rate > 0, refresh);
            if (clone == null) return;
            var buffered = clone as BufferedFrame;
            if (buffered == null || clone.Size != videoData.Size ||
                clone.Ratio != videoData.Ratio ||
                clone.ActiveArea != videoData.ActiveArea)
            {
                clone = buffered = new BufferedFrame(videoData);
            }
            if (VideoFilter == VideoFilter.NoFlick)
            {
                // A resolution change (for example VDAC4 FT -> Evo) also
                // changes the scanline pitch. Start a new history at full gain.
                if (_historySize != videoData.Size || _historyArea != videoData.ActiveArea ||
                    _historyRatio != videoData.Ratio)
                {
                    if (_lastBuffer.Length < clone.Buffer.Length)
                        _lastBuffer = new int[clone.Buffer.Length];
                    Array.Copy(videoData.Buffer, _lastBuffer, clone.Buffer.Length);
                    _historySize = videoData.Size;
                    _historyArea = videoData.ActiveArea;
                    _historyRatio = videoData.Ratio;
                }
                FilterNoFlick(videoData.Buffer, clone.Buffer);
            }
            else
            {
                _historySize = Size.Empty;
                Array.Copy(videoData.Buffer, clone.Buffer, clone.Buffer.Length);
            }
            buffered.CadenceHz = rate;
            if (buffered.CadenceHz > 0) buffered.Arrived = Stopwatch.GetTimestamp();
            _showQueue.Enqueue(clone);
        }

        // An isolated late wakeup must not change the phase of a smooth
        // stream. Observe timing on the consumer only. Two late arrivals or
        // deliveries in a quarter second enable brief scan alignment.
        private void ObserveTiming(BufferedFrame frame, int hz, long now)
        {
            var previous = _lastVideoData as BufferedFrame;
            int rate = frame == null ? 0 : frame.CadenceHz;
            if (rate <= 0 || hz != _lastRefresh || hz / rate < 2 || hz % rate != 0 ||
                previous == null || previous.CadenceHz != rate || _texture0 == null ||
                frame.Size != previous.Size || frame.Ratio != previous.Ratio ||
                frame.ActiveArea != previous.ActiveArea)
            {
                _lateAt = _alignUntil = 0;
                return;
            }

            long period = Stopwatch.Frequency / rate;
            long gap = Math.Max(frame.Arrived - previous.Arrived, now - _lastUpload);
            if (gap > 2 * period)
            {
                _lateAt = _alignUntil = 0;
                return;
            }
            if (gap <= period + Stopwatch.Frequency / (2L * hz)) return;
            long window = Stopwatch.Frequency / 4;
            if (_lateAt != 0 && now - _lateAt <= window) _alignUntil = now + window;
            _lateAt = now;
        }

        // At e.g. 100 Hz, a frame arriving just before a scan instead of
        // just after it can create a 1/3 pattern. Reuse the current texture
        // for its remaining scan(s) only while audio sets the guest clock.
        // Never block the producer, skip a FIFO entry or hold up a backlog.
        private bool RepeatScan()
        {
            var current = _lastVideoData as FrameVideo;
            int rate = current == null ? 0 : current.CadenceHz;
            int hz = Allocator.RefreshRate;
            if (_alignUntil == 0 || rate <= 0 || _texture0 == null || hz != _lastRefresh ||
                hz / rate < 2 || hz % rate != 0 || _scans >= hz / rate) return false;
            ++_scans;
            IFrameVideo next;
            if (!_showQueue.TryPeek(out next) || _updateQueue.IsEmpty) return false;
            var buffered = next as BufferedFrame;
            if (buffered == null || buffered.CadenceHz != rate || buffered.Size != current.Size ||
                buffered.ActiveArea != current.ActiveArea || buffered.Ratio != current.Ratio) return false;
            // Only wait if the new frame is less than one scan old. A delayed
            // Present must not shift all subsequent frames back by a scan.
            long now = Stopwatch.GetTimestamp();
            long halfScan = Stopwatch.Frequency / (2L * hz);
            return now < _alignUntil && now - buffered.Arrived < 2 * halfScan &&
                now - _lastUpload < Stopwatch.Frequency / rate - halfScan;
        }

        #endregion Public


        #region Private

        private void RenderSprite(
            D3DXSprite sprite,
            Direct3DTexture9 texture,
            Rectangle srcRect,
            RectangleF dstRect, 
            bool antiAlias)
        {
            sprite.Begin(D3DXSPRITEFLAG.NONE);
            try
            {
                if (sprite == _sprite)
                {
                    if (PixelScalingEnabled)
                    {
                        antiAlias = _scaling.Apply(Allocator.Device, _textureEdge, srcRect, dstRect);
                        if (antiAlias)
                        {
                            const int linear = (int)D3DTEXTUREFILTERTYPE.D3DTEXF_LINEAR;
                            Allocator.Device.SetSamplerState(0, D3DSAMPLERSTATETYPE.D3DSAMP_MINFILTER, linear);
                            Allocator.Device.SetSamplerState(0, D3DSAMPLERSTATETYPE.D3DSAMP_MAGFILTER, linear);
                        }
                    }
                    else _scaling.Disable();
                }
                if (!antiAlias)
                {
                    Allocator.Device.SetSamplerState(0, D3DSAMPLERSTATETYPE.D3DSAMP_MINFILTER, (int)D3DTEXTUREFILTERTYPE.D3DTEXF_POINT);
                    Allocator.Device.SetSamplerState(0, D3DSAMPLERSTATETYPE.D3DSAMP_MAGFILTER, (int)D3DTEXTUREFILTERTYPE.D3DTEXF_POINT);
                    Allocator.Device.SetSamplerState(0, D3DSAMPLERSTATETYPE.D3DSAMP_MIPFILTER, (int)D3DTEXTUREFILTERTYPE.D3DTEXF_POINT);
                }
                D3DXHelper.Draw2D(sprite, texture, dstRect, srcRect);
            }
            finally
            {
                sprite.End();
            }
        }

        private void UpdateTextureSize(Size size)
        {
            if (_texture0 != null)
            {
                _texture0.Dispose();
                _texture0 = null;
            }
            if (_textureMaskTv != null)
            {
                _textureMaskTv.Dispose();
                _textureMaskTv = null;
            }

            _frameSize = size;
            var maxSize = Math.Max(size.Width, size.Height);
            var potSize = ScaleHelper.GetPotSize(maxSize);
            _textureEdge = potSize;
            _texture0 = Allocator.Device.CreateTexture(
                potSize,
                potSize,
                1, 
                D3DUSAGE.NONE, 
                D3DFORMAT.D3DFMT_X8R8G8B8,
                D3DPOOL.D3DPOOL_MANAGED);

            var maskSizeTv = new Size(size.Width, size.Height * MimicTvRatio);
            var maxSizeTv = Math.Max(maskSizeTv.Width, maskSizeTv.Height);
            var potSizeTv = ScaleHelper.GetPotSize(maxSizeTv);
            _textureMaskTv = Allocator.Device.CreateTexture(
                potSizeTv,
                potSizeTv,
                1, 
                D3DUSAGE.NONE, 
                D3DFORMAT.D3DFMT_A8R8G8B8, 
                D3DPOOL.D3DPOOL_MANAGED);
            var lockRect = _textureMaskTv.LockRectangle(0, D3DLOCK.NONE);
            try
            {
                FillTvMask(lockRect, maskSizeTv);
            }
            finally
            {
                _textureMaskTv.UnlockRectangle(0);
            }
        }

        private static int PixelStride(D3DLOCKED_RECT rect, int width)
        {
            if (rect.pBits == IntPtr.Zero || (rect.Pitch & 3) != 0 || rect.Pitch / 4 < width)
                throw new InvalidOperationException("Invalid 32-bit texture layout.");
            return rect.Pitch / 4;
        }

        private static unsafe void FillTvMask(D3DLOCKED_RECT rect, Size size)
        {
            int stride = PixelStride(rect, size.Width);
            int* row = (int*)rect.pBits;
            for (int y = 0; y < size.Height; y++)
            {
                // Keep the existing visible gap positions (4, 8, ...).
                // Explicitly initialize row 0 and never write row Height.
                int color = y != 0 && y % MimicTvRatio == 0 ? MimicTvAlpha << 24 : 0;
                for (int x = 0; x < size.Width; x++)
                    row[x] = color;
                row += stride;
            }
        }

        private void UpdateTextureData(IFrameVideo videoData)
        {
            if (_texture0 == null)
            {
                return;
            }
            var lockRect = _texture0.LockRectangle(0, D3DLOCK.NONE);
            try
            {
                unsafe
                {
                    fixed (int* srcPtr = videoData.Buffer)
                    {
                        NativeMethods.CopyStride(
                            (int*)lockRect.pBits,
                            srcPtr,
                            _frameSize.Width,
                            _frameSize.Height,
                            PixelStride(lockRect, _frameSize.Width));
                    }
                }
            }
            finally
            {
                _texture0.UnlockRectangle(0);
            }
        }

        private void FilterNoFlick(int[] source, int[] destination)
        {
            int size = destination.Length;

            // floor((a+b)/2) = (a & b) + ((a ^ b) >> 1). Mask the low
            // bit of each byte before shifting so RGB channels never mix.
            // History always holds the unfiltered preceding accepted frame.
            const int alpha = unchecked((int)0xFF000000);
            var history = _lastBuffer;
            for (int i = 0; i < size; i++)
            {
                int current = source[i];
                int prior = history[i];
                history[i] = current;
                destination[i] = alpha | ((current & prior & 0x00FFFFFF)
                    + (((current ^ prior) & 0x00FEFEFE) >> 1));
            }
        }

        #endregion Private
    }
}
