using System.Runtime.InteropServices;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>Шрифт из памяти, доступный только рисованию панелей.</summary>
internal sealed class PanelFontFile : IDisposable
{
    private readonly IDWriteFactory5 _factory;
    private readonly IDWriteInMemoryFontFileLoader _loader;

    public unsafe PanelFontFile(IDWriteFactory writer, byte[] data)
    {
        _factory = writer.QueryInterface<IDWriteFactory5>();
        _loader = _factory.CreateInMemoryFontFileLoader();
        _factory.RegisterFontFileLoader(_loader);
        fixed (byte* start = data)
        {
            // Владелец не указан, поэтому DirectWrite делает свою копию
            using var file = _loader.CreateInMemoryFontFileReference(_factory, (nint)start, (uint)data.Length, null!);
            using var builder = _factory.CreateFontSetBuilder();
            builder.AddFontFile(file);
            using var set = builder.CreateFontSet();
            Collection = _factory.CreateFontCollectionFromFontSet(set);
        }
    }

    public IDWriteFontCollection Collection { get; }

    public void Dispose()
    {
        Collection.Dispose();
        _factory.UnregisterFontFileLoader(_loader);
        _loader.Dispose();
        _factory.Dispose();
    }
}
