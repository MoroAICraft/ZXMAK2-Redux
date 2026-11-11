// Compile as x86 with the .NET Framework compiler. No native device is opened.
// Usage: CursorSafetyProbe.exe <candidate runtime directory or Host.WinForms.dll>
// Exercises the production private predicate through one reflection-created delegate;
// expected results come from a byte-by-byte mask, not a copy of its modular formula.
using System;
using System.IO;
using System.Reflection;

internal static class CursorSafetyProbe
{
    private static Func<int, int, int, int, int, bool> writable;
    private static long checks;

    private static void Check(bool condition, string message)
    {
        checks++;
        if (!condition) throw new InvalidOperationException(message);
    }

    private static bool[] SafeByteMask(int play, int write, int total)
    {
        var mask = new bool[total];
        // Equal cursors deliberately mean unknown/unsafe, not a whole free ring.
        if (play == write) return mask;
        for (int position = write; position != play; position = (position + 1) % total)
            mask[position] = true;
        return mask;
    }

    private static bool ByteOracle(bool[] mask, int offset, int length)
    {
        for (int byteIndex = 0; byteIndex < length; byteIndex++)
            if (!mask[(offset + byteIndex) % mask.Length]) return false;
        return true;
    }

    private static void Verify(int offset, int length, int play, int write,
        int total, bool expected, string label)
    {
        bool actual = writable(offset, length, play, write, total);
        checks++;
        if (actual != expected)
            throw new InvalidOperationException(String.Format(
                "{0}: offset={1}, length={2}, play={3}, write={4}, total={5}; expected={6}, actual={7}",
                label, offset, length, play, write, total, expected, actual));
    }

    private static void Examples()
    {
        // 80-byte ring models four 20-unit segments. Play at20, driver lead15.
        Verify(0, 20, 20, 35, 80, true, "previous segment safely before play");
        Verify(20, 20, 20, 35, 80, false, "current play segment committed");
        Verify(30, 20, 20, 35, 80, false, "starts inside committed driver lead");
        Verify(35, 20, 20, 35, 80, true, "begins exactly at safe write cursor");
        Verify(40, 20, 20, 35, 80, true, "next free segment");
        Verify(60, 20, 20, 35, 80, true, "last free segment");
        Verify(35, 65, 20, 35, 80, true, "entire safe arc wraps at ring end");
        Verify(35, 66, 20, 35, 80, false, "one byte beyond safe arc");
        Verify(10, 10, 20, 35, 80, true, "ends immediately before play byte");
        Verify(10, 11, 20, 35, 80, false, "includes first playing byte");
        Verify(70, 30, 20, 35, 80, true, "wrapped span ends at play");
        Verify(70, 31, 20, 35, 80, false, "wrapped span crosses play");

        // The driver's committed region itself wraps around the end of the ring.
        Verify(0, 20, 70, 5, 80, false, "wrapped committed region");
        Verify(5, 65, 70, 5, 80, true, "nonwrapped whole safe region");
        Verify(60, 20, 70, 5, 80, false, "crosses play in last segment");
        Verify(20, 20, 70, 5, 80, true, "middle segment remains free");

        // Driver write lead longer than one20ms segment: old play-only check
        // incorrectly permits the next segment, which overlaps committed bytes.
        Verify(20, 20, 0, 35, 80, false, "long driver lead rejects next segment");
        Verify(40, 20, 0, 35, 80, true, "long driver lead leaves other segments");
        for (int offset = 0; offset < 80; offset++)
            Verify(offset, 1, 7, 7, 80, false, "equal cursors fail closed");
        Console.WriteLine("PASS documented cursor and half-open-boundary examples");
    }

    private static void ExhaustiveSmallRings()
    {
        for (int total = 1; total <= 32; total++)
        for (int play = 0; play < total; play++)
        for (int write = 0; write < total; write++)
        {
            bool[] mask = SafeByteMask(play, write, total);
            for (int offset = 0; offset < total; offset++)
            for (int length = 1; length <= total; length++)
                Verify(offset, length, play, write, total,
                    ByteOracle(mask, offset, length), "exhaustive byte oracle");
        }
        Console.WriteLine("PASS all starts/lengths/cursors in rings1..32, including wrapped writes");
    }

