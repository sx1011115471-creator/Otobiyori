// BY @YUZUCREATION
using System.Windows;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Otobiyori;

internal sealed class PlaybackTray : IDisposable
{
    private readonly MainWindow _window;
    private readonly Drawing.Icon _icon;
    private readonly NativeTrayMenu _menu = new();
    private readonly Forms.NotifyIcon _notification;

    internal PlaybackTray(MainWindow window)
    {
        _window = window;
        var uri = new Uri("Assets/Brand/Otobiyori.ico", UriKind.Relative);
        using var resource = Application.GetResourceStream(uri).Stream;
        _icon = new Drawing.Icon(resource, Forms.SystemInformation.SmallIconSize);

        _notification = new Forms.NotifyIcon
        {
            Icon = _icon,
            Text = Tooltip(window.Title),
            Visible = true,
        };
        _notification.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) window.RevealFromDesktop();
            else if (e.Button == Forms.MouseButtons.Right) OpenMenu();
        };
        _window.PlaybackStatusChanged += UpdateStatus;
    }

    private void OpenMenu()
    {
        var command = _menu.Show(_window.CanSkipTrackFromTray(-1), _window.CanTogglePlaybackFromTray,
            _window.CanSkipTrackFromTray(1), _window.IsPlayingFromTray);
        switch (command)
        {
            case TrayCommand.Open: _window.RevealFromDesktop(); break;
            case TrayCommand.Previous: _window.SkipTrackFromTray(-1); break;
            case TrayCommand.Toggle: _window.TogglePlaybackFromTray(); break;
            case TrayCommand.Next: _window.SkipTrackFromTray(1); break;
            case TrayCommand.Exit: _window.RequestExit(); break;
        }
    }

    private void UpdateStatus(string status) => _notification.Text = Tooltip(status);

    private static string Tooltip(string status)
    {
        const int limit = 127;
        if (status.Length <= limit) return status;
        var end = char.IsHighSurrogate(status[limit - 2]) ? limit - 2 : limit - 1;
        return status[..end] + "…";
    }

    public void Dispose()
    {
        _window.PlaybackStatusChanged -= UpdateStatus;
        _notification.Visible = false;
        _notification.Dispose();
        _menu.Dispose();
        _icon.Dispose();
    }
}
