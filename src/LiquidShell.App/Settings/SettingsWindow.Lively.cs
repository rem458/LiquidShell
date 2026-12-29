using System.IO;
using System.Windows;
using System.Windows.Controls;
using LiquidShell.Core.Festive;
using LiquidShell.Core.Settings;
using Microsoft.Win32;
using static LiquidShell.App.Settings.Look;

namespace LiquidShell.App.Settings;

/// <summary>Праздник, свой отсчёт, обои по времени суток и звуки.</summary>
public sealed partial class SettingsWindow
{
    private TextBox? _event;

    /// <summary>Поле события: нужно тестам.</summary>
    internal TextBox? EventField => _event;

    private void ChangeLively(Func<LivelySettings, LivelySettings> change) => ChangeShell(shell => shell with { Lively = change(shell.Lively) });

    private void ChangeLook(Func<LookSettings, LookSettings> change) => ChangeShell(shell => shell with { Look = change(shell.Look) });

    private void ShowLively()
    {
        var options = _settings.Shell.Lively;
        Card(
            Row(Tr("Новогоднее оформление"), Tr("«Само» — с 25 декабря по 8 января. Кнопка есть и в меню с каплей"), Segments(
                [(Tr("Само"), HolidayMode.Auto), (Tr("Да"), HolidayMode.On), (Tr("Нет"), HolidayMode.Off)],
                options.Holiday, value => ChangeLively(lively => lively with { Holiday = value }))),
            Row(Tr("Снег на рабочем столе"), Tr("Падает под окнами. В играх и на экономии заряда не идёт"), Switch(options.Snow, value => ChangeLively(lively => lively with { Snow = value }))),
            Row(Tr("Гирлянда на Dock"), null, Switch(options.Garland, value => ChangeLively(lively => lively with { Garland = value }))),
            Row(Tr("Отсчёт и салют в новогоднюю ночь"), Tr("31 декабря с 18 часов остров считает время до полуночи"), Switch(options.NewYear, value => ChangeLively(lively => lively with { NewYear = value }))));

        _event = new TextBox { Width = 220 };
        _event.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                SaveEvent();
            }
        };
        var counted = options.EventName.Length > 0 && options.EventDate is { } date ? $"{options.EventName}, {Lang.Format(date.ToDateTime(default), "d MMMM yyyy")}" : null;
        Card(Row(
            Tr("Своё событие"), counted ?? Tr("Остров посчитает дни. Напишите, например, «экзамен 12 января»"),
            counted is null
                ? Buttons(_event, Button(Tr("Считать"), SaveEvent))
                : Button(Tr("Убрать"), () =>
                {
                    ChangeLively(lively => lively with { EventName = "", EventDate = null });
                    Refresh();
                })));

        List<UIElement> rows =
        [
            Row(Tr("Обои по времени суток"), Tr("Утро с 6, день с 11, вечер с 17, ночь с 22 часов. Ваши обои вернутся, когда вы выключите смену или программу"), Switch(options.WallpaperByTime, value =>
            {
                ChangeLively(lively => lively with { WallpaperByTime = value });
                Refresh();
            })),
        ];
        if (options.WallpaperByTime)
        {
            rows.AddRange(
            [
                Picture(Tr("Утро"), DayPart.Morning), Picture(Tr("День"), DayPart.Day),
                Picture(Tr("Вечер"), DayPart.Evening), Picture(Tr("Ночь"), DayPart.Night),
            ]);
        }

        Card([.. rows]);
        Card(
            Row(Tr("Заставка с часами"), Tr("Через сколько минут без дела. Поверх игр и видео не появляется, пароль не спрашивает"), Segments(
                [(Tr("Нет"), 0), ("5", 5), ("10", 10), ("20", 20)],
                options.ClockScreenMinutes, value => ChangeLively(lively => lively with { ClockScreenMinutes = value }))),
            Row(Tr("Посмотреть заставку"), null, Button(Tr("Показать"), () => _shell.ShowClockScreen())));
        Card(
            Row(Tr("Звуки"), Tr("Снимок экрана, запись и корзина"), Switch(options.Sounds, value => ChangeLively(lively => lively with { Sounds = value }))),
            Row(Tr("Щелчок громкости"), Tr("Когда громкость меняют клавишами"), Switch(options.VolumeSound, value => ChangeLively(lively => lively with { VolumeSound = value }))));

        Grid Picture(string title, DayPart part)
        {
            var path = DayParts.PictureOf(options, part);
            var choose = Button(Tr("Своя картинка…"), () =>
            {
                var dialog = new OpenFileDialog { Title = Tr("Картинка для обоев"), Filter = Tr("Картинки|*.jpg;*.jpeg;*.png;*.bmp") };
                if (dialog.ShowDialog(this) == true)
                {
                    SetPicture(part, dialog.FileName);
                }
            });
            return Row(title, path.Length == 0 ? Tr("Нарисованные холмы") : Path.GetFileName(path), path.Length == 0 ? choose : Buttons(choose, Button(Tr("Убрать"), () => SetPicture(part, ""))));
        }

        void SetPicture(DayPart part, string path)
        {
            ChangeLively(lively => DayParts.WithPicture(lively, part, path));
            Refresh();
        }
    }

    internal void SaveEvent()
    {
        if (_event?.Text is not { } text || text.Trim().Length == 0)
        {
            return;
        }

        if (EventQuery.Parse(text, DateTime.Now) is not { } found)
        {
            MessageBox.Show(this, Tr("Напишите название и день, например «экзамен 12 января»."), Tr("Своё событие"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        ChangeLively(lively => lively with { EventName = found.Name, EventDate = found.Date });
        Refresh();
    }
}
