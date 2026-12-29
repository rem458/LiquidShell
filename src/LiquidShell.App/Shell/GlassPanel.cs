using System.Numerics;
using LiquidShell.Core.Animation;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Rendering.Capture;
using LiquidShell.Rendering.Composition;
using LiquidShell.Rendering.Glass;
using Vortice.Mathematics;

namespace LiquidShell.App.Shell;

/// <summary>
/// Стеклянная панель. Наследник рисует содержимое в <see cref="Draw"/> и там же
/// объявляет области, которые реагируют на мышь: их положение всегда совпадает с картинкой.
/// Все методы вызываются в потоке оболочки.
/// </summary>
internal abstract class GlassPanel : IDisposable
{
    private readonly List<Zone> _zones = [];
    private readonly Spring _presence = new(0, response: 0.24, damping: 1.0);
    private readonly Spring _retreat = new(0, response: 0.42, damping: 1.0);
    private GlassRenderer? _glass;
    private CompositionSurface? _surface;
    private Box _area = new(0, 0, 10, 10);
    private Zone? _pressed;
    private object? _hover;
    private float? _downX;
    private bool _panning;
    private bool _open;
    private bool _shown;
    private bool _dirty = true;
    private bool _wasHidden;

    protected GlassPanel(ShellHost host, string title, bool activatable = false)
    {
        Host = host;
        Activatable = activatable;
        Window = new OverlayWindow(title, default, padding: 0, activatable);
        Window.Pointer += e => host.Guard(() => OnPointer(e));
        Window.KeyPressed += key => host.Guard(() => OnKey(key));
        Window.CharacterTyped += character => host.Guard(() => OnCharacter(character));
        Window.Deactivated += () => host.Guard(OnDeactivated);
        host.Add(this);
    }

    public OverlayWindow Window { get; }

    /// <summary>Панель открыта или открывается.</summary>
    public bool IsOpen => _open;

    /// <summary>Панель ещё видна, в том числе пока плавно исчезает.</summary>
    public bool IsVisible => _shown;

    /// <summary>Положение на основном мониторе, логические пиксели.</summary>
    public Box Area => _area;

    protected ShellHost Host { get; }

    protected bool Activatable { get; }

    protected virtual Theme Theme => Host.Theme;

    /// <summary>Рисовать стекло. Без него у панели остаётся прозрачный холст.</summary>
    protected virtual bool HasGlass => true;

    /// <summary>Внешний вид стекла.</summary>
    protected abstract GlassPreset Preset { get; }

    /// <summary>Место вокруг панели, куда может выступать содержимое.</summary>
    protected virtual float Overflow => 0f;

    /// <summary>Размер самого стекла, если он меньше области панели. Стекло стоит по центру.</summary>
    protected virtual Vector2 GlassSize => new(_area.Width, _area.Height);

    /// <summary>Отдельные стеклянные плитки вместо сплошной панели: места на панели, логические пиксели.</summary>
    protected virtual IEnumerable<Box>? GlassTiles => null;

    /// <summary>Насколько стекло ниже центра области, логические пиксели.</summary>
    protected virtual float GlassOffset => 0f;

    /// <summary>Плотность заливки цветом темы.</summary>
    protected virtual float OverlayStrength => Host.Settings.GlassTint;

    /// <summary>Масштаб, с которого панель начинает появляться.</summary>
    protected virtual float EntranceScale => 0.96f;

    /// <summary>Точка, из которой панель появляется, в долях её размера.</summary>
    protected virtual Vector2 EntranceOrigin => new(0.5f, 0f);

    /// <summary>
    /// Насколько панель сдвигается, уступая место полноэкранной программе, логические пиксели.
    /// 0 — панель просто исчезает.
    /// </summary>
    protected virtual float RetreatDistance => 0f;

    /// <summary>Куда панель уходит: вниз, вверх или вбок.</summary>
    protected virtual Vector2 RetreatDirection => Vector2.UnitY;

    /// <summary>
    /// Панель лежит на рабочем столе под окнами. Стекло такой панели показывает только обои:
    /// окна над ней отражаться в ней не должны.
    /// </summary>
    protected virtual bool OnDesktop => false;

    /// <summary>В стекле видны обои, а не окна.</summary>
    public virtual bool ShowsWallpaper => OnDesktop;

    /// <summary>Панель нужна и поверх полноэкранной программы.</summary>
    public virtual bool WorksInGames => false;

    /// <summary>Панель открыта, но целиком за краем экрана: рисовать её незачем.</summary>
    protected virtual bool IsConcealed => false;

    /// <summary>То, над чем находится курсор.</summary>
    protected object? Hover => _hover;

    /// <summary>То, что сейчас нажато.</summary>
    protected object? Pressed => _pressed?.Key;

