using System.Runtime.InteropServices;
using LiquidShell.Rendering.Composition;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Core;
using Windows.Media.Playback;
using WinRT;

namespace LiquidShell.Rendering.Capture;

/// <summary>
/// Проигрывает файл и отдаёт кадры текстурой, чтобы видео лежало внутри стеклянной панели.
/// Декодирует сама Windows, на видеокарте, если та умеет.
/// </summary>
public sealed partial class VideoSurface : IDisposable
{
    private readonly MediaPlayer _player;
    private readonly MediaSource _source;
    private readonly Action _changed;
    private RenderTexture? _texture;
    private IDirect3DSurface? _target;
    private volatile bool _disposed;

    /// <param name="changed">Пришёл новый кадр, стала известна длина или случилась ошибка. Вызывается в чужом потоке.</param>
    public VideoSurface(string path, Action changed)
    {
        _changed = changed;
        _source = MediaSource.CreateFromUri(new Uri(path));
        _player = new MediaPlayer { IsVideoFrameServerEnabled = true, IsLoopingEnabled = false, AutoPlay = true };
        _player.CommandManager.IsEnabled = false; // просмотр файла не должен занимать кнопки проигрывателя
        _player.VideoFrameAvailable += (_, _) => Notify();
        _player.MediaOpened += (_, _) => Notify();
        _player.MediaEnded += (_, _) => Notify();
        _player.MediaFailed += (_, e) =>
        {
            Error = e.ErrorMessage is { Length: > 0 } text ? text : e.Error.ToString();
            Notify();
        };
        _player.Source = _source;
    }

    /// <summary>Почему файл не проигрывается, или null.</summary>
    public string? Error { get; private set; }

    /// <summary>Размер кадра; нули, пока файл не открыт или если в нём нет видео.</summary>
    public (int Width, int Height) Size => ((int)_player.PlaybackSession.NaturalVideoWidth, (int)_player.PlaybackSession.NaturalVideoHeight);

    public TimeSpan Duration => _player.PlaybackSession.NaturalDuration;

    public bool IsPlaying => _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;

    public TimeSpan Position
    {
        get => _player.PlaybackSession.Position;
        set => _player.PlaybackSession.Position = value;
    }

    /// <summary>Текстура с последним кадром или null.</summary>
    public ID3D11Texture2D? Texture => _texture?.Texture;

    public void Toggle()
    {
        if (IsPlaying)
        {
            _player.Pause();
            return;
        }

        if (Duration > TimeSpan.Zero && Position >= Duration - TimeSpan.FromMilliseconds(200))
        {
            Position = TimeSpan.Zero;
        }

        _player.Play();
    }

    /// <summary>Забирает свежий кадр. Вызывается из потока отрисовки.</summary>
    /// <param name="width">Ширина, в которой видео показано: лишние точки не считаются.</param>
    public void Update(GraphicsDevice graphics, int width, int height)
    {
        if (Size.Width == 0 || width < 1 || height < 1)
        {
            return;
        }

        if (_texture is null || _texture.Width != width || _texture.Height != height)
        {
            ReleaseGraphics();
            RenderTexture.Ensure(ref _texture, graphics.Device, (uint)width, (uint)height);
            using var surface = _texture!.Texture.QueryInterface<IDXGISurface>();
            _target = Wrap(surface);
        }

        _player.CopyFrameToVideoSurface(_target);
    }

    /// <summary>Освобождает кадр: видеокарта перезапущена. Следующий <see cref="Update"/> создаст его заново.</summary>
    public void ReleaseGraphics()
    {
        _target?.Dispose();
        _texture?.Dispose();
        (_target, _texture) = (null, null);
    }

    private void Notify()
    {
        if (!_disposed)
        {
            _changed();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _player.Source = null;
        _player.Dispose();
        _source.Dispose();
        ReleaseGraphics();
    }

    /// <summary>Поверхность в виде, понятном проигрывателю и кодировщику Windows.</summary>
    internal static IDirect3DSurface Wrap(IDXGISurface surface)
    {
        Marshal.ThrowExceptionForHR(CreateDirect3D11SurfaceFromDXGISurface(surface.NativePointer, out var pointer));
        try
        {
            return MarshalInterface<IDirect3DSurface>.FromAbi(pointer);
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    [LibraryImport("d3d11.dll")]
    private static partial int CreateDirect3D11SurfaceFromDXGISurface(nint surface, out nint result);
}
