// The small windows: pop-up panel, right-click menu, text input dialog, and one section's view.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace TaskbarWidgets
{
    /// <summary>A borderless, see-through, always-on-top window that never takes keyboard focus.</summary>
    public class QuietWindow : Window
    {
        public IntPtr Hwnd = IntPtr.Zero;

        public QuietWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            Focusable = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Theme.Crisp(this);
            SourceInitialized += delegate
            {
                Hwnd = new WindowInteropHelper(this).Handle;
                Native.AddExStyle(Hwnd, Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
                var src = HwndSource.FromHwnd(Hwnd);
                if (src != null) src.AddHook(Hook);
            };
        }

        static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_MOUSEACTIVATE) { handled = true; return new IntPtr(Native.MA_NOACTIVATE); }
            return IntPtr.Zero;
        }
    }

    /// <summary>Builds the visible parts of the pop-up and the menu. Kept apart from the windows so
    /// they can be rendered to an image for testing.</summary>
    public static class Chrome
    {
        public const double ScrollBarWidth = 6, ScrollBarGap = 8;

        // A slim scroll bar in the pop-up's colours: a rounded grey thumb on a faint track, no arrow buttons.
        // It starts below the ✕ so the two never overlap. Clicking the track pages up / down.
        const string ScrollBarXaml =
            "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>"
          + "<Setter Property='Width' Value='6'/><Setter Property='MinWidth' Value='6'/><Setter Property='Margin' Value='8,26,0,2'/>"
          + "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>"
          + "<Border Background='#333537' CornerRadius='3'><Track x:Name='PART_Track' IsDirectionReversed='True'>"
          + "<Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageUpCommand' Focusable='False'><RepeatButton.Template>"
          + "<ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></RepeatButton.Template></RepeatButton></Track.DecreaseRepeatButton>"
          + "<Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageDownCommand' Focusable='False'><RepeatButton.Template>"
          + "<ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></RepeatButton.Template></RepeatButton></Track.IncreaseRepeatButton>"
          + "<Track.Thumb><Thumb Focusable='False' MinHeight='24'><Thumb.Template><ControlTemplate TargetType='Thumb'>"
          + "<Border x:Name='b' Background='#636D7A' CornerRadius='3'/>"
          + "<ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='#7D8794'/></Trigger>"
          + "<Trigger Property='IsDragging' Value='True'><Setter TargetName='b' Property='Background' Value='#9AA4B2'/></Trigger></ControlTemplate.Triggers>"
          + "</ControlTemplate></Thumb.Template></Thumb></Track.Thumb>"
          + "</Track></Border></ControlTemplate></Setter.Value></Setter></Style>";

        static Style scrollBarStyle;
        static bool scrollBarTried;

        /// <summary>Null if the style can't be built (the pop-up then keeps Windows' own scroll bar).</summary>
        public static Style ScrollBarStyle
        {
            get
            {
                if (!scrollBarTried)
                {
                    scrollBarTried = true;
                    try { scrollBarStyle = (Style)System.Windows.Markup.XamlReader.Parse(ScrollBarXaml); scrollBarStyle.Seal(); }
                    catch (Exception e) { Log.Error("pop-up scroll bar style", e); }
                }
                return scrollBarStyle;
            }
        }

        /// <summary>The scroll area inside a pop-up made by Panel() (null for anything else).</summary>
        public static ScrollViewer ScrollOf(FrameworkElement panelRoot)
        {
            var border = panelRoot as Border;
            var grid = border == null ? null : border.Child as Grid;
            return grid == null || grid.Children.Count == 0 ? null : grid.Children[0] as ScrollViewer;
        }

        public static FrameworkElement Panel(FrameworkElement content, double maxHeight, Action onClose)
        {
            var close = new Border { Child = Lumen.Icon(Lumen.X, Lumen.Muted, 16), Tag = "close", ToolTip = "Close", CornerRadius = Lumen.RadiusMd };
            close.HorizontalAlignment = HorizontalAlignment.Right;
            close.VerticalAlignment = VerticalAlignment.Top;
            close.Margin = new Thickness(0, -6, -8, 0);
            close.Width = 32; close.Height = 32;
            close.Cursor = Cursors.Hand;
            close.Background = Brushes.Transparent;
            close.MouseEnter += delegate { close.Background = Lumen.Surface2; };
            close.MouseLeave += delegate { close.Background = Brushes.Transparent; };
            close.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; if (onClose != null) onClose(); };

            var scroll = new ScrollViewer
            {
                Content = content,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false
            };
            var bar = ScrollBarStyle;
            if (bar != null) scroll.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = bar;
            // too tall to fit (the room inside is the height minus 34: 16 + 16 padding, 1 + 1 edge): leave room for the scroll bar, so it doesn't sit on top of wide content
            // (radar, graphs) and cut off its right edge
            try
            {
                content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (content.DesiredSize.Height > Math.Max(120, maxHeight) - 34 && !double.IsNaN(content.Width) && content.Width > 0)
                    scroll.Width = content.Width + content.Margin.Left + content.Margin.Right
                                   + (bar != null ? ScrollBarWidth + ScrollBarGap : SystemParameters.VerticalScrollBarWidth + 6);
            }
            catch (Exception e) { Log.Error("measuring pop-up", e); }
            var grid = new Grid();
            grid.Children.Add(scroll);
            grid.Children.Add(close);
            var border = new Border
            {
                Background = Lumen.Surface1,
                BorderBrush = Lumen.Edge,
                BorderThickness = new Thickness(1),
                CornerRadius = Lumen.RadiusLg,
                Padding = new Thickness(16),
                Child = grid,
                MaxHeight = Math.Max(120, maxHeight),
                SnapsToDevicePixels = true
            };
            Theme.Crisp(border);
            return border;
        }

        /// <summary>A menu taller than the room it has (a scaled screen, many custom widgets) scrolls, so every row,
        /// Settings and Quit included, can still be reached. Returns the size to show it at.</summary>
        public static Size FitMenu(FrameworkElement menu, double availableHeight)
        {
            menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var border = menu as Border;
            var scroll = border == null ? null : border.Child as ScrollViewer;
            if (scroll != null && menu.DesiredSize.Height > availableHeight)
            {
                // the border's own padding and edge take about 10
                scroll.MaxHeight = Math.Max(120, availableHeight - 10);
                scroll.Width = double.NaN;
                menu.InvalidateMeasure();   // a window that isn't being laid out yet would keep the size it measured before
                menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            }
            return menu.DesiredSize;
        }

        public static FrameworkElement Menu(IList<MenuEntry> entries, Action<MenuEntry> onPick)
        {
            var stack = new StackPanel { MinWidth = 210 };
            foreach (var entry in entries)
            {
                if (entry == null) continue;
                var e = entry;
                if (e.IsSeparator)
                {
                    stack.Children.Add(new Border { Height = 1, Background = Lumen.Edge, Margin = new Thickness(8, 4, 8, 4) });
                    continue;
                }
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                if (e.Checked == true)
                {
                    var tick = Lumen.Icon(Lumen.Check, Lumen.Ink, 14);
                    tick.HorizontalAlignment = HorizontalAlignment.Center;
                    row.Children.Add(tick);
                }
                var label = Lumen.Text(e.Label, e.IsHeader ? Lumen.Muted : Lumen.Ink, e.IsHeader ? 8 : 9.5, e.IsHeader);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                label.MaxWidth = 320;
                Grid.SetColumn(label, 1);
                row.Children.Add(label);
                var holder = new Border
                {
                    Child = row,
                    Padding = e.IsHeader ? new Thickness(4, 8, 12, 4) : new Thickness(4, 7, 12, 7),
                    Background = Brushes.Transparent,
                    CornerRadius = new CornerRadius(4),
                    Margin = new Thickness(4, 0, 4, 0)
                };
                if (!e.IsHeader && e.Action != null)
                {
                    holder.Cursor = Cursors.Hand;
                    holder.MouseEnter += delegate { holder.Background = Lumen.Surface3; };
                    holder.MouseLeave += delegate { holder.Background = Brushes.Transparent; };
                    holder.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs a) { a.Handled = true; onPick(e); };
                }
                stack.Children.Add(holder);
            }
            var border = new Border
            {
                Background = Lumen.Surface1,
                BorderBrush = Lumen.Edge,
                BorderThickness = new Thickness(1),
                CornerRadius = Lumen.RadiusLg,
                Padding = new Thickness(0, 4, 0, 4),
                SnapsToDevicePixels = true
            };
            // inside a scroller that stays out of the way until the menu is taller than the screen (see FitMenu)
            var scroll = new ScrollViewer
            {
                Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Tag = "menuscroll"
            };
            var sbar = ScrollBarStyle;
            if (sbar != null) scroll.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = sbar;
            border.Child = scroll;
            Theme.Crisp(border);
            return border;
        }
    }

    /// <summary>A tiny dialog with one text box. This one does take focus (it needs typing).</summary>
    public class InputDialog : Window
    {
        readonly TextBox box = new TextBox();
        public string Result;

        /// <summary>With messageOnly there is no text box and no Cancel: just the text and OK.</summary>
        public InputDialog(string title, string prompt, string initial, bool messageOnly = false)
        {
            Title = title;
            WindowStyle = WindowStyle.ToolWindow;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
            ShowInTaskbar = false;
            Lumen.Dialog(this);

            var stack = new StackPanel { Margin = new Thickness(16), Width = 320 };
            var label = Lumen.Text(prompt, Lumen.Ink, 10);
            label.TextWrapping = TextWrapping.Wrap;
            stack.Children.Add(label);
            box.Text = initial ?? "";
            box.Margin = new Thickness(0, 8, 0, 16);
            box.Style = Lumen.TextInput;
            box.MaxLength = 200;
            if (messageOnly) label.Margin = new Thickness(0, 0, 0, 16);
            else stack.Children.Add(box);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var ok = new Button { Content = "OK", Style = Lumen.PrimaryButton, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "Cancel", Style = Lumen.SecondaryButton, IsCancel = true };
            ok.Click += delegate { Result = box.Text; DialogResult = true; };
            buttons.Children.Add(ok);
            if (messageOnly) { ok.Margin = new Thickness(0); ok.IsCancel = true; }
            else buttons.Children.Add(cancel);
            stack.Children.Add(buttons);
            Content = stack;
            Loaded += delegate
            {
                Native.ForceForeground(new WindowInteropHelper(this).Handle);  // we are never the focused app
                Activate();
                if (messageOnly) ok.Focus();
                else { box.Focus(); box.SelectAll(); }
            };
        }

        /// <summary>Shows a message with an OK button.</summary>
        public static void Tell(string title, string message)
        {
            try { new InputDialog(title, message, null, true).ShowDialog(); }
            catch (Exception e) { Log.Error("message dialog", e); }
        }

        /// <summary>Returns the trimmed text, or null if cancelled / empty.</summary>
        public static string Ask(string title, string prompt, string initial = "")
        {
            try
            {
                var d = new InputDialog(title, prompt, initial);
                if (d.ShowDialog() != true || d.Result == null) return null;
                string t = d.Result.Trim();
                return t.Length == 0 ? null : t;
            }
            catch (Exception e) { Log.Error("input dialog", e); return null; }
        }
    }

    /// <summary>One plugin's strip on the taskbar: its visible widgets side by side, draggable as a unit.</summary>
    public class SectionView
    {
        public const double ItemPad = 9;   // each item gets this much space on both sides

        public readonly string Plugin;
        public readonly List<Widget> Widgets;
        public readonly Grid Root = new Grid();
        public double Width;
        public double LastShownWidth;   // width the last time it was on the bar (0 = not yet this run)

        readonly Host host;
        readonly StackPanel items = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(1, 0, 1, 0) };
        readonly Border highlight;
        readonly Dictionary<Widget, Border> wrappers = new Dictionary<Widget, Border>();
        List<Widget> shown = new List<Widget>();

        // press / drag state
        bool pressed, dragging;
        double pressX, pressLeft;
        Widget pressWidget;

        public SectionView(Host host, string plugin, List<Widget> widgets)
        {
            this.host = host;
            Plugin = plugin;
            Widgets = widgets;
            Root.Visibility = Visibility.Hidden;   // Hidden, not Collapsed: it must still be measurable
            highlight = new Border
            {
                Background = Theme.Hover,
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(1, 5, 1, 6),
                Visibility = Visibility.Hidden,
                IsHitTestVisible = false
            };
            Root.Children.Add(highlight);
            Root.Children.Add(items);
            // No mouse handlers here: the bar's window is click-through, and the host feeds presses,
            // moves and releases in from its mouse hook (see MouseHook.cs).
        }

        string StripKey { get { return "section:" + Plugin; } }
        /// <summary>The new bar keeps places of its own, so switching back and forth loses nothing.</summary>
        string LayoutKey { get { return host.BarMode ? "section:bar:" + Plugin : StripKey; } }

        /// <summary>New bar: the part of the bar it is held by. One the owner never placed is in its starting group,
        /// whatever its entry says (a layout copied from another PC keeps the anchor but loses the place).</summary>
        public Anchor Anchor
        {
            get
            {
                Anchor first;
                BarRules.FirstPlace(PerScreen.KindOf(Plugin), out first);
                if (!X.HasValue) return first;
                switch (host.Config.GetStr("layout", LayoutKey, "anchor"))
                {
                    case "left": return Anchor.Left;
                    case "center": return Anchor.Center;
                    case "right": return Anchor.Right;
                    default: return first;
                }
            }
            set { host.Config.Set("layout", LayoutKey, "anchor", value == Anchor.Left ? "left" : value == Anchor.Center ? "center" : "right"); }
        }

        /// <summary>New bar: forget where the owner put it, its screen too.</summary>
        public void ForgetPlace()
        {
            foreach (string k in new[] { "x", "anchor", "monitor" }) host.Config.Set("layout", LayoutKey, k, null);
        }

        /// <summary>On a side taskbar: items one under the other, and <see cref="X"/>, <see cref="Left"/> and
        /// <see cref="Width"/> are measured down the taskbar instead of across it.</summary>
        public bool Vertical { get; private set; }

        /// <summary>Where it sits along the taskbar. A side taskbar keeps its own spot ("y"), so turning the
        /// taskbar sideways and back doesn't lose the arrangement.</summary>
        public double? X
        {
            get { return host.Config.GetNum("layout", LayoutKey, Vertical ? "y" : "x"); }
            set { host.Config.Set("layout", LayoutKey, Vertical ? "y" : "x", value.HasValue ? (object)Math.Round(value.Value) : null); }
        }

        public bool Auto
        {
            get { return host.Config.GetBool("layout", LayoutKey, Vertical ? "autoy" : "auto", false); }
            set { host.Config.Set("layout", LayoutKey, Vertical ? "autoy" : "auto", value); }
        }

        /// <summary>Turn sideways (or back): every item makes a fresh view of the right shape.</summary>
        public void SetVertical(bool v)
        {
            if (v == Vertical) return;
            Vertical = v;
            items.Orientation = v ? Orientation.Vertical : Orientation.Horizontal;
            items.Margin = v ? new Thickness(0, 1, 0, 1) : new Thickness(1, 0, 1, 0);
            highlight.Margin = v ? new Thickness(4, 1, 4, 1) : new Thickness(1, 5, 1, 6);
            items.Children.Clear();
            foreach (var wrap in wrappers.Values) wrap.Child = null;
            wrappers.Clear();
            shown = new List<Widget>();
            foreach (var w in Widgets) { w.Vertical = v; w.ResetView(); }
            Root.Width = double.NaN; Root.Height = double.NaN;
            Canvas.SetLeft(Root, 0); Canvas.SetTop(Root, 0);
        }

        /// <summary>Put it at this spot along the taskbar.</summary>
        public void SetPos(double pos)
        {
            if (Vertical) { Canvas.SetTop(Root, pos); Canvas.SetLeft(Root, 0); }
            else { Canvas.SetLeft(Root, pos); Canvas.SetTop(Root, 0); }
        }

        /// <summary>The monitor whose taskbar it sits on ("\\.\DISPLAY2"); null for the main taskbar.</summary>
        public string Monitor
        {
            get
            {
                string m = host.Config.GetStr("layout", LayoutKey, "monitor");
                if (!host.BarMode) return m;
                // never moved in the new bar: it starts on the screen the strip has it on. "" = moved to the main screen.
                m = m ?? host.Config.GetStr("layout", StripKey, "monitor");
                return m == "" ? null : m;
            }
            set { host.Config.Set("layout", LayoutKey, "monitor", host.BarMode ? value ?? "" : value); }
        }

        public List<Widget> VisibleWidgets()
        {
            return Widgets.Where(w => host.IsItemEnabled(w) && w.Visible).ToList();
        }

        public bool HasVisible { get { return Widgets.Any(w => host.IsItemEnabled(w) && w.Visible); } }
        public bool Ready { get { return Widgets.Any(w => host.IsItemEnabled(w) && w.Visible && SafeReady(w)); } }
        public bool Placed { get { return HasVisible && (host.BarMode || X.HasValue); } }
        public bool Dragging { get { return dragging; } }
        /// <summary>Where it starts along the taskbar (from the left, or from the top on a side taskbar).</summary>
        public double Left { get { double v = Vertical ? Canvas.GetTop(Root) : Canvas.GetLeft(Root); return double.IsNaN(v) ? 0 : v; } }

        static bool SafeReady(Widget w)
        {
            try { return w.Ready; } catch (Exception e) { Log.Error(w.Id + ".Ready", e); return true; }
        }

        /// <summary>Bring the row of items in line with what is enabled / visible, then re-measure.</summary>
        public void Sync()
        {
            var vis = VisibleWidgets();
            if (!vis.SequenceEqual(shown))
            {
                items.Children.Clear();
                foreach (var w in vis)
                {
                    Border wrap;
                    if (!wrappers.TryGetValue(w, out wrap))
                    {
                        double pad = ItemPad;
                        try { pad = Math.Max(0, Math.Min(40, w.ItemPadding)); } catch { }
                        w.Vertical = Vertical;
                        wrap = new Border { Background = Brushes.Transparent, Padding = Vertical ? new Thickness(0, Math.Min(pad, 6), 0, Math.Min(pad, 6)) : new Thickness(pad, 0, pad, 0), Tag = w };
                        var view = w.View;
                        view.VerticalAlignment = VerticalAlignment.Center;
                        if (Vertical) view.HorizontalAlignment = HorizontalAlignment.Center;
                        wrap.Child = view;
                        wrappers[w] = wrap;
                    }
                    items.Children.Add(wrap);
                }
                shown = vis;
            }
            // Measure now, not at the next layout pass: the host needs the width to place neighbours.
            // UpdateLayout flushes changes made deep inside a widget's view (a new text, say), which
            // a plain Measure on this element would not notice.
            var bar = host.BarOf(this);
            if (Vertical) { Root.Width = bar.W; Root.Height = double.NaN; }
            else { Root.Height = bar.H; Root.Width = double.NaN; }
            var unbounded = new Size(double.PositiveInfinity, double.PositiveInfinity);
            Root.Measure(unbounded);
            Root.UpdateLayout();
            if (!Root.IsMeasureValid) Root.Measure(unbounded);
            Width = Math.Ceiling(Vertical ? Root.DesiredSize.Height : Root.DesiredSize.Width);   // its length along the taskbar
            // not inside a real window (self-test): nothing else will position the items
            if (PresentationSource.FromVisual(Root) == null && VisualTreeHelper.GetParent(bar.Root) == null)
                Root.Arrange(Vertical ? new Rect(0, 0, bar.W, Width) : new Rect(0, 0, Width, bar.H));
        }

        /// <summary>The item under a point (x relative to the section); the nearest one in the gaps.</summary>
        public Widget WidgetAtX(double x)
        {
            Widget best = null;
            double bestDist = double.MaxValue;
            foreach (var w in shown)
            {
                Border wrap;
                if (!wrappers.TryGetValue(w, out wrap)) continue;
                double left;
                try { var at = wrap.TranslatePoint(new Point(0, 0), Root); left = Vertical ? at.Y : at.X; } catch { continue; }
                double right = left + (Vertical ? wrap.ActualHeight : wrap.ActualWidth);
                double dist = x < left ? left - x : x >= right ? x - right : 0;
                if (dist < bestDist) { bestDist = dist; best = w; }
            }
            return best ?? shown.FirstOrDefault() ?? Widgets[0];
        }

        /// <summary>Where a widget's item starts, relative to the section.</summary>
        public double OffsetOf(Widget w)
        {
            Border wrap;
            if (w == null || !wrappers.TryGetValue(w, out wrap) || !shown.Contains(w)) return 0;
            try { var at = wrap.TranslatePoint(new Point(0, 0), Root); return Vertical ? at.Y : at.X; } catch { return 0; }
        }

        // ---- press / drag / click (also driven directly by the self-test) ----
        public void Press(double screenX, Widget on)
        {
            pressed = true;
            dragging = false;
            pressX = screenX;
            pressLeft = Left;
            pressWidget = on;
        }

        public void MoveTo(double screenX)
        {
            if (!pressed) return;
            double dx = screenX - pressX;
            if (!dragging && Math.Abs(dx) <= 4) return;
            if (!dragging)
            {
                dragging = true;
                host.OnDragStart(this);
            }
            double x = Math.Max(0, Math.Min(pressLeft + dx, Math.Max(0, host.BarOf(this).Usable - Width)));
            SetPos(x);
        }

        /// <summary>Where on the section it is held, in DIPs from its start (mid-drag), given where its taskbar starts on screen (DIPs).</summary>
        public double Grab(double barStartDip) { return Math.Max(0, Math.Min(Width, pressX - barStartDip - pressLeft)); }

        /// <summary>Mid-drag, now on another taskbar: carry on from here (cursor position and section start, in that taskbar's DIPs).</summary>
        public void ContinueDrag(double screenX, double left)
        {
            if (!pressed) return;
            dragging = true;
            pressX = screenX;
            pressLeft = left;
            SetPos(Math.Max(0, Math.Min(left, Math.Max(0, host.BarOf(this).Usable - Width))));
        }

        /// <param name="captureLost">True when the press ended without a mouse-up (treated as a drop, never a click).</param>
        public void Release(bool captureLost)
        {
            if (!pressed) return;
            pressed = false;
            bool wasDrag = dragging;
            dragging = false;
            var w = pressWidget;
            pressWidget = null;
            if (wasDrag)
            {
                // let go over another monitor's taskbar: it moves there
                if (!captureLost && host.DropOnOtherBar(this, pressX - host.BarLeftDip(this) - pressLeft)) return;
                if (host.BarMode) { host.DropTile(this); return; }
                X = Left;
                Auto = false;
                host.Relayout();
                // dropped on top of a neighbour: it lands beside it; remember where it actually ended up
                if (X.HasValue && Math.Abs(Left - X.Value) > 0.5) X = Left;
                host.Config.SaveSoon();
            }
            else if (!captureLost && w != null) host.OnItemClick(w);
        }

        public bool Pressed { get { return pressed; } }

        /// <summary>Hover highlight, driven by the host from the cursor position.</summary>
        public void SetHover(bool on) { highlight.Visibility = on || pressed ? Visibility.Visible : Visibility.Hidden; }

        public void ClearHover() { SetHover(false); }
    }
}
