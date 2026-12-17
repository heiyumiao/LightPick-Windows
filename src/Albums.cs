using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

partial class Picker
{
    const string Camera = "DCIM/Camera";
    string defaultFile, album = Camera, folderPath;
    bool choosing, showAlbumsOnce;
    volatile int browseID;
    readonly Dictionary<string, List<Album>> directories = new Dictionary<string, List<Album>>();
    static string Label(string path)
    {
        switch (path)
        {
            case "DCIM/Camera":
                return "相机";
            case "DCIM/Screenshots":
                return "截图";
            case "DCIM/WeixinWork":
                return "企业微信";
            case "Pictures/WeChat":
                return "微信";
            case "Pictures/WeiXin":
                return "微信 (WeiXin)";
            case "Pictures":
                return "图片";
            case "":
                return "内部存储";
            default:
                return path.Substring(path.LastIndexOf('/') + 1);
        }
    }

    string DataFile(string path)
    {
        if (path == Camera)
            return defaultFile;
        using (var hash = SHA256.Create())
        {
            string token = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(path))).Replace("-", "");
            return defaultFile + "." + token + ".tsv";
        }
    }

    bool video;
    string photoFile;
    string Unit
    {
        get
        {
            return video ? "个" : "张";
        }
    }

    string Kind
    {
        get
        {
            return video ? "视频" : "照片";
        }
    }

    string LastFolder()
    {
        try
        {
            if (File.Exists(defaultFile + ".current"))
                return File.ReadAllText(defaultFile + ".current", Encoding.UTF8);
        }
        catch
        {
        }

        return Camera;
    }

    void SetupAlbums(string file)
    {
        photoFile = file;
        video = Environment.GetCommandLineArgs().Contains("--video");
        try
        {
            if (!video && !Environment.GetCommandLineArgs().Contains("--photos") && File.Exists(file + ".mode"))
                video = File.ReadAllText(file + ".mode") == "video";
        }
        catch
        {
        }

        SelectMode(video);
        On("Photos", () => SwitchMode(false));
        On("Videos", () => SwitchMode(true));
        On("Albums", () => Browse(null, false));
        On("Popular", () => Browse(null, false));
        On("BrowsePhone", () => Browse("", false));
        On("GoUp", () =>
        {
            int slash = folderPath.LastIndexOf('/');
            Browse(slash < 0 ? "" : folderPath.Substring(0, slash), false);
        });
        On("AlbumClose", CloseChooser);
        On("Rescan", () => Browse(folderPath, true));
    }

    void SelectMode(bool movie)
    {
        video = movie;
        defaultFile = video ? Path.ChangeExtension(photoFile, null) + "-video.tsv" : photoFile;
        SetSource(LastFolder());
        B("Videos").Foreground = video ? gold : gray;
        B("Photos").Foreground = video ? gray : gold;
        B("Videos").Background = video ? accent : Brushes.Transparent;
        B("Photos").Background = video ? Brushes.Transparent : accent;
        T("ExportText").Text = video ? "导出保留视频" : "导出保留原片";
        B("Export").ToolTip = "将本目录保留的" + Kind + "复制到电脑";
        T("KeepKey").Text = video ? "Enter" : "空格";
        T("PhoneLabel").Text = "手机  /  " + Kind;
        Show("ZoomTools", !video);
        Show("Picture", !video);
    }

    void SwitchMode(bool movie)
    {
        if (movie == video || busy || exporting || choosing)
            return;
        ConnectTo(null, movie);
    }

    void SetSource(string path)
    {
        album = path;
        state = new Picks(DataFile(path), video);
        state.Filter = 0;
        T("AlbumLabel").Text = Label(path) + " · 切换目录";
        B("Albums").ToolTip = "手机  /  " + (path.Length == 0 ? "内部存储" : path.Replace("/", "  /  ")) + "\n切换目录   Ctrl + O";
        win.Title = "轻选  ·  " + Label(path) + "  ·  " + Kind;
    }

    void RememberAlbum()
    {
        try
        {
            string file = defaultFile + ".current";
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(photoFile + ".mode", video ? "video" : "photo", Encoding.UTF8);
            File.WriteAllText(file + ".new", album, Encoding.UTF8);
            if (File.Exists(file))
                File.Replace(file + ".new", file, null);
            else
                File.Move(file + ".new", file);
        }
        catch
        {
            Toast("无法记住上次目录，下次可从目录列表中打开");
        }
    }

    void CloseChooser()
    {
        browseID++;
        choosing = false;
        Show("AlbumPanel", false);
        if (video && ready && !board)
            screen.Visibility = Visibility.Visible;
        Pump();
    }

    void SelectAlbum(string path)
    {
        if (busy || exporting)
            return;
        CloseChooser();
        if (path != album || all.Count == 0)
            ConnectTo(path);
    }

    void Browse(string path, bool refresh)
    {
        if (busy || exporting)
            return;
        if (video && !board)
        {
            if (playing)
                TogglePlay();
            screen.Visibility = Visibility.Hidden;
        }

        choosing = true;
        folderPath = path;
        int request = ++browseID;
        if (refresh)
            directories.Clear();
        Show("AlbumPanel", true);
        bool quick = path == null;
        B("Popular").Background = quick ? accent : Brushes.Transparent;
        B("Popular").Foreground = quick ? gold : gray;
        B("BrowsePhone").Background = !quick ? accent : Brushes.Transparent;
        B("BrowsePhone").Foreground = !quick ? gold : gray;
        Show("Trail", !quick);
        B("GoUp").IsEnabled = !String.IsNullOrEmpty(path);
        T("FolderPath").Text = "内部存储" + (String.IsNullOrEmpty(path) ? "" : "  /  " + path.Replace("/", "  /  "));
        T("FolderPath").ToolTip = T("FolderPath").Text;
        Get<StackPanel>("AlbumRows").Children.Clear();
        Get<ScrollViewer>("AlbumScroll").ScrollToTop();
        T("AlbumMessage").Text = "正在读取手机目录…";
        string key = path == null ? "*" : "/" + path;
        if (directories.ContainsKey(key))
        {
            DrawAlbums(directories[key]);
            return;
        }

        lib.Job(() =>
        {
            try
            {
                var result = lib.Browse(path, () => browseID != request);
                lib.Post(() =>
                {
                    if (browseID != request)
                        return;
                    directories[key] = result;
                    DrawAlbums(result);
                });
            }
            catch (Exception ex)
            {
                string error = ex is IOException ? ex.Message : "读取失败。请解锁手机并选择「文件传输」，然后刷新列表。";
                lib.Post(() =>
                {
                    if (browseID == request)
                        T("AlbumMessage").Text = error;
                });
            }
        });
    }

    void DrawAlbums(List<Album> items)
    {
        var rows = Get<StackPanel>("AlbumRows");
        T("AlbumMessage").Text = items.Count == 0 ? "这里没有找到可用的" + Kind + "目录。\n请尝试浏览其他目录，或解锁手机后刷新列表。" : "";
        T("AlbumMessage").IsHitTestVisible = false;
        foreach (var entry in items)
        {
            string path = entry.Path;
            bool selected = path == album && all.Count > 0;
            var grid = new Grid
            {
                Height = 62
            };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal
            };
            row.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M1,4 Q1,2 3,2 H9 L12,5 H21 Q23,5 23,7 V17 Q23,19 21,19 H3 Q1,19 1,17 Z M1,8 H23"), Stroke = selected ? gold : gray, StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center });
            var title = new StackPanel
            {
                Width = 323,
                Margin = new Thickness(14, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            title.Children.Add(new TextBlock { Text = Label(path) + (selected ? "    ·    当前目录" : ""), Foreground = selected ? gold : Brushes.White, FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            title.Children.Add(new TextBlock { Text = String.IsNullOrEmpty(path) ? "手机" : path.Replace("/", " / "), FontSize = 12, Foreground = gray, TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(title);
            row.Children.Add(new TextBlock { Text = entry.Count > 0 ? entry.Count + " " + Unit : "查看子目录", Width = 95, Foreground = selected ? gold : gray, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
            var open = new Button
            {
                Height = 56,
                Content = row,
                Background = selected ? accent : panel,
                ToolTip = path,
                Padding = new Thickness(0)
            };
            open.Click += delegate
            {
                if (entry.Count > 0)
                    SelectAlbum(path);
                else
                    Browse(path, false);
            };
            grid.Children.Add(open);
            if (entry.HasChildren && entry.Count > 0)
            {
                var sub = new Button
                {
                    Content = "子目录  ›",
                    Height = 56,
                    Width = 100,
                    Background = panel,
                    Margin = new Thickness(6, 0, 0, 0)
                };
                sub.Click += delegate
                {
                    Browse(path, false);
                };
                Grid.SetColumn(sub, 1);
                grid.Children.Add(sub);
            }

            rows.Children.Add(grid);
        }
    }
}
