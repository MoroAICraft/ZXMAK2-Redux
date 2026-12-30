using System;
using System.IO;
using System.Runtime.InteropServices;

// Linked into both EXEs: startup must run before any native sound call.
internal static class PortableBootstrap
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string path);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr owner, string text, string caption, uint flags);

    public static void ShowError(Exception error)
    {
        string text = error.Message;
        string hint = error is FileNotFoundException || error is FileLoadException ||
            error is BadImageFormatException || error is DllNotFoundException
            ? "Extract the complete archive to a new folder. Keep the matching Lib folder next to ZXMAK2.exe."
            : "Check that this copy is writable and is not already running.";
        MessageBox(IntPtr.Zero, "ZXMAK2 could not start.\n\n" + text +
            "\n\n" + hint, "ZXMAK2 portable startup", 0x10);
    }

    public static void Initialize()
    {
        var root = AppDomain.CurrentDomain.BaseDirectory;
        var native = Path.Combine(root, "Lib", "Native");
        if (!SetDllDirectory(Directory.Exists(native) ? native : root))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        // Do not change CWD: command-line user paths retain their meaning.
    }
}
