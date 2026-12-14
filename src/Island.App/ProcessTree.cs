// SPDX-License-Identifier: GPL-3.0-or-later
// Parent processes, to find the terminal window an agent runs in: walk up
// from the agent (node/claude → pwsh → WindowsTerminal) until a process owns
// a window. One Toolhelp snapshot per call: a few milliseconds.

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Island.App;

static partial class ProcessTree
{
    const uint TH32CS_SNAPPROCESS = 0x2;
    static readonly IntPtr InvalidHandle = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    /// <summary>pid → parent pid of every process.</summary>
    public static Dictionary<int, int> Parents()
    {
        var map = new Dictionary<int, int>();
        var snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == InvalidHandle || snap == IntPtr.Zero)
            return map;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snap, ref e))
                return map;
            do
                map[(int)e.th32ProcessID] = (int)e.th32ParentProcessID;
            while (Process32NextW(snap, ref e));
        }
        finally
        {
            CloseHandle(snap);
        }
        return map;
    }

    /// <summary>The process and its ancestors, nearest first (at most 24).</summary>
    public static List<int> Lineage(int pid, Dictionary<int, int>? parents = null)
    {
        parents ??= Parents();
        var chain = new List<int>();
        for (var p = pid; p > 4 && chain.Count < 24 && !chain.Contains(p); p = parents.GetValueOrDefault(p))
            chain.Add(p);
        return chain;
    }

    /// <summary>The window in front belongs to this process or one of its ancestors (its terminal).</summary>
    public static bool OwnsForeground(int pid)
    {
        if (pid <= 0)
            return false;
        var fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero)
            return false;
        GetWindowThreadProcessId(fg, out var fgPid);
        return Lineage(pid).Contains((int)fgPid);
    }

    /// <summary>Bring up the nearest window up the process tree; false when none was found.</summary>
    public static bool Focus(int pid)
    {
        foreach (var p in Lineage(pid))
        {
            try
            {
                using var proc = Process.GetProcessById(p);
                if (proc.MainWindowHandle != IntPtr.Zero)
                    return Native.SetForegroundWindow(proc.MainWindowHandle);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // gone or not ours: keep walking up
            }
        }
        return false;
    }
}