    private static void ActualAudioSizes()
    {
        var random = new Random(0x1998);
        foreach (int rate in new[] { 22050, 44100, 48000, 96000 })
        foreach (int segments in new[] { 2, 3, 4, 6, 8 })
        {
            int length = rate / 50 * 4;
            int total = length * segments;
            for (int iteration = 0; iteration < 120; iteration++)
            {
                int play = random.Next(total);
                int write = iteration % 10 == 0 ? play : random.Next(total);
                bool[] mask = SafeByteMask(play, write, total);
                for (int segment = 0; segment < segments; segment++)
                {
                    int offset = segment * length;
                    Verify(offset, length, play, write, total,
                        ByteOracle(mask, offset, length), "actual audio segment byte oracle");
                }
                // Also cover arbitrary byte-aligned cursor ends and wrapping spans.
                int arbitraryOffset = random.Next(total);
                int arbitraryLength = random.Next(1, total + 1);
                Verify(arbitraryOffset, arbitraryLength, play, write, total,
                    ByteOracle(mask, arbitraryOffset, arbitraryLength), "actual wrapped span");
            }
        }
        Console.WriteLine("PASS 22050/44100/48000/96000Hz stereo PCM16, 2/3/4/6/8 segments");
    }

    private static void SchedulerPolicyModel()
    {
        // This checks only the proposed policy around the predicate, not the
        // actual worker or native driver's timing. Worker integration needs
        // its separate fault-boundary test.
        int[] queue = { 101, 102, 103, 104 };
        int consumed = 0, lastConsidered = 0;
        int[] ring = { -1, -1, -1, -1 };
        for (int segment = 1; segment < 4; segment++)
        {
            if (writable(segment * 20, 20, 0, 35, 80))
                ring[segment] = queue[consumed++];
            lastConsidered = segment;
        }
        Check(ring[1] == -1, "policy model overwrote committed segment");
        Check(ring[2] == 101 && ring[3] == 102,
            "policy model dequeued during skip or reordered source frames");
        Check(consumed == 2 && lastConsidered == 3,
            "policy model failed to advance without consuming unsafe segment");
        Console.WriteLine("PASS limited policy model: unsafe skip preserves queue order and advances index");
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length != 1)
                throw new ArgumentException("Usage: CursorSafetyProbe <candidate runtime or Host.WinForms.dll>");
            string supplied = Path.GetFullPath(args[0]);
            string library = supplied;
            if (Directory.Exists(supplied))
            {
                library = Path.Combine(supplied, "Lib", "Managed", "ZXMAK2.Host.WinForms.dll");
                if (!File.Exists(library)) library = Path.Combine(supplied, "ZXMAK2.Host.WinForms.dll");
            }
            if (!File.Exists(library)) throw new FileNotFoundException("Candidate assembly missing", library);
            string directory = Path.GetDirectoryName(library);
            AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e)
            {
                string path = Path.Combine(directory, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };
            Assembly assembly = Assembly.LoadFrom(library);
            Type type = assembly.GetType("ZXMAK2.Host.WinForms.Mdx.DirectSound", true);
            MethodInfo predicate = type.GetMethod("IsSegmentWritable",
                BindingFlags.Static | BindingFlags.NonPublic, null,
                new[] { typeof(int), typeof(int), typeof(int), typeof(int), typeof(int) }, null);
            if (predicate == null || predicate.ReturnType != typeof(bool))
                throw new MissingMethodException(type.FullName, "private static bool IsSegmentWritable(int,int,int,int,int)");
            writable = (Func<int, int, int, int, int, bool>)Delegate.CreateDelegate(
                typeof(Func<int, int, int, int, int, bool>), predicate);
            Console.WriteLine("Candidate assembly: {0}", library);
            Examples();
            ExhaustiveSmallRings();
            ActualAudioSizes();
            SchedulerPolicyModel();
            Console.WriteLine("PASS cursor safe-write predicate: {0} assertions", checks);
            Console.WriteLine("No native endpoint or worker timing exercised; full-wrap loss, preemption and audible output remain separate tests.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
