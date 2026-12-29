using System.IO;
using System.Media;
using LiquidShell.Core.Media;

namespace LiquidShell.App.Shell;

/// <summary>Тихие звуки оболочки. В игре и при выключенном звуке их нет.</summary>
internal sealed class Sounds(ShellController shell)
{
    private readonly Dictionary<Sound, byte[]> _files = [];
    private volatile SoundPlayer? _player;

    /// <summary>Звуки, которые должны были прозвучать: нужно тестам.</summary>
    internal List<Sound> Played { get; } = [];

    public void Play(Sound sound)
    {
        var options = shell.Host.Settings.Shell.Lively;
        if (shell.Host.IsSuspended || shell.Audio is { Available: true, Muted: true } || !(sound == Sound.Tick ? options.VolumeSound : options.Sounds))
        {
            return;
        }

        if (shell.Host.IsHeadless)
        {
            Played.Add(sound);
            return;
        }

        if (!_files.TryGetValue(sound, out var file))
        {
            file = _files[sound] = Chime.Create(sound);
        }

        shell.Host.Background(() =>
        {
            // Новый звук обрывает прежний, поэтому частые щелчки громкости не копятся
            var player = new SoundPlayer(new MemoryStream(file));
            player.Load();
            player.Play();
            _player = player; // пока звук идёт, его данные должны оставаться в памяти
        });
    }
}
