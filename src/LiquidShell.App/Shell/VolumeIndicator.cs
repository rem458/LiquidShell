using LiquidShell.Core.Settings;
using LiquidShell.Native.Shell;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>Показывает громкость, пока её меняют клавишами.</summary>
internal sealed class VolumeIndicator : GlassPanel
{
    private const float PanelWidth = 260f;
    private const float PanelHeight = 48f;

    private readonly ShellController _shell;
    private readonly ShellTimer _hide;

    public VolumeIndicator(ShellController shell)
        : base(shell.Host, "LiquidShell.Volume")
    {
        _shell = shell;
        _hide = Host.Every(1.4, Hide);
        _hide.Enabled = false;
        shell.StateChanged += () =>
        {
            if (IsOpen)
            {
                Invalidate();
            }
        };
    }

    protected override GlassPreset Preset => Host.Settings.ControlCenter with { CornerRadius = PanelHeight / 2f };

    protected override float OverlayStrength => Math.Min(1f, Host.Settings.GlassTint + 0.15f);

    protected override System.Numerics.Vector2 EntranceOrigin => new(0.5f, 1f);

    public void Change(VolumeKey key)
    {
        if (key == VolumeKey.Mute)
        {
            _shell.ToggleMuted();
        }
        else
        {
            _shell.ChangeVolume(key == VolumeKey.Up ? 0.02f : -0.02f);
        }

        if (!_shell.ControlCenter.IsOpen) // там громкость и так видна
        {
            SetArea(new Box(MathF.Round((Host.ScreenWidth - PanelWidth) / 2f), Host.ScreenHeight - 176f, PanelWidth, PanelHeight));
            Open();
            _hide.Restart();
        }
    }

    private void Hide()
    {
        _hide.Enabled = false;
        Close();
    }

    protected override void Draw(Canvas canvas)
    {
        var audio = _shell.Audio;
        var level = audio.Muted || !audio.Available ? 0f : Math.Clamp(audio.Volume, 0f, 1f);
        canvas.Glyph(TopBar.VolumeGlyph(audio), new Box(12f, 0f, 32f, Area.Height), 17f, Theme.Text);
        var track = new Box(52f, (Area.Height / 2f) - 3f, Area.Width - 116f, 6f);
        canvas.Fill(track, 3f, Theme.ControlStrong);
        if (level > 0f)
        {
            canvas.Fill(track with { Width = Math.Max(6f, track.Width * level) }, 3f, Theme.Text);
        }

        canvas.Text(
            MathF.Round(level * 100f).ToString(Texts.Culture), new Box(track.Right + 8f, 0f, 40f, Area.Height), 13f, Theme.Secondary,
            FontWeight.SemiBold, Align.Center);
    }
}
