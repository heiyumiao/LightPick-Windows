using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

partial class Picker
{
    const int Small = 416;
    void BuildStrip()
    {
        if (Current == null)
            return;
        var strip = Get<StackPanel>("Strip");
        strip.Children.Clear();
        cells.Clear();
        slots = Math.Max(1, Math.Min(view.Count, (int)(seek.ActualWidth / 78)));
        int first = Math.Max(0, Math.Min(index - slots / 2, view.Count - slots));
        for (int k = first; k < first + slots; k++)
        {
            int pos = k;
            var photo = view[pos];
            var img = new Image
            {
                Stretch = Stretch.UniformToFill,
                Opacity = k == index ? 1 : .82
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            if (thumbs.ContainsKey(photo))
                img.Source = thumbs[photo];
            cells[photo] = img;
            var inner = new Grid
            {
                Background = panel,
                ClipToBounds = true
            };
            inner.Children.Add(img);
            if (photo.Mark != 0)
            {
                var badge = new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Background = photo.Mark == 1 ? gold : ColorOf("#DC282930"),
                    CornerRadius = new CornerRadius(4, 0, 0, 0),
                    Width = 19,
                    Height = 18
                };
                badge.Child = new TextBlock
                {
                    Text = photo.Mark == 1 ? "♥" : "×",
                    FontFamily = new FontFamily("Segoe UI Symbol"),
                    FontSize = 13,
                    Foreground = photo.Mark == 1 ? Brushes.Black : Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                inner.Children.Add(badge);
            }

            var box = new Border
            {
                Width = 74,
                Height = 58,
                Margin = new Thickness(2, 0, 2, 0),
                Padding = new Thickness(2),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(6),
                Cursor = Cursors.Hand,
                ToolTip = photo.Name,
                BorderBrush = k == index ? gold : Brushes.Transparent,
                Child = inner,
                Background = Brushes.Transparent
            };
            box.MouseLeftButtonDown += delegate
            {
                Display(pos);
            };
            box.MouseEnter += delegate
            {
                img.Opacity = 1;
            };
            box.MouseLeave += delegate
            {
                img.Opacity = pos == index ? 1 : .82;
            };
            strip.Children.Add(box);
        }

        Get<Border>("Track").Width = seek.ActualWidth * (index + 1) / view.Count;
        Pump();
    }

    bool fullFailed;
    void Pump()
    {
        if (choosing)
            return;
        if (video)
        {
            PumpVideos();
            return;
        }

        if (board)
        {
            PumpBoard();
            return;
        }

        if (busy || reading || exporting || Current == null)
            return;
        MediaItem p = Current;
        int size = previewSize;
        if (ready && scale.ScaleX > 1.01 && large != p && !fullFailed)
            size = 0;
        else if (ready || bad.Contains(p))
        {
            p = null;
            foreach (int d in new[]
            {
                1,
                -1,
                2,
                3
            }

            )
            {
                int n = index + d;
                if (n < 0 || n >= view.Count)
                    continue;
                var other = view[n];
                if (!previews.ContainsKey(other) && !bad.Contains(other))
                {
                    p = other;
                    break;
                }
            }

            if (p == null)
            {
                size = Small;
                p = cells.Keys.Where(x => !bad.Contains(x) && !thumbs.ContainsKey(x)).OrderBy(x => Math.Abs(view.IndexOf(x) - index)).FirstOrDefault();
            }
        }

        if (p == null)
            return;
        reading = true;
        int ver = version;
        bool makeThumb = size > 0 && size != Small && !thumbs.ContainsKey(p);
        lib.Job(() =>
        {
            BitmapSource src = null, tiny = null;
            try
            {
                src = lib.Decode(p, size);
                if (makeThumb)
                    tiny = lib.Decode(p, Small);
            }
            catch (Exception)
            {
            }

            lib.Post(() =>
            {
                reading = false;
                if (!all.Contains(p))
                {
                    Pump();
                    return;
                }

                if (src == null)
                {
                    if (size == 0)
                    {
                        if (ver == version)
                        {
                            fullFailed = true;
                            Toast("无法加载原始尺寸");
                        }
                    }
                    else if (size == Small || !ready && p == Current || p != Current)
                    {
                        bad.Add(p);
                        if (p == Current && !ready)
                            Failed();
                    }
                }
                else
                {
                    if (size == Small)
                        tiny = src;
                    if (tiny != null)
                        CacheThumb(p, tiny);
                    if (size == previewSize)
                    {
                        if (previews.Count >= 7)
                        {
                            var drop = previews.Keys.OrderByDescending(x => view.Contains(x) ? Math.Abs(view.IndexOf(x) - index) : int.MaxValue).First();
                            previews.Remove(drop);
                        }

                        previews[p] = src;
                        if (p == Current && large != p)
                            Present(src, false);
                    }
                    else if (size == 0 && p == Current && scale.ScaleX > 1)
                        Present(src, true);
                }

                Pump();
            });
        });
    }

    double Dpi()
    {
        var source = PresentationSource.FromVisual(win);
        return source == null ? 1 : source.CompositionTarget.TransformToDevice.M11;
    }

    void UpdateScale()
    {
        var p = Current;
        if (video || !ready || p == null || stage.ActualWidth < 1 || stage.ActualHeight < 1)
            return;
        fitRatio = Math.Min(stage.ActualWidth / p.W, stage.ActualHeight / p.H) * Dpi();
        B("Fit").Content = scale.ScaleX <= 1 ? "适应" : Math.Round(scale.ScaleX * fitRatio * 100) + "%";
        RenderOptions.SetBitmapScalingMode(image, scale.ScaleX * fitRatio >= 2 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        B("In").IsEnabled = scale.ScaleX < 128;
        B("Out").IsEnabled = scale.ScaleX > 1;
        image.Cursor = scale.ScaleX > 1 ? Cursors.Hand : Cursors.Arrow;
    }

    void Clamp()
    {
        if (video || !ready || Current == null)
            return;
        double w = stage.ActualWidth, h = stage.ActualHeight;
        double ratio = Math.Min(w / Current.W, h / Current.H) * scale.ScaleX;
        double dx = Math.Max(0, (Current.W * ratio - w) / 2), dy = Math.Max(0, (Current.H * ratio - h) / 2);
        pan.X = Math.Min(dx, Math.Max(-dx, pan.X));
        pan.Y = Math.Min(dy, Math.Max(-dy, pan.Y));
    }

    void ToggleZoom(Point? at)
    {
        Zoom(scale.ScaleX > 1 ? 0 : Math.Max(1.2, 1 / fitRatio), at);
    }

    void Zoom(double multiplier, Point? at)
    {
        if (video || !ready)
            return;
        double old = scale.ScaleX, next = Math.Max(1, Math.Min(128, old * multiplier));
        double x = at.HasValue ? at.Value.X - stage.ActualWidth / 2 : 0, y = at.HasValue ? at.Value.Y - stage.ActualHeight / 2 : 0;
        pan.X = x - (x - pan.X) * next / old;
        pan.Y = y - (y - pan.Y) * next / old;
        scale.ScaleX = scale.ScaleY = next;
        Clamp();
        UpdateScale();
        Pump();
    }

    void Full()
    {
        if (exporting || board || Current == null && !fullscreen)
            return;
        if (!fullscreen)
        {
            oldState = win.WindowState;
            win.WindowState = WindowState.Normal;
            win.WindowStyle = WindowStyle.None;
            win.ResizeMode = ResizeMode.NoResize;
            win.WindowState = WindowState.Maximized;
        }
        else
        {
            win.WindowState = WindowState.Normal;
            win.WindowStyle = WindowStyle.SingleBorderWindow;
            win.ResizeMode = ResizeMode.CanResize;
            win.WindowState = oldState;
        }

        fullscreen = !fullscreen;
        Show("Header", !fullscreen);
        Show("Footer", !fullscreen);
        Show("Film", !fullscreen && Current != null);
        Show("Toast", false);
        B("Full").Content = fullscreen ? "\uE73F" : "\uE740";
        if (fullscreen)
            Toast(video ? "空格播放或暂停   ·   Enter 保留   ·   X 略过" : "空格保留   ·   X 略过   ·   Esc 退出全屏");
    }

    void KeyPress(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.System)
            return;
        if (choosing)
        {
            if (e.Key == Key.Escape)
                CloseChooser();
            else if (e.Key == Key.F5)
                Browse(folderPath, true);
            else if (e.Key == Key.PageDown)
                Get<ScrollViewer>("AlbumScroll").PageDown();
            else if (e.Key == Key.PageUp)
                Get<ScrollViewer>("AlbumScroll").PageUp();
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Control && (e.Key == Key.D1 || e.Key == Key.D2))
        {
            SwitchMode(e.Key == Key.D2);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Browse(null, false);
            e.Handled = true;
            return;
        }

        if (e.IsRepeat && e.Key != Key.Left && e.Key != Key.Right)
        {
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z)
        {
            Undo();
            e.Handled = true;
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Alt) == 0)
        {
            int step = (e.Key == Key.Add || e.Key == Key.OemPlus) ? 1 : (e.Key == Key.Subtract || e.Key == Key.OemMinus) ? -1 : 0;
            if (step != 0 || e.Key == Key.D0 || e.Key == Key.NumPad0)
            {
                if (board)
                    SizeTiles(step);
                else if (video)
                {
                    if (step != 0)
                        ChangeSpeed(step);
                }
                else
                    Zoom(step == 0 ? 0 : step > 0 ? 1.4 : 1 / 1.4, null);
                e.Handled = true;
                return;
            }
        }

        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0)
            return;
        if (board)
        {
            if (e.Key == Key.F5)
                Connect();
            else if (e.Key == Key.F1)
                Help();
            else if (e.Key == Key.Left || e.Key == Key.Right)
            {
                int pos = monthButtons.IndexOf(activeMonth) + (e.Key == Key.Left ? -1 : 1);
                if (pos >= 0 && pos < monthButtons.Count)
                    monthButtons[pos].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            else if (e.Key == Key.PageDown)
                gallery.PageDown();
            else if (e.Key == Key.PageUp)
                gallery.PageUp();
            else if (e.Key == Key.Home)
                gallery.ScrollToTop();
            else if (e.Key == Key.End)
                gallery.ScrollToBottom();
            else
                return;
            e.Handled = true;
            return;
        }

        e.Handled = true;
        switch (e.Key)
        {
            case Key.Space:
                if (video)
                    TogglePlay();
                else
                    Mark(1);
                break;
            case Key.Enter:
                Mark(1);
                break;
            case Key.J:
                if (video)
                    Jump(-5);
                break;
            case Key.L:
                if (video)
                    Jump(5);
                break;
            case Key.M:
                if (video)
                    Mute();
                break;
            case Key.X:
                Mark(2);
                break;
            case Key.C:
                Mark(0);
                break;
            case Key.Left:
                Move(-1);
                break;
            case Key.Right:
                Move(1);
                break;
            case Key.Home:
                if (view.Count > 0)
                    Display(0);
                break;
            case Key.End:
                if (view.Count > 0)
                    Display(view.Count - 1);
                break;
            case Key.F5:
                Connect();
                break;
            case Key.F11:
                Full();
                break;
            case Key.Escape:
                if (fullscreen)
                    Full();
                else if (scale.ScaleX > 1)
                    Zoom(0, null);
                else
                    Back();
                break;
            case Key.F1:
                Help();
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    void Help()
    {
        string mediaTips = video ? "点封面播放，点左上角圆圈保留，右键略过。\n空格播放或暂停，M 静音或开声，J / L 跳转 5 秒，+ / − 切换倍速。\nEnter 保留，X 略过，C 取消标记。" : "单击保留，右键略过，点放大镜看大图。\n双击或滚轮缩放，拖动平移，按 0 恢复。\n空格或 Enter 保留，X 略过，C 取消标记。";
        MessageBox.Show(win, "Ctrl + 1 照片    Ctrl + 2 视频    Ctrl + O 切换目录\n\n" + mediaTips + "\n\n分区内 Shift + 单击连续保留，Ctrl + Z 撤销。\n「略过其余」和「保留其余」只影响本区待选内容。\n按天分区时，悬停在缩略图上可拆分或合并。\n\n← / → 翻页，F11 全屏，Esc 返回，F5 刷新。\n照片和视频进度独立保存，导出仅复制当前目录、当前类型的保留文件。", "轻选  ·  快捷键与说明", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    void Export()
    {
        if (exporting)
        {
            cancel = true;
            B("Export").Content = "正在停止…";
            return;
        }

        var list = all.Where(x => x.Mark == 1).ToList();
        if (list.Count == 0 || busy)
            return;
        string dir;
        using (var dlg = new Forms.FolderBrowserDialog())
        {
            dlg.Description = "选择保存位置，将新建子文件夹并复制「" + Label(album) + "」中的 " + list.Count + " " + Unit + "保留" + Kind + "（约 " + (list.Sum(x => x.Size) / 1048576.0).ToString("N0") + " MB）。";
            dlg.SelectedPath = Environment.GetFolderPath(video ? Environment.SpecialFolder.MyVideos : Environment.SpecialFolder.MyPictures);
            if (dlg.ShowDialog(new Owner(new WindowInteropHelper(win).Handle)) != Forms.DialogResult.OK)
                return;
            string path = Path.Combine(dlg.SelectedPath, "轻选" + Kind + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            dir = path;
            for (int i = 2; Directory.Exists(dir) || File.Exists(dir); i++)
                dir = path + "_" + i;
        }

        try
        {
            Directory.CreateDirectory(dir);
        }
        catch (Exception e)
        {
            MessageBox.Show(win, e.Message, "无法创建导出文件夹");
            return;
        }

        exporting = true;
        cancel = false;
        UpdateButtons();
        object label = B("Export").Content;
        B("Export").Content = "停止导出";
        B("Export").ToolTip = "完成当前文件后停止";
        T("Progress").Text = "导出中  0 / " + list.Count;
        lib.Job(() =>
        {
            int done = 0;
            string error = null;
            foreach (var p in list)
            {
                if (cancel)
                    break;
                try
                {
                    Library.CopyOriginal(p, dir);
                    done++;
                }
                catch (Exception e)
                {
                    error = p.Name + "\n" + e.Message;
                    break;
                }

                string status = "导出中  " + done + " / " + list.Count;
                lib.Post(() => T("Progress").Text = status);
            }

            lib.Post(() =>
            {
                exporting = false;
                B("Export").Content = label;
                B("Export").ToolTip = "将本目录保留的" + Kind + "复制到电脑";
                UpdateButtons();
                Pump();
                string text = done == list.Count ? "已导出 " + done + " " + Unit + Kind + "。" : "已停止，成功复制 " + done + " / " + list.Count + " " + Unit + "。";
                if (error != null)
                    text += "\n" + error + "\n请检查连接和剩余空间。";
                if (MessageBox.Show(win, text + "\n\n" + dir + "\n\n打开文件夹？", "轻选  ·  导出", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                {
                    try
                    {
                        System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\"");
                    }
                    catch
                    {
                    }
                }
            });
        });
    }

    sealed class Owner : Forms.IWin32Window
    {
        public IntPtr Handle { get; private set; }

        public Owner(IntPtr handle)
        {
            Handle = handle;
        }
    }
}
