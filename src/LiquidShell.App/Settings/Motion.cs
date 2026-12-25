using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace LiquidShell.App.Settings;

/// <summary>
/// Движение в окнах настроек и установки. Анимация только украшает: конечные значения уже заданы,
/// поэтому без неё (она выключена в Windows или окна нет на экране) всё сразу стоит на своих местах.
/// </summary>
internal static class Motion
{
    public static bool IsOn => SystemParameters.ClientAreaAnimation;

    /// <summary>Ведёт свойство от <paramref name="from"/> к его настоящему значению.</summary>
    public static void Play(IAnimatable target, DependencyProperty property, double from, double to, int milliseconds, IEasingFunction? ease = null)
    {
        if (IsOn)
        {
            target.BeginAnimation(property, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds))
            {
                EasingFunction = ease ?? new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop,
            });
        }
    }

    /// <summary>Новая страница всплывает снизу и проявляется.</summary>
    public static void Enter(FrameworkElement page, double distance = 14)
    {
        if (!page.IsLoaded || !IsOn)
        {
            return;
        }

        var shift = new TranslateTransform();
        page.RenderTransform = shift;
        Play(page, UIElement.OpacityProperty, 0, 1, 260);
        Play(shift, TranslateTransform.YProperty, distance, 0, 260);
    }

    /// <summary>Кружок переключателя переезжает, а цвет дорожки проявляется.</summary>
    public static void Toggle(CheckBox box)
    {
        if (!box.IsLoaded || box.Template?.FindName("Knob", box) is not FrameworkElement knob || box.Template.FindName("On", box) is not UIElement on)
        {
            return;
        }

        const double travel = 16;
        var (sign, opacity) = box.IsChecked == true ? (-1, 0) : (1, 1);
        var shift = new TranslateTransform();
        knob.RenderTransform = shift;
        Play(shift, TranslateTransform.XProperty, sign * travel, 0, 280, new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 });
        Play(on, UIElement.OpacityProperty, opacity, 1 - opacity, 200);
    }
}

/// <summary>
/// Ряд или столбец кнопок выбора. Выбранную отмечает плашка, которая переезжает к ней от прежней.
/// </summary>
internal sealed class SlidePanel : Panel
{
    /// <summary>Доля пути, пройденная плашкой.</summary>
    private static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(SlidePanel), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsArrange));

    private readonly Border _mark = new();
    private Rect _from = Rect.Empty;
    private Rect _shown = Rect.Empty;

    public SlidePanel()
    {
        AddVisualChild(_mark); // логическим не делаем: Panel о нём не знает, и до плашки не дошли бы цвета темы
        AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, _) => Slide()));
    }

    public Orientation Orientation { get; set; } = Orientation.Horizontal;

    /// <summary>Имя кисти, которой закрашена плашка.</summary>
    public string Mark
    {
        get;
        set
        {
            field = value;
            _mark.SetResourceReference(Border.BackgroundProperty, value);
        }
    } = "";

    public double MarkRadius
    {
        get => _mark.CornerRadius.TopLeft;
        set => _mark.CornerRadius = new CornerRadius(value);
    }

    private double Progress => (double)GetValue(ProgressProperty);

    protected override int VisualChildrenCount => base.VisualChildrenCount + 1;

    protected override Visual GetVisualChild(int index) => index == 0 ? _mark : base.GetVisualChild(index - 1);

    private void Slide()
    {
        if (IsLoaded && !_shown.IsEmpty)
        {
            _from = _shown;
            Motion.Play(this, ProgressProperty, 0, 1, 260);
        }

        InvalidateArrange();
    }

    protected override Size MeasureOverride(Size available)
    {
        var isRow = Orientation == Orientation.Horizontal;
        var (width, height) = (0d, 0d);
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(isRow ? new Size(double.PositiveInfinity, available.Height) : new Size(available.Width, double.PositiveInfinity));
            var size = child.DesiredSize;
            (width, height) = isRow ? (width + size.Width, Math.Max(height, size.Height)) : (Math.Max(width, size.Width), height + size.Height);
        }

        _mark.Measure(new Size(width, height));
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var place = 0d;
        var target = Rect.Empty;
        foreach (UIElement child in InternalChildren)
        {
            var size = child.DesiredSize;
            var slot = Orientation == Orientation.Horizontal ? new Rect(place, 0, size.Width, final.Height) : new Rect(0, place, final.Width, size.Height);
            child.Arrange(slot);
            place += Orientation == Orientation.Horizontal ? size.Width : size.Height;
            if (child is ToggleButton { IsChecked: true, Margin: var margin })
            {
                target = new Rect(slot.X + margin.Left, slot.Y + margin.Top, slot.Width - margin.Left - margin.Right, slot.Height - margin.Top - margin.Bottom);
            }
        }

        var share = _from.IsEmpty ? 1 : Progress;
        _shown = target.IsEmpty || share >= 1 ? target : new Rect(
            Between(_from.X, target.X), Between(_from.Y, target.Y), Between(_from.Width, target.Width), Between(_from.Height, target.Height));
        _mark.Arrange(_shown.IsEmpty ? default : _shown);
        return final;

        double Between(double from, double to) => from + ((to - from) * share);
    }
}

