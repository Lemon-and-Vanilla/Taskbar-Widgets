// Lumen: the design system for everything that opens on screen (pop-ups, menus, dialogs, Settings, tooltips).
// Values come from Lumen's tokens.json. The strip on the taskbar itself keeps its own look (Theme, in Core.cs).
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TaskbarWidgets
{
    public static class Lumen
    {
        // ---- colour tokens ----
        public static readonly Brush
            Bg = Theme.B("#0b0d10"), Surface1 = Theme.B("#13181b"), Surface2 = Theme.B("#1a1f24"), Surface3 = Theme.B("#232a30"),
            Edge = Theme.B("#2a3038"), EdgeStrong = Theme.B("#636d7a"),
            Ink = Theme.B("#e8ecf1"), Muted = Theme.B("#9aa4b2"), Subtle = Theme.B("#7d8794"),
            Accent = Theme.B("#204454"), AccentHover = Theme.B("#2b5d77"), AccentSoft = Theme.B("#243c7ca1"), OnAccent = Theme.B("#e6f6ff"),
            Success = Theme.B("#3ddc97"), Warning = Theme.B("#ffb547"), Danger = Theme.B("#ff6b78"),
            /// <summary>The focus-ring blue. Also draws graph lines and meter fills: the accent itself is too dark to read as a thin mark.</summary>
            Line = Theme.B("#597f88");

        // ---- data colours: for telling readings apart inside pop-ups (graphs, meters, channels, their headings), never for buttons or panels ----
        public static readonly Brush Blue = Theme.B("#7cc4ff"), Teal = Theme.B("#4fd1c5"), SpotifyGreen = Theme.B("#1db954");

        public static readonly CornerRadius RadiusSm = new CornerRadius(2), RadiusMd = new CornerRadius(4), RadiusLg = new CornerRadius(6);

        /// <summary>Montserrat from the fonts folder next to the app; Segoe UI if that folder is missing.</summary>
        public static readonly FontFamily Font = LoadFont();

        static FontFamily LoadFont()
        {
            const string fallback = "Segoe UI Variable Text, Segoe UI";
            try
            {
                string dir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fonts");
                if (File.Exists(System.IO.Path.Combine(dir, "Montserrat-Regular.ttf")))
                    return new FontFamily(new Uri(dir + "\\"), "./#Montserrat, " + fallback);
            }
            catch (Exception e) { Log.Error("loading Montserrat", e); }
            return new FontFamily(fallback);
        }

        // ---- type ----
        /// <summary>Lumen's type scale (display 32, title 17, body 14, label 13, caption 12, overline 11) nearest to a size in points.</summary>
        public static double Size(double pt)
        {
            return pt >= 24 ? 32 : pt >= 12 ? 17 : pt >= 10.5 ? 14 : pt >= 9.5 ? 13 : pt >= 8.5 ? 12 : 11;
        }

        public static TextBlock Text(string s, Brush color, double pt = 10, bool bold = false, bool emoji = false)
        {
            var t = Theme.Text(s, Of(color ?? Ink), pt, bold, emoji);
            if (emoji) return t;
            t.FontFamily = Font;
            t.FontSize = Size(pt);
            t.FontWeight = bold ? FontWeights.SemiBold : t.FontSize >= 14 ? FontWeights.Normal : FontWeights.Medium;
            return t;
        }

        /// <summary>A section header inside a panel: small, semibold, capitals.</summary>
        public static TextBlock Overline(string s, Brush color = null) { return Text(s, color ?? Muted, 8, true); }

        static readonly Dictionary<Brush, Brush> map = new Dictionary<Brush, Brush>
        {
            { Theme.Fg, Ink }, { Theme.Dim, Muted }, { Theme.Warn, Warning }, { Theme.Danger, Danger }, { Theme.Good, Success }, { Theme.Green, SpotifyGreen },
            { Theme.Accent, Blue }, { Theme.Sea, Teal }
        };

        /// <summary>The Lumen colour for one of the taskbar's (for helpers the two share); anything else stays as it is.</summary>
        public static Brush Of(Brush b)
        {
            Brush l;
            return b != null && map.TryGetValue(b, out l) ? l : b;
        }

        // ---- icons (Lucide) ----
        public const string X = "M18,6 L6,18 M6,6 L18,18", Check = "M20,6 L9,17 L4,12";

        /// <summary>A Lucide line icon: 24 x 24 grid, 1.75 px stroke.</summary>
        public static FrameworkElement Icon(string data, Brush color, double size)
        {
            var c = new Canvas { Width = 24, Height = 24 };
            c.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(data), Stroke = color, StrokeThickness = 1.75 * 24 / size,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            });
            return new Viewbox { Width = size, Height = size, Child = c };
        }

        // ---- styles for Windows' own controls (dialogs, tooltips) ----
        const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' ";

        static string ButtonXaml(string fill, string ink, string hover)
        {
            return "<Style " + Ns + "TargetType='Button'><Setter Property='Height' Value='36'/><Setter Property='MinWidth' Value='88'/>"
                + "<Setter Property='Foreground' Value='" + ink + "'/><Setter Property='FontSize' Value='13'/><Setter Property='FontWeight' Value='Medium'/>"
                + "<Setter Property='Cursor' Value='Hand'/><Setter Property='FocusVisualStyle' Value='{x:Null}'/>"
                + "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>"
                + "<Border x:Name='ring' CornerRadius='6' BorderThickness='2' BorderBrush='Transparent' Margin='-4' Padding='2'>"
                + "<Border x:Name='b' Background='" + fill + "' CornerRadius='4' Padding='16,0'><ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border></Border>"
                + "<ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='" + hover + "'/></Trigger>"
                + "<Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='ring' Property='BorderBrush' Value='#597F88'/></Trigger>"
                + "<Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.4'/><Setter Property='Cursor' Value='Arrow'/>"
                + "<Setter TargetName='b' Property='Background' Value='" + fill + "'/></Trigger></ControlTemplate.Triggers>"
                + "</ControlTemplate></Setter.Value></Setter></Style>";
        }

        static string InputXaml(string type)
        {
            return "<Style " + Ns + "TargetType='" + type + "'><Setter Property='MinHeight' Value='36'/><Setter Property='Padding' Value='8,0'/>"
                + "<Setter Property='Foreground' Value='#E8ECF1'/><Setter Property='CaretBrush' Value='#E8ECF1'/><Setter Property='SelectionBrush' Value='#597F88'/>"
                + "<Setter Property='FontSize' Value='13'/><Setter Property='FocusVisualStyle' Value='{x:Null}'/>"
                + "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='" + type + "'>"
                + "<Border x:Name='b' Background='#1A1F24' BorderBrush='#636D7A' BorderThickness='1' CornerRadius='2'>"
                + "<ScrollViewer x:Name='PART_ContentHost' VerticalAlignment='Center'/></Border>"
                + "<ControlTemplate.Triggers><Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='#597F88'/>"
                + "<Setter TargetName='b' Property='BorderThickness' Value='2'/></Trigger></ControlTemplate.Triggers>"
                + "</ControlTemplate></Setter.Value></Setter></Style>";
        }

        const string ToolTipXaml = "<Style " + Ns + "TargetType='ToolTip'><Setter Property='Foreground' Value='#E8ECF1'/><Setter Property='FontSize' Value='12'/>"
            + "<Setter Property='FontWeight' Value='Medium'/><Setter Property='HasDropShadow' Value='False'/>"
            + "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ToolTip'>"
            + "<Border Background='#1A1F24' BorderBrush='#2A3038' BorderThickness='1' CornerRadius='4' Padding='8,4'><ContentPresenter MaxWidth='320'>"
            + "<ContentPresenter.Resources><Style TargetType='TextBlock'><Setter Property='TextWrapping' Value='Wrap'/></Style></ContentPresenter.Resources></ContentPresenter></Border>"
            + "</ControlTemplate></Setter.Value></Setter></Style>";

        static readonly Dictionary<string, Style> styles = new Dictionary<string, Style>();

        static Style Make(string key, string xaml)
        {
            Style s;
            if (styles.TryGetValue(key, out s)) return s;
            try
            {
                s = (Style)XamlReader.Parse(xaml);
                s.Setters.Add(new Setter(Control.FontFamilyProperty, Font));
                s.Seal();
            }
            catch (Exception e) { Log.Error("Lumen style: " + key, e); s = null; }   // Windows' own look is the fallback
            return styles[key] = s;
        }

        public static Style PrimaryButton { get { return Make("primary", ButtonXaml("#204454", "#E6F6FF", "#2B5D77")); } }
        public static Style SecondaryButton { get { return Make("secondary", ButtonXaml("#1A1F24", "#E8ECF1", "#232A30")); } }
        public static Style TextInput { get { return Make("input", InputXaml("TextBox")); } }
        public static Style PasswordInput { get { return Make("password", InputXaml("PasswordBox")); } }
        public static Style Tip { get { return Make("tooltip", ToolTipXaml); } }

        /// <summary>Make every tooltip in the app look like Lumen (call once, when the app starts).</summary>
        public static void StyleToolTips(ResourceDictionary into) { var s = Tip; if (s != null) into[typeof(ToolTip)] = s; }

        /// <summary>The frame of a small dialog: dark title bar, panel colour, Lumen type.</summary>
        public static void Dialog(Window w)
        {
            w.Background = Surface1;
            w.Foreground = Ink;
            w.FontFamily = Font;
            w.UseLayoutRounding = true;   // 1 px lines stay sharp at 125% / 150% scaling
            w.SourceInitialized += delegate { Native.DarkTitleBar(new System.Windows.Interop.WindowInteropHelper(w).Handle); };
        }

        /// <summary>A text link / quiet action: muted, brighter under the mouse.</summary>
        public static TextBlock Link(string text, string tag, Action click, double pt = 9.5)
        {
            var t = Text(text, Muted, pt, true);
            t.Cursor = Cursors.Hand;
            t.Background = Brushes.Transparent;
            t.HorizontalAlignment = HorizontalAlignment.Left;
            t.Tag = tag;
            t.MouseEnter += delegate { t.Foreground = Ink; };
            t.MouseLeave += delegate { t.Foreground = Muted; };
            t.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; click(); };
            return t;
        }
    }
}
