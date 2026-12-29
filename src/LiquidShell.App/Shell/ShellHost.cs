using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Core.Imaging;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using LiquidShell.Rendering.Capture;
using LiquidShell.Rendering.Composition;
using SharpGen.Runtime;

namespace LiquidShell.App.Shell;

/// <summary>
/// Поток оболочки. В нём живут все панели: окна, ввод, анимация и отрисовка.
/// Поэтому панелям не нужна синхронизация, но долгие операции нужно отдавать
/// в <see cref="Background{T}"/>. Когда ничего не меняется, поток спит.
/// </summary>
internal sealed unsafe class ShellHost : IDisposable
{
    private const uint AllInput = 0x04FF;
    private const uint InputAvailable = 0x0004;

    private readonly Action<string> _log;
    private readonly ConcurrentQueue<Action> _actions = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly AutoResetEvent _frameArrived = new(false);
    private readonly List<GlassPanel> _panels = [];
    private readonly List<ShellTimer> _timers = [];
    private readonly List<NativeRect> _areas = [];
    private readonly Dictionary<int, Action> _hotkeys = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Thread? _thread;
    private WindowScene? _scene;
    private StillBackdrop? _still;
    private Hsl? _tint;
    private TimeSpan _sceneTime;

    /// <summary>Как часто обновлять живое стекло без зарядки.</summary>
    private static readonly TimeSpan SlowGlass = TimeSpan.FromMilliseconds(100);

    /// <summary>Сколько ждать поток при выходе, мс.</summary>
    private const int StopTimeout = 5000;

    private volatile bool _stopping;
    private volatile string _step = "запуск"; // чем занят поток: попадёт в журнал, если он остановится
    private OverlayWindow[] _windows = [];
    private volatile bool _isSnapshot;
    private ShellTimer? _snapshotWatch;
    private TimeSpan _snapshotUntil;
    private long _beat;
    private TimeSpan _previous;
    private ExceptionDispatchInfo? _failure; // графика отказала внутри обработчика, откуда ошибку выпускать нельзя
    private readonly Queue<long> _losses = [];
    private bool _isCalm;

    /// <summary>Столько сбоев видеокарты за <see cref="LossWindow"/> мс, и живое стекло выключается до следующего запуска.</summary>
    private const int LossLimit = 3;
    private const long LossWindow = 10 * 60 * 1000;
    private const int RestoreAttempts = 40;

    public ShellHost(AppSettings settings, Action<string> log)
    {
        Settings = settings;
        Theme = Theme.For(settings.Appearance);
        _log = log;
    }

    /// <summary>Действующие настройки. Меняются через <see cref="Apply"/>.</summary>
    public AppSettings Settings { get; private set; }

    public Theme Theme { get; private set; }

    public GraphicsDevice Graphics { get; private set; } = null!;

    public Canvas Canvas { get; private set; } = null!;

    /// <summary>Основной монитор: границы в физических пикселях.</summary>
    public NativeRect Screen { get; private set; }

    /// <summary>Физических пикселей в логическом.</summary>
    public float Scale { get; private set; } = 1f;

    public float ScreenWidth => Screen.Width / Scale;

    public float ScreenHeight => Screen.Height / Scale;

    internal Func<GraphicsDevice> CreateGraphics { get; init; } = () => new GraphicsDevice();

    /// <summary>Панели рисуются только в память, окна не показываются. Нужно для снимков в тестах.</summary>
    public bool IsHeadless { get; init; }

    /// <summary>
    /// Поток недавно подавал признаки жизни. Перехватчик клавиш спрашивает об этом,
    /// прежде чем забрать нажатие у Windows. Можно вызывать из любого потока.
    /// </summary>
    public bool IsResponsive => Environment.TickCount64 - Volatile.Read(ref _beat) < 700;

    /// <summary>Насколько беречь заряд.</summary>
    public PowerEconomy Economy { get; private set; }

    /// <summary>Видеокарта: нужна сообщению о проблеме.</summary>
    public string AdapterName { get; private set; } = "";

    /// <summary>Нарисовано кадров с начала работы.</summary>
    public long FramesRendered { get; private set; }

    /// <summary>Панели видны на экране. Если нет, поток не тратит ресурсы.</summary>
    public bool IsSuspended { get; private set; }

