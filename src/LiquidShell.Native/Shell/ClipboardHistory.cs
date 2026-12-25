using System.Runtime.InteropServices.WindowsRuntime;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace LiquidShell.Native.Shell;

/// <summary>Запись журнала буфера обмена: текст или картинка.</summary>
/// <param name="Image">Уменьшенная картинка для показа.</param>
/// <param name="Time">Когда скопировано; у закреплённого не запоминается.</param>
public sealed record ClipboardEntry(string Id, string? Text, IconImage? Image, DateTimeOffset? Time = null);

/// <summary>Журнал буфера обмена Windows. Методы медленные, вызывать в фоне.</summary>
public static class ClipboardHistory
{
    public static bool IsEnabled => Clipboard.IsHistoryEnabled();

    /// <summary>Записи, начиная с последней.</summary>
    /// <param name="width">Наибольшая ширина картинок, физические пиксели.</param>
    public static IReadOnlyList<ClipboardEntry> Read(int width, int height)
    {
        var result = new List<ClipboardEntry>();
        foreach (var item in Items())
        {
            try
            {
                if (item.Content.Contains(StandardDataFormats.Text))
                {
                    var text = Wait(item.Content.GetTextAsync());
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        result.Add(new ClipboardEntry(item.Id, text, null, item.Timestamp));
                    }
                }
                else if (item.Content.Contains(StandardDataFormats.Bitmap))
                {
                    using var stream = Wait(Wait(item.Content.GetBitmapAsync()).OpenReadAsync());
                    result.Add(new ClipboardEntry(item.Id, null, Decode(stream, width, height), item.Timestamp));
                }
            }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
            {
                // Запись успели удалить или её формат не читается: остальные показать можно
            }
        }

        return result;
    }

    /// <summary>Делает запись текущим содержимым буфера.</summary>
    public static bool Select(string id) =>
        Find(id) is { } item && Clipboard.SetHistoryItemAsContent(item) == SetHistoryItemAsContentStatus.Success;

    public static void Delete(string id)
    {
        if (Find(id) is { } item)
        {
            Clipboard.DeleteItemFromHistory(item);
        }
    }

    /// <summary>Удаляет всё, кроме закреплённого в самой Windows.</summary>
    public static void Clear() => Clipboard.ClearHistory();

    /// <summary>Картинка целиком в формате PNG.</summary>
    public static byte[]? ReadPng(string id)
    {
        if (Find(id) is not { } item)
        {
            return null;
        }

        using var source = Wait(Wait(item.Content.GetBitmapAsync()).OpenReadAsync());
        using var bitmap = Wait(Wait(BitmapDecoder.CreateAsync(source)).GetSoftwareBitmapAsync());
        using var target = new InMemoryRandomAccessStream();
        var encoder = Wait(BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, target));
        encoder.SetSoftwareBitmap(bitmap);
        encoder.FlushAsync().AsTask().GetAwaiter().GetResult();
        return ReadAll(target);
    }

    public static IconImage Decode(byte[] png, int width, int height)
    {
        using var stream = new InMemoryRandomAccessStream();
        stream.WriteAsync(png.AsBuffer()).AsTask().GetAwaiter().GetResult();
        stream.Seek(0);
        return Decode(stream, width, height);
    }

    /// <param name="respectRotation">Повернуть снимок так, как его держали.</param>
    internal static IconImage Decode(IRandomAccessStream stream, int width, int height, bool respectRotation = false)
    {
        var decoder = Wait(BitmapDecoder.CreateAsync(stream));
        var isTurned = respectRotation && decoder.OrientedPixelWidth != decoder.PixelWidth;
        if (isTurned)
        {
            (width, height) = (height, width);
        }

        var scale = Math.Min(1.0, Math.Min(width / (double)decoder.PixelWidth, height / (double)decoder.PixelHeight));
        var size = ((uint)Math.Max(1, decoder.PixelWidth * scale), (uint)Math.Max(1, decoder.PixelHeight * scale));
        var transform = new BitmapTransform { ScaledWidth = size.Item1, ScaledHeight = size.Item2, InterpolationMode = BitmapInterpolationMode.Fant };
        var pixels = Wait(decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            respectRotation ? ExifOrientationMode.RespectExifOrientation : ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.DoNotColorManage));
        return isTurned
            ? new IconImage((int)size.Item2, (int)size.Item1, pixels.DetachPixelData())
            : new IconImage((int)size.Item1, (int)size.Item2, pixels.DetachPixelData());
    }

    private static byte[] ReadAll(InMemoryRandomAccessStream stream)
    {
        var data = new byte[stream.Size];
        stream.Seek(0);
        stream.ReadAsync(data.AsBuffer(), (uint)data.Length, InputStreamOptions.None).AsTask().GetAwaiter().GetResult();
        return data;
    }

    private static ClipboardHistoryItem? Find(string id) => Items().FirstOrDefault(item => item.Id == id);

    private static IReadOnlyList<ClipboardHistoryItem> Items()
    {
        var result = Wait(Clipboard.GetHistoryItemsAsync());
        return result.Status == ClipboardHistoryItemsResultStatus.Success ? result.Items : [];
    }

    private static T Wait<T>(global::Windows.Foundation.IAsyncOperation<T> operation) => operation.AsTask().GetAwaiter().GetResult();
}