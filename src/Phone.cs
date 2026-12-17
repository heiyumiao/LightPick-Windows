using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

static class PhoneStream
{
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    interface IShellItem
    {
        void BindToHandler(IntPtr ctx, ref Guid handler, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IStream stream);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object obj, out IntPtr pidl);
    [DllImport("shell32.dll", PreserveSig = false)]
    static extern void SHCreateItemFromIDList(IntPtr pidl, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);
    public static void Read(object source, Stream target, long previewBytes = 0, long length = 0, Func<long, bool> onRead = null)
    {
        Guid shell = typeof(IShellItem).GUID, stream = typeof(IStream).GUID, handler = new Guid("1CEBB3AB-7C10-499A-A417-92CA16C4CB83");
        IShellItem item = null;
        IStream input = null;
        IntPtr count = Marshal.AllocHGlobal(4);
        try
        {
            IntPtr pidl;
            SHGetIDListFromObject(source, out pidl);
            try
            {
                SHCreateItemFromIDList(pidl, ref shell, out item);
            }
            finally
            {
                Marshal.FreeCoTaskMem(pidl);
            }

            item.BindToHandler(IntPtr.Zero, ref handler, ref stream, out input);
            byte[] block = new byte[262144];
            bool jumped = false;
            while (true)
            {
                Marshal.WriteInt32(count, 0);
                input.Read(block, block.Length, count);
                int n = Marshal.ReadInt32(count);
                if (n == 0)
                    break;
                target.Write(block, 0, n);
                if (onRead != null && !onRead(target.Position))
                    throw new OperationCanceledException();
                if (!jumped && previewBytes > 0 && target.Position >= previewBytes && length > target.Position + 3145728)
                {
                    long tail = length - 3145728;
                    input.Seek(tail, 0, IntPtr.Zero);
                    target.Position = tail;
                    jumped = true;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(count);
            if (input != null)
                Marshal.ReleaseComObject(input);
            if (item != null)
                Marshal.ReleaseComObject(item);
        }
    }
}