    protected abstract void Draw(Canvas canvas);

    /// <summary>Продвигает анимацию содержимого.</summary>
    /// <returns>true, если анимация продолжается.</returns>
    protected virtual bool Step(double seconds) => false;

    protected virtual void OnKey(int key)
    {
    }

    protected virtual void OnCharacter(char character)
    {
    }

    protected virtual void OnDeactivated()
    {
    }

    /// <summary>Курсор движется над панелью, координаты логические.</summary>
    protected virtual void OnHover(float x, float y, bool inside)
    {
    }

    protected virtual void OnClosed()
    {
    }

    /// <summary>Закрытая панель растворилась до конца.</summary>
    protected virtual void OnHidden()
    {
    }

    /// <summary>Насколько панель проявилась: от 0 до 1.</summary>
    protected float Presence => (float)Math.Clamp(_presence.Value, 0, 1);

    /// <summary>Содержимое можно двигать, зажав левую кнопку мыши.</summary>
    protected virtual bool CanPan => false;

    /// <param name="distance">Сдвиг от точки нажатия по горизонтали.</param>
    protected virtual void OnPan(float distance)
    {
    }

    protected virtual void OnPanEnd()
    {
    }

    public void Invalidate() => _dirty = true;

    /// <summary>Содержимое изменилось, и его видно.</summary>
    public bool NeedsDrawing => _dirty && _shown && !IsConcealed;

    protected void SetArea(Box area)
    {
        _area = area;
        var scale = Host.Scale;
        var left = Host.Screen.Left + (int)MathF.Round(area.X * scale);
        var top = Host.Screen.Top + (int)MathF.Round(area.Y * scale);
        var padding = (int)MathF.Ceiling(Math.Max(GlassGeometry.ShadowPadding(Preset), Overflow) * scale);
        Window.SetPanel(
            new NativeRect
            {
                Left = left,
                Top = top,
                Right = left + Math.Max(1, (int)MathF.Round(area.Width * scale)),
                Bottom = top + Math.Max(1, (int)MathF.Round(area.Height * scale)),
            },
            padding);
        Invalidate();
    }

    /// <summary>Переводит место на панели в пиксели её видимого окна.</summary>
    protected NativeRect ToWindow(Box box)
    {
        var (x, y) = (Window.Panel.Left - Window.Bounds.Left, Window.Panel.Top - Window.Bounds.Top);
        return new NativeRect
        {
            Left = x + (int)MathF.Round(box.X * Host.Scale),
            Top = y + (int)MathF.Round(box.Y * Host.Scale),
            Right = x + (int)MathF.Round(box.Right * Host.Scale),
            Bottom = y + (int)MathF.Round(box.Bottom * Host.Scale),
        };
    }

    /// <summary>Область, принимающая мышь, в координатах панели.</summary>
    protected void SetInputArea(Box area)
    {
        var scale = Host.Scale;
        var panel = Window.Panel;
        Window.SetInputArea(new NativeRect
        {
            Left = panel.Left + (int)MathF.Floor(area.X * scale),
            Top = panel.Top + (int)MathF.Floor(area.Y * scale),
            Right = panel.Left + (int)MathF.Ceiling(area.Right * scale),
            Bottom = panel.Top + (int)MathF.Ceiling(area.Bottom * scale),
        });
    }

    public virtual void Open()
    {
        if (_open)
        {
            return;
        }

        _open = true;
        _presence.Target = 1;
        if (!Host.IsSuspended)
        {
            _retreat.Snap(0); // панель закрыли, пока шла игра, и вернуться на место она не успела
        }

        _hover = null;
        Invalidate();
        if ((!Host.IsSuspended || WorksInGames) && !Host.IsHeadless)
        {
            _shown = true;
            if (OnDesktop)
            {
                Window.SendToBack();
            }
            else
            {
                Window.BringToFront();
            }

            Window.Show(Activatable);
        }
    }

    public virtual void Close()
    {
        if (_open)
        {
            _open = false;
            _pressed = null;
            _downX = null;
            _panning = false;
            _presence.Target = 0;
            OnClosed();
        }
    }

    public void Toggle()
    {
        if (_open)
        {
            Close();
        }
        else
        {
            Open();
        }
    }

    /// <summary>Полноэкранная программа открылась или закрылась.</summary>
    public virtual void OnSuspended(bool suspended)
    {
        if (suspended)
        {
            if (RetreatDistance != 0f)
            {
                _retreat.Target = 1; // окно спрячется, когда панель уедет за край
            }
            else if (_open)
            {
                _shown = false;
                Window.Hide();
            }
        }
        else if (_open)
        {
            _retreat.Target = 0;
            _shown = true;
            Invalidate();
            Window.Show(activate: false);
        }
    }

