using System.Drawing;
using Forms = System.Windows.Forms;

namespace VolumeLeveler.Services;

/// <summary>
/// Notification-area icon. The Volume Leveler mark is rendered at the taskbar's DPI in white or black to match the
/// taskbar theme, with an accent dot while leveling is on (faded, with an amber pause badge, while paused). The menu
/// is a themed WPF context
/// menu owned by the app. WinForms re-adds the icon after Explorer restarts. Create and use on the UI thread.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private Icon? _icon;
    private IntPtr _iconHandle;
    private bool _lightTaskbar;
    private bool _leveling = true;
    private Action? _balloonAction;
    private bool _disposed;

    public TrayIcon(bool lightTaskbar)
    {
        _lightTaskbar = lightTaskbar;
        _notifyIcon = new Forms.NotifyIcon { Text = "Volume Leveler" };
        _notifyIcon.MouseUp += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) LeftClick?.Invoke(this, EventArgs.Empty);
            else if (e.Button == Forms.MouseButtons.Right) RightClick?.Invoke(this, EventArgs.Empty);
            else if (e.Button == Forms.MouseButtons.Middle) MiddleClick?.Invoke(this, EventArgs.Empty);
        };
        _notifyIcon.BalloonTipClicked += (_, _) => TakeBalloonAction()?.Invoke();
        _notifyIcon.BalloonTipClosed += (_, _) => TakeBalloonAction();
        Render();
    }

    public event EventHandler? LeftClick;

    public event EventHandler? RightClick;

    /// <summary>Middle click: pause or resume leveling.</summary>
    public event EventHandler? MiddleClick;

    public void Show() => _notifyIcon.Visible = true;

    public void SetTooltip(string text)
    {
        if (_disposed) return;
        _notifyIcon.Text = text.Length > 127 ? text[..127] : text; // shell limit: 128 chars with the terminator
    }

    public void SetState(bool lightTaskbar, bool leveling)
    {
        if (_disposed || (lightTaskbar == _lightTaskbar && leveling == _leveling)) return;
        _lightTaskbar = lightTaskbar;
        _leveling = leveling;
        Render();
    }

    /// <summary>DPI or resolution changed: draw the bitmap again at the new size.</summary>
    public void Rerender()
    {
        if (!_disposed) Render();
    }

    /// <param name="onClick">Runs when the user clicks the notification (not when it times out or is closed).</param>
    public void ShowBalloon(string title, string text, Action? onClick = null)
    {
        if (_disposed) return;
        _balloonAction = onClick;
        _notifyIcon.ShowBalloonTip(5000, title, text.Length > 255 ? text[..254] + "…" : text, Forms.ToolTipIcon.None);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon?.Dispose();
        if (_iconHandle != IntPtr.Zero) Native.DestroyIcon(_iconHandle);
    }

    private Action? TakeBalloonAction()
    {
        var action = _balloonAction;
        _balloonAction = null;
        return action;
    }

    private void Render()
    {
        int size = Math.Max(16, (int)Math.Round(16 * Native.PrimaryDpi() / 96.0));
        var color = _lightTaskbar ? Color.FromArgb(0x1A, 0x1A, 0x1A) : Color.White;
        Color? dot = null;
        if (_leveling) dot = _lightTaskbar ? Color.FromArgb(0x00, 0x5F, 0xB8) : Color.FromArgb(0x60, 0xCD, 0xFF);
        else color = Color.FromArgb(0x80, color); // paused: the mark fades and gets the pause badge

        using var bitmap = LevelerGlyph.Render(size, color, dot, paused: !_leveling);

        // Swap first, then free the old HICON (the shell may still be drawing it).
        var oldIcon = _icon;
        var oldHandle = _iconHandle;
        _iconHandle = bitmap.GetHicon();
        _icon = Icon.FromHandle(_iconHandle);
        _notifyIcon.Icon = _icon;
        oldIcon?.Dispose();
        if (oldHandle != IntPtr.Zero) Native.DestroyIcon(oldHandle);
    }
}
