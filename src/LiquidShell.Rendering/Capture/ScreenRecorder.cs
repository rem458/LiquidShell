using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using LiquidShell.Core.Media;
using LiquidShell.Native;
using LiquidShell.Native.Devices;
using LiquidShell.Rendering.Composition;
using Vortice;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;

namespace LiquidShell.Rendering.Capture;

/// <summary>Идущая запись.</summary>
public interface IScreenRecorder : IDisposable
{
    /// <summary>Сколько уже записано.</summary>
    TimeSpan Elapsed { get; }

    /// <summary>Завершается, когда файл готов: null — всё удалось, иначе причина неудачи.</summary>
    Task<string?> Finished { get; }

    /// <summary>Заканчивает запись. Файл дописывается ещё долю секунды.</summary>
    void Stop();
}

/// <summary>
/// Записывает экран, его часть или окно в MP4. Кадры и звук собирает один поток, кодирует сама Windows,
/// на видеокарте, если та умеет. Свои графические устройства: запись не мешает отрисовке оболочки.
/// </summary>
public sealed class ScreenRecorder : IScreenRecorder
{
    private const int FrameRate = 60;
    private const int Chunk = SystemSound.Rate / 20; // 50 мс звука
    private static readonly TimeSpan Still = TimeSpan.FromSeconds(0.25); // неподвижный экран всё равно подтверждается
    private static readonly TimeSpan Latency = TimeSpan.FromSeconds(0.2);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private static readonly Vortice.DCommon.PixelFormat Opaque = new(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore);

    private readonly nint _window;
    private readonly NativeRect _area;
    private readonly bool _withSound;
    private readonly Action<string>? _log;
    private readonly AutoResetEvent _wake = new(false);
    private readonly TaskCompletionSource<string?> _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<(int Width, int Height)> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Stopwatch _clock = new();
    private readonly Lock _gate = new();
    private readonly ConcurrentQueue<Frame> _free = [];
    private readonly List<Frame> _frames = [];
    private Request? _video;
    private Request? _audio;
    private volatile bool _stopping;
    private volatile bool _over;
    private volatile bool _hasSound;

