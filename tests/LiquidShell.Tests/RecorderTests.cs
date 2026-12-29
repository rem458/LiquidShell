using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LiquidShell.Core.Media;
using LiquidShell.Native;
using LiquidShell.Rendering.Capture;
using Windows.Media.Editing;
using Windows.Storage;
using Xunit;

namespace LiquidShell.Tests;

public sealed class SoundTrackTests
{
    private const int Rate = 1000;

    [Fact]
    public void Молчание_заполняется_тишиной_а_звук_остаётся_на_своём_месте()
    {
        var track = new SoundTrack(Rate);
        Assert.Null(track.Take(100, Seconds(0.2), Seconds(0.2))); // звук ещё может прийти
        Assert.All(track.Take(100, Seconds(0.31), Seconds(0.2))!, value => Assert.Equal(0, value));
        Assert.Equal(Seconds(0.1), track.Position);

        // Ничего не играло до 1,0 с, потом пришло 100 мс звука
        track.Add(Loud(100), Seconds(1.1));
        Assert.All(track.Take(900, Seconds(1.1), Seconds(0.2))!, value => Assert.Equal(0, value));
        Assert.All(track.Take(100, Seconds(1.1), Seconds(0.2))!, value => Assert.Equal(7, value));
        Assert.Equal(Seconds(1.1), track.Position);

        // Небольшая неровность доставки тишину не вставляет
        track.Add(Loud(100), Seconds(1.25));
        Assert.All(track.Take(100, Seconds(1.25), Seconds(0.2))!, value => Assert.Equal(7, value));

        static short[] Loud(int length) => [.. Enumerable.Repeat((short)0x0707, length * 2)];
        static TimeSpan Seconds(double value) => TimeSpan.FromSeconds(value);
    }

    [Theory]
    [InlineData(1920, 1080, 1920, 1080)]
    [InlineData(801, 603, 800, 602)]
    [InlineData(5120, 2880, 3840, 2160)]
    [InlineData(3440, 1440, 3440, 1440)]
    [InlineData(20, 30, 64, 64)]
    public void Размер_кадра_подходит_кодировщику(int width, int height, int frameWidth, int frameHeight) =>
        Assert.Equal((frameWidth, frameHeight), RecordSize.Fit(width, height));
}

[Trait("Категория", "Рабочий стол")]
[Collection("Рабочий стол")]
public sealed class RecorderTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Окно_записывается_в_видео(bool sound)
    {
        var path = Path.Combine(Path.GetTempPath(), $"liquidshell-record-{Guid.NewGuid():N}.mp4");
        try
        {
            var (handle, area, close) = ShowClock();
            var recorder = new ScreenRecorder(handle, area, path, sound, output.WriteLine);
            await Task.Delay(3000, TestContext.Current.CancellationToken);
            var elapsed = recorder.Elapsed;
            output.WriteLine($"Кадров в памяти: {recorder.FrameCount}");
            Assert.InRange(elapsed.TotalSeconds, 1.5, 3.1);
            Assert.InRange(recorder.FrameCount, 1, 24); // видеопамять не растёт с длиной записи
            var watch = Stopwatch.StartNew();
            recorder.Stop();
            Assert.Null(await recorder.Finished.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            output.WriteLine($"Записано {elapsed.TotalSeconds:0.00} с, дописано за {watch.ElapsedMilliseconds} мс, {new FileInfo(path).Length / 1024} КБ");
            close();

            var clip = await MediaClip.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(path));
            var video = clip.GetVideoEncodingProperties();
            output.WriteLine($"{video.Subtype} {video.Width}×{video.Height}, {clip.OriginalDuration.TotalSeconds:0.00} с, дорожек звука {clip.EmbeddedAudioTracks.Count}");
            Assert.Equal(RecordSize.Fit(area.Width, area.Height), ((int)video.Width, (int)video.Height));
            Assert.InRange(clip.OriginalDuration.TotalSeconds, elapsed.TotalSeconds - 0.4, elapsed.TotalSeconds + 0.4);
            Assert.Equal(sound ? 1 : 0, clip.EmbeddedAudioTracks.Count);
            if (Environment.GetEnvironmentVariable("LIQUIDSHELL_KEEP") is { Length: > 0 } keep)
            {
                var film = new MediaComposition();
                film.Clips.Add(clip);
                using var picture = await film.GetThumbnailAsync(TimeSpan.FromSeconds(1.5), 0, 0, VideoFramePrecision.NearestFrame);
                await using var png = File.Create(Path.Combine(keep, $"record-{sound}.jpg"));
                await picture.AsStreamForRead().CopyToAsync(png, TestContext.Current.CancellationToken);
                File.Copy(path, Path.Combine(keep, $"record-{sound}.mp4"), overwrite: true);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Небольшое окно, где всё время что-то меняется.</summary>
    private static (nint Handle, NativeRect Area, Action Close) ShowClock()
    {
        var ready = new TaskCompletionSource<(nint, NativeRect, Action)>();
        var thread = new Thread(() =>
        {
            var text = new TextBlock { FontSize = 40, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var window = new Window
            {
                Width = 420, Height = 260, Left = 40, Top = 60, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize, Background = Brushes.DarkSlateBlue, Content = text,
            };
            var clock = Stopwatch.StartNew();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Render, (_, _) => text.Text = $"{clock.ElapsedMilliseconds}", window.Dispatcher);
            window.Show();
            var handle = new WindowInteropHelper(window).Handle;
            Win32.GetWindowRect(handle, out var rect);
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => ready.SetResult((handle, rect, () => window.Dispatcher.InvokeShutdown())));
            Dispatcher.Run();
            timer.Stop();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    }
}
