using LiquidShell.Core.Animation;

namespace LiquidShell.App.Shell;

/// <summary>Прокрутка содержимого панели колесом.</summary>
internal sealed class ScrollArea
{
    private Spring _offset = Create();
    private float _content;

    /// <summary>Видимая часть в координатах панели.</summary>
    public Box View { get; private set; }

    /// <summary>Где начинается содержимое с учётом прокрутки.</summary>
    public float Top => View.Y - (float)_offset.Value;

    private double Limit => Math.Max(0, _content - View.Height);

    public void Reset() => _offset = Create();

    public void Layout(Box view, float content)
    {
        (View, _content) = (view, content);
        _offset.Target = Math.Clamp(_offset.Target, 0, Limit);
    }

    public bool Step(double seconds)
    {
        if (_offset.IsSettled)
        {
            return false;
        }

        _offset.Advance(seconds, 0.2);
        return true;
    }

    public void Wheel(int delta) => _offset.Target = Math.Clamp(_offset.Target - (delta * 0.8), 0, Limit);

    /// <summary>Прокручивает так, чтобы часть содержимого стала видна целиком.</summary>
    public void Reveal(float top, float bottom)
    {
        if (top < _offset.Target)
        {
            _offset.Target = Math.Max(0, top);
        }
        else if (bottom > _offset.Target + View.Height)
        {
            _offset.Target = Math.Clamp(bottom - View.Height, 0, Limit);
        }
    }

    public bool IsVisible(Box box) => box.Bottom > View.Y && box.Y < View.Bottom;

    /// <summary>Видимая часть области: по скрытой щёлкнуть нельзя.</summary>
    public Box Clip(Box box)
    {
        var top = Math.Max(box.Y, View.Y);
        return box with { Y = top, Height = Math.Max(0f, Math.Min(box.Bottom, View.Bottom) - top) };
    }

    public void DrawBar(Canvas canvas, Theme theme)
    {
        if (Limit <= 0)
        {
            return;
        }

        var height = Math.Max(24f, View.Height * View.Height / _content);
        var y = View.Y + ((View.Height - height) * (float)Math.Clamp(_offset.Value / Limit, 0, 1));
        canvas.Fill(new Box(View.Right - 5f, y, 3f, height), 1.5f, theme.Tertiary);
    }

    private static Spring Create() => new(0, response: 0.28, damping: 1.0);
}
