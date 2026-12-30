// Win32 calls used by the host. Everything here is defensive: a failed call returns a
// harmless default instead of throwing.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Globalization;

namespace TaskbarWidgets
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public int Width { get { return Right - Left; } }
        public int Height { get { return Bottom - Top; } }
        public bool Contains(int x, int y, int margin)
        {
            return x >= Left - margin && x < Right + margin && y >= Top - margin && y < Bottom + margin;
        }
        public bool Same(RECT o) { return Left == o.Left && Top == o.Top && Right == o.Right && Bottom == o.Bottom; }
        public override string ToString() { return "(" + Left + "," + Top + "," + Right + "," + Bottom + ")"; }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    public static class Native
    {
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
        public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;

        [StructLayout(LayoutKind.Sequential)]
        struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

        [StructLayout(LayoutKind.Sequential)]
        struct APPBARDATA
        {
            public int cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge;
            public RECT rc; public IntPtr lParam;
        }

        delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", SetLastError = true)] static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder sb, int max);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
        [DllImport("user32.dll", EntryPoint = "GetWindowLong")] static extern int GetWindowLong32(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")] static extern IntPtr GetWindowLong64(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLong")] static extern int SetWindowLong32(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")] static extern IntPtr SetWindowLong64(IntPtr hwnd, int index, IntPtr value);
        [DllImport("shell32.dll")] static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
        [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);

        static readonly uint OwnPid = (uint)Process.GetCurrentProcess().Id;

        public static long GetExStyle(IntPtr hwnd)
        {
            return IntPtr.Size == 8 ? GetWindowLong64(hwnd, GWL_EXSTYLE).ToInt64() : GetWindowLong32(hwnd, GWL_EXSTYLE);
        }

        /// <summary>Make <paramref name="owner"/> the owner of a window: Windows keeps an owned window just
        /// above its owner, in whatever layer the owner is in (the taskbar moves up to a special layer while
        /// Start or search is open; owned by it, the bar goes up with it instead of disappearing behind it).</summary>
        public static void SetOwner(IntPtr hwnd, IntPtr owner)
        {
            if (hwnd == IntPtr.Zero) return;
            if (IntPtr.Size == 8) SetWindowLong64(hwnd, -8 /* GWLP_HWNDPARENT */, owner);
            else SetWindowLong32(hwnd, -8, owner.ToInt32());
        }

        public static void SetExStyle(IntPtr hwnd, long style)
        {
            if (IntPtr.Size == 8) SetWindowLong64(hwnd, GWL_EXSTYLE, new IntPtr(style));
            else SetWindowLong32(hwnd, GWL_EXSTYLE, unchecked((int)style));
        }

        public static void AddExStyle(IntPtr hwnd, int bits) { if (hwnd != IntPtr.Zero) SetExStyle(hwnd, GetExStyle(hwnd) | (uint)bits); }
        public static void RemoveExStyle(IntPtr hwnd, int bits) { if (hwnd != IntPtr.Zero) SetExStyle(hwnd, GetExStyle(hwnd) & ~(long)(uint)bits); }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();

        /// <summary>The process that is Windows' shell (it owns the desktop and the taskbar); 0 while there is none
        /// (signing in, the shell restarting).</summary>
        public static uint ShellPid() { return PidOf(GetShellWindow()); }

        /// <summary>The process a window belongs to; 0 for no window.</summary>
        public static uint PidOf(IntPtr hwnd)
        {
            uint pid = 0;
            if (hwnd != IntPtr.Zero) GetWindowThreadProcessId(hwnd, out pid);
            return pid;
        }

        /// <summary>Every top-level window of this class with its process, top of the stack first.</summary>
        static List<KeyValuePair<IntPtr, uint>> WindowsOfClass(string cls)
        {
            var list = new List<KeyValuePair<IntPtr, uint>>();
            IntPtr h = IntPtr.Zero;
            for (int i = 0; i < 16; i++)
            {
                h = FindWindowEx(IntPtr.Zero, h, cls, null);
                if (h == IntPtr.Zero) break;
                list.Add(new KeyValuePair<IntPtr, uint>(h, PidOf(h)));
            }
            return list;
        }

        /// <summary>Every main-taskbar window there is. More than one while another program stands in for the taskbar.</summary>
        public static List<KeyValuePair<IntPtr, uint>> TaskbarWindows() { return WindowsOfClass("Shell_TrayWnd"); }

        /// <summary>The first of these that is the shell's own; none rather than someone else's.</summary>
        public static IntPtr PickTaskbar(IList<KeyValuePair<IntPtr, uint>> inStackOrder, uint shellPid)
        {
            if (shellPid != 0)
                foreach (var w in inStackOrder) if (w.Value == shellPid) return w.Key;
            return IntPtr.Zero;
        }

        /// <summary>Is another program's taskbar window first in line? Never while there is no shell: its taskbar can be
        /// there a moment before the shell can be told by.</summary>
        public static bool FirstIsForeign(IList<KeyValuePair<IntPtr, uint>> inStackOrder, uint shellPid)
        {
            return shellPid != 0 && inStackOrder.Count > 0 && inStackOrder[0].Value != shellPid;
        }

        /// <summary>Windows' own main taskbar, not just the first window with its name.</summary>
        public static IntPtr Taskbar() { return PickTaskbar(TaskbarWindows(), ShellPid()); }
        public static bool TaskbarIsForeign() { return FirstIsForeign(TaskbarWindows(), ShellPid()); }

        /// <summary>Windows' own taskbars on the other monitors (when it shows the taskbar on all displays).</summary>
        public static List<IntPtr> SecondaryTaskbars()
        {
            var list = new List<IntPtr>();
            uint shell = ShellPid();
            if (shell != 0)
                foreach (var w in WindowsOfClass("Shell_SecondaryTrayWnd")) if (w.Value == shell) list.Add(w.Key);
            return list;
        }

        /// <summary>Where the notification area (tray icons and clock) starts on a taskbar, in screen pixels; null if it has none.</summary>
        /// <summary>Where the app icons are on a taskbar (screen pixels); null if it can't be found.</summary>
        public static RECT? AppIconArea(IntPtr taskbar)
        {
            if (taskbar == IntPtr.Zero) return null;
            IntPtr area = FindWindowEx(taskbar, IntPtr.Zero, "ReBarWindow32", null);
            if (area == IntPtr.Zero) area = FindWindowEx(taskbar, IntPtr.Zero, "WorkerW", null);   // other monitors' taskbars
            RECT r;
            if (area == IntPtr.Zero || !IsWindowVisible(area) || !GetWindowRect(area, out r) || r.Width <= 0 || r.Height <= 0) return null;
            return r;
        }

        public static RECT? TrayArea(IntPtr taskbar)
        {
            if (taskbar == IntPtr.Zero) return null;
            IntPtr area = FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            RECT r;
            if (area == IntPtr.Zero || !IsWindowVisible(area) || !GetWindowRect(area, out r) || r.Width <= 0 || r.Height <= 0) return null;
            return r;
        }

        /// <summary>The main taskbar or one on another monitor.</summary>
        public static bool IsTaskbarWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            string c = ClassName(hwnd);
            return c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd";
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct MONITORINFOEX
        {
            public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfoEx(IntPtr mon, ref MONITORINFOEX mi);

        /// <summary>The name of the monitor a window is on ("\\.\DISPLAY2"); "" if unknown.</summary>
        public static string MonitorDevice(IntPtr hwnd)
        {
            try
            {
                var mi = new MONITORINFOEX();
                mi.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
                IntPtr mon = MonitorFromWindow(hwnd, 2 /* nearest */);
                return mon != IntPtr.Zero && GetMonitorInfoEx(mon, ref mi) ? mi.szDevice ?? "" : "";
            }
            catch { return ""; }
        }

        public static string ClassName(IntPtr hwnd)
        {
            var sb = new StringBuilder(128);
            return GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
        }

        public static bool IsOurs(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            return pid == OwnPid;
        }

        /// <summary>Is a full-screen window really sitting on top of this taskbar right now? Asks Windows which window
        /// is at several points along the taskbar (our own see-through bar is skipped by that): covered only if
        /// every point belongs to one and the same window, and that window fills the monitor. So a taskbar that
        /// Windows has brought forward (Start is open) counts as visible, even with a game still behind it.</summary>
        /// <summary>"game.exe, window class X" from what <see cref="FullscreenOver"/> found.</summary>
        public static string Describe(string what)
        {
            if (what == null) return "?";
            int bar = what.IndexOf('|');
            if (bar < 0) return what;
            string proc = "?";
            int pid;
            if (int.TryParse(what.Substring(0, bar), NumberStyles.None, CultureInfo.InvariantCulture, out pid))
                try { using (var p = Process.GetProcessById(pid)) proc = p.ProcessName; } catch { }
            return proc + ", window class " + what.Substring(bar + 1);
        }

        public static bool FullscreenOver(IntPtr taskbar, RECT bar, RECT mon, out string what)
        {
            what = null;
            if (taskbar == IntPtr.Zero || bar.Width <= 0 || bar.Height <= 0) return false;
            try
            {
                uint shellPid;
                GetWindowThreadProcessId(taskbar, out shellPid);
                bool side = bar.Height > bar.Width;
                var hits = new List<LayoutMath.Hit>();
                for (int i = 1; i <= LayoutMath.CoverSamples; i++)
                {
                    var p = new POINT();
                    if (side) { p.X = (bar.Left + bar.Right) / 2; p.Y = bar.Top + bar.Height * i / (LayoutMath.CoverSamples + 1); }
                    else { p.X = bar.Left + bar.Width * i / (LayoutMath.CoverSamples + 1); p.Y = (bar.Top + bar.Bottom) / 2; }
                    IntPtr h = WindowFromPoint(p);
                    IntPtr root = h == IntPtr.Zero ? IntPtr.Zero : GetAncestor(h, 2 /* GA_ROOT */);
                    if (root == IntPtr.Zero) root = h;
                    var hit = new LayoutMath.Hit { Window = root };
                    if (root != IntPtr.Zero)
                    {
                        uint pid;
                        GetWindowThreadProcessId(root, out pid);
                        hit.TaskbarOrOurs = pid == OwnPid || IsTaskbarWindow(root);
                        hit.Shell = pid == shellPid;
                        hit.ExStyle = GetExStyle(root);
                        hit.Class = ClassName(root);
                        GetWindowRect(root, out hit.Rect);
                        hit.Pid = pid;
                    }
                    hits.Add(hit);
                }
                if (!LayoutMath.CoveredAlong(hits, mon)) return false;
                // just the id: looking up the program's name takes a snapshot of every process, and this runs every
                // 400 ms for as long as a game is full screen. <see cref="Describe"/> names it when it's logged.
                what = hits[0].Pid.ToString(CultureInfo.InvariantCulture) + "|" + hits[0].Class;
                return true;
            }
            catch { return false; }
        }

        /// <summary>True for "no window", one of our own windows, or the taskbar.</summary>
        public static bool IsOursOrTaskbar(IntPtr hwnd)
        {
            return hwnd == IntPtr.Zero || IsTaskbarWindow(hwnd) || IsOurs(hwnd);
        }

        /// <summary>Monitor rectangle (whole monitor, not work area) that holds the window.</summary>
        public static RECT MonitorRect(IntPtr hwnd)
        {
            var mi = new MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            IntPtr mon = MonitorFromWindow(hwnd, 2 /* nearest */);
            if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi)) return mi.rcMonitor;
            return new RECT { Left = 0, Top = 0, Right = GetSystemMetricsSafe(0), Bottom = GetSystemMetricsSafe(1) };
        }

        public static RECT MonitorRectAt(POINT p)
        {
            var mi = new MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            IntPtr mon = MonitorFromPoint(p, 2);
            if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi)) return mi.rcMonitor;
            return new RECT { Left = 0, Top = 0, Right = GetSystemMetricsSafe(0), Bottom = GetSystemMetricsSafe(1) };
        }

        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        static int GetSystemMetricsSafe(int i) { int v = GetSystemMetrics(i); return v > 0 ? v : (i == 0 ? 1920 : 1080); }

        /// <summary>Is window <paramref name="a"/> above window <paramref name="b"/> in the stacking order?</summary>
        public static bool IsAbove(IntPtr a, IntPtr b)
        {
            if (a == IntPtr.Zero || b == IntPtr.Zero) return false;
            IntPtr w = GetWindow(b, 3 /* GW_HWNDPREV */);
            for (int i = 0; i < 2000 && w != IntPtr.Zero; i++)
            {
                if (w == a) return true;
                w = GetWindow(w, 3);
            }
            return false;
        }

        /// <summary>Give a window keyboard focus. Windows only lets the focused app hand focus over,
        /// so briefly share input with whichever thread has it.</summary>
        public static string LastForegroundDetail = "";

        public static bool ForceForeground(IntPtr target)
        {
            if (target == IntPtr.Zero || !IsWindow(target)) return false;
            IntPtr fg = GetForegroundWindow();
            if (fg == target) return true;
            uint me = GetCurrentThreadId(), pid;
            uint other = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out pid) : 0;
            bool attached = other != 0 && other != me && AttachThreadInput(me, other, true);
            int attachErr = Marshal.GetLastWin32Error();
            bool set = false;
            try { set = SetForegroundWindow(target); }
            finally { if (attached) AttachThreadInput(me, other, false); }
            LastForegroundDetail = "attached=" + attached + " (err " + attachErr + ", my thread " + me + ", their thread " + other + ") set=" + set;
            if (GetForegroundWindow() == target) return true;
            // the change can take a moment to show up
            for (int i = 0; i < 10; i++)
            {
                System.Threading.Thread.Sleep(10);
                if (GetForegroundWindow() == target) return true;
            }
            return false;
        }

        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// <summary>Give a normal window Windows' dark title bar (does nothing on versions without one).</summary>
        public static void DarkTitleBar(IntPtr hwnd)
        {
            try { int on = 1; if (DwmSetWindowAttribute(hwnd, 20, ref on, 4) != 0) DwmSetWindowAttribute(hwnd, 19, ref on, 4); }
            catch { }
        }

        /// <summary>Windows keeps some shell / Store windows "visible" but cloaked (not really on screen).</summary>
        public static bool IsCloaked(IntPtr hwnd)
        {
            try { int v; return DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out v, sizeof(int)) == 0 && v != 0; }
            catch { return false; }
        }

        /// <summary>Can focus sensibly be handed to this window?</summary>
        public static bool IsUsableAppWindow(IntPtr hwnd)
        {
            return hwnd != IntPtr.Zero && IsWindow(hwnd) && IsWindowVisible(hwnd) && !IsIconic(hwnd) && !IsCloaked(hwnd);
        }

        public static IntPtr Desktop() { return FindWindow("Progman", null); }

        public static bool TaskbarAutoHides()
        {
            try
            {
                var d = new APPBARDATA();
                d.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
                return (SHAppBarMessage(4 /* ABM_GETSTATE */, ref d).ToInt64() & 1) != 0;
            }
            catch { return false; }
        }

        /// <summary>Windows' own "a full-screen app is running" signal (games, F11 video...).</summary>
        public static bool FullscreenAppRunning()
        {
            try
            {
                int state;
                if (SHQueryUserNotificationState(out state) != 0) return false;
                return state == 2 /* QUNS_BUSY */ || state == 3 /* QUNS_RUNNING_D3D_FULL_SCREEN */;
            }
            catch { return false; }
        }

        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

        /// <summary>Is the window that would receive a click at this point one of ours?
        /// (See-through parts of our windows don't count: clicks pass through them.)</summary>
        public static bool IsOurWindowAt(POINT p)
        {
            IntPtr h = WindowFromPoint(p);
            if (h == IntPtr.Zero) return false;
            IntPtr root = GetAncestor(h, 2 /* GA_ROOT */);
            return IsOurs(root != IntPtr.Zero ? root : h);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string name);

        /// <summary>Is the taskbar the window under this point? (Our click-through bar doesn't count;
        /// the Start menu, thumbnails or a full-screen app on top of the taskbar do.)</summary>
        public static bool IsTaskbarAt(POINT p)
        {
            IntPtr h = WindowFromPoint(p);
            if (h == IntPtr.Zero) return false;
            IntPtr root = GetAncestor(h, 2 /* GA_ROOT */);
            return IsTaskbarWindow(root != IntPtr.Zero ? root : h);
        }

        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        /// <summary>Last resort for taking focus back from the taskbar: Windows lifts its focus lock while
        /// Alt is held (that's how Alt+Tab works), so tap Alt around the request. Only used when the
        /// taskbar has focus, where a lone Alt tap does nothing.</summary>
        public static bool ForceForegroundWithAlt(IntPtr target)
        {
            if (target == IntPtr.Zero || !IsWindow(target) || !IsTaskbarWindow(GetForegroundWindow())) return false;
            keybd_event(0x12 /* VK_MENU */, 0, 0, UIntPtr.Zero);
            try { SetForegroundWindow(target); }
            finally { keybd_event(0x12, 0, 2 /* KEYUP */, UIntPtr.Zero); }
            for (int i = 0; i < 10 && GetForegroundWindow() != target; i++) System.Threading.Thread.Sleep(10);
            return GetForegroundWindow() == target;
        }

        public static bool AnyMouseButtonDown()
        {
            return (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0;
        }
    }
}