/// <summary>
/// Ползунок: щелчок по дорожке плавно ведёт бегунок к месту щелчка, и его сразу можно тянуть дальше.
/// Под курсором бегунок слегка растёт.
/// </summary>
internal sealed class SmoothSlider : Slider
{
    private const int GlideTime = 220;

    private bool _follows;
    private bool _gliding;
    private double _target;

    private Track? Track => GetTemplateChild("PART_Track") as Track;

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Track is not { Thumb.IsMouseOver: false } track)
        {
            Stop();
            base.OnPreviewMouseLeftButtonDown(e); // за сам бегунок тянет стандартный ползунок
            return;
        }

        Focus();
        _follows = CaptureMouse();
        Glide(ValueAt(track, e));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_follows || Track is not { } track || ValueAt(track, e) is var value && value == _target)
        {
            return;
        }

        if (_gliding)
        {
            Glide(value);
        }
        else
        {
            Value = _target = value;
        }
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        if (_follows)
        {
            ReleaseMouseCapture();
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _follows &= IsMouseCaptured;
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsMouseOverProperty || e.Property == IsMouseCaptureWithinProperty)
        {
            Grow(IsMouseCaptureWithin ? 1.22 : IsMouseOver ? 1.1 : 1);
        }
    }

    private static double Share(Track track, MouseEventArgs e)
    {
        var thumb = track.Thumb.ActualWidth;
        return Math.Clamp((e.GetPosition(track).X - (thumb / 2)) / Math.Max(1, track.ActualWidth - thumb), 0, 1);
    }

    private double ValueAt(Track track, MouseEventArgs e) => Minimum + (Share(track, e) * (Maximum - Minimum));

    /// <summary>Ведёт само значение, поэтому стекло на экране меняется вместе с бегунком.</summary>
    private void Glide(double value)
    {
        _target = value;
        if (!Motion.IsOn)
        {
            Value = value;
            return;
        }

        var from = Value;
        var animation = new DoubleAnimation(from, value, TimeSpan.FromMilliseconds(GlideTime))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        animation.Completed += (_, _) =>
        {
            if (_gliding && value == _target)
            {
                Stop();
            }
        };
        _gliding = true;
        BeginAnimation(ValueProperty, animation);
    }

    private void Stop()
    {
        if (!_gliding)
        {
            return;
        }

        _gliding = false;
        Value = _target; // сначала настоящее значение, потом снимаем анимацию: иначе бегунок на миг вернётся назад
        BeginAnimation(ValueProperty, null);
    }

    private void Grow(double scale)
    {
        if (Track?.Thumb is not { } thumb)
        {
            return;
        }

        if (thumb.RenderTransform is not ScaleTransform { IsFrozen: false } transform)
        {
            thumb.RenderTransformOrigin = new Point(0.5, 0.5);
            thumb.RenderTransform = transform = new ScaleTransform();
        }

        var from = transform.ScaleX;
        (transform.ScaleX, transform.ScaleY) = (scale, scale);
        Motion.Play(transform, ScaleTransform.ScaleXProperty, from, scale, 160);
        Motion.Play(transform, ScaleTransform.ScaleYProperty, from, scale, 160);
    }
}
