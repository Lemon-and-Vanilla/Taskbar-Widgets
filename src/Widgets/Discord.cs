// Discord section: the server and channel open in Discord, whether you're in a call, and whether you're
// muted or deafened in Discord, on the taskbar; a pop-up with Mute / Deafen buttons and your chat volume
// and mic level. Discord doesn't let other apps read or control it, so:
//  - where you are comes from Discord's window title, and "in a call" from SteelSeries Sonar (Discord
//    using your mic);
//  - Mute / Deafen press the keybinds you give Discord (Settings > Keybinds), and the widget keeps track
//    of what it pressed. Muting inside Discord itself can't be seen (right-click > Reset fixes the icons).
// No Discord login or token is ever used.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TaskbarWidgets.Widgets
{
    /// <summary>What Discord's window title says. Never changed once made.</summary>
    public class DiscordView
    {
        public string Server = "";      // "" for direct messages / home
        public string Channel = "";     // "#general", "@friend", "Friends", ...
        public bool Dm;
        public int Mentions;            // "(3) ..." in the title (Discord doesn't currently do this)
        public bool Unread;             // "• ..." in the title
    }

    /// <summary>One reading. Never changed once published.</summary>
    public class DiscordState
    {
        public bool Running;
        public DiscordView View;        // null while its window is closed to the tray
        public bool? InCall;            // null: can't tell (Sonar isn't running)
        public IntPtr Window;
    }

    /// <summary>Pure logic, kept apart so it can be tested.</summary>
    public static class DiscordLogic
    {
        public static readonly Brush Blurple = Theme.B("#5865f2"), CallGreen = Theme.B("#3ba55d");
        public const string DefaultMuteKey = "Ctrl+Shift+F9", DefaultDeafenKey = "Ctrl+Shift+F10";

        /// <summary>"voice chattington | The Group Chat - Discord" -> channel "#voice chattington", server "The Group Chat".</summary>
        public static DiscordView ParseTitle(string title)
        {
            string t = (title ?? "").Trim();
            if (t.Length == 0) return null;
            var v = new DiscordView();
            var m = Regex.Match(t, "^\\((\\d{1,4})\\)\\s*");
            if (m.Success) { v.Mentions = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture); t = t.Substring(m.Length); }
            if (t.StartsWith("•")) { v.Unread = true; t = t.Substring(1).TrimStart(); }
            if (t.Equals("Discord", StringComparison.OrdinalIgnoreCase)) return v;
            if (t.EndsWith(" - Discord", StringComparison.OrdinalIgnoreCase)) t = t.Substring(0, t.Length - " - Discord".Length);
            else if (t.StartsWith("Discord | ", StringComparison.OrdinalIgnoreCase)) t = t.Substring("Discord | ".Length);
            else return null;   // not Discord's main window
            int bar = t.LastIndexOf(" | ", StringComparison.Ordinal);
            string channel = (bar >= 0 ? t.Substring(0, bar) : t).Trim();
            v.Server = bar >= 0 ? t.Substring(bar + 3).Trim() : "";
            v.Dm = channel.StartsWith("@");
            if (channel.StartsWith("#")) channel = channel.Substring(1);
            // a server channel gets a "#"; direct messages and pages like "Friends" keep their own name
            v.Channel = v.Server.Length > 0 && !v.Dm ? "#" + channel : channel;
            return v;
        }

        /// <summary>In a call when Discord is using the mic (from Sonar's app routing); null if Sonar can't tell.</summary>
        public static bool? InCall(SonarState s)
        {
            if (s == null || !s.Running || s.Apps == null) return null;
            List<SonarApp> mic;
            if (!s.Apps.TryGetValue(SonarLogic.Mic, out mic) || mic == null) return false;
            return mic.Any(a => a.Active && a.Name.IndexOf("discord", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>Discord's own rules: muting while deafened undeafens and unmutes; deafening keeps the mute
        /// setting underneath (it comes back when you undeafen).</summary>
        public static void ToggleMute(ref bool muted, ref bool deafened)
        {
            if (deafened) { deafened = false; muted = false; }
            else muted = !muted;
        }

        public static void ToggleDeafen(ref bool muted, ref bool deafened) { deafened = !deafened; }

        /// <summary>"ctrl + shift + f9" -> virtual-key codes (modifiers first), or null if it isn't a key combo
        /// the widget can press (Ctrl / Shift / Alt plus one of F1-F24, A-Z, 0-9).</summary>
        public static List<byte> ParseKeys(string combo)
        {
            if (string.IsNullOrWhiteSpace(combo)) return null;
            var mods = new List<byte>();
            byte? key = null;
            foreach (string raw in combo.Split('+'))
            {
                string k = raw.Trim().ToUpperInvariant();
                if (k.Length == 0) return null;
                byte mod = k == "CTRL" || k == "CONTROL" ? (byte)0x11 : k == "SHIFT" ? (byte)0x10 : k == "ALT" ? (byte)0x12 : (byte)0;
                if (mod != 0) { if (key != null || mods.Contains(mod)) return null; mods.Add(mod); continue; }
                if (key != null) return null;   // two main keys
                int f;
                if (k.Length >= 2 && k[0] == 'F' && int.TryParse(k.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out f) && f >= 1 && f <= 24) key = (byte)(0x6F + f);
                else if (k.Length == 1 && ((k[0] >= 'A' && k[0] <= 'Z') || (k[0] >= '0' && k[0] <= '9'))) key = (byte)k[0];
                else return null;
            }
            if (key == null) return null;
            mods = mods.OrderBy(m => m == 0x11 ? 0 : m == 0x10 ? 1 : 2).ToList();   // Ctrl, Shift, Alt: the same order however it was typed
            mods.Add(key.Value);
            return mods;
        }

        /// <summary>A key combo written the usual way: "Ctrl+Shift+F9"; null if it can't be pressed.</summary>
        public static string KeysText(string combo)
        {
            var keys = ParseKeys(combo);
            if (keys == null) return null;
            return string.Join("+", keys.Select(k => k == 0x11 ? "Ctrl" : k == 0x10 ? "Shift" : k == 0x12 ? "Alt" : k >= 0x70 && k <= 0x87 ? "F" + (k - 0x6F) : ((char)k).ToString()));
        }
    }

    public class DiscordSource
    {
        static readonly Dictionary<Host, DiscordSource> Sources = new Dictionary<Host, DiscordSource>();
        public static DiscordSource For(Host host)
        {
            lock (Sources)
            {
                DiscordSource s;
                if (!Sources.TryGetValue(host, out s)) { s = new DiscordSource(host); Sources[host] = s; }
                return s;
            }
        }

        readonly Host host;
        volatile DiscordState state;
        bool testMode;
        public DiscordSource(Host host) { this.host = host; }
        public DiscordState State { get { return state; } }
        public void SetTestState(DiscordState s) { testMode = true; state = s; }

        /// <summary>Test hook: record key presses instead of sending them.</summary>
        public Action<string> KeyHook;

        public void Read()
        {
            if (testMode) return;
            var s = new DiscordState();
            try
            {
                foreach (var p in Process.GetProcessesByName("Discord"))
                {
                    using (p)
                    {
                        s.Running = true;
                        string title;
                        try { title = p.MainWindowTitle; } catch { continue; }
                        var v = DiscordLogic.ParseTitle(title);
                        if (v != null && s.View == null) { s.View = v; try { s.Window = p.MainWindowHandle; } catch { } }
                    }
                }
            }
            catch (Exception e) { Log.Error("discord: reading", e); }
            var sonar = SonarSource.For(host);
            sonar.Poll();
            s.InCall = s.Running ? DiscordLogic.InCall(sonar.State) : (bool?)false;
            state = s;
        }

        /// <summary>Bring Discord to the front (or open it).</summary>
        public void Open()
        {
            var s = state;
            try
            {
                if (s != null && s.Window != IntPtr.Zero && Native.ForceForeground(s.Window)) return;
                Process.Start("discord://-/");
            }
            catch (Exception e) { Log.Error("discord: opening", e); }
        }

        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);
        const uint KeyUp = 0x0002, Extended = 0x0001;

        /// <summary>Press a key combo (Discord's global keybinds pick it up even while it's in the background).</summary>
        public bool Press(string combo)
        {
            var keys = DiscordLogic.ParseKeys(combo);
            if (keys == null) return false;
            var hook = KeyHook;
            if (hook != null) { hook(DiscordLogic.KeysText(combo)); return true; }
            try
            {
                foreach (byte k in keys) keybd_event(k, (byte)MapVirtualKey(k, 0), 0, UIntPtr.Zero);
                Thread.Sleep(30);
                for (int i = keys.Count - 1; i >= 0; i--) keybd_event(keys[i], (byte)MapVirtualKey(keys[i], 0), KeyUp, UIntPtr.Zero);
                return true;
            }
            catch (Exception e) { Log.Error("discord: pressing " + combo, e); return false; }
        }
    }

    // ---- taskbar item ----------------------------------------------------------------------------
    public class DiscordWidget : Widget
    {
        public const string Glyph = "", Headphones = "";   // chat bubble, headphones (Segoe icons)
        TextBlock icon, top, under, micIcon, headIcon;
        Line headSlash;
        FrameworkElement micPart, headPart;

        public override string Id { get { return "discord.status"; } }
        public override string Title { get { return "Discord"; } }
        public override string Plugin { get { return "discord"; } }
        public override int Order { get { return 38; } }
        public override double IntervalSeconds { get { return 2; } }
        public override double PanelWidth { get { return 380; } }
        public override bool Ready { get { return Src.State != null; } }
        public DiscordSource Src { get { return DiscordSource.For(Host); } }
        SonarSource Sonar { get { return SonarSource.For(Host); } }

        // ---- settings (config.json, "settings" > "discord") ----
        object Cfg(string key) { return Host.Config.Get("settings", "discord", key); }
        void SetCfg(string key, object v) { Host.Config.Set("settings", "discord", key, v); Host.Config.SaveSoon(); }
        /// <summary>Both icons' state, saved once, off the UI thread (a click shouldn't wait on OneDrive's copy of the file).</summary>
        void SetMuteState(bool muted, bool deafened)
        {
            Host.Config.Set("settings", "discord", "muted", muted);
            Host.Config.Set("settings", "discord", "deafened", deafened);
            var cfg = Host.Config;
            Host.RunInBackground("discord: saving", delegate { cfg.Save(); });
        }
        bool Flag(string key, bool dflt) { object v = Cfg(key); return v is bool ? (bool)v : dflt; }

        /// <summary>Show the server and channel names on the bar (turn off for screen sharing).</summary>
        public bool ShowNames { get { return Flag("showNames", true); } set { SetCfg("showNames", value); } }
        /// <summary>You've told the widget the keybinds are set up in Discord.</summary>
        public bool KeysReady { get { return Flag("keysReady", false); } set { SetCfg("keysReady", value); } }
        public string MuteKey { get { return DiscordLogic.KeysText(Cfg("muteKey") as string) ?? DiscordLogic.DefaultMuteKey; } set { SetCfg("muteKey", value); } }
        public string DeafenKey { get { return DiscordLogic.KeysText(Cfg("deafenKey") as string) ?? DiscordLogic.DefaultDeafenKey; } set { SetCfg("deafenKey", value); } }
        /// <summary>What the widget last set (Discord can't be asked).</summary>
        public bool Muted { get { return Flag("muted", false); } }
        public bool Deafened { get { return Flag("deafened", false); } }

        public override void Update()
        {
            Src.Read();
            var s = Src.State;
            Visible = s != null && s.Running;
            Changed = false;   // the pop-up updates itself in place
        }

        protected override FrameworkElement CreateView()
        {
            bool v = Vertical;
            var row = new StackPanel { Orientation = v ? Orientation.Vertical : Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                                       HorizontalAlignment = v ? HorizontalAlignment.Center : HorizontalAlignment.Left, Tag = "discord" };
            icon = SonarWidget.Icon(Glyph, DiscordLogic.Blurple, v ? 14 : 12);
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.Margin = v ? new Thickness(0, 0, 0, 2) : new Thickness(0, 0, 7, 0);
            icon.Tag = "icon";
            row.Children.Add(icon);
            // a side taskbar has no room for the names: they go in the tooltip
            var st = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 140, Visibility = v ? Visibility.Collapsed : Visibility.Visible };
            top = Theme.Text("Discord", Theme.Fg, 9.5, true);
            top.TextTrimming = TextTrimming.CharacterEllipsis;
            top.Tag = "top";
            under = new TextBlock { FontFamily = Theme.Font, FontSize = Theme.Pt(6.5), FontWeight = FontWeights.SemiBold, Foreground = Theme.Dim,
                                    TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, -1, 0, 0), Tag = "under" };
            st.Children.Add(top);
            st.Children.Add(under);
            row.Children.Add(st);

            // Discord mute / deafen: click either one on the bar
            micIcon = SonarWidget.Icon(SonarWidget.MicOn, Theme.Fg, 10.5);
            micPart = new Border { Child = micIcon, Background = Theme.Hit, Padding = new Thickness(3, 4, 3, 4), Margin = new Thickness(v ? 0 : 8, 0, 0, 0),
                                   VerticalAlignment = VerticalAlignment.Center, Tag = "dmute" };
            var icons = v ? new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center } : row;
            icons.Children.Add(micPart);
            var head = new Grid { Width = 16, Height = 16 };
            headIcon = SonarWidget.Icon(Headphones, Theme.Fg, 10.5);
            headIcon.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(headIcon);
            headSlash = new Line { X1 = 2, Y1 = 2, X2 = 14, Y2 = 14, Stroke = Theme.Danger, StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Tag = "slash" };
            head.Children.Add(headSlash);
            headPart = new Border { Child = head, Background = Theme.Hit, Padding = new Thickness(3, 4, 3, 4), VerticalAlignment = VerticalAlignment.Center, Tag = "ddeafen" };
            icons.Children.Add(headPart);
            if (v) row.Children.Add(icons);
            Refresh();
            return row;
        }

        public override void Refresh()
        {
            if (top == null) return;
            var s = Src.State ?? new DiscordState();
            var v = s.View;
            bool call = s.InCall == true;
            bool names = ShowNames;
            icon.Foreground = call ? DiscordLogic.CallGreen : DiscordLogic.Blurple;
            top.Text = !names || v == null ? "Discord" : v.Server.Length > 0 ? v.Server : v.Dm ? "Direct messages" : "Discord";
            under.Inlines.Clear();
            if (call) under.Inlines.Add(new Run("● in call") { Foreground = DiscordLogic.CallGreen });
            string channel = names && v != null ? v.Channel : "";
            if (channel.Length > 0)
            {
                if (call) under.Inlines.Add(new Run(" · ") { Foreground = Theme.Dim });
                under.Inlines.Add(new Run(channel) { Foreground = Theme.Dim });
            }
            if (!call && channel.Length == 0) under.Inlines.Add(new Run(v == null ? "in the tray" : "open") { Foreground = Theme.Dim });
            // on a side taskbar the names are in the icon's tooltip
            icon.ToolTip = Vertical ? (top.Text + (channel.Length > 0 ? "\n" + channel : "") + (call ? "\nIn a call" : "")) : null;

            bool micOff = Muted || Deafened, deaf = Deafened;
            micIcon.Text = micOff ? SonarWidget.MicOff : SonarWidget.MicOn;
            micIcon.Foreground = micOff ? Theme.Danger : KeysReady ? Theme.Fg : Theme.Dim;
            headIcon.Foreground = deaf ? Theme.Danger : KeysReady ? Theme.Fg : Theme.Dim;
            headSlash.Visibility = deaf ? Visibility.Visible : Visibility.Collapsed;
            micPart.ToolTip = !KeysReady ? "Set up Discord mute (click)" : micOff ? (deaf ? "Deafened in Discord: click to undeafen and unmute" : "Muted in Discord: click to unmute") : "Click to mute in Discord";
            headPart.ToolTip = !KeysReady ? "Set up Discord deafen (click)" : deaf ? "Deafened in Discord: click to undeafen" : "Click to deafen in Discord";

            var panel = panelView;
            if (panel != null && Host.PanelWidget == this) panel.Update();
        }

        /// <summary>Press Discord's Toggle Mute keybind (or show how to set it up).</summary>
        public void ToggleMute()
        {
            if (!KeysReady) { OpenPanel(); return; }
            if (!Src.Press(MuteKey)) return;
            bool m = Muted, d = Deafened;
            DiscordLogic.ToggleMute(ref m, ref d);
            SetMuteState(m, d);
            Refresh();
        }

        /// <summary>Press Discord's Toggle Deafen keybind (or show how to set it up).</summary>
        public void ToggleDeafen()
        {
            if (!KeysReady) { OpenPanel(); return; }
            if (!Src.Press(DeafenKey)) return;
            bool m = Muted, d = Deafened;
            DiscordLogic.ToggleDeafen(ref m, ref d);
            SetMuteState(m, d);
            Refresh();
        }

        /// <summary>Discord was muted / unmuted some other way: just set the icons back to "on".</summary>
        public void ResetStatus() { SetMuteState(false, false); Refresh(); }

        void OpenPanel() { if (Host.PanelWidget != this) Host.TogglePanel(this); }

        /// <summary>Was the click on this element? (The bar reports clicks for the whole item.)</summary>
        static bool CursorOn(FrameworkElement el, bool sideways)
        {
            try
            {
                if (el == null || el.Visibility != Visibility.Visible || PresentationSource.FromVisual(el) == null) return false;
                POINT p;
                if (!Native.GetCursorPos(out p)) return false;
                var local = el.PointFromScreen(new Point(p.X, p.Y));
                // a bottom / top taskbar: the icon's width, top to bottom of the bar; a side one: on the icon itself
                if (sideways) return local.Y >= -2 && local.Y <= el.ActualHeight + 2 && local.X >= -2 && local.X <= el.ActualWidth + 2;
                return local.X >= -2 && local.X <= el.ActualWidth + 2;
            }
            catch { return false; }
        }

        public override void OnClick()
        {
            if (CursorOn(micPart, Vertical)) ToggleMute();
            else if (CursorOn(headPart, Vertical)) ToggleDeafen();
            else Host.TogglePanel(this);
        }

        DiscordPanel panelView;
        public DiscordPanel PanelView { get { return panelView; } }
        public override void BuildPanel(PanelBuilder p) { panelView = new DiscordPanel(this, p); }

        public override List<MenuEntry> MenuItems()
        {
            return new List<MenuEntry>
            {
                MenuEntry.Check("Show server and channel names", ShowNames, delegate { ShowNames = !ShowNames; Refresh(); }),
                MenuEntry.Item("Set mute / deafen keys…", delegate { AskKeys(); }),
                MenuEntry.Item("Reset mute / deafen status", delegate { ResetStatus(); }),
                MenuEntry.Item("Open Discord", delegate { Src.Open(); })
            };
        }

        public void AskKeys()
        {
            string m = InputDialog.Ask("Discord mute key", "The key combo you gave \"Toggle Mute\" in Discord (Settings > Keybinds).\nCtrl / Shift / Alt plus F1-F24, a letter or a number:", MuteKey);
            if (m == null) return;
            string d = InputDialog.Ask("Discord deafen key", "The key combo you gave \"Toggle Deafen\" in Discord:", DeafenKey);
            if (d == null) return;
            if (DiscordLogic.KeysText(m) == null || DiscordLogic.KeysText(d) == null || DiscordLogic.KeysText(m) == DiscordLogic.KeysText(d))
            {
                InputDialog.Tell("Discord keys", "Use two different combos like Ctrl+Shift+F9, made of Ctrl / Shift / Alt plus F1-F24, a letter or a number.");
                return;
            }
            MuteKey = DiscordLogic.KeysText(m);
            DeafenKey = DiscordLogic.KeysText(d);
            Refresh();
        }

        /// <summary>Sonar change shown at once on this item and the SteelSeries one.</summary>
        public void ChangeSonar(string key, double? volume, bool? mute)
        {
            Sonar.Set(key, volume, mute);
            foreach (var w in Host.Widgets.OfType<SonarWidget>()) w.Refresh();
            Refresh();
        }
    }

    // ---- pop-up -----------------------------------------------------------------------------------
    public class DiscordPanel
    {
        readonly DiscordWidget w;
        readonly TextBlock status, where, chatPct, micPct, muteText, deafText, keysLine;
        readonly Border muteBtn, deafBtn;
        readonly VolumeSlider chat, mic;
        readonly StackPanel voice, setup;
        readonly TextBlock noSonar;
        /// <summary>Discord's blurple, lightened enough to read as small text on the dark panel.</summary>
        static readonly Brush Blurple = Theme.B("#8c96f7");
        DateTime chatChanged = DateTime.MinValue, micChanged = DateTime.MinValue;


        public DiscordPanel(DiscordWidget w, PanelBuilder p)
        {
            this.w = w;
            var head = new DockPanel { Margin = new Thickness(0, 0, 32, 2) };
            status = Lumen.Text("", Lumen.Muted, 9, true);
            status.VerticalAlignment = VerticalAlignment.Bottom;
            status.Tag = "status";
            DockPanel.SetDock(status, Dock.Right);
            head.Children.Add(status);
            head.Children.Add(Lumen.Text("Discord", Lumen.Ink, 13, true));
            p.Add(head);
            where = Lumen.Text("", Lumen.Muted, 9.5);
            where.TextWrapping = TextWrapping.Wrap;
            where.Tag = "where";
            p.Add(where);

            // ---- Discord's own mute / deafen ----
            p.Head("IN DISCORD", Blurple);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            muteBtn = ToggleButton(SonarWidget.MicOn, "Mute", "btn:mute", out muteText, delegate { w.ToggleMute(); });
            deafBtn = ToggleButton(DiscordWidget.Headphones, "Deafen", "btn:deafen", out deafText, delegate { w.ToggleDeafen(); });
            deafBtn.Margin = new Thickness(8, 0, 0, 0);
            buttons.Children.Add(muteBtn);
            buttons.Children.Add(deafBtn);
            p.Add(buttons);
            keysLine = Lumen.Text("", Lumen.Muted, 8);
            keysLine.TextWrapping = TextWrapping.Wrap;
            keysLine.Margin = new Thickness(0, 5, 0, 0);
            keysLine.Tag = "keysline";
            p.Add(keysLine);

            // first time: how to set up the keybinds
            setup = new StackPanel { Margin = new Thickness(0, 6, 0, 0), Tag = "setup" };
            var steps = Lumen.Text("", Lumen.Ink, 9);
            steps.TextWrapping = TextWrapping.Wrap;
            steps.Tag = "steps";
            setup.Children.Add(steps);
            var links = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            links.Children.Add(Lumen.Link("Done, they're set", "keysdone", delegate { w.KeysReady = true; w.Refresh(); }));
            links.Children.Add(Lumen.Link("Use different keys…", "keysedit", delegate { w.AskKeys(); }));
            ((FrameworkElement)links.Children[1]).Margin = new Thickness(14, 0, 0, 0);
            setup.Children.Add(links);
            p.Add(setup);

            // ---- Sonar volumes ----
            p.Head("VOLUME (SONAR)", SonarLogic.Color("chatRender"));
            voice = new StackPanel();
            chat = Slider("Chat", SonarLogic.Color("chatRender"), SonarWidget.Speaker, "slider:chat", out chatPct);
            voice.Children.Add((FrameworkElement)chat.Parent);
            mic = Slider("Mic", SonarLogic.Color(SonarLogic.Mic), SonarWidget.MicOn, "slider:mic", out micPct);
            voice.Children.Add((FrameworkElement)mic.Parent);
            chat.ValueChanged += delegate(double v) { chatChanged = DateTime.UtcNow; Move("chatRender", v); };
            mic.ValueChanged += delegate(double v) { micChanged = DateTime.UtcNow; Move(SonarLogic.Mic, v); };
            p.Add(voice);
            noSonar = Lumen.Text("Chat volume, mic level and call status come from SteelSeries Sonar, which isn't running.", Lumen.Muted, 9);
            noSonar.TextWrapping = TextWrapping.Wrap;
            noSonar.Tag = "nosonar";
            p.Add(noSonar);

            var open = Lumen.Link("Open Discord ↗", "open", delegate { w.Src.Open(); });
            open.Margin = new Thickness(0, 12, 0, 0);
            p.Add(open);
            var note = Lumen.Text("Discord doesn't share messages, unread counts or who's in your call with other apps.", Lumen.Muted, 8);
            note.TextWrapping = TextWrapping.Wrap;
            note.Margin = new Thickness(0, 6, 0, 0);
            p.Add(note);
            Update();
        }

        static Border ToggleButton(string glyph, string label, string tag, out TextBlock text, Action click)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var ic = SonarWidget.Icon(glyph, Lumen.Ink, 10.5);
            ic.VerticalAlignment = VerticalAlignment.Center;
            ic.Margin = new Thickness(0, 0, 6, 0);
            row.Children.Add(ic);
            text = Lumen.Text(label, Lumen.Ink, 9.5, true);
            text.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(text);
            var b = new Border { Child = row, Padding = new Thickness(12, 5, 14, 5), CornerRadius = Lumen.RadiusMd, BorderThickness = new Thickness(1),
                                 BorderBrush = Lumen.Edge, Background = Lumen.Surface2, Cursor = Cursors.Hand, Tag = tag, MinWidth = 104 };
            b.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; click(); };
            return b;
        }

        VolumeSlider Slider(string label, Brush color, string glyph, string tag, out TextBlock pct)
        {
            var line = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            var ic = SonarWidget.Icon(glyph, Lumen.Muted, 10.5);
            ic.Width = 24;
            ic.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(ic, Dock.Left);
            line.Children.Add(ic);
            var name = Lumen.Text(label, color, 9.5, true);
            name.Width = 40;
            name.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(name, Dock.Left);
            line.Children.Add(name);
            pct = Lumen.Text("–", Lumen.Ink, 9.5, true);
            pct.Width = 48;
            pct.TextAlignment = TextAlignment.Right;
            pct.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(pct, Dock.Right);
            line.Children.Add(pct);
            var slider = new VolumeSlider { Margin = new Thickness(4, 0, 4, 0), FillColor = Lumen.Of(color), Tag = tag };
            line.Children.Add(slider);
            return slider;
        }

        void Move(string key, double v)
        {
            var c = SonarSource.For(w.Host).State;
            var ch = c == null ? null : c.Get(key);
            if (ch == null) return;
            w.ChangeSonar(key, v, ch.Muted && v > 0.001 ? (bool?)false : null);
        }

        /// <summary>UI thread: show the newest reading.</summary>
        public void Update()
        {
            var s = w.Src.State ?? new DiscordState();
            var v = s.View;
            status.Text = !s.Running ? "Not running" : s.InCall == true ? "● In a call" : s.InCall == false ? "Not in a call" : "";
            status.Foreground = s.InCall == true ? Lumen.Success : Lumen.Muted;
            if (!s.Running) where.Text = "Discord isn't running.";
            else if (v == null) where.Text = "Discord is in the tray.";
            else if (!w.ShowNames) where.Text = "Names are hidden (right-click the item to show them).";
            else if (v.Server.Length > 0) where.Text = "Looking at " + v.Channel + " in " + v.Server;
            else where.Text = v.Channel.Length > 0 ? "Looking at " + v.Channel : "Discord is open.";

            bool ready = w.KeysReady, muted = w.Muted || w.Deafened, deaf = w.Deafened;
            Paint(muteBtn, muteText, muted, muted ? "Muted" : "Mute", muted ? SonarWidget.MicOff : SonarWidget.MicOn, ready);
            Paint(deafBtn, deafText, deaf, deaf ? "Deafened" : "Deafen", DiscordWidget.Headphones, ready);
            setup.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
            ((TextBlock)setup.Children[0]).Text = "To use these, give Discord two keybinds (Settings › Keybinds › Add a keybind):\n"
                + "   Toggle Mute  →  " + w.MuteKey + "\n   Toggle Deafen  →  " + w.DeafenKey;
            keysLine.Text = ready ? "These press your Discord keybinds (" + w.MuteKey + " / " + w.DeafenKey + "). If you mute inside Discord, right-click the item › Reset mute / deafen status." : "";
            keysLine.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;

            var sonar = SonarSource.For(w.Host).State;
            var c = sonar == null ? null : sonar.Get("chatRender");
            var m = sonar == null ? null : sonar.Get(SonarLogic.Mic);
            voice.Visibility = c != null || m != null ? Visibility.Visible : Visibility.Collapsed;
            noSonar.Visibility = c != null || m != null ? Visibility.Collapsed : Visibility.Visible;
            Show(chat, chatPct, c, chatChanged);
            Show(mic, micPct, m, micChanged);
        }

        static void Paint(Border b, TextBlock text, bool on, string label, string glyph, bool ready)
        {
            text.Text = label;
            var ic = (TextBlock)((StackPanel)b.Child).Children[0];
            ic.Text = glyph;
            var fg = on ? Lumen.Danger : ready ? Lumen.Ink : Lumen.Muted;
            text.Foreground = fg; ic.Foreground = fg;
            b.BorderBrush = on ? Lumen.Danger : Lumen.Edge;
            b.Background = Lumen.Surface2;
        }

        static void Show(VolumeSlider slider, TextBlock pct, SonarChannel c, DateTime changed)
        {
            slider.IsEnabled = c != null;
            if (c == null) { pct.Text = "–"; return; }
            pct.Text = c.Muted ? "muted" : SonarLogic.Pct(c.Volume);
            pct.Foreground = c.Muted ? Lumen.Danger : Lumen.Ink;
            slider.Opacity = c.Muted ? 0.45 : 1;
            if (SpotifyNowPlaying.ShouldSyncSlider(slider.IsDragging, changed, DateTime.UtcNow)) slider.Value = c.Volume;
        }
    }
}
