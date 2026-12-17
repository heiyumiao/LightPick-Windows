using System;
using System.IO;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using System.Threading;
using System.Linq;
using System.Runtime.InteropServices;

static class Clips
{
    static readonly string dir = Path.Combine(Path.GetTempPath(), "LightPickMovie_" + Guid.NewGuid().ToString("N"));
    public static volatile bool Closing;
    static string FindFfmpeg()
    {
        string tool = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools", "ffmpeg.exe");
        if (File.Exists(tool))
            return tool;
        string links = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Links");
        foreach (string folder in new[]
        {
            links
        }.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')))
        {
            try
            {
                string path = folder.Trim().Trim('"');
                if (path.Length < 3 || path[1] != ':' || path[2] != '\\')
                    continue;
                string candidate = Path.Combine(path, "ffmpeg.exe");
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (ArgumentException)
            {
            }
        }

        return null;
    }

    public static readonly string FFmpeg = FindFfmpeg();
    public static string TempFile()
    {
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, Guid.NewGuid().ToString("N") + ".mp4");
    }

    public static void Drop(string file)
    {
        try
        {
            if (file != null && Path.GetDirectoryName(file) == dir)
                File.Delete(file);
        }
        catch
        {
        }
    }

    public static void Cleanup()
    {
        try
        {
            if (!Directory.Exists(dir))
                return;
            foreach (string file in Directory.GetFiles(dir, "*.mp4"))
                Drop(file);
            Directory.Delete(dir, false);
        }
        catch
        {
        }
    }

    public static string Stamp(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");
    }

    [DllImport("kernel32.dll")]
    static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, IntPtr input, uint ilen, IntPtr output, uint olen, out uint bytes, IntPtr ov);
    public static void Transfer(MediaItem p, string path, bool partial, Func<long, bool> progress)
    {
        // For cover art, a sparse file with the header and tail usually contains
        // the first keyframe and the MP4 index. Cover retries with the full clip.
        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 262144))
        {
            if (partial && p.Size > 6000000)
            {
                uint n;
                DeviceIoControl(output.SafeFileHandle, 0x900c4, IntPtr.Zero, 0, IntPtr.Zero, 0, out n, IntPtr.Zero);
            }

            PhoneStream.Read(p.Item, output, partial ? 1572864 : 0, p.Size, progress);
            if (output.Length < 1 || output.Length != p.Size)
                throw new IOException("视频读取不完整，请检查 USB 连接");
        }
    }

    public static BitmapSource Cover(MediaItem p, Func<bool> canceled)
    {
        if (FFmpeg == null)
            return null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            string tmp = TempFile();
            try
            {
                if (canceled())
                    throw new OperationCanceledException();
                Transfer(p, tmp, attempt == 0, n => !canceled());
                if (canceled())
                    throw new OperationCanceledException();
                var info = new ProcessStartInfo(FFmpeg, "-hide_banner -nostdin -threads 3 -protocol_whitelist file -i \"" + tmp + "\" -map 0:v:0 -an -frames:v 1 -vf \"scale=768:768:force_original_aspect_ratio=decrease\" -c:v mjpeg -q:v 4 -f image2pipe pipe:1");
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.RedirectStandardOutput = true;
                info.RedirectStandardError = true;
                using (var proc = Process.Start(info))
                using (var mem = new MemoryStream())
                {
                    var log = proc.StandardError.ReadToEndAsync();
                    var copy = proc.StandardOutput.BaseStream.CopyToAsync(mem);
                    if (!proc.WaitForExit(12000))
                    {
                        try
                        {
                            proc.Kill();
                        }
                        catch
                        {
                        }

                        throw new IOException("封面生成超时");
                    }

                    copy.Wait();
                    var duration = Regex.Match(log.Result, @"Duration: (\d+):(\d+):(\d+)");
                    if (duration.Success)
                        p.Seconds = int.Parse(duration.Groups[1].Value) * 3600 + int.Parse(duration.Groups[2].Value) * 60 + int.Parse(duration.Groups[3].Value);
                    if (mem.Length < 1)
                        throw new IOException("无法生成封面");
                    mem.Position = 0;
                    BitmapImage image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = mem;
                    image.EndInit();
                    image.Freeze();
                    p.W = image.PixelWidth;
                    p.H = image.PixelHeight;
                    return image;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                if (attempt == 1 || Closing)
                    throw;
            }
            finally
            {
                Drop(tmp);
            }
        }

        return null;
    }
}
