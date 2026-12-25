using LiquidShell.Native;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;

namespace LiquidShell.App.Shell;

/// <summary>Меню свободного места рабочего стола. Стандартное остаётся доступным из него же.</summary>
internal sealed class DesktopMenu(ShellController shell)
{
    public MenuPanel Panel { get; } = new(shell.Host, shell.Popups);

    /// <param name="point">Место щелчка, физические пиксели.</param>
    public void Show(NativePoint point) => shell.Host.Background(DesktopView.Read, state => Show(point, state));

    internal void Show(NativePoint point, DesktopState? state)
    {
        var host = shell.Host;
        if (!host.IsSuspended)
        {
            shell.ClosePanels();
            Panel.Show(
                Entries(point, state), (point.X - host.Screen.Left) / host.Scale, (point.Y - host.Screen.Top) / host.Scale,
                above: false, "меню рабочего стола");
        }
    }

    private IReadOnlyList<MenuEntry> Entries(NativePoint point, DesktopState? state) =>
    [
        new(Tr("Вид")) { Children = () => ViewEntries(state) },
        new(Tr("Обновить##рабочий стол"), Run(DesktopView.Refresh)),
        MenuEntry.Separator,
        new(Tr("Создать папку"), Run(DesktopView.CreateFolder)),
        new(Tr("Создать текстовый документ"), Run(DesktopView.CreateTextFile)),
        new(Tr("Вставить"), System.Windows.Clipboard.ContainsFileDropList() ? Paste : null) { Shortcut = "Ctrl+V" },
        MenuEntry.Separator,
        new(Tr("Параметры экрана"), () => shell.Launch("ms-settings:display")),
        new(Tr("Сменить обои"), () => shell.Launch("ms-settings:personalization-background")),
        new(Tr("Персонализация"), () => shell.Launch("ms-settings:personalization")),
        new(Tr("Открыть в Терминале"), () => shell.Launch("wt.exe", $"-d \"{DesktopView.DesktopFolder}\"")),
        MenuEntry.Separator,
        new(Tr("Стандартное меню Windows"), () => DesktopMouseHook.Replay(point)) { Shortcut = Tr("Shift+щелчок") },
    ];

    private IReadOnlyList<MenuEntry> ViewEntries(DesktopState? state) => state is null
        ? [new(Tr("Проводник не отвечает"))]
        :
        [
            new(Tr("Крупные значки"), Run(() => DesktopView.SetIconSize(96))) { Checked = state.IconSize >= 72 },
            new(Tr("Обычные значки"), Run(() => DesktopView.SetIconSize(48))) { Checked = state.IconSize is >= 40 and < 72 },
            new(Tr("Мелкие значки"), Run(() => DesktopView.SetIconSize(32))) { Checked = state.IconSize < 40 },
            MenuEntry.Separator,
            new(Tr("Упорядочивать автоматически"), Run(() => DesktopView.SetAutoArrange(!state.AutoArrange))) { Checked = state.AutoArrange },
            new(Tr("Выравнивать по сетке"), Run(() => DesktopView.SetSnapToGrid(!state.SnapToGrid))) { Checked = state.SnapToGrid },
            MenuEntry.Separator,
            new(Tr("Показывать значки"), Run(DesktopView.ToggleIcons)) { Checked = state.ShowsIcons },
        ];

    private Action Run(Action action) => () => shell.Host.Background(action);

    private static void Paste()
    {
        WindowActions.TakeForeground(DesktopView.Window);
        Keyboard.Press(Keyboard.Control, (byte)'V');
    }
}
