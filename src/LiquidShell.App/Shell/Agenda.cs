using System.IO;
using System.Media;
using LiquidShell.Core.Agenda;

namespace LiquidShell.App.Shell;

/// <summary>Дела и события: добавляются из поиска, видны в календаре, в срок напоминают о себе в острове.</summary>
internal sealed class Agenda
{
    private readonly ShellController _shell;
    private readonly AgendaBook _book;

    public Agenda(ShellController shell, string? path)
    {
        _shell = shell;
        _book = new AgendaBook(path);
        shell.Host.Every(5, () => Remind(DateTime.Now));
    }

    public IReadOnlyList<AgendaItem> Items => _book.Items;

    public event Action? Changed;

    public IEnumerable<AgendaItem> On(DateTime day) => _book.On(day);

    public void Add(AgendaDraft draft)
    {
        var item = _book.Add(draft);
        Changed?.Invoke();
        var when = item.When is { } time ? $" — {AgendaQuery.Describe(time, item.HasTime, DateTime.Now)}" : "";
        Tell(new IslandNote("дело", Glyphs.Check, item.Text + when, 3) { Tint = _shell.Host.Theme.Accent }, Tr("Дело добавлено"));
    }

    public void Complete(string id)
    {
        _book.Complete(id, DateTime.Now);
        Changed?.Invoke();
    }

    public void Remove(string id)
    {
        _book.Remove(id);
        Changed?.Invoke();
    }

    internal void Remind(DateTime now)
    {
        if (_shell.Host.IsSuspended || _book.TakeDue(now) is not { Count: > 0 } due)
        {
            return; // в игре напоминание не увидели бы: оно подождёт выхода из неё
        }

        Changed?.Invoke();
        if (!_shell.Host.Settings.Shell.Island.Agenda)
        {
            return;
        }

        var first = due[0];
        Tell(
            due.Count == 1
                ? new IslandNote("напоминание", Glyphs.Bell, first.Text, 30) { Button = Tr("Готово"), Click = () => Complete(first.Id) }
                : new IslandNote("напоминание", Glyphs.Bell, Trf($"{first.Text} и ещё {due.Count - 1}"), 30) { Button = Tr("Показать"), Click = () => _shell.TogglePopup(_shell.Notifications, "часы") },
            Tr("Напоминание"));
        if (!_shell.IsQuiet && !_shell.Host.IsHeadless)
        {
            _shell.Host.Background(Ring);
        }
    }

    private void Tell(IslandNote note, string title)
    {
        if (_shell.Host.Settings.Shell.Island.Enabled)
        {
            _shell.Island.Show(note);
        }
        else
        {
            _shell.Notice.Show(title, note.Text);
        }
    }

    private static void Ring()
    {
        var sound = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", "Windows Notify Calendar.wav");
        if (File.Exists(sound))
        {
            using var player = new SoundPlayer(sound);
            player.PlaySync();
        }
    }
}
