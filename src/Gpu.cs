using System;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows;

sealed class VideoSurface : HwndHost
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowEx(int ex, string type, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr module, IntPtr param);
    [DllImport("user32.dll")]
    static extern bool DestroyWindow(IntPtr handle);
    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        return new HandleRef(this, CreateWindowEx(0, "static", "", 0x56000004, 0, 0, 10, 10, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero));
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        DestroyWindow(hwnd.Handle);
    }
}

sealed class NativeMovie : IDisposable
{
    const string Dll = "libmpv-2.dll";
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr LoadLibraryEx(string path, IntPtr reserved, uint flags);
    static IntPtr module;
    public static bool Available()
    {
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "--system-player") >= 0)
            return false;
        if (module != IntPtr.Zero)
            return true;
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (string path in new[]
        {
            Path.Combine(programFiles, "Jellyfin", "Jellyfin Media Player", Dll),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools", Dll)
        }

        )
        {
            if (!File.Exists(path))
                continue;
            // Search for the library's dependencies only in its folder and System32.
            module = LoadLibraryEx(path, IntPtr.Zero, 0x100 | 0x800);
            if (module != IntPtr.Zero)
                return true;
        }

        return false;
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr mpv_create();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern int mpv_initialize(IntPtr h);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern int mpv_set_option_string(IntPtr h, string n, string val);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern void mpv_terminate_destroy(IntPtr h);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern int mpv_command_string(IntPtr h, byte[] cmd);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern int mpv_get_property(IntPtr h, string key, int format, out double val);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern int mpv_get_property(IntPtr h, string key, int format, out int val);
    IntPtr h;
    public NativeMovie(IntPtr handle)
    {
        if (!Available())
            throw new FileNotFoundException("未找到 libmpv 播放组件。");
        if (handle == IntPtr.Zero)
            throw new Exception("无法创建播放窗口");
        h = mpv_create();
        if (h == IntPtr.Zero)
            throw new Exception("播放组件创建失败");
        try
        {
            foreach (string s in new[]
            {
                "config=no",
                "load-scripts=no",
                "ytdl=no",
                "vo=gpu",
                "gpu-context=d3d11",
                "hwdec=auto-safe",
                "keep-open=yes",
                "idle=yes",
                "osd-level=0",
                "mute=yes",
                "audio-display=no",
                "sub-auto=no",
                "audio-file-auto=no",
                "input-default-bindings=no",
                "resume-playback=no",
                "save-position-on-quit=no",
                "video-sync=audio",
                "vd-lavc-threads=6",
                "input-vo-keyboard=no"
            }

            )
            {
                var kv = s.Split('=');
                mpv_set_option_string(h, kv[0], kv[1]);
            }

            if (mpv_set_option_string(h, "wid", handle.ToInt64().ToString()) < 0 || mpv_initialize(h) < 0)
                throw new Exception("播放组件初始化失败");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public bool Cmd(string cmd)
    {
        return h != IntPtr.Zero && mpv_command_string(h, Encoding.UTF8.GetBytes(cmd + "\0")) >= 0;
    }

    public double Number(string name)
    {
        double v;
        return h != IntPtr.Zero && mpv_get_property(h, name, 5, out v) >= 0 && !Double.IsNaN(v) ? v : 0;
    }

    public bool Flag(string name)
    {
        int v;
        return h != IntPtr.Zero && mpv_get_property(h, name, 3, out v) >= 0 && v != 0;
    }

    public void Start(string path)
    {
        if (!Cmd("loadfile \"" + path.Replace('\\', '/') + "\" replace"))
            throw new IOException("无法打开视频文件");
        Cmd("set pause no");
    }

    public void Dispose()
    {
        if (h != IntPtr.Zero)
        {
            mpv_terminate_destroy(h);
            h = IntPtr.Zero;
        }
    }
}
