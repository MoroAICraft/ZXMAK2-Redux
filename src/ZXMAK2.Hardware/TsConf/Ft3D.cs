using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Ft812
    {
        // Only Tang slot 1 has the BL616 extensions. Other machines never load
        // this library. Bind the exact portable path and versioned C ABI once.
        private sealed class SceneState : SafeHandleZeroOrMinusOneIsInvalid
        {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            private static extern IntPtr LoadLibraryExW(string file, IntPtr reserved, uint flags);
            [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
            private static extern IntPtr GetProcAddress(IntPtr library, string name);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int Size();
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int Execute(SceneState state, [In, Out] byte[] memory, int bytes,
                int opcode, [In, Out] int[] args, int count, int scratchLost);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int Scene(SceneState state, [In, Out] byte[] memory, int bytes,
                [Out] int[] words, int capacity, uint frame, uint ms, int ssaa);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            internal delegate int Bitmap([In] byte[] memory, int bytes, int addr, int pitch, int rows,
                [In, Out] int[] target, int pixels, int stride, int x0, int x1, int y0, int y1,
                int u0, int v0, int du, int dv);

            internal static readonly Bitmap Blit;
            private static readonly Execute execute;
            private static readonly Scene generate;
            private static readonly int bytes;
            private readonly int[] args = new int[5];
            private int[] words;
            internal bool ScratchLost;

            static SceneState()
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Lib", "Native", "vdac4_3d.dll");
                if (!File.Exists(path)) return;
                // The module stays loaded for the lifetime of the delegates.
                IntPtr module = LoadLibraryExW(path, IntPtr.Zero, 0x800);
                if (module == IntPtr.Zero) return;
                var size = GetProcAddress(module, "zx3d_size_v1");
                var run = GetProcAddress(module, "zx3d_exec_v1");
                var frame = GetProcAddress(module, "zx3d_scene_v1");
                if (size == IntPtr.Zero || run == IntPtr.Zero || frame == IntPtr.Zero) return;
                int length = ((Size)Marshal.GetDelegateForFunctionPointer(size, typeof(Size)))();
                if (length <= 0 || length > (2 << 20)) return;
                execute = (Execute)Marshal.GetDelegateForFunctionPointer(run, typeof(Execute));
                generate = (Scene)Marshal.GetDelegateForFunctionPointer(frame, typeof(Scene));
                var blit = GetProcAddress(module, "zx3d_bitmap_v1");
                if (blit != IntPtr.Zero)
                    Blit = (Bitmap)Marshal.GetDelegateForFunctionPointer(blit, typeof(Bitmap));
                bytes = length;
            }

            internal static bool Available { get { return bytes != 0; } }

            internal SceneState(byte[] memory) : base(true)
            {
                SetHandle(Marshal.AllocHGlobal(bytes));
                GC.AddMemoryPressure(bytes);
                execute(this, memory, memory.Length, 0, args, 0, 0);
            }

            protected override bool ReleaseHandle()
            {
                Marshal.FreeHGlobal(handle);
                GC.RemoveMemoryPressure(bytes);
                return true;
            }

            internal int Run(Ft812 ft, int op, int available)
            {
                int count = Math.Min(available - 1, args.Length);
                for (int i = 0; i < count; ++i) args[i] = ft.Word(i + 1);
                int n = execute(this, ft.ram, ft.ramBytes, op - 256, args, count, ScratchLost ? 1 : 0);
                if (n <= 0) return n;
                ScratchLost = false;
                if (op == 0xac)
                {
                    Put(ft.fifo, (ft.rd + 4) & 4095, args[0]);
                    Put(ft.fifo, (ft.rd + 8) & 4095, args[1]);
                }
                if (op == 0xab)
                {
                    ft.InvalidatePixels();
                    ft.dirty = true;
                }
                return n;
            }

            internal bool Submit(Ft812 ft, uint frame, uint ms, bool aa)
            {
                if (words == null) words = new int[1024];
                int n = generate(this, ft.ram, ft.ramBytes, words, words.Length, frame, ms, aa ? 1 : 0);
                if (n < 1 || n >= words.Length || n * 4 > 4092 - ((ft.wr - ft.rd) & 4095)) return false;
                for (int i = 0; i < n; ++i)
                {
                    Put(ft.fifo, ft.wr, words[i]);
                    ft.wr = (ft.wr + 4) & 4095;
                }
                ft.Pump();
                return !ft.fault;
            }
        }

        private SceneState scene;
        private bool demo;
        private uint demoFrame, demoBase, demoDue;
        internal static bool Has3D { get { return SceneState.Available; } }

        private void Reset3D()
        {
            demo = false;
            if (scene != null) scene.Dispose();
            scene = null;
        }

        private int Command3D(int op, int available)
        {
            if (Has3D)
            {
                if (scene == null) scene = new SceneState(ram);
                int n = scene.Run(this, op, available);
                if (n >= 0) return n;
            }
            fault = true;
            return 0;
        }

        internal void EndDemo() { demo = false; }

        internal void BeginDemo(long time)
        {
            MoveTo(time);
            ResetCommands();
            // The ESP ft_open preset. One logical frame per three scans.
            Put(reg,0x2c,1344); Put(reg,0x30,296); Put(reg,0x34,1024);
            Put(reg,0x38,24); Put(reg,0x3c,160);
            Put(reg,0x40,806); Put(reg,0x44,37); Put(reg,0x48,768);
            Put(reg,0x4c,3); Put(reg,0x50,9);
            reg[0x70] = 1;
            SetPeriod();
            Put(fifo,0,-256+0xac);
            Put(fifo,4,0); Put(fifo,8,0);
            Commit(12);
            if (fault || Get(fifo,4) >> 24 != 0x3d) return;
            demoBase = demoDue = (uint)Get(reg,4);
            demoFrame = 0;
            demo = true;
            StepDemo();
        }

        private void StepDemo()
        {
            uint now = (uint)Get(reg,4);
            if (unchecked((int)(now-demoDue)) < 0 || wr != rd || swapFence || fault) return;
            uint elapsed = unchecked(now-demoBase);
            demoDue = unchecked(now+3);
            // demo3d.c 1.2 uses display time for movement and current time
            // for the ten-second SSAA alternation. No host wall clock.
            uint ms = (uint)(((ulong)elapsed+3)*16926/1000);
            bool aa = (((ulong)elapsed*16926/10000000) & 1) != 0;
            if (scene.Submit(this, demoFrame, ms, aa)) ++demoFrame;
            else demo = false;
        }
    }
}
