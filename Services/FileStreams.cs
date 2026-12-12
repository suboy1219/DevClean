using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DevClean.Services;

internal static class FileStreams
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StreamData
    {
        public long Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)] public string Name;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstStreamW(string path, int level, out StreamData data, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool FindNextStreamW(IntPtr handle, out StreamData data);
    [DllImport("kernel32.dll")] private static extern bool FindClose(IntPtr handle);

    public static IReadOnlyList<string> NamedStreams(string path)
    {
        var streams = new List<string>();
        IntPtr handle = FindFirstStreamW(path, 0, out var data, 0);
        if (handle == new IntPtr(-1))
        {
            int error = Marshal.GetLastWin32Error();
            if (error == 38) return streams; // No streams on an empty directory.
            throw new Win32Exception(error);
        }
        try
        {
            do { if (data.Name != "::$DATA") streams.Add(data.Name); }
            while (FindNextStreamW(handle, out data));
            int error = Marshal.GetLastWin32Error();
            if (error != 38) throw new Win32Exception(error);
        }
        finally { FindClose(handle); }
        return streams;
    }
}
