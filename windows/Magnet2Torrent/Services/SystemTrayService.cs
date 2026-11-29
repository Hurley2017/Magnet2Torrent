using System;
using System.IO;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Magnet2Torrent.Services;

public sealed class SystemTrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ToolStripMenuItem _pauseItem;
    private readonly Drawing.Icon? _ownedIcon;

    public event Action? RestoreRequested;
    public event Action? PauseAllRequested;
    public event Action? ExitRequested;

    public SystemTrayService()
    {
        var menu = new WinForms.ContextMenuStrip();
        var openItem = new WinForms.ToolStripMenuItem("Open Magnet2Torrent");
        openItem.Click += (_, _) => RestoreRequested?.Invoke();

        _pauseItem = new WinForms.ToolStripMenuItem("Pause Active Downloads");
        _pauseItem.Click += (_, _) => PauseAllRequested?.Invoke();

        var exitItem = new WinForms.ToolStripMenuItem("Exit Completely");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        menu.Items.Add(openItem);
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _ownedIcon = LoadTrayIcon();
        _notifyIcon = new WinForms.NotifyIcon
        {
            Text = "Magnet2Torrent",
            Icon = _ownedIcon ?? Drawing.SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = false
        };
        _notifyIcon.DoubleClick += (_, _) => RestoreRequested?.Invoke();
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
                RestoreRequested?.Invoke();
        };
    }

    private static Drawing.Icon? LoadTrayIcon()
    {
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "icon.ico");
            if (File.Exists(iconPath))
                return new Drawing.Icon(iconPath);

            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                return Drawing.Icon.ExtractAssociatedIcon(exePath);
        }
        catch
        {
            // Fall back to system icon
        }
        return null;
    }

    public void ShowInTray(int activeDownloadsCount, bool showBalloon = true)
    {
        var tip = activeDownloadsCount == 1
            ? "Magnet2Torrent — Downloading 1 torrent in background"
            : $"Magnet2Torrent — Downloading {activeDownloadsCount} torrents in background";
        _notifyIcon.Text = tip.Length > 63 ? tip[..63] : tip;
        _pauseItem.Enabled = activeDownloadsCount > 0;
        _notifyIcon.Visible = true;

        if (showBalloon)
        {
            _notifyIcon.ShowBalloonTip(
                2500,
                "Magnet2Torrent still running",
                $"{activeDownloadsCount} download(s) continuing in the background. Click the tray icon to reopen.",
                WinForms.ToolTipIcon.Info);
        }
    }

    public void UpdateDownloadCount(int activeDownloadsCount)
    {
        if (!_notifyIcon.Visible) return;
        var tip = activeDownloadsCount > 0
            ? $"Magnet2Torrent — {activeDownloadsCount} active download(s)"
            : "Magnet2Torrent — Downloads complete";
        _notifyIcon.Text = tip.Length > 63 ? tip[..63] : tip;
        _pauseItem.Enabled = activeDownloadsCount > 0;
    }

    public void HideTrayIcon()
    {
        _notifyIcon.Visible = false;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _ownedIcon?.Dispose();
    }
}
