using System.Globalization;

namespace LiquidShell.TestWindow;

/// <summary>
/// Обычное окно с системным заголовком. Аргументы: x y ширина высота и, если окно
/// должно считаться открытой программой, слово taskbar.
/// Печатает дескриптор окна, затем выполняет команды по одной в строке:
/// fullscreen, window, maximize, minimize, move x y, hang мс, close.
/// Вместо окна может изобразить панель задач (tray) или фоновую программу со значком (icon).
/// Слово clear даёт прозрачное окно, а overlay — ещё и такое, сквозь которое проходят щелчки.
/// </summary>
internal static class Program
{
    private const int NoRedirectionBitmap = 0x00200000;
    private const int Overlay = NoRedirectionBitmap | 0x08080020; // не активируется, слоистое, пропускает мышь

    private sealed class SampleForm(int extended) : Form
    {
        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= extended;
                return parameters;
            }
        }
    }

    [STAThread]
    private static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        if (args is ["tray"])
        {
            FakeTaskbar.Run();
            return;
        }

        if (args is ["icon"])
        {
            RunIcon();
            return;
        }

        var numbers = args.Take(4).Select(value => int.Parse(value, CultureInfo.InvariantCulture)).ToArray();
        using var form = new SampleForm(args.Contains("overlay") ? Overlay : args.Contains("clear") ? NoRedirectionBitmap : 0)
        {
            Text = "Проверка LiquidShell",
            StartPosition = FormStartPosition.Manual,
            Bounds = new Rectangle(numbers[0], numbers[1], numbers[2], numbers[3]),
            BackColor = Color.White,
            ShowInTaskbar = args.Contains("taskbar"),
        };
        form.Controls.Add(new Button { Text = "Кнопка", Left = 24, Top = 24, Width = 120, Height = 32 });

        form.Shown += (_, _) =>
        {
            Console.WriteLine(form.Handle);
            new Thread(() => ReadCommands(form)) { IsBackground = true }.Start();
        };
        Application.Run(form);
    }

    /// <summary>Значок в трее, который печатает полученные щелчки. Команда tip меняет подсказку.</summary>
    private static void RunIcon()
    {
        using var icon = new NotifyIcon { Icon = SystemIcons.Information, Text = "Проверка", Visible = true };
        icon.MouseClick += (_, e) => Console.WriteLine($"click {e.Button}");
        icon.MouseDoubleClick += (_, e) => Console.WriteLine($"double {e.Button}");
        using var invoker = new Control();
        invoker.CreateControl();
        Console.InputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine("ready");
        new Thread(() =>
        {
            while (Console.ReadLine() is { } line)
            {
                invoker.Invoke(() => icon.Text = line);
            }

            invoker.Invoke(Application.Exit);
        }) { IsBackground = true }.Start();
        Application.Run();
    }

    private static void ReadCommands(Form form)
    {
        while (Console.ReadLine() is { } line)
        {
            form.Invoke(() => Execute(form, line.Split(' ')));
            Console.WriteLine("ok");
        }

        form.BeginInvoke(form.Close); // проверка завершилась, не оставляем окно
    }

    private static void Execute(Form form, string[] command)
    {
        switch (command[0])
        {
            case "fullscreen":
                form.WindowState = FormWindowState.Normal;
                form.FormBorderStyle = FormBorderStyle.None;
                form.Bounds = Screen.FromControl(form).Bounds;
                break;
            case "window":
                form.FormBorderStyle = FormBorderStyle.Sizable;
                form.WindowState = FormWindowState.Normal;
                form.Bounds = new Rectangle(200, 200, 500, 320);
                break;
            case "maximize":
                form.WindowState = FormWindowState.Maximized;
                break;
            case "hang":
                form.BeginInvoke(() => Thread.Sleep(int.Parse(command[1], CultureInfo.InvariantCulture)));
                break;
            case "minimize":
                form.WindowState = FormWindowState.Minimized;
                break;
            case "move":
                form.Location = new Point(
                    int.Parse(command[1], CultureInfo.InvariantCulture), int.Parse(command[2], CultureInfo.InvariantCulture));
                break;
            case "close":
                form.Close();
                break;
        }
    }
}