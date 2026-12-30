namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Ft812
    {
        private int[] rotatedCanvas;

        // SETROTATE converts the existing calibration back to panel axes and
        // then to the new logical axes. Direct REG_ROTATE writes skip this.
        private void SetRotation(int value)
        {
            if (tang)
            {
                Put(reg,0x58,value); // BL616 stores the register only
                return;
            }
            int old = reg[0x58] & 7, next = value & 7;
            int width = ((R(0x34) & 2047)-1) << 16;
            int height = ((R(0x48) & 2047)-1) << 16;
            // Measured touch reflections for modes 6/7 differ from scanout.
            const int flipX = (1<<1) | (1<<3) | (1<<4) | (1<<7);
            const int flipY = (1<<1) | (1<<2) | (1<<5) | (1<<7);
            bool mirrorX = (((flipX >> old) ^ (flipX >> next)) & 1) != 0;
            bool mirrorY = (((flipY >> old) ^ (flipY >> next)) & 1) != 0;
            for (int i=0; i<3; ++i)
            {
                int a = 0x150+4*i, b = a+12;
                int x = Get(reg,(old & 2) == 0 ? a : b);
                int y = Get(reg,(old & 2) == 0 ? b : a);
                if (mirrorX) x = unchecked((i == 2 ? width : 0)-x);
                if (mirrorY) y = unchecked((i == 2 ? height : 0)-y);
                Put(reg,(next & 2) == 0 ? a : b,x);
                Put(reg,(next & 2) == 0 ? b : a,y);
            }
            Write(0x302058,(byte)next);
        }

        // Scan out the logical canvas into the fixed physical panel. Keep the
        // previous logical frame intact for scroll and background reuse.
        private void PaintRotated(int width, int height, int mode)
        {
            int[] dest = Output.Buffer;
            if (rotatedCanvas == null || rotatedCanvas.Length != dest.Length)
                rotatedCanvas = new int[dest.Length];
            bool portrait = (mode & 2) != 0;
            Paint(portrait ? height : width,portrait ? width : height,rotatedCanvas);
            int dx,dy;
            int start = PanelOrigin(width,height,mode,out dx,out dy);
            for (int y=0, p=0; y<height; ++y, start+=dy)
                for (int x=0, s=start; x<width; ++x, s+=dx)
                    dest[p++] = rotatedCanvas[s];
        }

        private static int PanelOrigin(int width,int height,int mode,out int dx,out int dy)
        {
            bool portrait = (mode & 2) != 0;
            dx = portrait ? height : 1;
            dy = portrait ? 1 : width;
            int start = 0;
            if (mode == 1 || mode == 3 || mode == 4 || mode == 6)
            {
                start += (width-1)*dx;
                dx = -dx;
            }
            if (mode == 1 || mode == 2 || mode == 5 || mode == 6)
            {
                start += (height-1)*dy;
                dy = -dy;
            }
            return start;
        }
    }
}
