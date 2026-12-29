using LiquidShell.Core.Settings;

namespace LiquidShell.App.Shell;

/// <summary>
/// Точка у Dock, к которой крепится меню, миниатюры или папка: панель стоит над ней, а если Dock сбоку — рядом.
/// </summary>
internal readonly record struct DockAnchor(float X, float Y, DockSide Side)
{
    /// <summary>Место панели такого размера, целиком на экране.</summary>
    public Box Place(float width, float height, float screenWidth, float screenHeight)
    {
        const float margin = 8f;
        var x = Side switch
        {
            DockSide.Left => X,
            DockSide.Right => X - width,
            _ => Math.Clamp(X - (width / 2f), margin, Math.Max(margin, screenWidth - width - margin)),
        };
        var y = Side == DockSide.Bottom
            ? Y - height
            : Math.Clamp(Y - (height / 2f), TopBar.Height + margin, Math.Max(TopBar.Height + margin, screenHeight - height - margin));
        return new Box(MathF.Round(x), MathF.Round(y), width, height);
    }
}

/// <summary>Значок, в который втягивается окно: отрезок вдоль края экрана и расстояние поперёк. Физические пиксели.</summary>
internal readonly record struct DockSpot(DockSide Side, float From, float To, float Depth);
