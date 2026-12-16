// Keep the widget alive when whatever started it closes.
//
// Windows can put a program and everything it launches in one "job object" (a process group). Apps
// like the Claude desktop app do this, and when they shut down or update they can end every process
// in their group. A widget launched from such an app (or a terminal inside it) would vanish with it.
// So at startup: if we're inside a job, start a fresh copy outside it and exit.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace TaskbarWidgets
{
    public static class Detach
    {
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STARTUPINFO
        {
            public int cb; public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CreateProcess(string app, string cmdLine, IntPtr procAttr, IntPtr threadAttr, bool inherit,
                                         uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

        const uint CREATE_BREAKAWAY_FROM_JOB = 0x01000000;

        public static bool InJob()
        {
            bool inJob;
            return IsProcessInJob(GetCurrentProcess(), IntPtr.Zero, out inJob) && inJob;
        }

        public enum Step { Stay, BreakAway, ViaExplorer }

        /// <summary>What to do at startup (pure, tested). Inside a group: first break away from it. Some
        /// launchers nest groups and breaking away only leaves the innermost, so if the moved copy is
        /// still inside one, have Explorer start it (Explorer's copies sit outside other apps' groups) and
        /// let that copy stay put. Each step happens at most once per 20 seconds, so it can never loop.</summary>
        public static Step Decide(bool inJob, string[] args, string lastStep, double secondsSinceLastStep)
        {
            args = args ?? new string[0];
            if (!inJob || args.Contains("--no-detach")) return Step.Stay;
            bool recent = secondsSinceLastStep >= 0 && secondsSinceLastStep < 20;
            if (args.Contains("--detached"))
                return recent && lastStep == "breakaway" ? Step.ViaExplorer : Step.Stay;
            if (recent && lastStep == "explorer") return Step.Stay;     // this is Explorer's copy: done
            if (recent && lastStep == "breakaway") return Step.Stay;    // a break-away just happened: don't loop
            return Step.BreakAway;
        }

        static string StampFile { get { return Path.Combine(Host.AppDir, "detach.stamp"); } }

        static void ReadStamp(out string step, out double age)
        {
            step = null; age = -1;
            try
            {
                if (!File.Exists(StampFile)) return;
                step = File.ReadAllText(StampFile).Trim();
                age = (DateTime.UtcNow - File.GetLastWriteTimeUtc(StampFile)).TotalSeconds;
            }
            catch { }
        }

        static void WriteStamp(string step) { try { File.WriteAllText(StampFile, step); } catch { } }

        /// <summary>Started through Explorer by a copy that is exiting right now. Explorer can't pass on flags, so this is
        /// how the new copy knows to wait for the old one to let go, instead of finding it "already running".</summary>
        public static bool JustRelaunchedByExplorer
        {
            get
            {
                string last; double age;
                ReadStamp(out last, out age);
                return last == "explorer" && age >= 0 && age < 30;
            }
        }

        /// <summary>Returns true when this copy should now exit (a replacement has been started).</summary>
        public static bool MoveOutIfNeeded(string[] args)
        {
            try
            {
                string last; double age;
                ReadStamp(out last, out age);
                var step = Decide(InJob(), args, last, age);
                if (step == Step.Stay)
                {
                    if (InJob() && args != null && args.Contains("--detached") == false && last == "explorer")
                        Log.Write("started by Explorer, outside the app that launched the widget");
                    return false;
                }
                string exe = Assembly.GetExecutingAssembly().Location;
                if (step == Step.BreakAway)
                {
                    WriteStamp("breakaway");
                    string keep = string.Join(" ", (args ?? new string[0]).Where(a => a == "--verbose").ToArray());
                    string cmd = "\"" + exe + "\" --detached" + (keep.Length > 0 ? " " + keep : "");
                    var si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)) };
                    PROCESS_INFORMATION pi;
                    if (CreateProcess(exe, cmd, IntPtr.Zero, IntPtr.Zero, false, CREATE_BREAKAWAY_FROM_JOB, IntPtr.Zero, Host.AppDir, ref si, out pi))
                    {
                        CloseHandle(pi.hThread);
                        CloseHandle(pi.hProcess);
                        Log.Write("started inside another app's process group: moving out, so closing or updating that app won't end the widget");
                        return true;
                    }
                    Log.Write("leaving the process group was refused (error " + Marshal.GetLastWin32Error() + "): asking Explorer to start it instead");
                }
                WriteStamp("explorer");
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + exe + "\"") { UseShellExecute = false });
                Log.Write("still inside an outer process group: restarting through Explorer");
                return true;
            }
            catch (Exception e) { Log.Error("moving out of another app's process group (running inside it)", e); }
            return false;
        }
    }
}
