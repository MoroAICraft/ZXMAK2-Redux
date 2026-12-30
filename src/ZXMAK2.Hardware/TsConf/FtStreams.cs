using System;
using System.IO;
using System.Runtime.InteropServices;
using ZipLib.Zip.Compression;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Ft812
    {
        private LoadJob loading;
        private int inflatedEnd, imageAddress, imageWidth, imageHeight;
        private int mediaBase, mediaSize;
        private int sourceSize, imageLayout, imagePalette;
        private readonly byte[] mediaPointers = new byte[8];

        private void ResetStreams()
        {
            ResetVideo();
            loading = null;
            inflatedEnd = imageAddress = imageWidth = imageHeight = 0;
            sourceSize = imageLayout = imagePalette = 0;
            mediaBase = mediaSize = 0;
            Array.Clear(mediaPointers,0,8);
        }

        // Consume complete words only. Neither a deselect on #77 nor the end
        // of a DMA burst is an end-of-file marker. Padding in the last word
        // may be nonzero. A following command belongs to the next word.
        private sealed partial class LoadJob
        {
            public readonly int Address, Options;
            public readonly bool Media;
            private readonly Inflater inflater;
            private readonly byte[] block;
            private int written;

            private readonly int capacity;
            private readonly bool canvas, vdac4;
            private readonly int box, room;

            public LoadJob(int address, int options, Ft812 ft, int box, int room)
            {
                this.box = box;
                this.room = room;
                capacity = ft.ramBytes;
                vdac4 = ft.tang;
                canvas = vdac4 && options != -1 && (options & 8) != 0;
                Address = address;
                Options = options;
                if (options == -1)
                {
                    inflater = new Inflater();
                    block = new byte[8192];
                }
                else Media = (options & 16) != 0;
            }

            public bool Accept(Ft812 ft, byte[] input, int offset)
            {
                if (inflater == null) return AcceptImage(ft,input,offset);
                inflater.SetInput(input,offset,4);
                do
                {
                    int n = inflater.Inflate(block);
                    if (n != 0)
                    {
                        if (!Inside(Address+written,n,ft.ramBytes)) throw new InvalidDataException();
                        Buffer.BlockCopy(block,0,ft.ram,Address+written,n);
                        ft.InvalidatePixels();
                        ft.dirty = true;
                        written += n;
                    }
                    if (inflater.IsFinished)
                    {
                        ft.inflatedEnd = Address+written;
                        return true;
                    }
                    if (n == 0)
                    {
                        if (!inflater.IsNeedingInput || inflater.IsNeedingDictionary) throw new InvalidDataException();
                        return false;
                    }
                } while (true);
            }
        }

        private void BeginStream(int address, int options, int box = 0, int room = 0)
        {
            if (!Inside(address,1,ramBytes) || (options != -1 && (options & 16) != 0 && mediaSize == 0))
            {
                fault = true;
                return;
            }
            if (scene != null) scene.ScratchLost = true;
            loading = new LoadJob(address,options,this,box,room);
        }

        private bool ConsumeStream(int available)
        {
            byte[] data = fifo;
            int at = rd;
            if (loading.Media)
            {
                int read = Get(mediaPointers,0), write = Get(mediaPointers,4);
                if (!Inside(mediaBase,mediaSize,ramBytes) || !Inside(read,4,mediaSize) || !Inside(write,4,mediaSize) || ((read|write)&3) != 0)
                { fault = true; return false; }
                if (read == write) return false;
                data = ram;
                at = mediaBase + read;
                Put(mediaPointers,0,read+4 == mediaSize ? 0 : read+4);
            }
            else
            {
                if (available == 0) return false;
                rd = (rd+4) & 4095;
            }
            try
            {
                if (loading.Accept(this,data,at)) loading = null;
                return true;
            }
            // The input is guest data. Report bad streams through CMD_READ,
            // just like a malformed command. CPURESET releases partial state.
            catch (Exception ex) when (ex is InvalidDataException || ex is ZipLib.SharpZipBaseException ||
                ex is ArgumentException || ex is InvalidOperationException || ex is IndexOutOfRangeException ||
                ex is OverflowException || ex is ExternalException)
            {
                loading = null;
                fault = true;
                return false;
            }
        }
    }
}
