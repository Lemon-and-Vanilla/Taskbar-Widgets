// Per-app volume: the same setting as an app's slider in the Windows volume mixer.
// All calls belong on a background (MTA) thread; every call opens the audio objects fresh and
// releases them again, so a removed or switched output device can never leave a stale handle.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace TaskbarWidgets
{
    public class AppVolumeReading
    {
        public bool Found;      // the app has an audio session (it has played something since it started)
        public float Level;     // 0..1
        public bool Muted;
    }

    public static class AppVolume
    {
        // ---- Core Audio interfaces (method order must match the Windows headers) ----
        // Created by its id rather than as a typed class: the audio device list is one shared object, and two
        // typed classes for it (here and in the audio visualizer) would make the second cast fail.
        public static object NewDeviceEnumerator() { return Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))); }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            void EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
            // (later methods not used, so not declared)
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection
        {
            void GetCount(out int count);
            void Item(int index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionManager2
        {
            void GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control);   // IAudioSessionManager
            void GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);      // IAudioSessionManager
            void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionEnumerator
        {
            void GetCount(out int count);
            void GetSession(int index, out IAudioSessionControl2 session);
        }

        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionControl2
        {
            // IAudioSessionControl
            void GetState(out int state);
            void GetDisplayName(out IntPtr name);
            void SetDisplayName(IntPtr name, IntPtr ctx);
            void GetIconPath(out IntPtr path);
            void SetIconPath(IntPtr path, IntPtr ctx);
            void GetGroupingParam(out Guid group);
            void SetGroupingParam(ref Guid group, IntPtr ctx);
            void RegisterAudioSessionNotification(IntPtr client);
            void UnregisterAudioSessionNotification(IntPtr client);
            // IAudioSessionControl2
            void GetSessionIdentifier(out IntPtr id);
            void GetSessionInstanceIdentifier(out IntPtr id);
            [PreserveSig] int GetProcessId(out uint pid);   // may return a success code for multi-process sessions
        }

        // ID checked against Windows' own audioses.dll (a wrong one fails with "no such interface")
        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISimpleAudioVolume
        {
            void SetMasterVolume(float level, ref Guid ctx);
            void GetMasterVolume(out float level);
            void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        static readonly object Sync = new object();   // one audio operation at a time

        static HashSet<uint> Pids(string processName)
        {
            var set = new HashSet<uint>();
            foreach (var p in Process.GetProcessesByName(processName))
            {
                try { set.Add((uint)p.Id); } catch { }
                finally { p.Dispose(); }
            }
            return set;
        }

        static void Release(object o) { if (o != null && Marshal.IsComObject(o)) try { Marshal.ReleaseComObject(o); } catch { } }

        /// <summary>Call <paramref name="each"/> for every audio session of the app on every active
        /// output device. The bool says whether that session is currently playing.</summary>
        static void ForEachSession(string processName, Action<ISimpleAudioVolume, bool> each)
        {
            var pids = Pids(processName);
            if (pids.Count == 0) return;
            ForEachSession(pids, each);
        }

        static int loggedVolumeFailure;

        /// <summary>pids == null: every session of every app.</summary>
        static void ForEachSession(HashSet<uint> pids, Action<ISimpleAudioVolume, bool> each)
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDeviceCollection devices = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)NewDeviceEnumerator();
                enumerator.EnumAudioEndpoints(0 /* eRender */, 1 /* DEVICE_STATE_ACTIVE */, out devices);
                int deviceCount;
                devices.GetCount(out deviceCount);
                for (int d = 0; d < deviceCount; d++)
                {
                    IMMDevice device = null;
                    object managerObj = null;
                    IAudioSessionEnumerator sessions = null;
                    try
                    {
                        devices.Item(d, out device);
                        Guid iid = typeof(IAudioSessionManager2).GUID;
                        device.Activate(ref iid, 0x17 /* CLSCTX_ALL */, IntPtr.Zero, out managerObj);
                        ((IAudioSessionManager2)managerObj).GetSessionEnumerator(out sessions);
                        int count;
                        sessions.GetCount(out count);
                        for (int i = 0; i < count; i++)
                        {
                            IAudioSessionControl2 control = null;
                            try
                            {
                                sessions.GetSession(i, out control);
                                uint pid;
                                if (control.GetProcessId(out pid) < 0 || pid == 0 || (pids != null && !pids.Contains(pid))) continue;
                                int state;
                                control.GetState(out state);
                                ISimpleAudioVolume volume;
                                try { volume = (ISimpleAudioVolume)control; }
                                catch (Exception e)
                                {
                                    // never silently: this is what made the slider look "not played yet"
                                    if (Interlocked.Exchange(ref loggedVolumeFailure, 1) == 0) Log.Error("app volume: a session has no volume control", e);
                                    continue;
                                }
                                each(volume, state == 1 /* AudioSessionStateActive */);
                            }
                            catch (Exception) { /* one odd session must not stop the rest */ }
                            finally { Release(control); }
                        }
                    }
                    catch (Exception) { /* a device going away mid-way: carry on with the others */ }
                    finally { Release(sessions); Release(managerObj); Release(device); }
                }
            }
            finally { Release(devices); Release(enumerator); }
        }

        /// <summary>Self-test: how many app audio sessions exist right now, and how many of them
        /// answered a volume read.</summary>
        public static void Probe(out int sessions, out int readable)
        {
            int seen = 0, ok = 0;
            lock (Sync)
            {
                // count every app session first, then those whose volume can be read
                CountSessions(out seen);
                ForEachSession((HashSet<uint>)null, delegate(ISimpleAudioVolume v, bool active)
                {
                    float level;
                    v.GetMasterVolume(out level);
                    if (level >= 0 && level <= 1) ok++;
                });
            }
            sessions = seen;
            readable = ok;
        }

        static void CountSessions(out int count)
        {
            int n = 0;
            IMMDeviceEnumerator enumerator = null;
            IMMDeviceCollection devices = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)NewDeviceEnumerator();
                enumerator.EnumAudioEndpoints(0, 1, out devices);
                int deviceCount;
                devices.GetCount(out deviceCount);
                for (int d = 0; d < deviceCount; d++)
                {
                    IMMDevice device = null; object managerObj = null; IAudioSessionEnumerator sessions = null;
                    try
                    {
                        devices.Item(d, out device);
                        Guid iid = typeof(IAudioSessionManager2).GUID;
                        device.Activate(ref iid, 0x17, IntPtr.Zero, out managerObj);
                        ((IAudioSessionManager2)managerObj).GetSessionEnumerator(out sessions);
                        int c;
                        sessions.GetCount(out c);
                        for (int i = 0; i < c; i++)
                        {
                            IAudioSessionControl2 control = null;
                            try
                            {
                                sessions.GetSession(i, out control);
                                uint pid;
                                if (control.GetProcessId(out pid) >= 0 && pid != 0) n++;
                            }
                            catch { }
                            finally { Release(control); }
                        }
                    }
                    catch { }
                    finally { Release(sessions); Release(managerObj); Release(device); }
                }
            }
            finally { Release(devices); Release(enumerator); }
            count = n;
        }

        public static AppVolumeReading Read(string processName)
        {
            lock (Sync)
            {
                var r = new AppVolumeReading();
                bool fromActive = false;
                ForEachSession(processName, delegate(ISimpleAudioVolume v, bool active)
                {
                    if (r.Found && (fromActive || !active)) return;   // prefer the session that is playing
                    float level; bool muted;
                    v.GetMasterVolume(out level);
                    v.GetMute(out muted);
                    r.Found = true; r.Level = Math.Max(0, Math.Min(1, level)); r.Muted = muted; fromActive = active;
                });
                return r;
            }
        }

        /// <summary>Set level and/or mute on all of the app's sessions. Returns false if it has none.</summary>
        public static bool Set(string processName, float? level, bool? mute)
        {
            lock (Sync)
            {
                bool any = false;
                Guid ctx = Guid.Empty;
                ForEachSession(processName, delegate(ISimpleAudioVolume v, bool active)
                {
                    if (level.HasValue) v.SetMasterVolume(Math.Max(0f, Math.Min(1f, level.Value)), ref ctx);
                    if (mute.HasValue) v.SetMute(mute.Value, ref ctx);
                    any = true;
                });
                return any;
            }
        }
    }

    /// <summary>Sends volume changes to a background thread, keeping only the newest one while a
    /// change is in flight, so dragging a slider never queues up hundreds of calls.</summary>
    public class VolumeCommander
    {
        readonly Action<float?, bool?> apply;
        readonly object sync = new object();
        float? pendingLevel;
        bool? pendingMute;
        bool hasPending, running;

        public int Applied;   // for tests

        public VolumeCommander(Action<float?, bool?> apply) { this.apply = apply; }

        public void Request(float? level, bool? mute)
        {
            lock (sync)
            {
                if (level.HasValue) pendingLevel = level;
                if (mute.HasValue) pendingMute = mute;
                hasPending = true;
                if (running) return;
                running = true;
            }
            ThreadPool.QueueUserWorkItem(delegate { Drain(); });
        }

        void Drain()
        {
            while (true)
            {
                float? level; bool? mute;
                lock (sync)
                {
                    if (!hasPending) { running = false; return; }
                    level = pendingLevel; mute = pendingMute;
                    pendingLevel = null; pendingMute = null; hasPending = false;
                }
                try { apply(level, mute); Interlocked.Increment(ref Applied); }
                catch (Exception e) { Log.Error("setting volume", e); }
            }
        }

        public bool Idle { get { lock (sync) return !running && !hasPending; } }
    }
}