    /// <summary>Объявляет область, которая реагирует на мышь. Вызывается из <see cref="Draw"/>.</summary>
    protected void Zone(
        Box box, object key, Action? click = null, Action? secondary = null, Action<float, float>? drag = null,
        Action<int>? wheel = null, Action? released = null, Action? middle = null) =>
        _zones.Add(new Zone(box, key, click, secondary, drag, wheel, released, middle));

    public bool Advance(double seconds)
    {
        if (!_shown)
        {
            return false;
        }

        var animating = Step(seconds);
        if (animating)
        {
            Invalidate();
        }

        if (!_presence.IsSettled)
        {
            _presence.Advance(seconds, 0.004);
            animating = true;
            if (_presence.IsSettled && !_open)
            {
                _shown = false;
                Window.Hide();
                OnHidden();
                return false;
            }
        }

        if (!_retreat.IsSettled)
        {
            _retreat.Advance(seconds, 0.003);
            animating = true;
            if (_retreat.IsSettled && _retreat.Target > 0)
            {
                _shown = false;
                Window.Hide();
                return false;
            }
        }

        if (_surface is not null)
        {
            var value = (float)Math.Clamp(_presence.Value, 0, 1);
            var padding = (Window.Bounds.Width - Window.Panel.Width) / 2f;
            var origin = new Vector2(padding) + (EntranceOrigin * new Vector2(Window.Panel.Width, Window.Panel.Height));
            _surface.SetPose(value, EntranceScale + ((1f - EntranceScale) * value), origin,
                RetreatDirection * ((float)_retreat.Value * RetreatDistance * Host.Scale));
        }

        return animating;
    }

    /// <summary>Область рабочего стола, которую сейчас видно сквозь панель, или null, если панель не рисуется.</summary>
    public NativeRect? SceneArea
    {
        get
        {
            if (!_shown || IsConcealed || !HasGlass)
            {
                return null;
            }

            _glass ??= new GlassRenderer(Host.Graphics);
            return _glass.SceneArea(CreateFrame(), (uint)Window.Bounds.Width, (uint)Window.Bounds.Height);
        }
    }

    /// <param name="scene">Живой фон; null, если фон неподвижен.</param>
    public bool Render(in Backdrop backdrop, WindowScene? scene)
    {
        if (HasGlass ? SceneArea is not { } area || (!_dirty && scene?.WasTouched(area) != true) : !NeedsDrawing)
        {
            return false;
        }

        var bounds = Window.Bounds;
        var (width, height) = ((uint)bounds.Width, (uint)bounds.Height);
        var isNew = _surface is null;
        _surface ??= new CompositionSurface(Host.Graphics, Window.View, width, height);
        if (isNew)
        {
            _surface.SetPose(0f, EntranceScale, default);
        }

        return RenderTo(_surface, backdrop);
    }

    /// <summary>Рисует панель на поверхности и выводит её на экран.</summary>
    internal bool RenderTo(CompositionSurface surface, in Backdrop backdrop)
    {
        var bounds = Window.Bounds;
        var (width, height) = ((uint)bounds.Width, (uint)bounds.Height);
        surface.Resize(width, height);
        if (!HasGlass)
        {
            Host.Graphics.Context.ClearRenderTargetView(surface.Target, default);
        }
        else if (!(_glass ??= new GlassRenderer(Host.Graphics)).Render(surface.Target, width, height, backdrop, CreateFrame(), _dirty))
        {
            return false;
        }

        _dirty = false;
        _zones.Clear();
        Host.Canvas.Begin(
            surface, new Vector2(Window.Panel.Left - bounds.Left, Window.Panel.Top - bounds.Top), Host.Scale);
        try
        {
            Draw(Host.Canvas);
        }
        finally
        {
            Host.Canvas.End();
        }

        surface.Present();
        return true;
    }

    private GlassFrame CreateFrame()
    {
        var bounds = Window.Bounds;
        var size = GlassSize * Host.Scale;
        return new GlassFrame(
            Preset, bounds.Left, bounds.Top, (int)MathF.Round(size.X), (int)MathF.Round(size.Y), Host.Scale,
            new Vector2(-0.25f, -0.95f), new Vector4(Theme.Glass, OverlayStrength),
            Theme.IsDark ? float.Lerp(0.28f, 0.17f, OverlayStrength) : 0f, (int)MathF.Round(GlassOffset * Host.Scale),
            GlassTiles?.Select(tile => new Rect(tile.X * Host.Scale, tile.Y * Host.Scale, tile.Width * Host.Scale, tile.Height * Host.Scale)).ToArray());
    }

