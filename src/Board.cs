using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Linq;
using System.Collections.Generic;

partial class Picker
{
    sealed class Edit
    {
        public int Filter, Mode;
        public MediaItem Boundary;
        public MediaItem Focus;
        public Dictionary<MediaItem, int> Before;
    }

    void ChangeCut(MediaItem photo, bool record)
    {
        if (exporting || busy)
            return;
        if (record)
            history.Push(new Edit { Filter = filter, Mode = state.Mode, Boundary = photo });
        bool split = state.Cuts.Add(photo.Id);
        if (!split)
            state.Cuts.Remove(photo.Id);
        OpenBoard(photo, true);
        Save();
        if (record)
            Toast(split ? "已从这里分区" : "已合并到上一个分区");
    }

    void Remember(IEnumerable<MediaItem> targets)
    {
        history.Push(new Edit { Filter = filter, Mode = state.Mode, Before = targets.ToDictionary(x => x, x => x.Mark) });
    }

    sealed class Tile
    {
        public Border Box;
        public Image Image;
        public TextBlock Caption, Duration;
        public int Detail;
    }

    readonly Dictionary<MediaItem, Tile> tiles = new Dictionary<MediaItem, Tile>();
    readonly List<Action> redraw = new List<Action>();
    readonly List<Button> monthButtons = new List<Button>();
    readonly List<List<MediaItem>> groups = new List<List<MediaItem>>();
    ScrollViewer gallery;
    StackPanel sections;
    bool board;
    MediaItem anchor, rangeStart;
    int columns = 3, previousColumns = 3;
    string month;
    Button activeMonth;
    bool Matches(MediaItem p)
    {
        return filter == 0 || p.Mark == filter - 1;
    }

    void SetupBoard()
    {
        sections = Get<StackPanel>("Sections");
        gallery = Get<ScrollViewer>("Gallery");
        On("Back", Back);
        On("RestSkip", () => FinishGroup(activeGroup, 2));
        On("RestKeep", () => FinishGroup(activeGroup, 1));
        for (int i = 0; i < 3; i++)
        {
            int mode = i;
            On("Mode" + i, () =>
            {
                if (state.Mode != mode)
                {
                    state.Mode = mode;
                    OpenBoard(anchor, true);
                }
            });
        }

        On("Smaller", () => SizeTiles(-1));
        On("Bigger", () => SizeTiles(1));
        On("Columns", () => SizeTiles(0));
        gallery.PreviewMouseWheel += (s, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
                return;
            e.Handled = true;
            SizeTiles(e.Delta > 0 ? 1 : -1);
        };
        gallery.SizeChanged += delegate
        {
            if (board)
                ResizeTiles();
        };
        sections.SizeChanged += (s, e) =>
        {
            if (e.WidthChanged && board)
                ResizeTiles();
        };
        gallery.ScrollChanged += (s, e) =>
        {
            if (!board || tiles.Count == 0 || gallery.ViewportHeight < 1)
                return;
            if (e.VerticalChange != 0)
            {
                var visible = VisiblePhoto(false);
                if (visible != null)
                {
                    anchor = visible;
                    UpdateRemainder();
                    DelaySave();
                }
            }

            Pump();
        };
    }

    void DelaySave()
    {
        saveTimer.Stop();
        saveTimer.Start();
    }

    MediaItem VisiblePhoto(bool preferPointer)
    {
        MediaItem found = null;
        double best = 0;
        foreach (var pair in tiles)
        {
            var box = pair.Value.Box;
            if (!box.IsVisible)
                continue;
            double y = box.TranslatePoint(new Point(), gallery).Y;
            double h = Math.Min(gallery.ViewportHeight, y + box.ActualHeight) - Math.Max(y, 0);
            if (h <= 0)
                continue;
            if (preferPointer && box.IsMouseOver)
                return pair.Key;
            if (h > best)
            {
                found = pair.Key;
                best = h;
            }
        }

        return found;
    }

    int MaxColumns()
    {
        return Math.Max(1, (int)(sections.ActualWidth / 126));
    }