    /// <param name="window">Окно, которое записывать; 0 — область экрана.</param>
    /// <param name="area">Область рабочего стола или место окна, физические пиксели.</param>
    public ScreenRecorder(nint window, NativeRect area, string path, bool sound, Action<string>? log = null)
    {
        (_window, _area, _withSound, _log, Path) = (window, area, sound, log, path);
        var thread = new Thread(Run) { IsBackground = true, Name = "Запись экрана" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        _ = Encode();
    }

    private sealed record Request(MediaStreamSourceSampleRequest Value, MediaStreamSourceSampleRequestDeferral Deferral);

    /// <summary>Место в видеопамяти под один кадр.</summary>
    private sealed record Frame(ID3D11Texture2D Texture, ID2D1Bitmap1 Target, IDirect3DSurface Surface) : IDisposable
    {
        public void Dispose()
        {
            Surface.Dispose();
            Target.Dispose();
            Texture.Dispose();
        }
    }

    public string Path { get; }

    /// <summary>Сколько кадров занято в видеопамяти: нужно тестам.</summary>
    public int FrameCount => _frames.Count;

    /// <inheritdoc/>
    public TimeSpan Elapsed => _clock.Elapsed;

    /// <inheritdoc/>
    public Task<string?> Finished => _finished.Task;

    /// <inheritdoc/>
    public void Stop()
    {
        _stopping = true;
        Wake();
    }

    /// <summary>Заканчивает запись и ждёт, пока файл закроется: выход из программы не должен его испортить.</summary>
    public void Dispose()
    {
        Stop();
        _finished.Task.Wait(Patience);
    }

    // --- Кодирование --------------------------------------------------------------

    private async Task Encode()
    {
        string? error = null;
        try
        {
            var (width, height) = await _ready.Task.ConfigureAwait(false);
            await using var file = new FileStream(Path, FileMode.CreateNew, FileAccess.ReadWrite);
            using var stream = file.AsRandomAccessStream();
            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
            (profile.Video.Width, profile.Video.Height) = ((uint)width, (uint)height);
            profile.Video.Bitrate = RecordSize.Bitrate(width, height, FrameRate);
            (profile.Video.FrameRate.Numerator, profile.Video.FrameRate.Denominator) = (FrameRate, 1);
            (profile.Video.PixelAspectRatio.Numerator, profile.Video.PixelAspectRatio.Denominator) = (1, 1);
            if (!_hasSound)
            {
                profile.Audio = null;
            }

            var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
            var prepared = await transcoder.PrepareMediaStreamSourceTranscodeAsync(CreateSource(width, height), stream, profile).AsTask().ConfigureAwait(false);
            if (prepared.CanTranscode)
            {
                await prepared.TranscodeAsync().AsTask().ConfigureAwait(false);
            }
            else
            {
                error = prepared.FailureReason.ToString();
            }
        }
        catch (Exception failure)
        {
            error = failure.Message; // запись не должна уронить оболочку ни при какой ошибке
        }

        _over = true;
        Wake();
        if (error is not null)
        {
            _log?.Invoke($"Запись экрана не удалась: {error}");
        }

        _finished.TrySetResult(error);
    }

    private MediaStreamSource CreateSource(int width, int height)
    {
        var raw = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)width, (uint)height);
        (raw.FrameRate.Numerator, raw.FrameRate.Denominator) = (FrameRate, 1);
        var video = new VideoStreamDescriptor(raw);
        var source = _hasSound
            ? new MediaStreamSource(video, new AudioStreamDescriptor(AudioEncodingProperties.CreatePcm(SystemSound.Rate, 2, 16)))
            : new MediaStreamSource(video);
        source.BufferTime = TimeSpan.Zero;
        source.CanSeek = false;
        source.Starting += (_, e) => e.Request.SetActualStartPosition(TimeSpan.Zero);
        source.SampleRequested += (_, e) =>
        {
            var request = new Request(e.Request, e.Request.GetDeferral());
            lock (_gate)
            {
                if (e.Request.StreamDescriptor is AudioStreamDescriptor)
                {
                    _audio = request;
                }
                else
                {
                    _video = request;
                }
            }

            Wake();
        };
        return source;
    }

    // --- Сбор кадров и звука --------------------------------------------------------

    private void Run()
    {
        SystemSound? sound = null;
        try
        {
            using var graphics = new GraphicsDevice();
            using var capture = Open(graphics) ?? throw new InvalidOperationException("Windows не разрешает снимать это окно");
            using var context = graphics.Direct2D.CreateDeviceContext(DeviceContextOptions.None);
            var closed = false;
            capture.Closed += () => closed = true; // записываемое окно закрыли
            sound = _withSound ? OpenSound() : null;
            _hasSound = sound is not null;
            var size = RecordSize.Fit(_area.Width, _area.Height);
            var limit = Stopwatch.StartNew();
            while (!capture.Update())
            {
                if (limit.Elapsed > Patience)
                {
                    throw new TimeoutException("Windows не прислала ни одного кадра");
                }

                _wake.WaitOne(20);
            }

            sound?.Read([]); // прозвучавшее до начала не нужно
            _clock.Start();
            _ready.TrySetResult(size);
            Collect(graphics, capture, context, sound, size, () => closed);
        }
        catch (Exception error)
        {
            _ready.TrySetException(error);
            if (_ready.Task.IsCompletedSuccessfully)
            {
                _log?.Invoke($"Запись экрана прервана: {error.Message}"); // записанное до сбоя сохранится
            }
        }
        finally
        {
            sound?.Dispose();
            _clock.Stop();
            Drain();
            _frames.ForEach(frame => frame.Dispose());
        }
    }

    private void Collect(GraphicsDevice graphics, LiveCapture capture, ID2D1DeviceContext context, SystemSound? sound, (int Width, int Height) size, Func<bool> closed)
    {
        var track = new SoundTrack(SystemSound.Rate);
        List<short> heard = [];
        TimeSpan? last = null;
        var fresh = true;
        while (!_stopping && !_over && !closed())
        {
            _wake.WaitOne(8);
            fresh |= capture.Update();
            var now = _clock.Elapsed;
            if (sound is not null)
            {
                heard.Clear();
                sound.Read(heard);
                if (heard.Count > 0)
                {
                    track.Add(CollectionsMarshal.AsSpan(heard), now);
                }

                if (Peek(ref _audio) && track.Position is var position && track.Take(Chunk, now, Latency) is { } bytes)
                {
                    var sample = MediaStreamSample.CreateFromBuffer(bytes.AsBuffer(), position);
                    sample.Duration = TimeSpan.FromSeconds(Chunk / (double)SystemSound.Rate);
                    Answer(ref _audio, sample);
                }
            }

            if (Peek(ref _video) && (last is null || now - last >= (fresh ? TimeSpan.FromSeconds(0.9 / FrameRate) : Still)))
            {
                var sample = Render(graphics, capture, context, size, last is null ? TimeSpan.Zero : now);
                sample.Duration = TimeSpan.FromSeconds(1.0 / FrameRate);
                Answer(ref _video, sample);
                (last, fresh) = (last is null ? TimeSpan.Zero : now, false);
            }
        }
    }

    /// <summary>
    /// Берёт кадр, который кодировщик уже отпустил. Последние отпущенные придерживаются:
    /// видеокарта могла не успеть их дочитать.
    /// </summary>
    private Frame Rent(GraphicsDevice graphics, ID2D1DeviceContext context, (int Width, int Height) size)
    {
        const int resting = 4;
        if (_free.Count > resting && _free.TryDequeue(out var free))
        {
            return free;
        }

        var texture = graphics.Device.CreateTexture2D(new Texture2DDescription(
            Format.B8G8R8A8_UNorm, (uint)size.Width, (uint)size.Height, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
        using var surface = texture.QueryInterface<IDXGISurface>();
        var frame = new Frame(
            texture, context.CreateBitmapFromDxgiSurface(surface, new BitmapProperties1(Opaque, 96, 96, BitmapOptions.Target | BitmapOptions.CannotDraw)),
            VideoSurface.Wrap(surface));
        _frames.Add(frame);
        return frame;
    }

    private MediaStreamSample Render(GraphicsDevice graphics, LiveCapture capture, ID2D1DeviceContext context, (int Width, int Height) size, TimeSpan time)
    {
        var source = capture.Texture!;
        var frame = Rent(graphics, context, size);
        using var from = source.Texture.QueryInterface<IDXGISurface>();
        using var picture = context.CreateBitmapFromDxgiSurface(from, new BitmapProperties1(Opaque));

        // Окно могут растянуть во время записи: кадр прежнего размера, а картинка вписывается в него
        var part = _window != 0
            ? new Rect(0, 0, source.Width, source.Height)
            : new Rect(_area.Left - capture.Bounds.Left, _area.Top - capture.Bounds.Top, _area.Width, _area.Height);
        var scale = Math.Min(size.Width / part.Width, size.Height / part.Height);
        var (width, height) = (part.Width * scale, part.Height * scale);
        var exact = Math.Abs(scale - 1f) < 0.004f; // разница в точку из-за чётности не должна размывать текст
        var place = exact
            ? new Rect(0, 0, part.Width, part.Height)
            : new Rect((size.Width - width) / 2f, (size.Height - height) / 2f, width, height);
        context.Target = frame.Target;
        context.BeginDraw();
        context.Clear(new Color4(0f, 0f, 0f, 1f));
        context.DrawBitmap(picture, new RawRectF(place.X, place.Y, place.Right, place.Bottom), 1f,
            exact ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityCubic, new RawRectF(part.X, part.Y, part.Right, part.Bottom), null);
        context.EndDraw().CheckError();
        context.Target = null;
        graphics.Context.Flush();

        var sample = MediaStreamSample.CreateFromDirect3D11Surface(frame.Surface, time);
        sample.Processed += (_, _) => _free.Enqueue(frame);
        return sample;
    }

    private LiveCapture? Open(GraphicsDevice graphics) => _window != 0
        ? LiveCapture.OfWindow(graphics, _window, _area, _wake, TimeSpan.FromSeconds(1.0 / FrameRate), cursor: true)
        : LiveCapture.OfMonitor(
            graphics, Win32.MonitorFromPoint(new NativePoint { X = (_area.Left + _area.Right) / 2, Y = (_area.Top + _area.Bottom) / 2 }, 2), _wake, cursor: true);

    /// <summary>Без звука запись всё равно полезна.</summary>
    private SystemSound? OpenSound()
    {
        try
        {
            return new SystemSound();
        }
        catch (Exception error)
        {
            _log?.Invoke($"Запись идёт без звука: {error.Message}");
            return null;
        }
    }

    private bool Peek(ref Request? request)
    {
        lock (_gate)
        {
            return request is not null;
        }
    }

    private void Answer(ref Request? slot, MediaStreamSample? sample)
    {
        Request? request;
        lock (_gate)
        {
            (request, slot) = (slot, null);
        }

        if (request is not null)
        {
            request.Value.Sample = sample;
            request.Deferral.Complete();
        }
    }

    /// <summary>Отвечает «больше ничего не будет», пока кодировщик не закончит.</summary>
    private void Drain()
    {
        var limit = Stopwatch.StartNew();
        while (!_over && limit.Elapsed < TimeSpan.FromSeconds(30))
        {
            Answer(ref _video, null);
            Answer(ref _audio, null);
            _wake.WaitOne(20);
        }
    }

    private void Wake() => _wake.Set();
}
