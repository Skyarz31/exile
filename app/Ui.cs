// Exile - petites briques d'interface communes à toutes les pages. Compatible C# 5.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Exile
{
    static class Ui
    {
        public static T Res<T>(string key) { return (T)Application.Current.Resources[key]; }
        public static Style Style(string key) { return Res<Style>(key); }

        public static T Color<T>(T e, DependencyProperty prop, string key) where T : FrameworkElement { e.SetResourceReference(prop, key + "Brush"); return e; }

        public static TextBlock Text(string text, double size = 14, string color = "TText", bool bold = false)
        {
            var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
            if (bold) t.FontWeight = FontWeights.SemiBold;
            return Color(t, TextBlock.ForegroundProperty, color);
        }

        public static TextBlock Glyph(string g, double size = 15, string color = null)
        {
            var t = new TextBlock { Text = g, FontFamily = Skin.Icons, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
            return color == null ? t : Color(t, TextBlock.ForegroundProperty, color);
        }

        // Bouton : icône facultative + texte. style = SzButton, AccentButton, DangerButton ou QuietButton.
        public static Button Button(string text, string glyph, string style, Action click)
        {
            var b = new Button { Style = Style(style) };
            if (glyph == null) b.Content = text;
            else
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                TextBlock g = Glyph(glyph, 14);
                g.Margin = new Thickness(0, 1, 8, 0);
                row.Children.Add(g);
                row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
                b.Content = row;
            }
            AutomationProperties.SetName(b, text);
            b.Click += delegate { click(); };
            return b;
        }

        public static Button IconButton(string glyph, string tip, Action click)
        {
            var b = new Button { Content = glyph, ToolTip = tip, Style = Style("IconButton"), Focusable = true };
            AutomationProperties.SetName(b, tip);
            b.Click += delegate { click(); };
            return b;
        }

        public static ToggleButton Switch(bool on, Action<bool> changed)
        {
            var t = new ToggleButton { Style = Style("Switch"), IsChecked = on };
            t.Click += delegate { changed(t.IsChecked == true); };
            return t;
        }

        // Choix exclusif : une piste et ses segments. options = valeur, libellé, valeur, libellé...
        public static Border Segmented(string current, Action<string> changed, params string[] options)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            string group = Guid.NewGuid().ToString();
            for (int i = 0; i < options.Length; i += 2)
            {
                string v = options[i];
                var r = new RadioButton { Content = options[i + 1], Style = Style("TextSegment"), GroupName = group, IsChecked = v == current, Tag = v };
                r.Click += delegate { changed(v); };
                row.Children.Add(r);
            }
            return new Border { Style = Style("SegTrack"), Child = row, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        }

        public static Border Card(UIElement child, double radius = 18)
        {
            return new Border { Style = Style("Card"), CornerRadius = new CornerRadius(radius), Child = child };
        }

        // Une liste rectangulaire dépasserait des coins arrondis de sa carte : on la découpe à la même forme.
        public static Border ListCard(FrameworkElement child, double radius = 18)
        {
            child.SizeChanged += delegate { child.Clip = new RectangleGeometry(new Rect(0, 0, child.ActualWidth, child.ActualHeight), radius - 1, radius - 1); };
            return Card(child, radius);
        }

        public static ListBox List(string template, SelectionMode mode)
        {
            var l = new ListBox { Style = Style("SzList"), ItemContainerStyle = Style("SzRow"), ItemTemplate = Res<DataTemplate>(template), SelectionMode = mode };
            return l;
        }

        // Corps d'une fenêtre qui défile s'il est trop haut pour l'écran : les boutons, eux, restent toujours visibles dessous.
        public static Grid Scrolled(FrameworkElement body, FrameworkElement buttons)
        {
            Grid g = Rows(-1, -1);
            At(g, new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, MaxHeight = Math.Max(160, SystemParameters.WorkArea.Height / Settings.Scale - 170) }, 0, 0);
            At(g, buttons, 1, 0);
            return g;
        }

        // Champ de recherche avec texte d'aide et croix pour vider.
        public static Grid Search(string hint, double width, out TextBox box)
        {
            var g = new Grid { Width = width };
            var b = new TextBox { FontSize = 13, Padding = new Thickness(33, 0, 28, 0), Height = 34 };
            AutomationProperties.SetName(b, hint);
            TextBlock icon = Glyph("\uE721", 13, "TMuted"), h = Text(hint, 13, "TMuted");
            icon.Margin = new Thickness(12, 0, 0, 0); icon.HorizontalAlignment = HorizontalAlignment.Left; icon.IsHitTestVisible = false;
            h.Margin = new Thickness(35, 0, 24, 1); h.VerticalAlignment = VerticalAlignment.Center; h.IsHitTestVisible = false; h.TextWrapping = TextWrapping.NoWrap; h.TextTrimming = TextTrimming.CharacterEllipsis;
            Button clear = IconButton("\uE894", L.T("Clear", "Effacer"), delegate { b.Text = ""; b.Focus(); });
            clear.Width = 24; clear.Height = 24; clear.FontSize = 9; clear.HorizontalAlignment = HorizontalAlignment.Right; clear.Margin = new Thickness(0, 0, 5, 0); clear.Visibility = Visibility.Collapsed;
            b.TextChanged += delegate { bool e = b.Text.Length == 0; h.Visibility = e ? Visibility.Visible : Visibility.Collapsed; clear.Visibility = e ? Visibility.Collapsed : Visibility.Visible; };
            g.Children.Add(b); g.Children.Add(icon); g.Children.Add(h); g.Children.Add(clear);
            box = b;
            return g;
        }

        // Rangée de réglage : libellé et explication à gauche, contrôle à droite, filet dessous.
        public static Border Row(string label, string help, FrameworkElement control, bool last = false)
        {
            var g = new Grid { MinHeight = 58 };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var s = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 9, 24, 9) };
            s.Children.Add(Text(label));
            if (help != null) { TextBlock h = Text(help, 12.5, "TMuted"); h.Margin = new Thickness(0, 2, 0, 0); s.Children.Add(h); }
            Grid.SetColumn(control, 1);
            control.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(s); g.Children.Add(control);
            var b = new Border { Child = g, BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1) };
            if (string.IsNullOrEmpty(AutomationProperties.GetName(control))) AutomationProperties.SetName(control, label);
            return Color(b, Border.BorderBrushProperty, "TLine");
        }

        public static TextBlock Section(string text)
        {
            TextBlock t = Text(text, 12.5, "TMuted", true);
            t.Margin = new Thickness(4, 22, 0, 8);
            return t;
        }

        // Message teinté avec un trait vertical à gauche.
        public static Border Notice(UIElement content, string color)
        {
            var bar = Color(new Border { Width = 3, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left }, Border.BackgroundProperty, color);
            var g = new Grid();
            var inner = new Border { Child = content, Margin = new Thickness(16, 0, 0, 0) };
            g.Children.Add(bar); g.Children.Add(inner);
            Border tint = Color(new Border { Child = g, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 11, 14, 11) }, Border.BackgroundProperty, color == "TAccent" ? "TSection" : color + "Soft");
            return Color(new Border { Child = tint, CornerRadius = new CornerRadius(12) }, Border.BackgroundProperty, "TRaised");   // teinte posée sur la couleur des cartes, pas sur le fond
        }

        public static ProgressBar Gauge(double pct, double height = 5) { return new ProgressBar { Style = Style("Gauge"), Value = pct, Height = height }; }

        // Voyant de travail sans durée connue. L'animation suit le réglage "Effets d'animation" de Windows.
        public static ProgressBar Spinner()
        {
            var p = new ProgressBar { Style = Style("Gauge"), IsIndeterminate = true, Height = 4 };
            // Seulement quand il est visible : une animation cachée oblige quand même WPF à redessiner la fenêtre à chaque image.
            TranslateTransform move = null;
            p.IsVisibleChanged += delegate
            {
                if (move != null) { move.BeginAnimation(TranslateTransform.XProperty, null); move = null; }
                p.ApplyTemplate();
                var b = p.Template.FindName("Glide", p) as Border;
                if (b == null) return;
                if (!p.IsVisible || !SystemParameters.ClientAreaAnimation) { b.ClearValue(Border.BackgroundProperty); return; }
                LinearGradientBrush live = b.Background is LinearGradientBrush ? ((LinearGradientBrush)b.Background).Clone() : null;
                if (live == null) return;
                move = new TranslateTransform(-1, 0);
                live.RelativeTransform = move;
                b.Background = live;
                move.BeginAnimation(TranslateTransform.XProperty, new System.Windows.Media.Animation.DoubleAnimation(-1, 1, TimeSpan.FromSeconds(1.3)) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
            };
            return p;
        }

        public static MenuItem Item(ItemsControl menu, string text, string glyph, bool enabled, Action click)
        {
            var m = new MenuItem { Header = new TextBlock { Text = text }, IsEnabled = enabled };
            if (glyph != null) m.Icon = Glyph(glyph, 14);
            m.Click += delegate { click(); };
            menu.Items.Add(m);
            return m;
        }

        // Menu des lignes d'une liste : clic droit, touche Menu ou Maj+F10 au clavier, et bouton "..." de la ligne (Tag = "more").
        public static void RowMenu(ListBox list, Func<object, ContextMenu> build)
        {
            Action<ListBoxItem, bool> open = (it, keyboard) =>
            {
                if (it == null) return;
                if (!it.IsSelected) list.SelectedItem = it.DataContext;
                ContextMenu m = build(it.DataContext);
                if (m == null) return;
                m.PlacementTarget = it;
                m.Placement = keyboard ? PlacementMode.Bottom : PlacementMode.MousePoint;
                m.IsOpen = true;
            };
            list.PreviewMouseRightButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                var it = ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) as ListBoxItem;
                if (it != null) { open(it, false); e.Handled = true; }
            };
            list.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                bool f10 = (e.Key == Key.System ? e.SystemKey : e.Key) == Key.F10 && (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                if (e.Key != Key.Apps && !f10) return;
                open(Keyboard.FocusedElement as ListBoxItem ?? list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem) as ListBoxItem, true);
                e.Handled = true;
            };
            list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(delegate(object s, RoutedEventArgs e)
            {
                var b = e.OriginalSource as Button;
                if (b != null && b.Tag as string == "more") open(ItemsControl.ContainerFromElement(list, b) as ListBoxItem, false);
            }));
        }

        public static void Open(string path, bool select)
        {
            try { System.Diagnostics.Process.Start(Sys.Find("explorer.exe"), (select ? "/select," : "") + "\"" + path + "\""); }
            catch (Exception ex) { Toast.Show(ex.Message, true); }
        }

        // Colonnes d'une grille : 0 = place restante, -1 = selon le contenu, sinon largeur en pixels.
        public static Grid Cols(params double[] widths)
        {
            var g = new Grid();
            foreach (double w in widths) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w == 0 ? new GridLength(1, GridUnitType.Star) : w < 0 ? GridLength.Auto : new GridLength(w) });
            return g;
        }
        public static Grid Rows(params double[] heights)
        {
            var g = new Grid();
            foreach (double h in heights) g.RowDefinitions.Add(new RowDefinition { Height = h == 0 ? new GridLength(1, GridUnitType.Star) : h < 0 ? GridLength.Auto : new GridLength(h) });
            return g;
        }
        public static T At<T>(Grid g, T e, int row, int col) where T : UIElement { Grid.SetRow(e, row); Grid.SetColumn(e, col); g.Children.Add(e); return e; }
        public static T Margin<T>(T e, double l, double t, double r, double b) where T : FrameworkElement { e.Margin = new Thickness(l, t, r, b); return e; }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
        public static void RoundCorners(Window w)   // coins arrondis de Windows 11 (sans effet sur Windows 10)
        {
            w.SourceInitialized += delegate { int v = 2; try { DwmSetWindowAttribute(new WindowInteropHelper(w).Handle, 33, ref v, 4); } catch { } };
        }

        // Boutons de la barre de titre : ce sont les commandes système, que quelqu'un doit exécuter.
        public static void RegisterCaptionCommands()
        {
            Action<RoutedCommand, Action<Window>> add = (cmd, run) => CommandManager.RegisterClassCommandBinding(typeof(Window), new CommandBinding(cmd,
                delegate(object s, ExecutedRoutedEventArgs e) { run((Window)s); }, delegate(object s, CanExecuteRoutedEventArgs e) { e.CanExecute = true; e.Handled = true; }));
            add(SystemCommands.CloseWindowCommand, SystemCommands.CloseWindow);
            add(SystemCommands.MinimizeWindowCommand, SystemCommands.MinimizeWindow);
            add(SystemCommands.MaximizeWindowCommand, SystemCommands.MaximizeWindow);
            add(SystemCommands.RestoreWindowCommand, SystemCommands.RestoreWindow);
        }
    }

    // ---------------------------------------------------------------- Fenêtres de dialogue
    static class Dlg
    {
        public static Window Create(string title, double width, FrameworkElement content)
        {
            Window owner = Application.Current.MainWindow;
            bool ownerOk = owner != null && owner.IsVisible;
            var w = new Window { Title = title, Width = width * Settings.Scale, SizeToContent = SizeToContent.Height, ShowInTaskbar = !ownerOk, Style = Ui.Style("SzDialog"), Content = content };
            if (ownerOk) { w.Owner = owner; w.WindowStartupLocation = WindowStartupLocation.CenterOwner; } else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            w.MaxHeight = SystemParameters.WorkArea.Height - 20;
            content.LayoutTransform = new ScaleTransform(Settings.Scale, Settings.Scale);
            AutomationProperties.SetName(w, title);
            w.PreviewKeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape) { e.Handled = true; w.Close(); } };
            Ui.RoundCorners(w);
            return w;
        }

        // Barre de boutons en bas à droite : le premier est l'action, "Annuler" reste le choix par défaut d'une action risquée.
        public static StackPanel Buttons(params Button[] buttons)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
            foreach (Button b in buttons) { b.MinWidth = 96; b.Margin = new Thickness(8, 0, 0, 0); p.Children.Add(b); }
            return p;
        }

        // Message. confirm = null : simple information avec "Fermer". Retourne true si l'utilisateur a confirmé.
        public static bool Show(string title, string message, IEnumerable<string> details, string confirm, bool danger, string cancel = null)
        {
            var s = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
            s.Children.Add(Ui.Text(message));
            if (details != null)
            {
                List<string> d = details.ToList();
                if (d.Count > 0)
                {
                    TextBlock t = Ui.Text(string.Join("\n", d.Take(8).ToArray()) + (d.Count > 8 ? "\n" + L.T("... and ", "... et ") + (d.Count - 8) + L.T(" more", " de plus") : ""), 12.5, "TMuted");
                    t.Margin = new Thickness(0, 12, 0, 0);
                    s.Children.Add(t);
                }
            }
            bool ok = false;
            Window w = null;
            Button no = Ui.Button(cancel ?? (confirm == null ? L.T("Close", "Fermer") : L.T("Cancel", "Annuler")), null, confirm == null ? "AccentButton" : "SzButton", delegate { w.Close(); });
            no.IsCancel = true;
            if (confirm == null) { no.IsDefault = true; s.Children.Add(Buttons(no)); }
            else
            {
                Button yes = Ui.Button(confirm, null, danger ? "DangerButton" : "AccentButton", delegate { ok = true; w.Close(); });
                yes.IsDefault = !danger; no.IsDefault = danger;
                s.Children.Add(Buttons(no, yes));
            }
            w = Create(title, 480, s);
            w.ShowDialog();
            return ok;
        }

        public static void Error(string message) { Show("Exile", message, null, null, false); }

        public static string Prompt(string title, string message, string initial, string confirm)
        {
            var s = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
            s.Children.Add(Ui.Text(message));
            var box = new TextBox { Text = initial ?? "", Height = 36, Margin = new Thickness(0, 14, 0, 0) };
            AutomationProperties.SetName(box, message);
            s.Children.Add(box);
            string result = null;
            Window w = null;
            Button no = Ui.Button(L.T("Cancel", "Annuler"), null, "SzButton", delegate { w.Close(); });
            Button yes = Ui.Button(confirm, null, "AccentButton", delegate { result = box.Text.Trim(); w.Close(); });
            no.IsCancel = true; yes.IsDefault = true;
            yes.IsEnabled = box.Text.Trim().Length > 0;
            box.TextChanged += delegate { yes.IsEnabled = box.Text.Trim().Length > 0; };
            s.Children.Add(Buttons(no, yes));
            w = Create(title, 480, s);
            w.Loaded += delegate { box.Focus(); box.SelectAll(); };
            w.ShowDialog();
            return result;
        }
    }

    // ---------------------------------------------------------------- Message bref en bas de la fenêtre
    static class Toast
    {
        public static Panel Host;
        static Border current;
        static DispatcherTimer timer;

        public static void Show(string message, bool error = false)
        {
            if (Host == null) return;
            if (!Host.Dispatcher.CheckAccess()) { Host.Dispatcher.BeginInvoke(new Action(delegate { Show(message, error); })); return; }
            Hide();
            TextBlock text = Ui.Text(message, 13);
            text.MaxWidth = 620;
            var bar = Ui.Color(new Border { Width = 3, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 11, 0) }, Border.BackgroundProperty, error ? "TDanger" : "TAccent");
            var row = new DockPanel();
            DockPanel.SetDock(bar, Dock.Left);
            row.Children.Add(bar); row.Children.Add(text);
            var b = new Border { Child = row, Padding = new Thickness(14, 10, 16, 10), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(228, 0, 0, 26), Effect = Ui.Res<System.Windows.Media.Effects.Effect>("SoftShadow") };
            Ui.Color(b, Border.BackgroundProperty, "TRaised"); Ui.Color(b, Border.BorderBrushProperty, "TLineStrong");
            AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
            b.MouseLeftButtonUp += delegate { Hide(); };
            Panel.SetZIndex(b, 100);
            Host.Children.Add(b);
            current = b;
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(error ? 9 : 6) };
            timer.Tick += delegate { Hide(); };
            timer.Start();
        }

        static void Hide()
        {
            if (timer != null) timer.Stop();
            if (current != null && Host != null) Host.Children.Remove(current);
            current = null;
        }
    }

    // ---------------------------------------------------------------- Choix d'un dossier (la vraie fenêtre de l'Explorateur, pas l'ancienne arborescence)
    static class FolderPicker
    {
        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")] class FileOpenDialog { }
        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint n, IntPtr types); void SetFileTypeIndex(uint i); void GetFileTypeIndex(out uint i);
            void Advise(IntPtr events, out uint cookie); void Unadvise(uint cookie);
            void SetOptions(uint o); void GetOptions(out uint o);
            void SetDefaultFolder(IShellItem i); void SetFolder(IShellItem i); void GetFolder(out IShellItem i); void GetCurrentSelection(out IShellItem i);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string n); void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string n);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string t); void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string t); void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string t);
            void GetResult(out IShellItem i);
        }
        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr a, ref Guid b, ref Guid c, out IntPtr d); void GetParent(out IShellItem i);
            void GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        }

        public static string Pick(string title)
        {
            var d = (IFileDialog)new FileOpenDialog();
            uint o;
            d.GetOptions(out o);
            d.SetOptions(o | 0x20 | 0x40);   // dossiers seulement, vrais chemins seulement
            d.SetTitle(title);
            Window w = Application.Current.MainWindow;
            if (d.Show(w == null ? IntPtr.Zero : new WindowInteropHelper(w).Handle) != 0) return null;
            IShellItem item;
            d.GetResult(out item);
            string path;
            item.GetDisplayName(0x80058000, out path);
            return path;
        }
    }
}
