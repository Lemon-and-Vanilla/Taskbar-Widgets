// Whether the new bar is on, on this PC. Kept in a folder of this PC's own: config.json may be shared by several
// PCs, and turning the bar on on one must not turn it on on the others.
using System;
using System.IO;

namespace TaskbarWidgets
{
    public static class BarSwitch
    {
        public static readonly string DefaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Taskbar Widgets");
        /// <summary>The self-test points this at a temp folder.</summary>
        public static string Dir = DefaultDir;

        static string OnFile { get { return Path.Combine(Dir, "newbar.on"); } }
        static string NoticeFile { get { return Path.Combine(Dir, "notice.txt"); } }

        /// <summary>The file is empty: only whether it is there counts.</summary>
        public static bool IsOn { get { return File.Exists(OnFile); } }

        /// <summary>False if it could not be written or removed.</summary>
        public static bool Set(bool on)
        {
            try
            {
                if (on) { Directory.CreateDirectory(Dir); File.WriteAllText(OnFile, ""); }
                else if (File.Exists(OnFile)) File.Delete(OnFile);
            }
            catch (Exception e) { Log.Error("the new bar's switch", e); }
            return IsOn == on;
        }

        public static bool Supported { get { return BarRules.IsWindows11(Environment.OSVersion.Version); } }

        /// <summary>Why the bar turned itself off, for the next start to show.</summary>
        public static void LeaveNotice(string why)
        {
            try { Directory.CreateDirectory(Dir); File.WriteAllText(NoticeFile, why); }
            catch (Exception e) { Log.Error("the new bar's notice", e); }
        }

        /// <summary>The waiting reason, read once; null when there is none.</summary>
        public static string TakeNotice()
        {
            try
            {
                if (!File.Exists(NoticeFile)) return null;
                string why = File.ReadAllText(NoticeFile);
                File.Delete(NoticeFile);
                return why;
            }
            catch (Exception e) { Log.Error("the new bar's notice", e); return null; }
        }
    }
}