    /// <summary>
    /// Идёт снимок экрана. Launchpad и поиск не закрываются, хотя фокус забрала программа
    /// для снимков, а стекло застывает: иначе в нём было бы видно её затемнение.
    /// </summary>
    public bool IsSnapshot => _isSnapshot;

    /// <summary>Начинается снимок. Передаётся номер содержимого буфера обмена до него.</summary>
    public event Action<uint>? SnapshotStarted;

    /// <summary>Снимок сделан или отменён.</summary>
    public event Action? SnapshotEnded;

    public event Action? SettingsChanged;

    /// <summary>Видеокарта отказывала несколько раз подряд, и живое стекло выключено до следующего запуска.</summary>
    public event Action? Calmed;

    public event Action? DisplayChanged;

    /// <summary>Запускает поток. <paramref name="build"/> создаёт панели, <paramref name="release"/> их закрывает.</summary>
    public void Start(Action build, Action release)
    {
        _thread = new Thread(() => Run(build, release)) { Name = "Оболочка" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    /// <summary>Готовит графику без запуска потока: нужно для снимков в тестах.</summary>
    public void Prepare()
    {
        ReadDisplay();
        Graphics = CreateGraphics();
        AdapterName = Graphics.AdapterName;
        Canvas = new Canvas(Graphics);
        ApplyFont();
    }

    /// <summary>Выполняет действие в потоке оболочки.</summary>
    public void Post(Action action)
    {
        _actions.Enqueue(action);
        _wake.Set();
    }

    /// <summary>Выполняет долгую работу в стороне, а результат отдаёт в поток оболочки.</summary>
    /// <param name="failed">Вызывается в потоке оболочки, если работа закончилась ошибкой.</param>
    public void Background<T>(Func<T> work, Action<T> done, Action? failed = null) => Task.Run(() =>
    {
        try
        {
            var result = work();
            Post(() => done(result));
        }
        catch (Exception error)
        {
            // У ошибок Windows текст часто пустой, поэтому без вида, кода и места причину не найти
            var place = error.StackTrace?.Split('\n').FirstOrDefault(line => line.Contains("LiquidShell", StringComparison.Ordinal))?.Trim();
            _log($"Фоновая операция не удалась: {error.GetType().Name} 0x{error.HResult:X8} {error.Message.Trim()} {place}");
            if (failed is not null)
            {
                Post(failed);
            }
        }
    });

    public void Background(Action work) => Background(
        () =>
        {
            work();
            return true;
        },
        _ => { });

    /// <summary>Анимация вне панелей. Вызывается каждый кадр и возвращает true, пока движение продолжается.</summary>
    internal Func<double, bool>? Motion { get; set; }

    /// <summary>Графика сейчас исчезнет: видеодрайвер перезапущен или программа закрывается.</summary>
    internal event Action? GraphicsReleasing;

    /// <summary>Снимает окно, пока результат не освободят. null, если Windows не разрешает.</summary>
    internal LiveCapture? Capture(nint window, NativeRect frame) => LiveCapture.OfWindow(Graphics, window, frame, _frameArrived);

    /// <summary>Повторяет действие в потоке оболочки.</summary>
    public ShellTimer Every(double seconds, Action action)
    {
        var timer = new ShellTimer(_clock, TimeSpan.FromSeconds(seconds), action);
        _timers.Add(timer);
        return timer;
    }

    /// <summary>Глобальное сочетание клавиш. Вызывать из потока оболочки.</summary>
    /// <returns>false, если сочетание занято другой программой.</returns>
    public bool RegisterHotkey(uint modifiers, uint key, Action action)
    {
        var id = _hotkeys.Count + 100;
        if (!Win32.RegisterHotKey(0, id, modifiers | 0x4000, key))
        {
            return false;
        }

        _hotkeys[id] = action;
        return true;
    }

    public void UnregisterHotkeys()
    {
        foreach (var id in _hotkeys.Keys)
        {
            Win32.UnregisterHotKey(0, id);
        }

        _hotkeys.Clear();
    }

    public void Add(GlassPanel panel)
    {
        _panels.Add(panel);
        _windows = [.. _panels.Select(item => item.Window)];
        panel.Window.DisplayChanged += () => Post(RefreshDisplay);
        panel.Window.DpiChanged += () => Post(RefreshDisplay);
    }

    public void Remove(GlassPanel panel)
    {
        _panels.Remove(panel);
        _windows = [.. _panels.Select(item => item.Window)];
    }

    /// <summary>Готовит панели к снимку. Вызывается из любого потока и сразу возвращается.</summary>
    public void BeginSnapshot()
    {
        var clipboard = Screenshots.CurrentSequence();
        var started = !_isSnapshot;
        _isSnapshot = true; // сразу, раньше чем программа для снимков заберёт фокус
        Post(() =>
        {
            _snapshotUntil = _clock.Elapsed + TimeSpan.FromSeconds(2); // программе для снимков нужно время, чтобы открыться
            _snapshotWatch ??= Every(0.2, WatchSnapshot);
            _snapshotWatch.Enabled = true;
            if (started)
            {
                SnapshotStarted?.Invoke(clipboard);
            }
        });
    }

    private void WatchSnapshot()
    {
        if (ScreenshotTools.IsActive())
        {
            _snapshotUntil = _clock.Elapsed + TimeSpan.FromSeconds(0.5);
        }
        else if (_clock.Elapsed > _snapshotUntil)
        {
            _snapshotWatch!.Enabled = false;

            _isSnapshot = false;
            SnapshotEnded?.Invoke();
        }
    }


    /// <summary>Принадлежит ли точка экрана какой-нибудь открытой панели.</summary>
    public bool IsOverPanel(NativePoint point)
    {
        var window = Win32.WindowFromPoint(point);
        return _panels.Exists(panel => panel.Window.Input == window);
    }

    /// <summary>Применяет настройки сразу ко всем панелям. Вызывать из потока оболочки.</summary>
    public void Apply(AppSettings settings)
    {
        Settings = settings;
        Theme = ReadTheme();
        ApplyFont();
        if (!settings.LiveGlass)
        {
            ReleaseScene();
        }

        _panels.ForEach(panel => panel.Invalidate());

        SettingsChanged?.Invoke();
    }

    private void ApplyFont()
    {
        if (Canvas?.UseFont(Settings.Shell.Look.Font) == false)
        {
            _log("Свой шрифт не загрузился, остаётся шрифт Windows");
        }
    }

    private Theme ReadTheme()
    {
        var theme = Theme.For(Settings.Appearance);
        return Settings.Shell.WallpaperTint && _tint is { } color ? theme.Tinted(color, Settings.Shell.WallpaperDepth) : theme;
    }

    /// <summary>Подбирает цвета под обои. Картинка читается уменьшенной и один раз на каждую смену обоев.</summary>
    public void ReadTint() => Background(() =>
    {
        const int width = 96; // строка меню занимает в такой картинке две верхние строки точек
        var pixels = Wallpaper.Read(width, 54);
        return (Color: WallpaperColor.Find(pixels), Bar: (BarTone.Read(pixels, width, 2, 0f, 0.25f), BarTone.Read(pixels, width, 2, 0.7f, 1f)));
    }, found =>
    {
        SetBarTones(found.Bar);
        SetTint(found.Color);
    });

    /// <summary>Обои под левым и правым краем строки меню; null, пока они не прочитаны.</summary>
    public (BarTone Left, BarTone Right)? BarTones { get; private set; }

    internal void SetBarTones((BarTone Left, BarTone Right) tones)
    {
        if (BarTones != tones)
        {
            BarTones = tones;
            _panels.ForEach(panel => panel.Invalidate());
        }
    }

    internal void SetTint(Hsl? color)
    {
        if (_tint != color)
        {
            _tint = color;
            Apply(Settings);
        }
    }

    /// <summary>Меняет частоту живого стекла: оно тратит больше всего заряда.</summary>
    public void SetEconomy(PowerEconomy economy)
    {
        if (Economy != economy)
        {
            Economy = economy;
            ReleaseScene(); // частота задаётся при начале захвата
            _panels.ForEach(panel => panel.Invalidate());
        }
    }

    /// <summary>Прячет все панели на время полноэкранной программы.</summary>
    public void SetSuspended(bool suspended)
    {
        if (IsSuspended == suspended)
        {
            return;
        }

        IsSuspended = suspended;

        // Игра может занять процессор целиком, а переключатель должен успевать открыться
        Thread.CurrentThread.Priority = suspended ? ThreadPriority.AboveNormal : ThreadPriority.Normal;
        foreach (var panel in _panels.ToArray())
        {
            panel.OnSuspended(suspended);
        }

        if (suspended)
        {
            ReleaseScene();
        }
    }

    /// <summary>Возвращает Windows память панелей, которые давно скрыты.</summary>
    public void ReleaseUnused()
    {
        if (_panels.Count(panel => panel.ReleaseUnused()) == 0)
        {
            return;
        }

        // Картинки и списки закрытых панелей уже не нужны, а сама среда вернула бы их место нескоро.
        // Удаление видеокарта завершает только после отправки команд
        Graphics.Context.Flush();
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    private void Run(Action build, Action release)
    {
        try
        {
            Prepare();
            build();
            while (!_stopping)
            {
                try
                {
                    Loop();
                }
                catch (Exception error) when (IsGraphicsError(error))
                {
                    Restore(error);
                }
            }
        }
        catch (Exception error)
        {
            _log($"Поток оболочки остановлен: {error}");
            Failed?.Invoke();
        }
        finally
        {
            _step = "завершение";
            release();
            UnregisterHotkeys();
            foreach (var panel in _panels.ToArray())
            {
                panel.Dispose();
            }

            ReleaseGraphics();
        }
    }

    /// <summary>Драйвер перезапущен, монитор отключён или захват прерван: создаёт графику заново.</summary>
    private void Restore(Exception error)
    {
        _step = "восстановление графики";
        _failure = null;
        var isLost = Graphics.IsLost;
        var message = error.Message.Split('\n')[0].Trim();
        _log($"Отрисовка прервана, перезапуск: {(isLost ? $"видеокарта, {Graphics.LossReason}" : $"0x{error.HResult:X8} {message}")}");
        ReleaseGraphics();

        // Остатки старого устройства, которые ждут сборщика мусора, держали бы его и мешали создать новое
        GC.Collect();
        GC.WaitForPendingFinalizers();
        for (var attempt = 1; ; attempt++)
        {
            Thread.Sleep(500); // драйверу нужно время, чтобы вернуться
            try
            {
                Prepare();
                break;
            }
            catch (Exception again) when (IsGraphicsError(again) && attempt < RestoreAttempts && !_stopping)
            {
                if (attempt == 1)
                {
                    _log($"Видеокарта ещё не готова: 0x{again.HResult:X8}");
                }
            }
        }

        _panels.ForEach(panel => panel.Invalidate());
        if (isLost)
        {
            CountLoss();
        }
    }

    /// <summary>Частые сбои: оставляет самое простое, что можно рисовать, чтобы не нагружать видеокарту.</summary>
    private void CountLoss()
    {
        var now = Environment.TickCount64;
        _losses.Enqueue(now);
        while (now - _losses.Peek() > LossWindow)
        {
            _losses.Dequeue();
        }

        if (!_isCalm && _losses.Count >= LossLimit)
        {
            _isCalm = true;
            _log($"Сбоев видеокарты подряд: {_losses.Count}. Живое стекло выключено до следующего запуска");
            Post(() => Calmed?.Invoke());
        }
    }

    private static bool IsGraphicsError(Exception error) => error is SharpGenException or COMException or InvalidOperationException;

    /// <summary>Поток остановился из-за ошибки: программу нужно закрыть, чтобы вернуть панель задач.</summary>
    public event Action? Failed;

    private void Loop()
    {
        _previous = _clock.Elapsed;
        var handles = stackalloc nint[2];
        handles[0] = _wake.SafeWaitHandle.DangerousGetHandle();
        handles[1] = _frameArrived.SafeWaitHandle.DangerousGetHandle();

        while (!_stopping)
        {
            var (animating, drawn) = Frame();
            _failure?.Throw();
            if (Graphics.IsLost)
            {
                // Когда ничего не меняется, рисовать нечего, и сам вывод о потере не сообщил бы:
                // на экране так и висела бы мёртвая картинка
                throw new InvalidOperationException("видеокарта перезапущена");
            }

            var now = _previous;
            _step = "ожидание";
            if (animating)
            {
                _ = Win32.DwmFlush(); // ждём следующего обновления монитора
            }
            else if (!drawn)
            {
                Win32.MsgWaitForMultipleObjectsEx(2, handles, NextTimer(), AllInput, InputAvailable);
                if (_clock.Elapsed - now > TimeSpan.FromMilliseconds(40))
                {
                    _previous = _clock.Elapsed - TimeSpan.FromMilliseconds(6);
                }
            }
        }
    }

    /// <summary>Один проход: сообщения, таймеры, анимация и рисование.</summary>
    private (bool Animating, bool Drawn) Frame()
    {
        Volatile.Write(ref _beat, Environment.TickCount64);
        _step = "сообщения окон";
        Pump();
        _step = "таймеры";
        RunTimers();
        _step = "анимация панелей";

        var now = _clock.Elapsed;
        var elapsed = Math.Min((now - _previous).TotalSeconds, 0.05); // после сна анимация не должна перескакивать
        _previous = now;

        var animating = false;
        foreach (var panel in _panels.ToArray())
        {
            animating |= panel.Advance(elapsed);
        }

        _step = "анимация окон";
        Guard(() => animating |= Motion?.Invoke(elapsed) == true);
        _step = "рисование панелей";
        return (animating, Render());
    }

    /// <summary>
    /// Выполняет то, что не возвращает управление, пока пользователь не закончит, например перенос файлов.
    /// Панели тем временем живут как обычно.
    /// </summary>
    public void RunModal(Action action)
    {
        using var timer = new ModalTimer(() =>
        {
            try
            {
                Frame();
            }
            catch (Exception error)
            {
                _log($"Кадр пропущен: {error.Message}"); // графику пересоздаст обычный проход
            }
        });
        action();
    }

    /// <summary>Обрабатывает сообщения окон и отложенные действия.</summary>
    internal void Pump()
    {
        while (Win32.PeekMessage(out var message, 0, 0, 0, 1))
        {
            if (message.Id == Win32.WmHotkey && message.Window == 0 && _hotkeys.TryGetValue((int)message.WParam, out var action))
            {
                Guard(action);
                continue;
            }

            Win32.TranslateMessage(message);
            Win32.DispatchMessage(message);
        }

        while (_actions.TryDequeue(out var posted))
        {
            Guard(posted);
        }
    }

    /// <summary>
    /// Ошибка в одном действии не должна закрывать всю оболочку. Отказ графики запоминается до конца кадра:
    /// действие могла вызвать сама Windows, а сквозь неё исключения не проходят.
    /// </summary>
    public void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (SharpGenException error) when (_thread is not null)
        {
            _failure ??= ExceptionDispatchInfo.Capture(error);
        }
        catch (Exception error) when (error is not SharpGenException)
        {
            _log($"Ошибка панели: {error}");
        }
    }

    private bool Render()
    {
        if (!_panels.Exists(panel => panel.IsVisible && (!IsSuspended || panel.WorksInGames)))
        {
            if (IsSuspended)
            {
                ReleaseScene(); // переключатель закрыт, игра больше ничем не делится
            }

            return false;
        }

        var isLive = Settings.LiveGlass && !_isCalm && Economy != PowerEconomy.Still;
        if (isLive && Economy == PowerEconomy.Slow && _scene is not null && _clock.Elapsed - _sceneTime < SlowGlass && !_panels.Exists(panel => panel.NeedsDrawing))
        {
            return false; // последний кадр не пропадёт: его заберёт ближайший проход
        }

        if (isLive && !(_isSnapshot && _scene is not null))
        {
            _scene ??= new WindowScene(Graphics, Screen, _frameArrived, IsPanel, ReadWallpaper, Economy == PowerEconomy.Slow ? SlowGlass : null);
            _sceneTime = _clock.Elapsed;
            _areas.Clear();
            foreach (var panel in _panels)
            {
                if (!panel.ShowsWallpaper && panel.SceneArea is { } area)
                {
                    _areas.Add(area);
                }
            }

            _scene.Update(_areas);
        }

        var backdrop = isLive ? _scene!.Backdrop : ReadWallpaper();
        var drawn = false;
        foreach (var panel in _panels.ToArray())
        {
            if (panel.ShowsWallpaper ? panel.Render(ReadWallpaper(), null) : panel.Render(backdrop, isLive && !_isSnapshot ? _scene : null))
            {
                drawn = true;
                FramesRendered++;
            }
        }

        return drawn;
    }

    internal bool IsPanel(nint window) => Array.Exists(_windows, item => item.View == window || item.Input == window) || Scenery?.View == window;

    /// <summary>Окно с украшением рабочего стола: в стекле панелей его быть не должно, иначе они перерисовывались бы вместе с ним.</summary>
    internal OverlayWindow? Scenery { get; set; }

    private Rendering.Glass.Backdrop ReadWallpaper() =>
        (_still ??= new StillBackdrop(Graphics, Wallpaper.Read(Screen.Width, Screen.Height), Screen)).Backdrop;

    /// <summary>Сменились обои.</summary>
    public void RefreshWallpaper()
    {
        _still?.Dispose();
        _still = null;
        _panels.ForEach(panel => panel.Invalidate());
    }

    internal void RunTimers()
    {
        var now = _clock.Elapsed;
        foreach (var timer in _timers.ToArray())
        {
            if (timer.Enabled && now >= timer.Next)
            {
                timer.Next = now + timer.Period;
                Guard(timer.Action);
            }
        }
    }

    private uint NextTimer()
    {
        var wait = 1000d;
        foreach (var timer in _timers)
        {
            if (timer.Enabled)
            {
                wait = Math.Min(wait, (timer.Next - _clock.Elapsed).TotalMilliseconds);
            }
        }

        return (uint)Math.Clamp(Math.Ceiling(wait), 0, 1000);
    }

    private void RefreshDisplay()
    {
        var before = (Screen, Scale);
        ReadDisplay();
        if (Equals(before, (Screen, Scale)))
        {
            return;
        }

        ReleaseBackdrops();
        DisplayChanged?.Invoke();
        _panels.ForEach(panel => panel.Invalidate());
    }

    private void ReadDisplay()
    {
        var monitor = Win32.MonitorFromPoint(default, 1); // основной монитор всегда содержит точку (0, 0)
        var info = new Win32.MonitorInfo { Size = (uint)sizeof(Win32.MonitorInfo) };
        if (Win32.GetMonitorInfo(monitor, ref info))
        {
            Screen = info.Bounds;
        }

        if (Win32.GetDpiForMonitor(monitor, 0, out var dpi, out _) >= 0)
        {
            Scale = dpi / 96f;
        }
    }

    private void ReleaseScene()
    {
        var scene = _scene;
        _scene = null;
        scene?.Dispose();
    }

    private void ReleaseBackdrops()
    {
        ReleaseScene();
        _still?.Dispose();
        _still = null;
    }

    private void ReleaseGraphics()
    {
        // У потерянной видеокарты отказать может любой шаг, а остальные всё равно нужны
        Release(() => GraphicsReleasing?.Invoke());
        Release(ReleaseBackdrops);
        _panels.ForEach(panel => Release(panel.ReleaseGraphics));
        Release(() => Canvas?.Dispose());
        Release(() => Graphics?.Dispose());

        void Release(Action action)
        {
            try
            {
                action();
            }
            catch (Exception error) when (IsGraphicsError(error))
            {
                _log($"Графика освобождена не до конца: {error.GetType().Name} 0x{error.HResult:X8}");
            }
        }
    }

    public void Dispose()
    {
        _stopping = true;
        _wake.Set();
        if (_thread is not null)
        {
            if (!_thread.Join(StopTimeout))
            {
                // Ждать дальше нельзя: пока программа не закрыта, панель задач остаётся скрытой.
                // Всё вернёт сторож, как после сбоя
                _log($"Поток оболочки не остановился, шаг: {_step}. Завершаю принудительно");
                using var self = Process.GetCurrentProcess();
                self.Kill();
            }
        }
        else
        {
            foreach (var panel in _panels.ToArray())
            {
                panel.Dispose();
            }

            ReleaseGraphics();
        }

        _wake.Dispose();
        _frameArrived.Dispose();
    }
}

/// <summary>Насколько беречь заряд аккумулятора.</summary>
internal enum PowerEconomy
{
    None,

    /// <summary>Живое стекло обновляется реже.</summary>
    Slow,

    /// <summary>Стекло показывает неподвижные обои.</summary>
    Still,
}

/// <summary>Повторяющееся действие в потоке оболочки.</summary>
internal sealed class ShellTimer(Stopwatch clock, TimeSpan period, Action action)
{
    public TimeSpan Period { get; } = period;

    public Action Action { get; } = action;

    public TimeSpan Next { get; set; } = clock.Elapsed;

    public bool Enabled { get; set; } = true;

    /// <summary>Отсчитывает период заново.</summary>
    public void Restart()
    {
        Next = clock.Elapsed + Period;
        Enabled = true;
    }
}
