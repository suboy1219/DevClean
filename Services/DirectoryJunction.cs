using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DevClean.Services;

internal static class DirectoryJunction
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint control, byte[] input,
        int inputLength, IntPtr output, int outputLength, out int returned, IntPtr overlapped);

    public static void Create(string link, string target)
    {
        if (Directory.Exists(link) || File.Exists(link)) throw new IOException("原路径已存在，不能建立兼容链接。");
        Directory.CreateDirectory(link);
        try
        {
            byte[] substitute = Encoding.Unicode.GetBytes(@"\??\" + Path.GetFullPath(target).TrimEnd('\\'));
            byte[] print = Encoding.Unicode.GetBytes(Path.GetFullPath(target).TrimEnd('\\'));
            byte[] buffer = new byte[20 + substitute.Length + print.Length];
            BitConverter.GetBytes(0xA0000003u).CopyTo(buffer, 0);
            BitConverter.GetBytes((ushort)(buffer.Length - 8)).CopyTo(buffer, 4);
            BitConverter.GetBytes((ushort)substitute.Length).CopyTo(buffer, 10);
            BitConverter.GetBytes((ushort)(substitute.Length + 2)).CopyTo(buffer, 12);
            BitConverter.GetBytes((ushort)print.Length).CopyTo(buffer, 14);
            substitute.CopyTo(buffer, 16);
            print.CopyTo(buffer, 18 + substitute.Length);
            using var handle = CreateFileW(link, 0x40000000, 0, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
            if (handle.IsInvalid || !DeviceIoControl(handle, 0x000900A4, buffer, buffer.Length,
                    IntPtr.Zero, 0, out _, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        catch
        {
            Directory.Delete(link, false);
            throw;
        }
    }

    public static bool PointsTo(string link, string target)
    {
        var info = new DirectoryInfo(link);
        return info.Exists && info.LinkTarget is not null &&
               string.Equals(info.ResolveLinkTarget(true)?.FullName.TrimEnd('\\'),
                   Path.GetFullPath(target).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }
}
