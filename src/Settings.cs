// The Settings window: general options, every widget's own options, and an editor for widgets you make yourself.
// SettingsView builds everything (so the self-test can drive it without a window); SettingsWindow just shows it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace TaskbarWidgets
{
    /// <summary>A flat button in the app's colours.</summary>
    public class UiButton : Border
    {
        public string Label;
        public Action OnClick;
        readonly Brush normal, hover;

        public UiButton(string label, Action onClick, bool primary = false, bool quiet = false)
        {
            Label = label;
            OnClick = onClick;
            normal = primary ? Lumen.Accent : quiet ? Brushes.Transparent : Lumen.Surface3;
            hover = primary ? Lumen.AccentHover : quiet ? Lumen.Surface2 : Lumen.Edge;
            Background = normal;
            CornerRadius = Lumen.RadiusMd;
            Padding = new Thickness(12, 7, 12, 7);
            Margin = new Thickness(0, 0, 8, 0);
            Cursor = Cursors.Hand;
            VerticalAlignment = VerticalAlignment.Center;
            Child = Lumen.Text(label, primary ? Lumen.OnAccent : Lumen.Ink, 10);
            MouseEnter += delegate { Background = hover; };
            MouseLeave += delegate { Background = normal; };
            MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; Click(); };
        }

        public void Click() { if (OnClick != null) OnClick(); }
    }

    /// <summary>An on / off switch.</summary>
    public class UiToggle : Border
    {
        public Action<bool> Changed;
        readonly Ellipse knob = new Ellipse { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
        bool on;

        public UiToggle(bool isOn, Action<bool> changed)
        {
            Changed = changed;
            Width = 40; Height = 24;
            CornerRadius = new CornerRadius(12);
            Cursor = Cursors.Hand;
            VerticalAlignment = VerticalAlignment.Center;
            Child = knob;
            Paint(isOn);
            MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; Click(); };
        }

        public bool On { get { return on; } }

        void Paint(bool v)
        {
            on = v;
            Background = v ? Lumen.Accent : Lumen.Surface3;
            knob.Fill = v ? Brushes.White : Lumen.Muted;
            knob.HorizontalAlignment = v ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            knob.Margin = new Thickness(3, 0, 3, 0);
        }

        public void Click()
        {
            Paint(!on);
            if (Changed != null) Changed(on);
        }
    }

    /// <summary>Pick one of a few: a row of pills (or colour dots).</summary>
    public class UiChoice : WrapPanel
    {
        public Action<string> Changed;
        public string Value { get; private set; }
        readonly List<KeyValuePair<string, Border>> pills = new List<KeyValuePair<string, Border>>();

        /// <param name="options">value, label and (optional) a colour to show as a dot instead of the label.</param>
        public UiChoice(string value, IEnumerable<string[]> options, Action<string> changed)
        {
            Changed = changed;
            foreach (var o in options)
            {
                string v = o[0];
                bool dot = o.Length > 2 && o[2] != null;
                var pill = new Border
                {
                    CornerRadius = new CornerRadius(dot ? 11 : 4), BorderThickness = new Thickness(dot ? 2 : 1), Cursor = Cursors.Hand,
                    Margin = new Thickness(0, 0, 6, 4), Padding = dot ? new Thickness(3) : new Thickness(10, 5, 10, 5), ToolTip = dot ? o[1] : null, Tag = v
                };
                if (dot) pill.Child = new Ellipse { Width = 12, Height = 12, Fill = Theme.B(o[2]) };
                else pill.Child = Lumen.Text(o[1], Lumen.Ink, 9.5);
                pill.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; Pick(v); };
                pills.Add(new KeyValuePair<string, Border>(v, pill));
                Children.Add(pill);
            }
            Paint(value);
        }

        void Paint(string value)
        {
            Value = value;
            foreach (var p in pills)
            {
                bool sel = p.Key == value;
                bool dot = p.Value.Child is Ellipse;
                p.Value.Background = dot ? Brushes.Transparent : sel ? Lumen.Accent : Lumen.Surface3;
                p.Value.BorderBrush = sel && dot ? Lumen.Ink : Brushes.Transparent;
            }
        }

        public void Pick(string value)
        {
            if (!pills.Any(p => p.Key == value)) return;
            Paint(value);
            if (Changed != null) Changed(value);
        }
    }

    public class SettingsView
    {
        public const double Width = 820, Height = 600;
        public const string General = "general", WidgetsPage = "widgets", Custom = "custom";

        public readonly Grid Root = new Grid();
        public readonly Border PreviewHost = new Border { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        readonly Host host;
        readonly StackPanel nav = new StackPanel { Margin = new Thickness(10, 14, 10, 10) };
        readonly ScrollViewer scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
        };
        TextBlock status;

        public string Page { get; private set; }
        /// <summary>The custom widget being edited (null = not editing).</summary>
        public CustomDef Draft { get; private set; }
        public bool DraftIsNew { get; private set; }
        public string StatusText { get { return status == null ? "" : status.Text; } }
        string sample, confirmDelete;

        public SettingsView(Host host)
        {
            this.host = host;
            Root.Background = Lumen.Surface1;
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(168) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var side = new Border { Background = Lumen.Bg, BorderBrush = Lumen.Edge, BorderThickness = new Thickness(0, 0, 1, 0), Child = nav };
            Root.Children.Add(side);
            var bar = Chrome.ScrollBarStyle;
            if (bar != null) scroll.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = bar;
            Grid.SetColumn(scroll, 1);
            Root.Children.Add(scroll);
            Theme.Crisp(Root);
            Show(General);
        }

        // ---- navigation ------------------------------------------------------------------------------------
        public void Show(string page)
        {
            Page = page == WidgetsPage || page == Custom ? page : General;
            Draft = null;
            confirmDelete = null;
            Rebuild();
        }

        /// <summary>Build the current page again (after something changed), keeping the scroll position.</summary>
        public void Rebuild()
        {
            double offset = scroll.VerticalOffset;
            nav.Children.Clear();
            var title = Lumen.Overline("TASKBAR WIDGETS");
            title.Margin = new Thickness(10, 0, 0, 10);
            nav.Children.Add(title);
            NavItem(General, "General");
            NavItem(WidgetsPage, "Widgets");
            NavItem(Custom, "My widgets");

            var page = new StackPanel { Margin = new Thickness(26, 18, 26, 22) };
            status = null;
            if (Draft != null) BuildEditor(page);
            else if (Page == WidgetsPage) BuildWidgets(page);
            else if (Page == Custom) BuildCustomList(page);
            else BuildGeneral(page);
            scroll.Content = page;
            scroll.ScrollToVerticalOffset(offset);
        }

        void NavItem(string page, string label)
        {
            bool sel = Page == page;
            var b = new UiButton(label, delegate { Show(page); }, false, true) { Tag = "nav:" + page, Margin = new Thickness(0, 0, 0, 2), Padding = new Thickness(10, 6, 10, 7) };
            ((TextBlock)b.Child).Foreground = sel ? Lumen.Ink : Lumen.Muted;
            ((TextBlock)b.Child).FontWeight = sel ? FontWeights.SemiBold : FontWeights.Medium;
            if (sel) { b.Background = Lumen.AccentSoft; b.MouseLeave += delegate { b.Background = Lumen.AccentSoft; }; }
            nav.Children.Add(b);
        }

        /// <summary>Rebuild a moment later: lets a menu action (which may finish in the background) settle first.</summary>
        void Later()
        {
            Rebuild();
            try
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
                t.Tick += delegate { t.Stop(); if (Draft == null) host.Try("settings refresh", Rebuild); };
                t.Start();
            }
            catch { }
        }

        // ---- building blocks --------------------------------------------------------------------------------
        static TextBlock Title(string text)
        {
            var t = Lumen.Text(text, Lumen.Ink, 15, true);
            t.Margin = new Thickness(0, 0, 0, 4);
            return t;
        }

        static TextBlock Note(string text, double pt = 9)
        {
            var t = Lumen.Text(text, Lumen.Muted, pt);
            t.TextWrapping = TextWrapping.Wrap;
            return t;
        }

        static Border Card(UIElement child)
        {
            return new Border
            {
                Background = Lumen.Surface2, CornerRadius = Lumen.RadiusMd,
                Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 12, 0, 0), Child = child
            };
        }

        /// <summary>A switch with its label (and an optional line under it).</summary>
        static FrameworkElement ToggleRow(string label, string note, bool on, Action<bool> changed, string tag = null, FrameworkElement extra = null)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4), LastChildFill = true };
            var t = new UiToggle(on, changed) { Tag = tag ?? "toggle:" + label, Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(t, Dock.Right);
            row.Children.Add(t);
            if (extra != null) { DockPanel.SetDock(extra, Dock.Right); row.Children.Add(extra); }
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Lumen.Text(label, Lumen.Ink, 10));
            if (note != null) text.Children.Add(Note(note, 8.5));
            row.Children.Add(text);
            return row;
        }

        static TextBox Box(string text, Action<string> changed, string tag, double width = 0)
        {
            var b = new TextBox
            {
                Text = text ?? "", Style = Lumen.TextInput, Tag = tag,
                HorizontalAlignment = width > 0 ? HorizontalAlignment.Left : HorizontalAlignment.Stretch
            };
            if (width > 0) b.Width = width;
            if (changed != null) b.TextChanged += delegate { changed(b.Text); };
            return b;
        }

        static void Field(Panel into, string label, UIElement control, string hint = null)
        {
            var g = new Grid { Margin = new Thickness(0, 5, 0, 5) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(128) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var l = Lumen.Text(label, Lumen.Muted, 9.5);
            l.VerticalAlignment = VerticalAlignment.Top;
            l.Margin = new Thickness(0, 9, 8, 0);
            g.Children.Add(l);
            var right = new StackPanel();
            right.Children.Add(control);
            if (hint != null) { var h = Note(hint, 8); h.Margin = new Thickness(0, 3, 0, 0); right.Children.Add(h); }
            Grid.SetColumn(right, 1);
            g.Children.Add(right);
            into.Children.Add(g);
        }

        static WrapPanel Buttons(params UiButton[] buttons)
        {
            var w = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (var b in buttons) if (b != null) { b.Margin = new Thickness(0, 0, 8, 6); w.Children.Add(b); }
            return w;
        }

        // ---- General ---------------------------------------------------------------------------------------
        /// <summary>Self-test: stand in for the Windows start-up entry (so a test never touches the real one).</summary>
        public static Func<bool> StartupIsOn = Startup.IsOn;
        public static Action StartupToggle = Startup.Toggle;

        void BuildGeneral(StackPanel page)
        {
            page.Children.Add(Title("General"));
            page.Children.Add(Note("Drag a widget along the taskbar to move it. Right-click any widget for its own menu."));

            var start = new StackPanel();
            start.Children.Add(ToggleRow("Start with Windows", "Open Taskbar Widgets when you sign in.", StartupIsOn(),
                delegate { host.Try("start with Windows", StartupToggle); Rebuild(); }, "toggle:startup"));
            page.Children.Add(Card(start));

            page.Children.Add(Card(BuildProfiles()));

            var layout = new StackPanel();
            layout.Children.Add(Lumen.Text("Layout", Lumen.Ink, 10.5, true));
            layout.Children.Add(Note("Reset puts every widget back in a row on the main taskbar. Which widgets are on or off stays the same.", 8.5));
            layout.Children.Add(Buttons(new UiButton("Reset layout", delegate { host.ResetLayout(); Say("Layout reset."); })));
            page.Children.Add(Card(layout));

            var app = new StackPanel();
            app.Children.Add(Lumen.Text("App", Lumen.Ink, 10.5, true));
            app.Children.Add(Note("Your settings are saved in config.json in the app folder.", 8.5));
            app.Children.Add(Buttons(
                new UiButton("Open app folder", delegate { if (!host.Headless) Process.Start(Host.AppDir); }),
                new UiButton("Restart", delegate { if (!host.Headless) Program.Restart(); }),
                new UiButton("Quit", delegate { if (!host.Headless) Program.Quit(); })));
            page.Children.Add(Card(app));

            status = Note("");
            status.Margin = new Thickness(0, 10, 0, 0);
            page.Children.Add(status);
        }

        // ---- profiles ----------------------------------------------------------------------------------------
        /// <summary>Asks for a line of text (title, prompt, starting text). The self-test swaps it out.</summary>
        public static Func<string, string, string, string> AskText = InputDialog.Ask;

        FrameworkElement BuildProfiles()
        {
            var cfg = host.Config;
            var box = new StackPanel();
            box.Children.Add(Lumen.Text("Profiles", Lumen.Ink, 10.5, true));
            box.Children.Add(Note("A profile remembers which widgets are on, where they sit and their order. Each PC uses its own, so a desktop and a laptop "
                + "sharing this folder can look different. Widget options (weather location, teams, your own widgets) are shared by all of them.", 8.5));
            string current = cfg.Profile;
            foreach (string name in cfg.Profiles)
            {
                string profile = name;
                bool mine = profile == current;
                var others = cfg.PcsUsing(profile).Where(pc => pc != cfg.Machine).ToList();
                var row = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 6, 0, 0) };
                var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(right, Dock.Right);
                if (!mine) right.Children.Add(new UiButton("Use on this PC", delegate { UseProfile(profile); }) { Tag = "use:" + profile });
                right.Children.Add(new UiButton("Rename", delegate
                {
                    string n = AskText("Rename profile", "New name for “" + profile + "”:", profile);
                    if (n != null) RenameProfile(profile, n);
                }) { Tag = "rename:" + profile });
                if (!mine && others.Count == 0)
                {
                    bool confirming = confirmDelete == "profile:" + profile;
                    right.Children.Add(new UiButton(confirming ? "Really delete?" : "Delete", delegate
                    {
                        if (confirmDelete == "profile:" + profile) DeleteProfile(profile);
                        else { confirmDelete = "profile:" + profile; Rebuild(); }
                    }) { Tag = "delprofile:" + profile, Margin = new Thickness(0) });
                }
                row.Children.Add(right);
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var title = Lumen.Text(profile, Lumen.Ink, 10, mine);
                title.TextTrimming = TextTrimming.CharacterEllipsis;
                text.Children.Add(title);
                var used = new List<string>();
                if (mine) used.Add("this PC (" + cfg.Machine + ")");
                used.AddRange(others);
                var sub = Note(used.Count > 0 ? "Used by " + string.Join(", ", used) : "Not in use", 8.5);
                sub.Tag = "usedby:" + profile;
                text.Children.Add(sub);
                row.Children.Add(text);
                box.Children.Add(row);
            }
            box.Children.Add(Buttons(new UiButton("New profile…", delegate
            {
                string n = AskText("New profile", "Name for the new profile.\nIt starts as a copy of “" + cfg.Profile + "”, and this PC switches to it.", "");
                if (n != null) NewProfile(n);
            }) { Tag = "newprofile" }));
            return box;
        }

        public bool UseProfile(string name)
        {
            bool ok = host.SwitchProfile(name);
            confirmDelete = null;
            Rebuild();
            Say(ok ? "This PC now uses “" + name + "”." : "That profile isn't there any more.", !ok);
            return ok;
        }

        /// <summary>Make a profile (a copy of the one in use) and switch this PC to it. Returns its name, or null.</summary>
        public string NewProfile(string name)
        {
            string made = host.Config.NewProfile(name);
            if (made == null) { Say("Type a name for the profile.", true); return null; }
            host.SwitchProfile(made);
            Rebuild();
            Say("Made “" + made + "”. This PC now uses it.");
            return made;
        }

        public bool RenameProfile(string oldName, string newName)
        {
            bool ok = host.Config.RenameProfile(oldName, newName);
            if (ok) host.Config.Save();
            Rebuild();
            Say(ok ? "Renamed." + NotOnDisk() : "That name is empty or already taken.", !ok || !host.Config.LastSaveOk);
            return ok;
        }

        public bool DeleteProfile(string name)
        {
            bool ok = host.Config.DeleteProfile(name);
            if (ok) host.Config.Save();
            confirmDelete = null;
            Rebuild();
            Say(ok ? "Deleted “" + name + "”." + NotOnDisk() : "A profile that a PC is using can't be deleted.", !ok || !host.Config.LastSaveOk);
            return ok;
        }

        /// <summary>Another widget's editor is open (maybe with unsaved changes): keep it, and say why, rather than
        /// throwing those changes away to open this one.</summary>
        public bool KeepOpenEdit(string widgetId)
        {
            if (Draft == null || Draft.Id == widgetId || "custom." + Draft.Id == widgetId) return false;   // the bar's ids are "custom.<id>"
            Say("Save or cancel “" + Draft.Name + "” first, then edit the other widget.", true);
            return true;
        }

        void Say(string text, bool problem = false)
        {
            if (status == null) return;
            status.Foreground = problem ? Lumen.Warning : Lumen.Success;
            status.Text = text ?? "";
        }

        // ---- Widgets (the built-in ones and their options) ----------------------------------------------------
        public static string PluginName(string plugin)
        {
            switch (plugin)
            {
                case "steelseries": return "SteelSeries Sonar";
                case "audio": return "Audio visualizer";
                case "canvas": return "Canvas";
                default: return string.IsNullOrEmpty(plugin) ? "" : char.ToUpperInvariant(plugin[0]) + plugin.Substring(1);
            }
        }

        void BuildWidgets(StackPanel page)
        {
            page.Children.Add(Title("Widgets"));
            page.Children.Add(Note("Turn items on or off, change each widget's options, and use the arrows to change the order of the items inside a widget (top of the list = leftmost on the taskbar)."));
            foreach (var sec in host.SectionsToList())
            {
                var items = sec.Widgets.Where(w => !(w is HandleWidget) && !(w is CustomWidget)).ToList();
                if (items.Count == 0) continue;
                var card = new StackPanel();
                card.Children.Add(Lumen.Text(PluginName(PerScreen.KindOf(sec.Plugin)), Lumen.Ink, 10.5, true));
                foreach (var w in items)
                {
                    var item = w;
                    StackPanel arrows = null;
                    if (items.Count > 1)
                    {
                        // order on the taskbar: the list here is left to right
                        arrows = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                        foreach (int dir in new[] { -1, 1 })
                        {
                            int d = dir;
                            bool can = host.CanMoveItem(item, d, false);
                            var b = new UiButton(d < 0 ? "▲" : "▼", delegate { if (host.MoveItem(item, d, false)) Rebuild(); })
                            {
                                Tag = (d < 0 ? "up:" : "down:") + item.Id, Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6, 1, 6, 2),
                                ToolTip = d < 0 ? "Move earlier (left on the taskbar)" : "Move later (right on the taskbar)", Opacity = can ? 1 : 0.3, IsHitTestVisible = can
                            };
                            ((TextBlock)b.Child).FontSize = 9;
                            arrows.Children.Add(b);
                        }
                    }
                    card.Children.Add(ToggleRow(item.Title ?? item.Id, null, host.IsItemEnabled(item),
                        delegate(bool on) { host.SetEnabled(item, on); Later(); }, "show:" + item.Id, arrows));
                }

                // the same options the right-click menu has
                var seen = new HashSet<string>();
                var buttons = new List<UiButton>();
                var checks = new List<FrameworkElement>();
                foreach (var w in items)
                {
                    List<MenuEntry> own = null;
                    var ww = w;
                    host.Try(w.Id + ".MenuItems", delegate { own = ww.MenuItems(); });
                    foreach (var e in own ?? new List<MenuEntry>())
                    {
                        if (e == null || e.IsHeader || e.IsSeparator || e.Action == null || string.IsNullOrEmpty(e.Label) || !seen.Add(e.Label)) continue;
                        var entry = e;
                        Action run = delegate { host.Try("settings: " + entry.Label, entry.Action); Later(); };
                        if (e.Checked != null) checks.Add(ToggleRow(e.Label, null, e.Checked == true, delegate { run(); }, "opt:" + sec.Plugin + ":" + e.Label));
                        else buttons.Add(new UiButton(e.Label, run) { Tag = "opt:" + sec.Plugin + ":" + e.Label });
                    }
                }
                if (checks.Count > 0 || buttons.Count > 0)
                {
                    card.Children.Add(new Border { Height = 1, Background = Lumen.Edge, Margin = new Thickness(0, 6, 0, 4) });
                    foreach (var c in checks) card.Children.Add(c);
                    if (buttons.Count > 0) card.Children.Add(Buttons(buttons.ToArray()));
                }
                page.Children.Add(Card(card));
            }
        }

        // ---- My widgets: the list ----------------------------------------------------------------------------
        static readonly string[][] KindBlurbs =
        {
            new[] { CustomDef.Text_, "Text", "A label, note or symbol" },
            new[] { CustomDef.Clock, "Clock", "Time or date, in any time zone" },
            new[] { CustomDef.Countdown, "Countdown", "Time left until a date" },
            new[] { CustomDef.Web, "Web value", "A number or text from a web address (JSON)" },
            new[] { CustomDef.Command_, "Command", "The first line a command prints" }
        };

        void BuildCustomList(StackPanel page)
        {
            page.Children.Add(Title("My widgets"));
            page.Children.Add(Note("Make your own widgets. Each one gets its own spot on the taskbar that you can drag around like the others."));
            // where "couldn't be written to config.json" shows after a save, duplicate or delete (nothing said it before)
            status = Note("");
            status.Margin = new Thickness(0, 6, 0, 0);
            page.Children.Add(status);

            var add = new StackPanel();
            add.Children.Add(Lumen.Text("Add a widget", Lumen.Ink, 10.5, true));
            bool full = host.CustomWidgets.Count() >= CustomStore.Max;
            if (full) add.Children.Add(Note("You have " + CustomStore.Max + " widgets, which is the most allowed. Delete one to add another.", 8.5));
            else
            {
                var grid = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
                foreach (var k in KindBlurbs)
                {
                    string kind = k[0];
                    var tile = new UiButton("+ " + k[1], delegate { NewCustom(kind); }) { Tag = "new:" + kind, Margin = new Thickness(0, 0, 8, 6), ToolTip = k[2] };
                    grid.Children.Add(tile);
                }
                add.Children.Add(grid);
            }
            page.Children.Add(Card(add));

            var list = host.CustomWidgets.ToList();
            if (list.Count == 0)
            {
                var empty = Note("Nothing here yet. Pick a type above to make your first one.");
                empty.Margin = new Thickness(2, 14, 0, 0);
                page.Children.Add(empty);
            }
            foreach (var w in list)
            {
                var item = w;
                var row = new DockPanel { LastChildFill = true };
                var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(right, Dock.Right);
                bool confirming = confirmDelete == item.Def.Id;
                right.Children.Add(new UiButton("Edit", delegate { EditCustom(item.Def.Id); }) { Tag = "edit:" + item.Def.Id });
                right.Children.Add(new UiButton("Copy", delegate { Duplicate(item.Def.Id); }) { Tag = "copy:" + item.Def.Id, ToolTip = "Make another one like this" });
                right.Children.Add(new UiButton(confirming ? "Really delete?" : "Delete", delegate
                {
                    if (confirmDelete == item.Def.Id) Delete(item.Def.Id);
                    else { confirmDelete = item.Def.Id; Rebuild(); }
                }) { Tag = "delete:" + item.Def.Id });
                right.Children.Add(new UiToggle(host.IsItemEnabled(item), delegate(bool on) { host.SetEnabled(item, on); Rebuild(); })
                    { Tag = "show:" + item.Id, ToolTip = "Show on the taskbar", Margin = new Thickness(4, 0, 0, 0) });
                row.Children.Add(right);
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var name = Lumen.Text(item.Title, Lumen.Ink, 10.5, true);
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                text.Children.Add(name);
                string shown = item.Shown;
                var sub = Lumen.Text(CustomLogic.KindName(item.Def.Kind) + (shown.Length > 0 ? "  ·  " + (item.Def.Icon.Length > 0 ? item.Def.Icon + " " : "") + shown : ""), Lumen.Muted, 8.5);
                sub.TextTrimming = TextTrimming.CharacterEllipsis;
                text.Children.Add(sub);
                row.Children.Add(text);
                page.Children.Add(Card(row));
            }
        }

        // ---- My widgets: actions (also driven by the self-test) -----------------------------------------------
        public void NewCustom(string kind)
        {
            if (host.CustomWidgets.Count() >= CustomStore.Max) return;
            Page = Custom;
            Draft = CustomDef.Starter(CustomDef.Kinds.Contains(kind) ? kind : CustomDef.Text_);
            DraftIsNew = true;
            sample = null;
            Rebuild();
            scroll.ScrollToTop();
        }

        public bool EditCustom(string idOrWidgetId)
        {
            var w = host.CustomWidgets.FirstOrDefault(x => x.Def.Id == idOrWidgetId || x.Id == idOrWidgetId);
            if (w == null) return false;
            Page = Custom;
            Draft = w.Def.Clone();
            DraftIsNew = false;
            sample = w.Value;
            Rebuild();
            scroll.ScrollToTop();
            return true;
        }

        public void Duplicate(string id)
        {
            var w = host.CustomWidgets.FirstOrDefault(x => x.Def.Id == id);
            if (w == null) return;
            var d = w.Def.Clone();
            d.Id = CustomStore.NewId();
            d.Name = (d.Name + " copy").Trim();
            host.SaveCustom(d);
            Rebuild();
            if (!host.Config.LastSaveOk) Say(NotOnDisk().Trim(), true);
        }

        public void Delete(string id)
        {
            host.DeleteCustom(id);
            confirmDelete = null;
            if (Draft != null && Draft.Id == id) Draft = null;
            Rebuild();
            if (!host.Config.LastSaveOk) Say(NotOnDisk().Trim(), true);
        }

        public void Cancel() { Draft = null; Rebuild(); }

        /// <summary>Save what's in the editor. False (with the reason in the status line) if something is missing.</summary>
        public bool Save()
        {
            if (Draft == null) return false;
            var d = Draft.Clone();
            d.Clean();
            string problem = d.Problem();
            if (problem != null) { Say(problem, true); return false; }
            var w = host.SaveCustom(d);
            if (w == null) { Say("Couldn't add it (there are already " + CustomStore.Max + ").", true); return false; }
            if (sample != null && w.Value == null && (d.Kind == CustomDef.Web || d.Kind == CustomDef.Command_))
            {
                w.SetValue(sample);   // the value "Test" just fetched: show it right away
                host.NotifyUpdated(w, true);
            }
            Draft = null;
            Rebuild();
            if (!host.Config.LastSaveOk) Say(NotOnDisk().Trim(), true);
            return true;
        }

        /// <summary>"" normally; a warning when config.json couldn't be written (busy, or unreadable since startup).</summary>
        string NotOnDisk()
        {
            return host.Config.LastSaveOk ? "" : " But it couldn't be written to config.json (see widget.log), so it may be lost when the widgets restart.";
        }

        /// <summary>Try the web address / command now and show what comes back.</summary>
        public void Test(bool wait = false)
        {
            if (Draft == null) return;
            var d = Draft.Clone();
            d.Clean();
            string problem = d.Problem();
            if (problem != null) { Say(problem, true); return; }
            Say("Trying it…");
            if (status != null) status.Foreground = Lumen.Muted;
            string v = null, err = null;
            Action work = delegate
            {
                try { v = CustomLogic.ValueOf(d, DateTime.UtcNow); }
                catch (Exception e) { err = e.Message; }
            };
            Action done = delegate
            {
                if (Draft == null || Draft.Id != d.Id) return;
                // tested something that has been edited since (or turned into another kind): that answer is old
                if ((Draft.Kind != d.Kind || (Draft.Url ?? "").Trim() != (d.Url ?? "") || (Draft.Path ?? "").Trim() != (d.Path ?? "") || (Draft.Command ?? "").Trim() != (d.Command ?? "")))
                { Say("That answer was for the settings before your edit. Test again."); return; }
                if (v != null) { sample = v; Say("It works. Got: " + CustomLogic.Shorten(v, 60)); }
                else Say("That didn't work: " + err, true);
                RefreshPreview();
            };
            if (wait) { work(); done(); }
            else host.RunInBackground("custom widget test", work, done);
        }

        public void RefreshPreview()
        {
            if (Draft == null) return;
            try { PreviewHost.Child = CustomWidget.Preview(Draft, sample ?? "123"); }
            catch (Exception e) { Log.Error("custom widget preview", e); }
        }

        // ---- My widgets: the editor --------------------------------------------------------------------------
        static readonly string[] IconPicks = { "★", "●", "♥", "⚡", "⏰", "☕", "📈", "💰", "🎮", "📅", "✉", "🔔" };

        void BuildEditor(StackPanel page)
        {
            var d = Draft;
            page.Children.Add(Title(DraftIsNew ? "New " + CustomLogic.KindName(d.Kind).ToLowerInvariant() + " widget" : "Edit widget"));

            // how it will look, on a strip the colour of the taskbar
            var strip = new Border { Background = Theme.Taskbar, CornerRadius = Lumen.RadiusMd, Height = 48, Margin = new Thickness(0, 8, 0, 8) };
            var stripGrid = new Grid();
            var tag = Lumen.Overline("PREVIEW", Lumen.Subtle);
            tag.HorizontalAlignment = HorizontalAlignment.Left; tag.VerticalAlignment = VerticalAlignment.Top; tag.Margin = new Thickness(10, 5, 0, 0);
            stripGrid.Children.Add(tag);
            if (PreviewHost.Parent is Panel) ((Panel)PreviewHost.Parent).Children.Remove(PreviewHost);
            stripGrid.Children.Add(PreviewHost);
            strip.Child = stripGrid;
            page.Children.Add(strip);

            Action touch = RefreshPreview;
            var what = new StackPanel();
            Field(what, "Name", Box(d.Name, delegate(string s) { d.Name = s; }, "f:name"), "Shown in menus and in this list.");
            Field(what, "Type", new UiChoice(d.Kind, KindBlurbs.Select(k => new[] { k[0], k[1] }), SetKind) { Tag = "f:kind" });

            if (d.Kind == CustomDef.Text_)
                Field(what, "Text", Box(d.Text, delegate(string s) { d.Text = s; touch(); }, "f:text"));
            if (d.Kind == CustomDef.Clock)
            {
                var fmt = Box(d.Format, delegate(string s) { d.Format = s; touch(); }, "f:format", 220);
                var picks = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
                foreach (string f in new[] { "h:mm tt", "HH:mm", "h:mm:ss tt", "ddd MMM d", "ddd h:mm tt", "yyyy-MM-dd" })
                {
                    string ff = f;
                    picks.Children.Add(new UiButton(CustomLogic.ClockText(f, d.Zone, DateTime.UtcNow), delegate { fmt.Text = ff; })
                        { Tag = "fmt:" + f, Margin = new Thickness(0, 0, 6, 4), Padding = new Thickness(8, 2, 8, 3) });
                }
                var fs = new StackPanel(); fs.Children.Add(fmt); fs.Children.Add(picks);
                Field(what, "Format", fs, "h hour · mm minutes · ss seconds · tt AM/PM · HH 24-hour · ddd day · MMM month · d date · yyyy year");
                Field(what, "Time zone", Box(d.Zone, delegate(string s) { d.Zone = s; touch(); }, "f:zone", 220),
                    "Leave empty for your own time. Or type a city or zone: Tokyo, London, Pacific, UTC.");
            }
            if (d.Kind == CustomDef.Countdown)
                Field(what, "Count down to", Box(d.Target, delegate(string s) { d.Target = s; touch(); }, "f:target", 220), "A date, with a time if you like: 2026-12-25 or 2026-12-25 18:00");
            if (d.Kind == CustomDef.Web)
            {
                Field(what, "Web address", Box(d.Url, delegate(string s) { if (s != d.Url) sample = null; d.Url = s; }, "f:url"), "A page that replies with JSON or plain text. It is fetched as-is, with nothing about you added.");
                Field(what, "Value to show", Box(d.Path, delegate(string s) { if (s != d.Path) sample = null; d.Path = s; }, "f:path", 300),
                    "Where the value is in the JSON, like  bitcoin.usd  or  data[0].price. Leave empty to show the first line of the reply.");
            }
            if (d.Kind == CustomDef.Command_)
                Field(what, "Command", Box(d.Command, delegate(string s) { if (s != d.Command) sample = null; d.Command = s; }, "f:command"),
                    "Runs hidden, as you, and shows the first line it prints. Only use commands you trust. Example:  powershell -NoProfile -Command \"(Get-Process).Count\"");
            if (d.Kind == CustomDef.Web || d.Kind == CustomDef.Command_)
            {
                Field(what, "Update every", new UiChoice(NearestInterval(d), IntervalOptions(d.Kind), delegate(string s) { d.Interval = int.Parse(s, CultureInfo.InvariantCulture); }) { Tag = "f:interval" });
                Field(what, "Round numbers", new UiChoice(d.Decimals.ToString(CultureInfo.InvariantCulture),
                    new[] { new[] { "-1", "Leave as is" }, new[] { "0", "0" }, new[] { "1", "0.0" }, new[] { "2", "0.00" }, new[] { "3", "0.000" } },
                    delegate(string s) { d.Decimals = int.Parse(s, CultureInfo.InvariantCulture); touch(); }) { Tag = "f:decimals" });
            }
            if (d.Kind != CustomDef.Text_)
                Field(what, "Show as", Box(d.Text, delegate(string s) { d.Text = s; touch(); }, "f:text"),
                    "{value} is swapped for the " + (d.Kind == CustomDef.Clock ? "time" : d.Kind == CustomDef.Countdown ? "time left" : "value") + ". Example:  BTC ${value}");
            page.Children.Add(Card(what));

            var look = new StackPanel();
            look.Children.Add(Lumen.Text("Look", Lumen.Ink, 10.5, true));
            var icon = Box(d.Icon, delegate(string s) { d.Icon = s.Trim(); touch(); }, "f:icon", 60);
            icon.MaxLength = 8;
            var iconRow = new WrapPanel();
            icon.Margin = new Thickness(0, 0, 8, 4);
            iconRow.Children.Add(icon);
            foreach (string ic in IconPicks)
            {
                string pick = ic;
                var b = new UiButton(ic, delegate { icon.Text = icon.Text == pick ? "" : pick; }) { Margin = new Thickness(0, 0, 4, 4), Padding = new Thickness(6, 2, 6, 3) };
                ((TextBlock)b.Child).FontFamily = Theme.Emoji;
                iconRow.Children.Add(b);
            }
            Field(look, "Icon", iconRow, "Optional. Pick one or type any symbol or emoji.");
            Field(look, "Small label", Box(d.Caption, delegate(string s) { d.Caption = s; touch(); }, "f:caption", 160), "Optional. A tiny caption under the text, like CPU or RAM on the system widget.");
            Field(look, "Colour", new UiChoice(ColorValue(d.Color), CustomLogic.Colors, delegate(string s) { d.Color = s; touch(); }) { Tag = "f:color" });
            Field(look, "Size", new UiChoice(NearestSize(d.Size), new[] { new[] { "8.5", "Small" }, new[] { "10", "Normal" }, new[] { "12", "Large" }, new[] { "14", "Huge" } },
                delegate(string s) { d.Size = double.Parse(s, CultureInfo.InvariantCulture); touch(); }) { Tag = "f:size" });
            Field(look, "Bold", new UiToggle(d.Bold, delegate(bool on) { d.Bold = on; touch(); }) { Tag = "f:bold", HorizontalAlignment = HorizontalAlignment.Left });
            page.Children.Add(Card(look));

            var click = new StackPanel();
            click.Children.Add(Lumen.Text("When clicked", Lumen.Ink, 10.5, true));
            Field(click, "Open", Box(d.Click, delegate(string s) { d.Click = s; }, "f:click"),
                "Optional. A web address, file, folder or app to open. Leave empty to show a small pop-up with the details.");
            page.Children.Add(Card(click));

            status = Note("");
            status.Margin = new Thickness(0, 10, 0, 0);
            page.Children.Add(status);
            bool testable = d.Kind == CustomDef.Web || d.Kind == CustomDef.Command_;
            string id = d.Id;
            page.Children.Add(Buttons(
                new UiButton(DraftIsNew ? "Add to taskbar" : "Save", delegate { Save(); }, true) { Tag = "save" },
                testable ? new UiButton("Test", delegate { Test(); }) { Tag = "test" } : null,
                new UiButton("Cancel", Cancel) { Tag = "cancel" },
                // shared by both PCs: one misclick would remove it everywhere, so ask once (as the list does)
                DraftIsNew ? null : new UiButton(confirmDelete == "edit:" + id ? "Really delete?" : "Delete", delegate
                {
                    if (confirmDelete == "edit:" + id) Delete(id);
                    else { confirmDelete = "edit:" + id; Rebuild(); }
                }) { Tag = "delete" }));
            RefreshPreview();
        }

        void SetKind(string kind)
        {
            if (Draft == null || Draft.Kind == kind) return;
            var starter = CustomDef.Starter(kind);
            string oldDefaultName = CustomDef.Starter(Draft.Kind).Name;
            bool hadDefaultText = Draft.Text.Trim().Length == 0 || Draft.Text == CustomDef.Starter(Draft.Kind).Text;
            Draft.Kind = kind;
            if (Draft.Name.Trim().Length == 0 || Draft.Name == oldDefaultName) Draft.Name = starter.Name;
            if (hadDefaultText) Draft.Text = starter.Text;
            if (Draft.Format.Length == 0) Draft.Format = starter.Format;
            if (Draft.Target.Length == 0) Draft.Target = starter.Target;
            Draft.Interval = Math.Max(Draft.Interval, CustomDef.MinInterval(kind));
            sample = null;
            Rebuild();
        }

        static IEnumerable<string[]> IntervalOptions(string kind)
        {
            var all = new[] { new[] { "5", "5 s" }, new[] { "30", "30 s" }, new[] { "60", "1 min" }, new[] { "300", "5 min" }, new[] { "900", "15 min" }, new[] { "3600", "1 hour" } };
            return all.Where(o => int.Parse(o[0], CultureInfo.InvariantCulture) >= CustomDef.MinInterval(kind));
        }

        static string NearestInterval(CustomDef d)
        {
            return IntervalOptions(d.Kind).OrderBy(o => Math.Abs(int.Parse(o[0], CultureInfo.InvariantCulture) - d.Interval)).First()[0];
        }

        static string NearestSize(double size)
        {
            return new[] { 8.5, 10, 12, 14 }.OrderBy(s => Math.Abs(s - size)).First().ToString(CultureInfo.InvariantCulture);
        }

        static string ColorValue(string color)
        {
            return CustomLogic.Colors.Any(c => c[0] == (color ?? "")) ? color ?? "" : "";
        }
    }

    /// <summary>The real window (a normal one: it shows on the taskbar and takes the keyboard).</summary>
    public class SettingsWindow : Window
    {
        static SettingsWindow current;
        readonly SettingsView view;
        readonly DispatcherTimer timer;

        SettingsWindow(Host host)
        {
            Title = "Taskbar Widgets Settings";
            Width = SettingsView.Width; Height = SettingsView.Height;
            MinWidth = 640; MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Lumen.Surface1;
            FontFamily = Lumen.Font;
            UseLayoutRounding = true;
            view = new SettingsView(host);
            Content = view.Root;
            SourceInitialized += delegate { Native.DarkTitleBar(new WindowInteropHelper(this).Handle); };
            Loaded += delegate { Front(); };
            // keeps a clock / countdown preview ticking
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += delegate
            {
                var d = view.Draft;
                if (d != null && (d.Kind == CustomDef.Clock || d.Kind == CustomDef.Countdown)) view.RefreshPreview();
            };
            timer.Start();
            Closed += delegate { timer.Stop(); if (current == this) current = null; };
            PreviewKeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape && view.Draft != null) { view.Cancel(); e.Handled = true; } };
        }

        void Front()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Native.ForceForeground(new WindowInteropHelper(this).Handle);   // we are never the focused app
            Activate();
        }

        public static void Open(Host host, string widgetId)
        {
            bool created = false;
            try
            {
                if (current == null) { current = new SettingsWindow(host); created = true; current.Show(); }
                else current.Front();
                if (!string.IsNullOrEmpty(widgetId) && !current.view.KeepOpenEdit(widgetId))
                {
                    if (!current.view.EditCustom(widgetId)) current.view.Show(SettingsView.WidgetsPage);
                }
            }
            catch (Exception e)
            {
                Log.Error("settings window", e);
                if (!created) return;   // an existing window (maybe with unsaved edits) stays
                var half = current;
                current = null;
                if (half != null) try { half.Close(); } catch { }   // not left open (with its timer running) behind a new one
            }
        }

        public static void CloseIfOpen()
        {
            var w = current;
            current = null;
            if (w != null) try { w.Close(); } catch { }
        }
    }
}
