using LiquidShell.Native;
using LiquidShell.Native.Shell;

namespace LiquidShell.App.Shell;

/// <summary>Сколько новых уведомлений у программы. Они перестают быть новыми, когда программу открыли.</summary>
internal sealed class Badges
{
    private readonly ShellController _shell;
    private readonly ShellTimer _timer;
    private readonly Dictionary<string, DateTime> _opened = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, int> _counts = new(StringComparer.OrdinalIgnoreCase);

    public Badges(ShellController shell)
    {
        _shell = shell;
        _timer = shell.Host.Every(4, new Poller<IReadOnlyList<SystemNotification>>(
            shell.Host, () => Notifications.IsAllowed ? Notifications.Read() : [], Show).Run);
        _timer.Enabled = false;
    }

    public event Action? Changed;

    public int CountOf(string appId) => _counts.GetValueOrDefault(appId);

    public void Apply()
    {
        var wanted = _shell.Host.Settings.Shell.DockBadges;
        _timer.Enabled = wanted && _shell.OwnsDesktop && !_shell.Host.IsSuspended;
        if (!wanted)
        {
            Set([]);
        }
    }

    internal void Show(IReadOnlyList<SystemNotification> items)
    {
        if (!_shell.Host.Settings.Shell.DockBadges)
        {
            return;
        }

        if (_shell.Apps.OwnerOf(Win32.GetForegroundWindow()) is { } active)
        {
            Open(active.Id);
        }

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            var id = _shell.AppOf(item.AppId, item.AppName).Id;
            if (!_opened.TryGetValue(id, out var opened) || item.Time > opened)
            {
                counts[id] = counts.GetValueOrDefault(id) + 1;
            }
        }

        Set(counts);
    }

    /// <summary>Пользователь перешёл к программе и всё увидел.</summary>
    public void Open(string appId)
    {
        _opened[appId] = DateTime.Now;
        if (_counts.Remove(appId))
        {
            Changed?.Invoke();
        }
    }

    private void Set(Dictionary<string, int> counts)
    {
        if (counts.Count != _counts.Count || counts.Any(pair => _counts.GetValueOrDefault(pair.Key) != pair.Value))
        {
            _counts = counts;
            Changed?.Invoke();
        }
    }
}