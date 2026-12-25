using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>Мелкие части, одинаковые на всех панелях: заголовки разделов и подсказки о клавишах.</summary>
internal static class Parts
{
    /// <summary>Заголовок раздела внутри списка.</summary>
    public static void Heading(Canvas canvas, Theme theme, string text, Box box) =>
        canvas.Text(text, box, 11.5f, theme.Secondary, FontWeight.SemiBold);

    /// <summary>Подсказки «клавиша — действие» в одну строку слева направо.</summary>
    /// <param name="width">Сколько места есть: подсказки, которые не помещаются, пропускаются.</param>
    public static void Keys(Canvas canvas, Theme theme, float x, float centerY, float width, params (string Key, string Action)[] hints)
    {
        var limit = x + width;
        foreach (var (key, action) in hints)
        {
            var cap = Math.Max(18f, canvas.Measure(key, 10.5f, FontWeight.SemiBold) + 10f);
            var label = canvas.Measure(action, 11.5f) + 2f;
            if (x + cap + 6f + label > limit)
            {
                return;
            }

            var box = Box.Centered(x + (cap / 2f), centerY, cap, 17f);
            canvas.Fill(box, 5f, theme.Control);
            canvas.Text(key, box, 10.5f, theme.Secondary, FontWeight.SemiBold, Align.Center);
            canvas.Text(action, new Box(box.Right + 6f, centerY - 9f, label, 18f), 11.5f, theme.Tertiary);
            x = box.Right + 6f + label + 14f;
        }
    }
}
