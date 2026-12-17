using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Text;
using Forms = System.Windows.Forms;

partial class Picker
{
    [STAThread]
    static void Main()
    {
        bool first;
        using (var mutex = new Mutex(true, "Local\\LightPick.Unified.1", out first))
        {
            if (!first)
            {
                foreach (var p in System.Diagnostics.Process.GetProcessesByName(System.Diagnostics.Process.GetCurrentProcess().ProcessName))
                {
                    if (p.MainWindowHandle == IntPtr.Zero)
                        continue;
                    if (IsIconic(p.MainWindowHandle))
                        ShowWindow(p.MainWindowHandle, 9);
                    SetForegroundWindow(p.MainWindowHandle);
                }

                return;
            }

            try
            {
                Library.SelectDevice(Environment.GetCommandLineArgs());
                var app = new Application();
                string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LightPick");
                var picker = new Picker(Library.Profile(root, Library.Device));
                picker.showAlbumsOnce = Environment.GetCommandLineArgs().Contains("--albums");
                picker.win.WindowState = WindowState.Maximized;
                app.Run(picker.win);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "轻选");
            }
        }
    }

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hwnd, int show);
    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr h, int n, ref int val, int len);
    readonly Window win;
    readonly Library lib;
    Picks state;
    List<MediaItem> all = new List<MediaItem>(), view = new List<MediaItem>();
    readonly Stack<Edit> history = new Stack<Edit>();
    readonly string[] filters =
    {
        "全部",
        "待选",
        "保留",
        "略过"
    };
    readonly Dictionary<MediaItem, BitmapSource> previews = new Dictionary<MediaItem, BitmapSource>(), thumbs = new Dictionary<MediaItem, BitmapSource>();
    readonly Dictionary<MediaItem, Image> cells = new Dictionary<MediaItem, Image>();
    readonly HashSet<MediaItem> bad = new HashSet<MediaItem>();
    readonly DispatcherTimer toastTimer = new DispatcherTimer(), saveTimer = new DispatcherTimer();
    readonly Image image;
    readonly Grid stage, seek;
    readonly ScaleTransform scale;
    readonly TranslateTransform pan;
    int index, filter, slots, previewSize;
    volatile int version;
    readonly DispatcherTimer reconnect = new DispatcherTimer();
    bool busy, fullscreen, exporting, reading, dragging, ready;
    volatile bool cancel;
    WindowState oldState;
    Point start;
    MediaItem large;
    double fitRatio = 1;
    MediaItem Current
    {
        get
        {
            return index >= 0 && index < view.Count ? view[index] : null;
        }
    }

    T Get<T>(string n)
        where T : FrameworkElement
    {
        return (T)win.FindName(n);
    }

    Button B(string name)
    {
        return Get<Button>(name);
    }

    TextBlock T(string name)
    {
        return Get<TextBlock>(name);
    }

    void On(string name, Action a)
    {
        B(name).Click += delegate
        {
            a();
        };
    }

    void Unavailable(string msg)
    {
        busy = false;
        Empty("暂时无法读取" + Kind, msg, "重新连接");
        UpdateButtons();
        if (!Clips.Closing && msg.Contains("手机") && !msg.StartsWith("此目录"))
            reconnect.Start();
    }

    static Brush ColorOf(string color)
    {
        var brush = (Brush)new BrushConverter().ConvertFromString(color);
        brush.Freeze();
        return brush;
    }

    readonly Brush gold = ColorOf("#FFCF70"), gray = ColorOf("#B5BAC5"), panel = ColorOf("#292C34"), accent = ColorOf("#403729");
    void Show(string name, bool show)
    {
        Get<FrameworkElement>(name).Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    public Picker(string file)
    {
        using (Stream x = Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
            win = (Window)XamlReader.Load(x);
        lib = new Library(win.Dispatcher);
        SetupAlbums(file);
        SetupBoard();
        SetupMovie();
        reconnect.Interval = TimeSpan.FromSeconds(6);
        reconnect.Tick += delegate
        {
            if (!busy && !choosing && !exporting && all.Count == 0 && !Clips.Closing)
                ConnectTo(album, null, true);
        };
        image = Get<Image>("Picture");
        stage = Get<Grid>("Stage");
        seek = Get<Grid>("Seek");
        var group = (TransformGroup)image.RenderTransform.Clone();
        image.RenderTransform = group;
        scale = (ScaleTransform)group.Children[0];
        pan = (TranslateTransform)group.Children[1];
        for (int i = 0; i < 4; i++)
        {
            int k = i;
            On("F" + k, () => ChangeFilter(k));
        }

        On("Prev", () => Move(-1));
        On("Next", () => Move(1));
        On("Keep", () => Mark(1));
        On("Skip", () => Mark(2));
        On("Clear", () => Mark(0));
        On("Undo", Undo);
        On("Refresh", Connect);
        On("Export", Export);
        On("Help", Help);
        On("Retry", () =>
        {
            if (all.Count == 0 || Current != null)
                Connect();
            else
                ChangeFilter(0);
        });
        On("In", () => Zoom(1.4, null));
        On("Out", () => Zoom(1 / 1.4, null));
        On("Fit", () => ToggleZoom(null));
        On("Full", Full);
        toastTimer.Interval = TimeSpan.FromMilliseconds(1750);
        toastTimer.Tick += delegate
        {
            Show("Toast", false);
            toastTimer.Stop();
        };
        saveTimer.Interval = TimeSpan.FromMilliseconds(350);
        saveTimer.Tick += delegate
        {
            Save();
        };
        win.SourceInitialized += delegate
        {
            try
            {
                int v = 1;
                DwmSetWindowAttribute(new WindowInteropHelper(win).Handle, 20, ref v, 4);
            }
            catch
            {
            }
        };
        win.Loaded += delegate
        {
            previewSize = Math.Max(1920, Math.Min(2880, (int)(win.ActualWidth * Dpi())));
            Connect();
        };
        win.Closing += (s, e) =>
        {
            if (exporting)
            {
                cancel = true;
                e.Cancel = true;
                return;
            }

            reconnect.Stop();
            Save();
            version++;
            browseID++;
            Clips.Closing = true;
            StopClip();
            if (player != null)
                player.Dispose();
            lib.Shutdown();
            Clips.Cleanup();
        };
        win.PreviewKeyDown += KeyPress;
        stage.SizeChanged += delegate
        {
            Clamp();
            UpdateScale();
        };
        stage.PreviewMouseWheel += (s, e) =>
        {
            Zoom(e.Delta > 0 ? 1.25 : 0.8, e.GetPosition(stage));
            e.Handled = true;
        };
        image.MouseLeftButtonDown += (s, e) =>
        {
            start = e.GetPosition(stage);
            if (e.ClickCount == 2)
                ToggleZoom(start);
            else if (scale.ScaleX > 1)
            {
                dragging = true;
                image.CaptureMouse();
            }
        };
        image.MouseMove += (s, e) =>
        {
            if (!dragging)
                return;
            var point = e.GetPosition(stage);
            pan.X += point.X - start.X;
            pan.Y += point.Y - start.Y;
            start = point;
            Clamp();
        };
        image.MouseLeftButtonUp += delegate
        {
            dragging = false;
            image.ReleaseMouseCapture();
        };
        image.LostMouseCapture += delegate
        {
            dragging = false;
        };
        seek.SizeChanged += delegate
        {
            BuildStrip();
        };
        seek.MouseLeftButtonDown += (s, e) =>
        {
            seek.CaptureMouse();
            Seek(e.GetPosition(seek).X);
        };
        seek.MouseMove += (s, e) =>
        {
            if (seek.IsMouseCaptured)
                Seek(e.GetPosition(seek).X);
        };
        seek.MouseLeftButtonUp += delegate
        {
            seek.ReleaseMouseCapture();
        };
        Get<Grid>("Film").MouseWheel += (s, e) => Move(e.Delta > 0 ? -1 : 1);
        Show("Transport", false);
        Show("Info", false);
        Show("Film", false);
        UpdateButtons();
    }

    bool Save()
    {
        saveTimer.Stop();
        if (all.Count == 0)
            return true;
        bool ok = state.Save(all, board ? anchor : Current, filter);
        T("Saved").Text = ok ? "进度自动保存到本机" : "保存失败，请检查磁盘权限和空间";
        T("Saved").Foreground = ok ? gray : Brushes.Orange;
        return ok;
    }

    void Toast(string message)
    {
        T("Notice").Text = message;
        Show("Toast", true);
        toastTimer.Stop();
        toastTimer.Start();
    }

    void Empty(string title, string text, string action)
    {
        T("Message").Text = title;
        T("Detail").Text = text;
        B("Retry").Content = action;
        Show("Retry", action != null);
        Show("Empty", true);
    }

    void Connect()
    {
        directories.Clear();
        ConnectTo(album);
    }

    void ConnectTo(string path, bool? newMode = null, bool silent = false)
    {
        if (busy || exporting)
            return;
        if (!Save())
        {
            Toast("当前进度保存失败，请检查磁盘空间后重试");
            return;
        }

        if (fullscreen)
            Full();
        reconnect.Stop();
        StopClip();
        if (string.IsNullOrEmpty(Library.Device))
        {
            Library.SelectDevice(Environment.GetCommandLineArgs());
            if (!string.IsNullOrEmpty(Library.Device))
            {
                photoFile = Library.Profile(Path.GetDirectoryName(photoFile), Library.Device);
                newMode = newMode ?? video;
            }
        }
        if (newMode.HasValue)
        {
            directories.Clear();
            browseID++;
            SelectMode(newMode.Value);
            path = album;
        }
        else if (path != album)
            SetSource(path);
        busy = true;
        version++;
        view.Clear();
        all.Clear();
        history.Clear();
        groups.Clear();
        board = false;
        Show("Board", false);
        Show("Stage", true);
        Show("Toast", false);
        Get<StackPanel>("Sections").Children.Clear();
        Get<StackPanel>("Months").Children.Clear();
        tiles.Clear();
        redraw.Clear();
        anchor = null;
        image.Source = null;
        previews.Clear();
        thumbs.Clear();
        bad.Clear();
        large = null;
        ready = false;
        Get<StackPanel>("Strip").Children.Clear();
        cells.Clear();
        Show("Transport", false);
        Show("Info", false);
        Show("Film", false);
        Show("Toast", false);
        if (!silent)
            Empty("正在读取 " + Label(path) + "…", "请保持手机解锁，USB 模式选择「文件传输」", null);
        UpdateButtons();
        lib.Job(() =>
        {
            try
            {
                lib.Video = video;
                var list = lib.Scan(path);
                lib.Post(() =>
                {
                    busy = false;
                    all = list;
                    state.Apply(list);
                    filter = state.Filter;
                    if (!all.Any(Matches))
                        filter = 0;
                    MediaItem last = all.Find(x => x.Id == state.Last);
                    if (last == null || !Matches(last))
                        last = all.First(Matches);
                    OpenBoard(last, true);
                    RememberAlbum();
                    if (showAlbumsOnce)
                    {
                        showAlbumsOnce = false;
                        Browse(null, false);
                    }

                    if (state.Failed)
                        Toast("无法读取进度文件，本次标记无法保存");
                });
            }
            catch (Exception e)
            {
                string msg = e is IOException ? e.Message : "请确认手机已解锁，并将 USB 连接设为「文件传输」，然后重试。";
                lib.Post(() => Unavailable(msg));
            }
        });
    }

    void ChangeFilter(int n)
    {
        if (busy || exporting || all.Count == 0)
            return;
        var old = board ? anchor : Current;
        filter = n;
        var target = all.FirstOrDefault(p => p.Month == old.Month && Matches(p)) ?? all.FirstOrDefault(Matches) ?? old;
        OpenBoard(target, false);
    }

    void Move(int delta)
    {
        if (index + delta >= 0 && index + delta < view.Count)
            Display(index + delta);
    }

    void Seek(double x)
    {
        if (view.Count == 0 || seek.ActualWidth == 0)
            return;
        int pos = Math.Max(0, Math.Min(view.Count - 1, (int)(x / seek.ActualWidth * view.Count)));
        if (pos != index)
            Display(pos);
    }

    void Mark(int value)
    {
        MediaItem p = Current;
        if (board || p == null || !ready || exporting || busy)
            return;
        bool change = p.Mark != value;
        if (change)
        {
            Remember(new[] { p });
            p.Mark = value;
        }

        int pos = index;
        if (value != 0 && index < view.Count - 1)
            pos++;
        else if (value != 0)
            Toast("已到本区末尾，按 Esc 返回分区");
        if (pos == index)
            RefreshViewerMarks();
        else
            Display(pos);
        Save();
        if (value != 0 && change && all.All(x => x.Mark != 0))
            Toast("已选完   ·   保留 " + all.Count(x => x.Mark == 1) + " " + Unit);
    }

    void Undo()
    {
        if (history.Count == 0 || exporting || busy)
            return;
        var step = history.Pop();
        filter = step.Filter;
        state.Mode = step.Mode;
        if (step.Boundary != null)
        {
            ChangeCut(step.Boundary, false);
            Toast("已撤销分区调整");
            return;
        }

        foreach (var pair in step.Before)
            pair.Key.Mark = pair.Value;
        var first = step.Before.First().Key;
        if (!board && step.Focus != null && view.Contains(step.Focus))
            RefreshViewerMarks();
        else if (!board && view.Contains(first) && step.Before.Count == 1)
            Display(view.IndexOf(first));
        else
            OpenBoard(step.Focus ?? first, true);
        Save();
        Toast("已撤销上一次标记  ·  " + step.Before.Count + " " + Unit);
    }

    void UpdateButtons()
    {
        var p = board ? null : Current;
        Show("Actions", !board);
        Show("Hint", board);
        Show("Back", !board && all.Count > 0);
        Get<Grid>("Board").IsEnabled = !exporting;
        B("Back").IsEnabled = !exporting;
        int[] counts =
        {
            all.Count,
            all.Count(x => x.Mark == 0),
            all.Count(x => x.Mark == 1),
            all.Count(x => x.Mark == 2)
        };
        for (int i = 0; i < 4; i++)
        {
            var b = B("F" + i);
            b.Content = filters[i] + (all.Count > 0 ? "  " + counts[i] : "");
            b.Foreground = i == filter ? gold : gray;
            b.Background = i == filter ? accent : Brushes.Transparent;
            b.IsEnabled = all.Count > 0 && !exporting;
        }

        B("Refresh").IsEnabled = !busy && !exporting;
        B("Photos").IsEnabled = B("Videos").IsEnabled = B("Albums").IsEnabled = !busy && !exporting;
        B("Export").IsEnabled = counts[2] > 0 && !busy;
        B("Export").Background = counts[2] > 0 ? gold : panel;
        B("Export").Foreground = counts[2] > 0 ? ColorOf("#262116") : Brushes.White;
        B("Keep").IsEnabled = B("Skip").IsEnabled = ready && !busy && !exporting;
        B("Undo").IsEnabled = history.Count > 0 && !exporting;
        B("Clear").IsEnabled = ready && !exporting;
        Show("Clear", p != null && p.Mark != 0);
        Show("Prev", index > 0 && p != null && !exporting);
        Show("Next", index < view.Count - 1 && p != null && !exporting);
        Get<Grid>("Film").IsEnabled = !exporting;
        B("Full").IsEnabled = !exporting;
        if (!exporting)
            T("Progress").Text = all.Count > 0 ? "已处理  " + (all.Count - counts[1]) + " / " + all.Count : "手机原片只读";
        UpdateRemainder();
    }

    void Display(int pos)
    {
        if (exporting || board)
            return;
        version++;
        StopClip();
        index = pos;
        MediaItem p = Current;
        Show("Transport", video && p != null);
        ready = false;
        fullFailed = false;
        large = null;
        image.Source = null;
        pan.X = pan.Y = 0;
        scale.ScaleX = scale.ScaleY = 1;
        Show("Info", p != null);
        Show("Film", !fullscreen && p != null);
        Show("Empty", false);
        saveTimer.Stop();
        saveTimer.Start();
        if (p == null)
        {
            Empty(filter == 1 ? "没有待选" + Kind + "了" : "暂时没有" + filters[filter] + "的" + Kind, "可切换到其他分类继续查看。", "查看全部");
            UpdateButtons();
            return;
        }

        T("Flag").Text = filters[p.Mark + 1];
        T("Flag").Foreground = p.Mark == 1 ? gold : gray;
        Get<Border>("FlagBg").Background = p.Mark == 1 ? accent : panel;
        T("Filename").Text = p.Name;
        T("Position").Text = "本区  " + (index + 1) + "   /   " + view.Count;
        T("Specs").Text = "";
        if (video)
        {
            T("Specs").Text = (p.Size / 1048576.0).ToString("0.0") + " MB";
            Empty("正在读取视频…", p.Name, null);
            UpdateButtons();
            BuildStrip();
            StartClip(p, version);
            return;
        }

        if (previews.ContainsKey(p))
            Present(previews[p], false);
        else if (bad.Contains(p))
            Failed();
        else
            Empty("正在读取照片…", p.Name, null);
        UpdateButtons();
        BuildStrip();
        Pump();
    }

    void Failed()
    {
        Empty("这张照片暂时无法读取", "请检查手机连接，或使用方向键查看其他照片。", "重新连接");
    }

    void Present(BitmapSource src, bool full)
    {
        var p = Current;
        if (p == null)
            return;
        ready = true;
        image.Source = src;
        if (full)
            large = p;
        T("Specs").Text = p.W + " × " + p.H + "    " + (p.Size / 1048576.0).ToString("0.0") + " MB";
        Show("Empty", false);
        UpdateScale();
        Clamp();
        UpdateButtons();
    }
}
