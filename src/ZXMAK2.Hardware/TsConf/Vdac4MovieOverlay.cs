using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Vdac4Movie
    {
        private bool listShown, overlayChanged, painted;
        private string panel, lastPanel, message, caption;
        private readonly string[] rows = new string[17];
        private int selected;
        private int[] clean;
        private Bitmap card;
        private int cardX, cardY;

        private static string NextText(byte[] data, ref int index, int end)
        {
            int start = index;
            while (index < end && data[index] != 0) index++;
            string s = Encoding.ASCII.GetString(data,start,Math.Min(60,index-start));
            if (index < end) index++;
            return s;
        }

        // Recreate list/message contents supplied by the guest. The panel font
        // and placement are an approximation of the ESP overlays.
        internal bool Overlay(byte command, byte[] data, int start, int count, long clock)
        {
            int end = start+count;
            if (count == 0) return false;
            if (command == 0x79)
            {
                int row = data[start++];
                if (row >= rows.Length) return false;
                for (; row<rows.Length && start<end; row++) rows[row] = NextText(data,ref start,end);
                return true;
            }
            if (command == 0x77)
            {
                if (count < 9) return false;
                listShown = (data[start]&127) != 0;
                bool keep = (data[start]&128) != 0;
                selected = Short(data,start+5)-Short(data,start+3);
                start += 9;
                caption = NextText(data,ref start,end);
                for (int i=0; i<rows.Length; i++)
                    if (start<end || !keep) rows[i] = NextText(data,ref start,end);
                KeepAlive(clock);
            }
            else
            {
                bool show = data[start++] != 0;
                message = show ? NextText(data,ref start,end)+"\n"+NextText(data,ref start,end)+
                    "\n"+NextText(data,ref start,end) : null;
            }
            overlayChanged = true;
            return true;
        }

        private void DrawOverlay(bool fresh)
        {
            bool redraw = overlayChanged || panel != lastPanel;
            if (!fresh && !redraw) return;
            if (!fresh && painted) Array.Copy(clean,Screen.Buffer,clean.Length);
            painted = false;
            if (redraw)
            {
                overlayChanged = false;
                lastPanel = panel;
                if (card != null) { card.Dispose(); card = null; }
                if (message == null && !listShown && panel == null) return;
                int height = message != null ? 140 : listShown ? 580 : 50;
                card = new Bitmap(760,height,PixelFormat.Format32bppArgb);
                cardX = (1280-card.Width)/2;
                cardY = height == 50 ? 640 : (720-height)/2;
                using (var g = Graphics.FromImage(card))
                using (var font = new Font(FontFamily.GenericMonospace,21,GraphicsUnit.Pixel))
                {
                    g.Clear(Color.FromArgb(19,31,53));
                    if (message != null) g.DrawString(message,font,Brushes.White,16,16);
                    else if (!listShown) g.DrawString(panel,font,Brushes.White,16,11);
                    else
                    {
                        g.DrawString(String.IsNullOrEmpty(caption) ? "VIDEO" : caption,font,Brushes.Gold,16,12);
                        for (int i=0; i<rows.Length; i++)
                        {
                            int y = 52+30*i;
                            if (selected == i) g.FillRectangle(Brushes.Teal,0,y,card.Width,30);
                            if (!String.IsNullOrEmpty(rows[i])) g.DrawString(rows[i],font,Brushes.White,16,y);
                        }
                    }
                }
            }
            if (card == null) return;
            if (clean == null) clean = new int[Screen.Buffer.Length];
            Array.Copy(Screen.Buffer,clean,clean.Length);
            var bits = card.LockBits(new Rectangle(0,0,card.Width,card.Height),ImageLockMode.ReadOnly,card.PixelFormat);
            try
            {
                for (int y=0; y<card.Height; y++)
                    Marshal.Copy(IntPtr.Add(bits.Scan0,y*bits.Stride),Screen.Buffer,(y+cardY)*1280+cardX,card.Width);
            }
            finally { card.UnlockBits(bits); }
            painted = true;
        }

        internal void Close() { if (card != null) { card.Dispose(); card = null; } }
    }
}
