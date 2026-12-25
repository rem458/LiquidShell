using LiquidShell.Core.Settings;
using LiquidShell.Native;

namespace LiquidShell.App.Shell;

/// <summary>Активные углы: курсор, упёршийся в угол экрана, выполняет выбранное действие.</summary>
internal sealed class HotCorners
{
    private const int Reach = 3; // пикселей от самого угла

    private readonly ShellHost _host;
    private readonly Action<CornerAction> _run;
    private readonly ShellTimer _timer;
    private bool _armed;
    private int _stay;

    public HotCorners(ShellHost host, Action<CornerAction> run)
    {
        (_host, _run) = (host, run);
        _timer = host.Every(0.08, Watch);
        _timer.Enabled = false;
    }

    public void Enable(bool enabled)
    {
        var options = _host.Settings.Shell;
        var isUsed = (CornerAction[])[options.TopLeftCorner, options.TopRightCorner, options.BottomLeftCorner, options.BottomRightCorner]
            is var actions && Array.Exists(actions, action => action != CornerAction.None);
        if (_timer.Enabled != (enabled && isUsed))
        {
            (_timer.Enabled, _armed) = (enabled && isUsed, false);
        }
    }

    /// <summary>Действие угла, в котором стоит курсор, или None.</summary>
    internal static CornerAction Find(NativePoint cursor, NativeRect screen, ShellSettings options)
    {
        var left = cursor.X < screen.Left + Reach && cursor.X >= screen.Left;
        var right = cursor.X >= screen.Right - Reach && cursor.X < screen.Right;
        var top = cursor.Y < screen.Top + Reach && cursor.Y >= screen.Top;
        var bottom = cursor.Y >= screen.Bottom - Reach && cursor.Y < screen.Bottom;
        return top && left ? options.TopLeftCorner
            : top && right ? options.TopRightCorner
            : bottom && left ? options.BottomLeftCorner
            : bottom && right ? options.BottomRightCorner
            : CornerAction.None;
    }

    private void Watch()
    {
        Win32.GetCursorPos(out var cursor);
        var action = Find(cursor, _host.Screen, _host.Settings.Shell);
        if (action == CornerAction.None)
        {
            (_armed, _stay) = (true, 0);
            return;
        }

        // С зажатой кнопкой в угол приносят окно или файл: после этого угол молчит, пока курсор из него не выйдет
        if (Win32.GetAsyncKeyState(1) < 0 || Win32.GetAsyncKeyState(2) < 0)
        {
            _armed = false;
        }

        if (_armed && ++_stay >= 2)
        {
            _armed = false;
            _run(action);
        }
    }
}
