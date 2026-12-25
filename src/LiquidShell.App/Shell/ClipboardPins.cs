using System.IO;
using System.Text.Json;

namespace LiquidShell.App.Shell;

/// <summary>Закреплённая запись. Без текста — картинка в соседнем файле.</summary>
internal sealed record ClipboardPin(string Id, string? Text);

/// <summary>
/// Закреплённые записи буфера обмена. Закреплённое в самой Windows программам не видно,
/// поэтому список свой. На диск попадает только то, что закрепил пользователь.
/// Методы медленные, вызывать в фоне.
/// </summary>
internal sealed class ClipboardPins(string folder)
{
    private readonly Lock _gate = new();

    private string ListFile => Path.Combine(folder, "pins.json");

    public IReadOnlyList<ClipboardPin> Load()
    {
        lock (_gate)
        {
            try
            {
                return File.Exists(ListFile) ? JsonSerializer.Deserialize<List<ClipboardPin>>(File.ReadAllText(ListFile)) ?? [] : [];
            }
            catch (JsonException)
            {
                return [];
            }
        }
    }

    public void Add(string? text, byte[]? png)
    {
        lock (_gate)
        {
            var pin = new ClipboardPin(Guid.NewGuid().ToString("N"), text);
            Directory.CreateDirectory(folder);
            if (png is not null)
            {
                File.WriteAllBytes(ImageFile(pin.Id), png);
            }

            Save(Load().Prepend(pin));
        }
    }

    public void Remove(string id)
    {
        lock (_gate)
        {
            var pins = Load();
            if (pins.Any(pin => pin.Id == id))
            {
                Save(pins.Where(pin => pin.Id != id));
                File.Delete(ImageFile(id));
            }
        }
    }

    public byte[]? ReadImage(string id) => File.Exists(ImageFile(id)) ? File.ReadAllBytes(ImageFile(id)) : null;

    private string ImageFile(string id) => Path.Combine(folder, id + ".png");

    private void Save(IEnumerable<ClipboardPin> pins)
    {
        var temporary = ListFile + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(pins.ToArray()));
        File.Move(temporary, ListFile, overwrite: true);
    }
}