    /// <summary>Событие мыши без самой мыши: нужно тестам.</summary>
    internal void Act(PointerEvent e) => OnPointer(e);

    /// <summary>То же для клавиш, набора и хода анимации.</summary>
    internal void ActKey(int key) => OnKey(key);

    internal void Act(char character) => OnCharacter(character);

    internal void Animate(double seconds) => Step(seconds);

    private void OnPointer(PointerEvent e)
    {
        var bounds = Window.Bounds;
        var x = (e.X - (Window.Panel.Left - bounds.Left)) / Host.Scale;
        var y = (e.Y - (Window.Panel.Top - bounds.Top)) / Host.Scale;

        switch (e.Action)
        {
            case PointerAction.Move:
                OnHover(x, y, inside: true);
                const float slack = 8f; // дрожание руки при щелчке не должно двигать страницу
                if (CanPan && _downX is { } from && (_panning || Math.Abs(x - from) > slack) && _pressed?.Drag is null)
                {
                    _panning = true;
                    _pressed = null; // это уже не щелчок
                    OnPan(x - from);
                    SetHover(null);
                    Invalidate();
                    break;
                }

                if (_pressed is { Drag: { } drag })
                {
                    drag(x, y);
                    Invalidate();
                }

                SetHover(Find(x, y)?.Key);
                break;

            case PointerAction.Leave:
                OnHover(0, 0, inside: false);
                SetHover(null);
                break;

            case PointerAction.Down:
                _downX = x;
                _pressed = Find(x, y);
                _pressed?.Drag?.Invoke(x, y);
                Invalidate();
                break;

            case PointerAction.Up:
                EndPan();
                var pressed = _pressed;
                _pressed = null;
                Invalidate();
                pressed?.Released?.Invoke();
                if (pressed?.Click is { } click && pressed.Box.Contains(x, y))
                {
                    click();
                }

                break;

            case PointerAction.Cancel:
                EndPan();
                _pressed?.Released?.Invoke();
                _pressed = null;
                Invalidate();
                break;

            case PointerAction.SecondaryUp:
                Find(x, y)?.Secondary?.Invoke();
                break;

            case PointerAction.MiddleUp:
                Find(x, y)?.Middle?.Invoke();
                break;

            case PointerAction.Wheel:
                for (var i = _zones.Count - 1; i >= 0; i--)
                {
                    if (_zones[i].Wheel is { } wheel && _zones[i].Box.Contains(x, y))
                    {
                        wheel(e.Delta);
                        Invalidate();
                        break;
                    }
                }

                break;
        }
    }

    private void EndPan()
    {
        _downX = null;
        if (_panning)
        {
            _panning = false;
            OnPanEnd();
        }
    }

    /// <summary>Верхняя область под курсором: объявленные позже лежат выше.</summary>
    private Zone? Find(float x, float y) =>
        _zones.FindLast(zone => zone.Box.Contains(x, y) && (zone.Click ?? zone.Secondary) is not null | zone.Drag is not null);

    /// <summary>Где на экране нарисована область, физические пиксели: нужно тестам, чтобы щёлкать по панели.</summary>
    internal NativePoint? PointOf(object key) => _zones.FindLast(zone => Equals(zone.Key, key)) is not { } zone
        ? null
        : new NativePoint
        {
            X = Window.Panel.Left + (int)(zone.Box.CenterX * Host.Scale), Y = Window.Panel.Top + (int)(zone.Box.CenterY * Host.Scale),
        };

    private void SetHover(object? key)
    {
        if (!Equals(_hover, key))
        {
            _hover = key;
            OnHoverChanged(key);
            Invalidate();
        }
    }

    protected virtual void OnHoverChanged(object? key)
    {
    }

    /// <summary>Отдаёт видеопамять, если панель скрыта с прошлой проверки. При открытии всё создаётся заново.</summary>
    /// <returns>true, если было что отдавать.</returns>
    internal bool ReleaseUnused()
    {
        var releases = !_shown && _wasHidden && _surface is not null;
        if (releases)
        {
            ReleaseGraphics();
            Invalidate();
        }

        _wasHidden = !_shown;
        return releases;
    }

    internal void ReleaseGraphics()
    {
        var (surface, glass) = (_surface, _glass);
        (_surface, _glass) = (null, null); // даже если освободить не удастся, пользоваться ими больше нельзя
        surface?.Dispose();
        glass?.Dispose();
    }

    public virtual void Dispose()
    {
        Host.Remove(this);
        ReleaseGraphics();
        Window.Dispose();
    }
}

/// <summary>Область панели, которая реагирует на мышь.</summary>
internal sealed record Zone(
    Box Box, object Key, Action? Click, Action? Secondary, Action<float, float>? Drag, Action<int>? Wheel, Action? Released, Action? Middle);
