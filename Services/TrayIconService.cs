using System.Drawing;
using System.Windows.Forms;

namespace DevClean.Services;

internal sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly Icon _icon;
    private bool _disposed;

    public TrayIconService(Action open, Action exit)
    {
        _icon = LoadIcon();

        _menu = new ContextMenuStrip
        {
            ShowImageMargin = false
        };
        _menu.Items.Add("打开 DevClean", null, (_, _) => open());
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("退出", null, (_, _) => exit());

        _notifyIcon = new NotifyIcon
        {
            Icon = _icon,
            Text = "DevClean · 开发者磁盘清理器",
            ContextMenuStrip = _menu,
            Visible = false
        };
        _notifyIcon.DoubleClick += (_, _) => open();
    }

    public void Show()
    {
        if (!_disposed)
        {
            _notifyIcon.Visible = true;
        }
    }

    public void Hide()
    {
        if (!_disposed)
        {
            _notifyIcon.Visible = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _icon.Dispose();
    }

    private static Icon LoadIcon()
    {
        try
        {
            string? processPath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(processPath))
            {
                Icon? extracted = Icon.ExtractAssociatedIcon(processPath);
                if (extracted is not null)
                {
                    return extracted;
                }
            }
        }
        catch (Exception)
        {
            // Fall back to the system icon if the executable icon cannot be read.
        }

        return (Icon)SystemIcons.Application.Clone();
    }
}