    void SizeTiles(int change)
    {
        if (!board || exporting)
            return;
        int next = change == 0 ? (columns == 1 ? previousColumns : 1) : columns - change;
        next = Math.Max(1, Math.Min(MaxColumns(), next));
        if (next == columns)
            return;
        if (columns > 1)
            previousColumns = columns;
        var keep = VisiblePhoto(true) ?? anchor;
        state.Columns = next;
        ResizeTiles();
        gallery.UpdateLayout();
        FocusPhoto(keep);
        anchor = keep;
        UpdateRemainder();
        DelaySave();
    }

    void ResizeTiles()
    {
        if (sections.ActualWidth < 120 || gallery.ActualHeight < 80)
            return;
        double width = sections.ActualWidth;
        columns = Math.Min(MaxColumns(), state.Columns > 0 ? state.Columns : 3);
        double w = Math.Floor(width / columns) - 10;
        double height = Math.Max(125, gallery.ActualHeight - 76);
        foreach (var tile in tiles.Values)
        {
            tile.Box.Width = w;
            tile.Box.Height = columns == 1 ? height : Math.Min(Math.Round(w * (video ? .70 : .93)) + 24, height);
        }

        B("Columns").Content = columns + " 列";
        B("Smaller").IsEnabled = columns < MaxColumns();
        B("Bigger").IsEnabled = columns > 1;
    }

    void Back()
    {
        if (board || exporting || Current == null)
            return;
        var last = Current;
        OpenBoard(last, true);
    }

    void Inspect(MediaItem p, List<MediaItem> group)
    {
        if (exporting || !board)
            return;
        board = false;
        Show("Board", false);
        Show("Stage", true);
        Show("Toast", false);
        view = group.ToList();
        Display(view.IndexOf(p));
    }

    void OpenBoard(MediaItem start, bool reveal)
    {
        if (exporting || busy || start == null)
            return;
        if (fullscreen)
            Full();
        board = true;
        version++;
        StopClip();
        Show("Transport", false);
        ready = false;
        image.Source = null;
        large = null;
        view.Clear();
        cells.Clear();
        index = 0;
        anchor = start;
        month = start.Month;
        rangeStart = null;
        Show("Toast", false);
        Show("Stage", false);
        Show("Film", false);
        Show("Info", false);
        Show("Board", true);
        for (int i = 0; i < 3; i++)
        {
            B("Mode" + i).Foreground = state.Mode == i ? gold : gray;
            B("Mode" + i).Background = state.Mode == i ? accent : Brushes.Transparent;
        }

        Fill();
        if (!reveal)
            gallery.ScrollToTop();
        if (activeMonth != null)
            activeMonth.BringIntoView();
        FocusPhoto(reveal ? start : null);
        DelaySave();
    }

    void FocusPhoto(MediaItem photo)
    {
        win.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!board)
                return;
            if (activeMonth != null)
                activeMonth.BringIntoView();
            if (photo != null && tiles.ContainsKey(photo))
            {
                var box = tiles[photo].Box;
                var top = box.TranslatePoint(new Point(), gallery).Y;
                if (top < 48 || top + box.ActualHeight > gallery.ViewportHeight)
                    gallery.ScrollToVerticalOffset(Math.Max(0, gallery.VerticalOffset + top - 60));
            }

