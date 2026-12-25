namespace LiquidShell.Native.Windows;

/// <summary>Узнаёт программы для снимков экрана: пока они работают, панели должны быть видны на снимке.</summary>
public static class ScreenshotTools
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "SnippingTool.exe", "ScreenClippingHost.exe", "ScreenSketch.exe", "Lightshot.exe", "ShareX.exe", "Greenshot.exe",
        "PicPick.exe", "Flameshot.exe", "Snipaste.exe", "Monosnap.exe",
    };

    public static bool Owns(nint window) => window != 0 && WindowInspector.ProcessName(window) is { } name && Names.Contains(name);

    /// <summary>Затемнение, на котором выделяют область снимка: закрывает весь экран.</summary>
    public static bool IsOverlay(nint window) => WindowInspector.IsShown(window) && WindowInspector.CoversMonitor(window) && Owns(window);

    /// <summary>Идёт ли сейчас снимок.</summary>
    public static bool IsActive() =>
        Owns(Win32.GetForegroundWindow()) || WindowInspector.TopLevelWindows().Any(IsOverlay);
}