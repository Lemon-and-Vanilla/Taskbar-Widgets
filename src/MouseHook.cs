// How the bar receives the mouse.
//
// The bar's window is completely click-through, so Explorer always sees the mouse moving over its
// taskbar. (If the bar took the mouse itself, Explorer would lose track of the cursor when you left
// the taskbar through a widget and keep the taskbar stuck open.) Clicks on a section are picked up
// by a low-level mouse hook instead: it runs on its own thread, does a few comparisons per event,
// swallows only presses that land on a section, and hands everything else on untouched.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace TaskbarWidgets
{
    /// <summary>A section's clickable area, in physical screen pixels.</summary>
    public struct HitRect
    {
        public int Left, Top, Right, Bottom, Section;
        public bool Contains(int x, int y) { return x >= Left && x < Right && y >= Top && y < Bottom; }
    }

    public enum HookAction { None, LeftDown, Move, LeftUp, RightClick }

    /// <summary>The hook's decisions, with no Windows calls in it so it can be tested.</summary>
    /// <summary>Notices a mouse hook that Windows has quietly removed: the cursor keeps moving, but no events arrive.
    /// (A program moving the cursor itself sends no events either; then the hook is just put back, which does no harm.)</summary>
    public class HookWatch
    {
        long lastEvent = DateTime.UtcNow.Ticks;
        int lastX = int.MinValue, lastY, moves;
        public const int Moves = 3;
        public static readonly long Quiet = TimeSpan.FromSeconds(10).Ticks;

        /// <summary>Hook thread: an event arrived.</summary>
        public void Heard(long nowTicks) { Interlocked.Exchange(ref lastEvent, nowTicks); }

        /// <summary>UI thread, every couple of seconds. True when the hook should be installed again.</summary>
        public bool Lost(int x, int y, long nowTicks)
        {
            long last = Interlocked.Read(ref lastEvent);
            if (nowTicks - last < Quiet) { moves = 0; lastX = x; lastY = y; return false; }
            if (lastX != int.MinValue && (x != lastX || y != lastY)) moves++;
            lastX = x; lastY = y;
            if (moves < Moves) return false;
            moves = 0;
            Interlocked.Exchange(ref lastEvent, nowTicks);   // give the new hook time before judging it
            return true;
        }
    }

    public class HookLogic
    {
        public const int WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205;

        int leftOn = -1, rightOn = -1;   // section a press started on, or -1

        public bool LeftPressed { get { return leftOn >= 0; } }

        /// <param name="msg">The mouse message (physical buttons).</param>
        /// <param name="swapped">Primary and secondary buttons swapped (left-handed setting).</param>
        /// <param name="rects">Sections currently on the bar (empty while it is hidden).</param>
        /// <param name="taskbarUnder">Is the taskbar the window under the point? False when something
        /// else covers that spot (Start menu, a thumbnail, a full-screen app...): never steal those clicks.</param>
        /// <returns>True to swallow the event.</returns>
        public bool Decide(int msg, int x, int y, bool swapped, HitRect[] rects, bool taskbarUnder, out HookAction action, out int section)
        {
            action = HookAction.None;
            section = -1;
            if (swapped)
            {
                if (msg == WM_LBUTTONDOWN) msg = WM_RBUTTONDOWN;
                else if (msg == WM_LBUTTONUP) msg = WM_RBUTTONUP;
                else if (msg == WM_RBUTTONDOWN) msg = WM_LBUTTONDOWN;
                else if (msg == WM_RBUTTONUP) msg = WM_LBUTTONUP;
            }
            switch (msg)
            {
                case WM_LBUTTONDOWN:
                    leftOn = -1;   // a press we never saw end is over now
                    section = Find(rects, x, y, taskbarUnder);
                    if (section < 0) return false;
                    leftOn = section;
                    action = HookAction.LeftDown;
                    return true;
                case WM_MOUSEMOVE:
                    if (leftOn < 0) return false;
                    section = leftOn;
                    action = HookAction.Move;
                    return false;   // never swallow moves: that would freeze the cursor
                case WM_LBUTTONUP:
                    if (leftOn < 0) return false;
                    section = leftOn;
                    leftOn = -1;
                    action = HookAction.LeftUp;
                    return true;    // the press was swallowed, so its release must be too
                case WM_RBUTTONDOWN:
                    rightOn = Find(rects, x, y, taskbarUnder);
                    return rightOn >= 0;
                case WM_RBUTTONUP:
                    if (rightOn < 0) return false;
                    int started = rightOn;
                    rightOn = -1;
                    int now = Find(rects, x, y, taskbarUnder);
                    if (now == started) { action = HookAction.RightClick; section = started; }
                    return true;
            }
            return false;
        }

        static int Find(HitRect[] rects, int x, int y, bool taskbarUnder)
        {
            if (rects == null || !taskbarUnder) return -1;
            for (int i = 0; i < rects.Length; i++)
                if (rects[i].Contains(x, y)) return rects[i].Section;
            return -1;
        }

        public void Reset() { leftOn = rightOn = -1; }
    }

    public class MouseHook : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr extra; }

        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }

        delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);

        const int WH_MOUSE_LL = 14, LLMHF_INJECTED = 1;

        /// <summary>Sections on the bar right now; replaced (never edited) by the UI thread.</summary>
        public volatile HitRect[] Rects = new HitRect[0];
        /// <summary>Called on the hook thread; must only queue work for the UI thread.</summary>
        public Action<HookAction, int, int, int> OnAction;

        readonly HookLogic logic = new HookLogic();
        readonly HookWatch watch = new HookWatch();
        const uint WM_REINSTALL = 0x8000 + 77;   // WM_APP + 77, posted to the hook thread
        readonly HookProc proc;   // kept in a field so it is never garbage-collected while hooked
        Thread thread;
        uint threadId;
        IntPtr hook = IntPtr.Zero;
        volatile bool installed;

        public bool Installed { get { return installed; } }

        public MouseHook() { proc = Callback; }

        public void Start()
        {
            var ready = new ManualResetEvent(false);
            thread = new Thread(delegate()
            {
                threadId = GetCurrentThreadId();
                hook = SetWindowsHookEx(WH_MOUSE_LL, proc, GetModuleHandle(null), 0);
                installed = hook != IntPtr.Zero;
                if (!installed) Log.Write("mouse hook could not be installed (error " + Marshal.GetLastWin32Error() + "): sections can't be clicked");
                ready.Set();
                MSG m;
                while (GetMessage(out m, IntPtr.Zero, 0, 0) > 0)
                {
                    if (m.message != WM_REINSTALL) continue;
                    // Windows drops a hook that once answered too slowly (a long pause of the whole app), without a word:
                    // put it back. Harmless if it was still there.
                    if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
                    hook = SetWindowsHookEx(WH_MOUSE_LL, proc, GetModuleHandle(null), 0);
                    installed = hook != IntPtr.Zero;
                    Log.Write(installed ? "mouse hook: no mouse events for a while although the mouse moved; installed it again"
                                        : "mouse hook could not be installed again (error " + Marshal.GetLastWin32Error() + ")");
                }
                if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
                installed = false;
            });
            thread.IsBackground = true;
            thread.Name = "mouse hook";
            thread.Priority = ThreadPriority.AboveNormal;   // Windows drops hooks that answer slowly
            thread.Start();
            ready.WaitOne(3000);
        }

        /// <summary>UI thread, every couple of seconds: is the hook still getting events?</summary>
        public void Watch()
        {
            POINT p;
            if (threadId == 0 || !GetCursorPos(out p)) return;
            if (watch.Lost(p.X, p.Y, DateTime.UtcNow.Ticks)) PostThreadMessage(threadId, WM_REINSTALL, IntPtr.Zero, IntPtr.Zero);
        }

        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);

        IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
        {
            watch.Heard(DateTime.UtcNow.Ticks);
            try
            {
                if (code >= 0)
                {
                    int msg = wParam.ToInt32();
                    if (msg >= HookLogic.WM_MOUSEMOVE && msg <= HookLogic.WM_RBUTTONUP)
                    {
                        var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                        HitRect[] rects = Rects;
                        // only ask what's under the point when it matters (presses on a section)
                        bool interesting = msg != HookLogic.WM_MOUSEMOVE && rects.Length > 0 && AnyContains(rects, info.pt.X, info.pt.Y);
                        bool taskbarUnder = interesting && Native.IsTaskbarAt(info.pt);
                        HookAction action;
                        int section;
                        bool swallow = logic.Decide(msg, info.pt.X, info.pt.Y, GetSystemMetrics(23 /* SM_SWAPBUTTON */) != 0,
                                                    rects, taskbarUnder, out action, out section);
                        if (action != HookAction.None && OnAction != null) OnAction(action, section, info.pt.X, info.pt.Y);
                        if (swallow) return new IntPtr(1);
                    }
                }
            }
            catch (Exception e) { Log.Error("mouse hook", e); }
            return CallNextHookEx(hook, code, wParam, lParam);
        }

        static bool AnyContains(HitRect[] rects, int x, int y)
        {
            for (int i = 0; i < rects.Length; i++) if (rects[i].Contains(x, y)) return true;
            return false;
        }

        public void Dispose()
        {
            if (threadId != 0) PostThreadMessage(threadId, 0x12 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