            Pump();
        }));
    }

    void Fill()
    {
        tiles.Clear();
        redraw.Clear();
        sections.Children.Clear();
        groups.Clear();
        BuildMonths();
        List<MediaItem> rows = all.Where(p => p.Month == month).ToList();
        foreach (var p in rows)
        {
            var prev = groups.Count == 0 ? null : groups.Last().Last();
            if (prev == null || (state.Mode != 2 && (p.Taken.Date != prev.Taken.Date || (state.Mode == 0 && state.Cuts.Contains(p.Id)) || (state.Mode == 1 && (prev.Taken - p.Taken).TotalMinutes > 30))))
                groups.Add(new List<MediaItem>());
            groups.Last().Add(p);
        }

        groups.RemoveAll(x => !x.Any(Matches));
        T("MonthLabel").Text = rows[0].Taken == DateTime.MinValue ? month : rows[0].Taken.ToString("yyyy 年 M 月");
        T("NoPhotos").Text = "本月没有" + filters[filter] + "的" + Kind + "。";
        Show("NoPhotos", groups.Count == 0);
        redraw.Add(delegate
        {
            T("MonthInfo").Text = groups.Count + " 个分区   ·   " + rows.Count(Matches) + " " + Unit + "   ·   已留 " + rows.Count(x => x.Mark == 1) + " " + Unit;
        });
        foreach (var group in groups)
        {
            var list = group.Where(Matches).ToList();
            var outer = new StackPanel
            {
                Margin = new Thickness(0, 0, 0, 18)
            };
            outer.Children.Add(GroupBar(list));
            var panelPhotos = new WrapPanel();
            foreach (var photo in list)
                panelPhotos.Children.Add(MakeTile(photo, list));
            outer.Children.Add(panelPhotos);
            if (list.Count >= 12)
                outer.Children.Add(GroupBar(list));
            sections.Children.Add(outer);
        }

        ResizeTiles();
        Paint();
    }

    void Paint()
    {
        foreach (var a in redraw)
            a();
        UpdateButtons();
        T("Hint").Text = video ? "点封面播放    ·    点左上角圆圈保留    ·    右键略过" : filter != 0 ? "当前仅显示「" + filters[filter] + "」，切回「全部」可整区处理" : (state.Mode == 0 ? "单击保留    ·    右键略过    ·    放大镜看大图    ·    悬停可分区" : "单击勾选保留    ·    右键略过    ·    点放大镜看大图");
    }

    void BuildMonths()
    {
        var bar = Get<StackPanel>("Months");
        bar.Children.Clear();
        monthButtons.Clear();
        activeMonth = null;
        T("MonthLegend").Text = filter == 0 ? "已处理 / 总数" : filters[filter] + " / 总数";
        foreach (var set in all.GroupBy(p => p.Month))
        {
            var list = set.ToList();
            if (!list.Any(Matches) && set.Key != month)
                continue;
            bool active = set.Key == month;
            var row = new Grid
            {
                Width = 134
            };
            var date = new TextBlock
            {
                Text = set.Key,
                FontSize = 14,
                Foreground = active ? gold : Brushes.White,
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal
            };
            var amount = new TextBlock
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12
            };
            row.Children.Add(date);
            row.Children.Add(amount);
            var b = new Button
            {
                Content = row,
                Height = 40,
                Background = active ? accent : Brushes.Transparent,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 1, 0, 1)
            };
            b.Click += delegate
            {
                OpenBoard(list.FirstOrDefault(Matches) ?? list[0], false);
            };
            if (active)
                activeMonth = b;
            bar.Children.Add(b);
            monthButtons.Add(b);
            redraw.Add(delegate
            {
                int n = filter == 0 ? list.Count(x => x.Mark != 0) : list.Count(Matches);
                amount.Text = n + " / " + list.Count;
                amount.Foreground = n == list.Count ? gold : gray;
            });
        }
    }

    Button Choice(string label, Action action, bool bright = false)
    {
        var b = new Button
        {
            Content = label,
            Height = 32,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(6, 0, 0, 0),
            FontSize = 13,
            Background = bright ? accent : panel,
            Foreground = bright ? gold : Brushes.White
        };
        b.Click += delegate
        {
            action();
        };
        return b;
    }

    List<MediaItem> activeGroup;
    void SetChoices(Button skip, Button keep, List<MediaItem> group, bool header)
    {
        int pending = group.Count(p => p.Mark == 0);
        int yes = group.Count(p => p.Mark == 1), no = group.Count - yes - pending;
        bool fresh = header && pending == group.Count;
        skip.Content = fresh ? "全部略过" : "略过其余 " + pending + " " + Unit;
        keep.Content = fresh ? "全部保留" : "保留其余 " + pending + " " + Unit;
        skip.ToolTip = "只保留已选的 " + yes + " " + Unit + "，将本区待选的 " + pending + " " + Unit + "标为略过";
        keep.ToolTip = "除了明确略过的 " + no + " " + Unit + "，本区其余全部保留，最终保留 " + (yes + pending) + " " + Unit;
        skip.IsEnabled = keep.IsEnabled = pending > 0 && !exporting && !busy;
    }

    void UpdateRemainder()
    {
        MediaItem focus = board ? anchor : Current;
        activeGroup = focus == null || busy || filter > 1 ? null : groups.Find(g => g.Contains(focus));
        bool show = activeGroup != null && activeGroup.Count > 1 && (board ? activeGroup.Any(p => p.Mark != 0) : true);
        Show("Remainder", show);
        Show("Hint", board && !show);
        if (!show)
            return;
        Grid.SetRow(Get<StackPanel>("Remainder"), board ? 5 : 4);
        MediaItem latest = activeGroup[0], earliest = activeGroup.Last();
        string label = state.Mode == 2 ? latest.Taken.ToString("yyyy 年 M 月") + " · 整月" : latest.Taken.ToString("M 月 d 日") + "   " + earliest.Taken.ToString("HH:mm") + " – " + latest.Taken.ToString("HH:mm");
        T("Scope").Text = label;
        int yes = activeGroup.Count(p => p.Mark == 1), no = activeGroup.Count(p => p.Mark == 2);
        T("Tally").Text = "共 " + activeGroup.Count + " " + Unit + "    已留 " + yes + "    略过 " + no;
        SetChoices(B("RestSkip"), B("RestKeep"), activeGroup, false);
    }

    void RefreshViewerMarks()
    {
        if (Current == null)
            return;
        int mark = Current.Mark;
        T("Flag").Text = filters[mark + 1];
        T("Flag").Foreground = mark == 1 ? gold : gray;
        Get<Border>("FlagBg").Background = mark == 1 ? accent : panel;
        UpdateButtons();
        BuildStrip();
    }

    void FinishGroup(List<MediaItem> group, int mark)
    {
        if (group == null || busy || exporting || filter > 1 || !groups.Contains(group))
            return;
        var pending = group.Where(p => p.Mark == 0).ToList();
        if (pending.Count == 0)
            return;
        var focus = board ? (group.Contains(anchor) ? anchor : group[0]) : Current;
        Remember(pending);
        history.Peek().Focus = focus;
        foreach (var p in pending)
            p.Mark = mark;
        if (board)
        {
            anchor = focus;
            rangeStart = null;
            if (filter == 1)
            {
                Fill();
                Pump();
            }
            else
                Paint();
        }
        else
            RefreshViewerMarks();
        Save();
        Toast((mark == 1 ? "已保留其余 " : "已略过其余 ") + pending.Count + " " + Unit + "   ·   本区共保留 " + group.Count(p => p.Mark == 1) + " " + Unit + "   ·   Ctrl + Z 撤销");
    }

    Grid GroupBar(List<MediaItem> photos)
    {
        DateTime a = photos.Last().Taken, b = photos[0].Taken;
        string name = state.Mode == 2 ? "本月全部" : a.ToString("M 月 d 日") + "  周" + "日一二三四五六"[(int)a.DayOfWeek];
        if (a == DateTime.MinValue)
            name = "拍摄时间未知";
        else if (state.Mode == 1 || state.Mode == 0 && groups.Count(g => g[0].Taken.Date == a.Date) > 1)
            name = a.ToString("M 月 d 日") + "   " + a.ToString("HH:mm") + (a.ToString("HH:mm") == b.ToString("HH:mm") ? "" : " – " + b.ToString("HH:mm"));
        var bar = new Grid
        {
            Height = 48,
            Margin = new Thickness(5, 0, 5, 0),
            Background = Brushes.Transparent
        };
        var left = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        left.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, FontSize = 15, VerticalAlignment = VerticalAlignment.Center });
        var stats = new TextBlock
        {
            Margin = new Thickness(14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13
        };
        left.Children.Add(stats);
        bar.Children.Add(left);
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var source = groups.Find(g => g.Contains(photos[0]));
        var keep = Choice("全部保留", () => FinishGroup(source, 1), true);
        var skip = Choice("全部略过", () => FinishGroup(source, 2));
        var reset = Choice("重置", () => Bulk(photos, 0));
        reset.ToolTip = "将本区恢复为待选";
        if (filter <= 1)
        {
            if (filter == 0)
                actions.Children.Add(reset);
            actions.Children.Add(skip);
            actions.Children.Add(keep);
        }

        bar.Children.Add(actions);
        redraw.Add(delegate
        {
            int k = photos.Count(x => x.Mark == 1), s = photos.Count(x => x.Mark == 2), n = photos.Count;
            stats.Text = n + " " + Unit + (filter != 0 ? "" : (k + s == 0 ? "   ·   待选" : "   ·   已留 " + k + "   略过 " + s));
            stats.Foreground = k + s == n ? gold : gray;
            SetChoices(skip, keep, source, true);
            reset.IsEnabled = k + s != 0;
        });
        return bar;
    }

    Border MakeTile(MediaItem photo, List<MediaItem> photos)
    {
        var box = new Border
        {
            Width = 192,
            Height = 180,
            Margin = new Thickness(5),
            CornerRadius = new CornerRadius(7),
            Background = ColorOf("#1E2026"),
            BorderThickness = new Thickness(2),
            Cursor = Cursors.Hand,
            ClipToBounds = true
        };
        var grid = new Grid
        {
            ClipToBounds = true
        };
        var picture = new Image
        {
            Stretch = Stretch.Uniform,
            Margin = new Thickness(1, 1, 1, 24)
        };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        if (thumbs.ContainsKey(photo))
            picture.Source = thumbs[photo];
        var caption = new TextBlock
        {
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 3)
        };
        var marker = new Border
        {
            CornerRadius = new CornerRadius(14),
            Height = 25,
            Width = 25,
            Margin = new Thickness(7),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            BorderThickness = new Thickness(1.3)
        };
        var symbol = new TextBlock
        {
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        marker.Child = symbol;
        marker.ToolTip = "点击保留或取消保留";
        var zoom = new Button
        {
            Content = video ? "\uE768" : "\uE71E",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 16,
            Width = 32,
            Height = 32,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(0),
            Margin = new Thickness(5),
            Background = ColorOf("#B01B1D21"),
            Foreground = Brushes.White,
            ToolTip = video ? "播放视频，按 Esc 返回" : "看大图，按 Esc 返回"
        };
        zoom.Click += delegate
        {
            Inspect(photo, photos);
        };
        grid.Children.Add(picture);
        grid.Children.Add(caption);
        grid.Children.Add(marker);
        grid.Children.Add(zoom);
        box.Child = grid;
        var duration = new TextBlock
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 12,
            Foreground = Brushes.White,
            Background = ColorOf("#CB090A0D"),
            Padding = new Thickness(6, 2, 6, 2),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 6, 30),
            Text = ClipText(photo)
        };
        if (video)
        {
            grid.Children.Add(duration);
            if (Clips.FFmpeg == null)
            {
                var fallback = new TextBlock
                {
                    Foreground = gray,
                    FontSize = 13,
                    Text = photo.Name,
                    TextWrapping = TextWrapping.Wrap,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 10, 0),
                    TextAlignment = TextAlignment.Center,
                    IsHitTestVisible = false
                };
                grid.Children.Insert(0, fallback);
            }
        }

        int idx = all.IndexOf(photo);
        Button cut = null;
        if (filter == 0 && state.Mode == 0 && idx > 0 && all[idx - 1].Taken.Date == photo.Taken.Date)
        {
            bool boundary = state.Cuts.Contains(photo.Id);
            cut = new Button
            {
                Content = boundary ? "合并上区" : "从这张分区",
                FontSize = 12,
                Padding = new Thickness(10, 0, 10, 0),
                Height = 28,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 28),
                Foreground = boundary ? gold : Brushes.White,
                Background = ColorOf("#E1202229"),
                Visibility = Visibility.Hidden
            };
            cut.Click += delegate
            {
                ChangeCut(photo, true);
            };
            box.MouseEnter += delegate
            {
                cut.Visibility = Visibility.Visible;
            };
            box.MouseLeave += delegate
            {
                cut.Visibility = Visibility.Hidden;
            };
            grid.Children.Add(cut);
        }

        box.ToolTip = photo.Name + (video ? "\n点击播放，点左上角圆圈保留，右键略过" : "\n单击保留，右键略过，Shift + 单击连续保留");
        box.MouseLeftButtonDown += (s, e) =>
        {
            if (!zoom.IsMouseOver && (cut == null || !cut.IsMouseOver))
            {
                if (video && !marker.IsMouseOver && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
                    Inspect(photo, photos);
                else
                    Toggle(photo, photos, false);
                e.Handled = true;
            }
        };
        box.MouseRightButtonDown += (s, e) =>
        {
            Toggle(photo, photos, true);
            e.Handled = true;
        };
        var tile = new Tile
        {
            Box = box,
            Image = picture,
            Caption = caption,
            Duration = duration
        };
        tiles[photo] = tile;
        redraw.Add(delegate
        {
            bool kept = photo.Mark == 1, passed = photo.Mark == 2;
            box.BorderBrush = kept ? gold : Brushes.Transparent;
            picture.Opacity = passed ? .42 : 1;
            marker.Background = kept ? gold : ColorOf("#9908080B");
            marker.BorderBrush = kept ? gold : Brushes.White;
            symbol.Foreground = kept ? Brushes.Black : Brushes.White;
            symbol.Text = kept ? "\uE73E" : passed ? "\uE711" : "";
            caption.Foreground = kept ? gold : gray;
            caption.Text = bad.Contains(photo) ? (video ? "点击直接播放" : "读取失败 · F5 重试") : photo.Taken.ToString("HH:mm:ss") + (kept ? "   保留" : passed ? "   略过" : "");
        });
        return box;
    }

    void Toggle(MediaItem photo, List<MediaItem> group, bool skip)
    {
        if (!board || exporting)
            return;
        if (!skip && (Keyboard.Modifiers & ModifierKeys.Shift) != 0 && rangeStart != null && group.Contains(rangeStart))
        {
            int x = group.IndexOf(rangeStart), y = group.IndexOf(photo);
            Bulk(group.GetRange(Math.Min(x, y), Math.Abs(x - y) + 1), 1);
            return;
        }

        rangeStart = photo;
        int target = skip ? 2 : 1;
        Bulk(new List<MediaItem> { photo }, photo.Mark == target ? 0 : target);
    }

    void Bulk(List<MediaItem> photos, int action)
    {
        if (!board || exporting || busy)
            return;
        var changes = photos.Where(p => p.Mark != action).ToList();
        if (changes.Count == 0)
            return;
        Remember(changes);
        foreach (var p in changes)
            p.Mark = action;
        anchor = photos[0];
        if (filter != 0)
        {
            Fill();
            Pump();
        }
        else
            Paint();
        Save();
        if (photos.Count > 1)
            Toast((action == 1 ? "已保留 " : action == 2 ? "已略过 " : "已重置 ") + photos.Count + " " + Unit + "   ·   Ctrl + Z 撤销");
    }

    void PumpBoard()
    {
        if (video)
        {
            PumpVideos();
            return;
        }

        if (!board || busy || reading || exporting)
            return;
        MediaItem p = null, detail = null, background = null;
        int limit = Small, upgrade = 0;
        double dpi = Dpi();
        foreach (var pair in tiles)
        {
            var shot = pair.Key;
            var tile = pair.Value;
            if (bad.Contains(shot))
                continue;
            if (!thumbs.ContainsKey(shot) && background == null)
                background = shot;
            if (!tile.Box.IsVisible)
                continue;
            double top = tile.Box.TranslatePoint(new Point(), gallery).Y;
            bool visible = top + tile.Box.ActualHeight > 0 && top < gallery.ViewportHeight;
            if (!thumbs.ContainsKey(shot))
            {
                if (visible && p == null)
                    p = shot;
                continue;
            }

            int longest = Math.Max(shot.W, shot.H);
            double fit = Math.Min(tile.Box.Width / Math.Max(1, shot.W), (tile.Box.Height - 24) / Math.Max(1, shot.H));
            int need = visible ? Math.Min(longest, (int)Math.Ceiling(fit * dpi * longest)) : 0;
            if (need <= Small && tile.Detail > 0)
            {
                tile.Image.Source = thumbs[shot];
                tile.Detail = 0;
            }
            else if (detail == null && need > Small && need > tile.Detail)
            {
                detail = shot;
                upgrade = Math.Min(longest, ((need + 255) / 256) * 256);
            }
        }

        if (p == null && detail != null)
        {
            p = detail;
            limit = upgrade;
        }

        if (p == null)
            p = background;
        if (p == null)
            return;
        reading = true;
        lib.Job(() =>
        {
            BitmapSource src = null;
            try
            {
                src = lib.Decode(p, limit);
            }
            catch
            {
            }

            lib.Post(() =>
            {
                reading = false;
                if (all.Contains(p))
                {
                    if (limit > Small)
                    {
                        if (board && tiles.ContainsKey(p))
                        {
                            tiles[p].Detail = limit;
                            if (src != null)
                                tiles[p].Image.Source = src;
                        }
                    }
                    else if (src != null)
                    {
                        CacheThumb(p, src);
                    }
                    else
                    {
                        bad.Add(p);
                        if (tiles.ContainsKey(p))
                            tiles[p].Caption.Text = "读取失败 · F5 重试";
                        if (!board && p == Current && !ready)
                            Failed();
                    }
                }

                Pump();
            });
        });
    }

    static string ClipText(MediaItem p)
    {
        return p.Seconds > 0 ? Clips.Stamp(p.Seconds) : Math.Max(1, Math.Round(p.Size / 1048576.0)) + " MB";
    }

    void PumpVideos()
    {
        if (choosing || busy || reading || exporting || Clips.Closing || Clips.FFmpeg == null)
            return;
        MediaItem p = null;
        if (board)
        {
            foreach (var pair in tiles)
            {
                if (thumbs.ContainsKey(pair.Key) || bad.Contains(pair.Key))
                    continue;
                if (p == null)
                    p = pair.Key;
                if (!pair.Value.Box.IsVisible)
                    continue;
                double y = pair.Value.Box.TranslatePoint(new Point(), gallery).Y;
                if (y + pair.Value.Box.ActualHeight > 0 && y < gallery.ViewportHeight)
                {
                    p = pair.Key;
                    break;
                }
            }
        }
        else if (ready && Current != null)
        {
            p = cells.Keys.Where(x => !thumbs.ContainsKey(x) && !bad.Contains(x)).OrderBy(x => Math.Abs(view.IndexOf(x) - index)).FirstOrDefault();
        }

        if (p == null)
            return;
        int v = version;
        reading = true;
        lib.Job(() =>
        {
            BitmapSource src = null;
            try
            {
                src = Clips.Cover(p, () => Clips.Closing || v != version);
            }
            catch
            {
            }

            lib.Post(() =>
            {
                reading = false;
                if (all.Contains(p))
                {
                    if (src != null)
                        CacheThumb(p, src);
                    else if (version == v)
                    {
                        bad.Add(p);
                        if (tiles.ContainsKey(p))
                            tiles[p].Caption.Text = "点击直接播放";
                    }
                }

                Pump();
            });
        });
    }

    void CacheThumb(MediaItem p, BitmapSource src)
    {
        if (thumbs.Count >= (video ? 95 : 165))
        {
            foreach (var key in thumbs.Keys.Where(x => !tiles.ContainsKey(x) && !cells.ContainsKey(x)).Take(35).ToList())
                thumbs.Remove(key);
        }

        thumbs[p] = src;
        if (tiles.ContainsKey(p))
        {
            tiles[p].Image.Source = src;
            if (video)
                tiles[p].Duration.Text = ClipText(p);
        }

        if (cells.ContainsKey(p))
            cells[p].Source = src;
    }
}
