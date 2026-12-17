using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Text;
using System.Globalization;

sealed class MediaItem
{
    public string Name, Order;
    public DateTime Taken;
    public string Month
    {
        get
        {
            return Taken == DateTime.MinValue ? "未注明" : Taken.ToString("yyyy.MM");
        }
    }

    public long Size;
    public object Item;
    public int W, H, Mark, Seconds;
    public string Id
    {
        get
        {
            return Name + "|" + Size;
        }
    }
}

sealed class Album
{
    public string Path;
    public int Count;
    public bool HasChildren;
}

sealed class Library
{
    readonly Dispatcher ui;
    readonly AutoResetEvent wake = new AutoResetEvent(false);
    readonly object gate = new object ();
    readonly Queue<Action> jobs = new Queue<Action>();
    readonly Dictionary<MediaItem, byte[]> cache = new Dictionary<MediaItem, byte[]>();
    readonly List<MediaItem> recent = new List<MediaItem>();
    readonly Thread t;
    public void Shutdown()
    {
        wake.Set();
        t.Join(2200);
    }

    public bool Video;
    public static string Device = string.Empty;
    public static string Profile(string directory, string device)
    {
        string key;
        using (var hash = System.Security.Cryptography.SHA256.Create())
            key = "device-" + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(device))).Replace("-", "");
        string profile = Path.Combine(directory, key + ".tsv");
        if (File.Exists(profile) || File.Exists(profile + ".mode") || File.Exists(Path.Combine(directory, key + "-video.tsv")))
            return profile;

        // Older installations used an alphanumeric filename derived from the display name.
        string compact = device.Replace(" ", "");
        if (Regex.IsMatch(compact, @"\A[A-Za-z0-9]{1,96}\z"))
        {
            string legacy = Path.Combine(directory, compact + ".tsv");
            if (File.Exists(legacy) || File.Exists(legacy + ".current") || File.Exists(Path.Combine(directory, compact + "-video.tsv")))
                return legacy;
        }
        return profile;
    }

    public static void SelectDevice(string[] args)
    {
        int i = Array.IndexOf(args, "--device");
        if (i >= 0 && i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
        {
            Device = args[i + 1];
            return;
        }

        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
            var names = new List<string>();
            foreach (dynamic item in shell.NameSpace(17).Items())
            {
                string path = item.Path;
                if (path != null && path.IndexOf("6ac27878-a6fa-4155-ba85-f98f491d4f33", StringComparison.OrdinalIgnoreCase) >= 0)
                    names.Add((string)item.Name);
            }

            if (names.Count == 1)
                Device = names[0];
        }
        catch
        {
        }
    }

    object shell, folder;
    public Library(Dispatcher dispatcher)
    {
        ui = dispatcher;
        t = new Thread(Loop);
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    void Loop()
    {
        while (!Clips.Closing)
        {
            Action a = null;
            lock (gate)
            {
                if (jobs.Count > 0)
                    a = jobs.Dequeue();
            }

            if (a != null)
                a();
            else
                wake.WaitOne();
        }
    }

    public void Job(Action a)
    {
        lock (gate)
            jobs.Enqueue(a);
        wake.Set();
    }

    public void Post(Action a)
    {
        if (!ui.HasShutdownStarted)
            ui.BeginInvoke(a);
    }

    // Shell items and their IStreams stay on the library's STA thread.
    static object Child(dynamic f, params string[] names)
    {
        foreach (dynamic obj in f.Items())
        {
            if (names.Contains((string)obj.Name, StringComparer.OrdinalIgnoreCase))
                return obj.GetFolder;
        }

        return null;
    }

    static readonly Regex PictureName = new Regex(@"\.(jpg|jpeg|png|bmp|heic|heif|tiff?|webp|gif)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex VideoName = new Regex(@"\.(mp4|mov|m4v|mkv|avi|webm|3gp)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    bool Accept(string name)
    {
        return !name.StartsWith(".") && (Video ? VideoName : PictureName).IsMatch(name) && Path.GetFileName(name) == name && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    object Disk()
    {
        if (string.IsNullOrEmpty(Device))
            throw new IOException("请连接并解锁一台手机，USB 模式选择「文件传输」。");
        shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
        object phone = null;
        foreach (dynamic node in ((dynamic)shell).NameSpace(17).Items())
        {
            if (!string.Equals((string)node.Name, Device, StringComparison.OrdinalIgnoreCase))
                continue;
            if (phone != null)
                throw new IOException("有多台同名设备，请只连接要筛选的手机。");
            phone = node.GetFolder;
        }

        if (phone == null)
            throw new IOException("未找到目标手机。请连接 USB 数据线，解锁手机并选择「文件传输」。");
        object disk = Child(phone, "Internal shared storage", "内部共享存储空间", "内部存储设备", "内部存储");
        if (disk == null)
            throw new IOException("请解锁手机，允许访问手机数据，并将 USB 用途设为「文件传输」。");
        return disk;
    }

    static object At(object disk, string path)
    {
        object dir = disk;
        foreach (string name in path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
        {
            dir = Child(dir, name);
            if (dir == null)
                throw new IOException("未能找到 " + path + "。请确认手机连接，或点击左上角切换目录。");
        }

        return dir;
    }

    Album InspectFolder(object dir, string path, List<Tuple<string, object>> children)
    {
        var info = new Album
        {
            Path = path
        };
        foreach (dynamic it in ((dynamic)dir).Items())
        {
            string name = it.Name;
            if (name.StartsWith("."))
                continue;
            if (it.IsFolder)
            {
                info.HasChildren = true;
                if (children != null)
                    children.Add(Tuple.Create(name, (object)it));
            }
            else if (Accept(name))
                info.Count++;
        }

        return info;
    }

    public List<Album> Browse(string path, Func<bool> stale)
    {
        var disk = Disk();
        var list = new List<Album>();
        foreach (var parent in path == null ? new[]
        {
            "DCIM",
            "Pictures"
        }

        : new[]
        {
            path
        }

        )
        {
            if (stale())
                break;
            var children = new List<Tuple<string, object>>();
            object dir;
            if (path == null)
            {
                dir = Child(disk, parent);
                if (dir == null)
                    continue;
            }
            else
                dir = At(disk, parent);
            var current = InspectFolder(dir, parent, children);
            if (current.Count > 0)
            {
                current.HasChildren = false;
                list.Add(current);
            }

            foreach (var child in children)
            {
                if (stale())
                    break;
                string key = parent == "" ? child.Item1 : parent + "/" + child.Item1;
                try
                {
                    Album a = InspectFolder(((dynamic)child.Item2).GetFolder, key, null);
                    if (a.Count > 0 || path != null && a.HasChildren)
                        list.Add(a);
                }
                catch
                {
                    if (path != null)
                        list.Add(new Album { Path = key, HasChildren = true });
                }
            }
        }

        return list.OrderByDescending(x => x.Count).ThenBy(x => x.Path).ToList();
    }

    public List<MediaItem> Scan(string path = "DCIM/Camera")
    {
        recent.Clear();
        cache.Clear();
        folder = At(Disk(), path);
        List<MediaItem> photos = new List<MediaItem>();
        foreach (dynamic item in ((dynamic)folder).Items())
        {
            string name = item.Name;
            if (!Accept(name) || item.IsFolder)
                continue;
            long size = Convert.ToInt64(item.ExtendedProperty("System.Size"));
            string order = Regex.Replace(Regex.Match(name, @"20\d{2}[-_]?\d{2}[-_]?\d{2}[_ -]?\d{2}[-_]?\d{2}[-_]?\d{2}").Value, @"\D", "");
            DateTime taken;
            if (!DateTime.TryParseExact(order, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out taken))
            {
                try
                {
                    taken = Convert.ToDateTime(item.ExtendedProperty("System.DateModified"));
                }
                catch
                {
                }

                order = taken.ToString("yyyyMMddHHmmss");
            }

            photos.Add(new MediaItem { Name = name, Size = size, Order = order, Taken = taken, Item = (object)item });
        }

        if (photos.Count == 0)
            throw new IOException("此目录没有可读取的" + (Video ? "视频" : "照片") + "。请确认手机解锁，或点击左上角切换目录。");
        return photos.OrderByDescending(p => p.Order, StringComparer.Ordinal).ThenByDescending(p => p.Name, StringComparer.Ordinal).ToList();
    }

    byte[] Fetch(MediaItem p)
    {
        byte[] b;
        if (!cache.TryGetValue(p, out b))
        {
            using (var stream = new MemoryStream(p.Size > 0 && p.Size < 100000000 ? (int)p.Size : 0))
            {
                PhoneStream.Read(p.Item, stream);
                if (stream.Length == 0 || (p.Size > 0 && stream.Length != p.Size))
                    throw new IOException("未能读取完整原片");
                b = stream.Length == stream.Capacity ? stream.GetBuffer() : stream.ToArray();
            }

            cache[p] = b;
        }

        recent.Remove(p);
        recent.Add(p);
        while (recent.Count > 1 && (recent.Count > 21 || cache.Values.Sum(x => (long)x.Length) > 120000000))
        {
            cache.Remove(recent[0]);
            recent.RemoveAt(0);
        }

        return b;
    }

    public BitmapSource Decode(MediaItem p, int limit)
    {
        using (MemoryStream input = new MemoryStream(Fetch(p), false))
        {
            var frame = BitmapFrame.Create(input, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            int w = frame.PixelWidth, h = frame.PixelHeight, orientation = 1;
            try
            {
                BitmapMetadata meta = frame.Metadata as BitmapMetadata;
                if (meta != null)
                    orientation = Convert.ToInt32(meta.GetQuery("/app1/ifd/{ushort=274}") ?? meta.GetQuery("/ifd/{ushort=274}") ?? 1);
            }
            catch
            {
            }

            p.W = orientation >= 5 ? h : w;
            p.H = orientation >= 5 ? w : h;
            input.Position = 0;
            BitmapImage pic = new BitmapImage();
            pic.BeginInit();
            pic.StreamSource = input;
            pic.CacheOption = BitmapCacheOption.OnLoad;
            pic.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (limit > 0 && Math.Max(w, h) > limit)
            {
                if (w >= h)
                    pic.DecodePixelWidth = limit;
                else
                    pic.DecodePixelHeight = limit;
            }

            pic.EndInit();
            pic.Freeze();
            if (limit > 0 && limit <= 512)
            {
                var pixels = new WriteableBitmap(pic);
                pixels.Freeze();
                return Rotate(pixels, orientation);
            }

            return Rotate(pic, orientation);
        }
    }

    static BitmapSource Rotate(BitmapSource pic, int orientation)
    {
        if (orientation <= 1 || orientation > 8)
            return pic;
        Matrix m = Matrix.Identity;
        if (orientation == 2 || orientation == 5 || orientation == 7)
            m.Scale(-1, 1);
        if (orientation == 4)
            m.Scale(1, -1);
        if (orientation == 3)
            m.Rotate(180);
        if (orientation == 6 || orientation == 7)
            m.Rotate(90);
        if (orientation == 5 || orientation == 8)
            m.Rotate(270);
        var result = new TransformedBitmap(pic, new MatrixTransform(m));
        result.Freeze();
        return result;
    }

    public static string CopyOriginal(MediaItem p, string dir)
    {
        string tmp = Path.Combine(dir, "." + Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            using (FileStream output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                PhoneStream.Read(p.Item, output);
                if (output.Length == 0 || (p.Size > 0 && output.Length != p.Size))
                    throw new IOException("文件大小不符");
            }

            string path = Path.Combine(dir, p.Name);
            for (int n = 2; File.Exists(path) || Directory.Exists(path); n++)
                path = Path.Combine(dir, Path.GetFileNameWithoutExtension(p.Name) + " (" + n + ")" + Path.GetExtension(p.Name));
            File.Move(tmp, path);
            return path;
        }
        finally
        {
            if (File.Exists(tmp))
                File.Delete(tmp);
        }
    }
}

sealed class Picks
{
    readonly string file;
    public readonly HashSet<string> Cuts = new HashSet<string>();
    readonly Dictionary<string, int> marks = new Dictionary<string, int>();
    public string Last = "";
    public int Filter, Mode, Columns;
    public bool Failed;
    public Picks(string path, bool video = false)
    {
        Mode = video ? 2 : 0;
        file = path;
        try
        {
            if (!File.Exists(file))
                return;
            foreach (string line in File.ReadAllLines(file, Encoding.UTF8))
            {
                string[] pair = line.Split('\t');
                if (pair.Length != 2)
                    continue;
                if (pair[0] == "last")
                    Last = pair[1];
                else if (pair[0] == "cols")
                {
                    int n;
                    if (int.TryParse(pair[1], out n) && n >= 1 && n <= 100)
                        Columns = n;
                }
                else if (pair[0] == "cut")
                    Cuts.Add(pair[1]);
                else if (pair[0] == "mode" && "012".Contains(pair[1]) && pair[1].Length == 1)
                    Mode = int.Parse(pair[1]);
                else if (pair[0] == "filter" && "0123".Contains(pair[1]) && pair[1].Length == 1)
                    Filter = int.Parse(pair[1]);
                else if (pair[0] == "1" || pair[0] == "2")
                    marks[pair[1]] = int.Parse(pair[0]);
            }
        }
        catch
        {
            Failed = true;
        }
    }

    public void Apply(List<MediaItem> photos)
    {
        foreach (var p in photos)
            marks.TryGetValue(p.Id, out p.Mark);
    }

    public bool Save(List<MediaItem> photos, MediaItem current, int filter)
    {
        if (Failed)
            return false;
        try
        {
            if (current != null)
                Last = current.Id;
            Filter = filter;
            foreach (var p in photos)
                if (p.Mark == 0)
                    marks.Remove(p.Id);
                else
                    marks[p.Id] = p.Mark;
            var rows = new List<string>
            {
                "last\t" + Last,
                "filter\t" + Filter,
                "mode\t" + Mode,
                "cols\t" + Columns
            };
            foreach (string cut in Cuts)
                rows.Add("cut\t" + cut);
            foreach (var pair in marks)
                rows.Add(pair.Value + "\t" + pair.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllLines(file + ".new", rows, Encoding.UTF8);
            if (File.Exists(file))
                File.Replace(file + ".new", file, null);
            else
                File.Move(file + ".new", file);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
