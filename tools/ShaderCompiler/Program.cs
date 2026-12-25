using System.Runtime.InteropServices;
using System.Text;

// Использование: ShaderCompiler <папка вывода> <файл.hlsl:точка входа:профиль>...
// Компилятор d3dcompiler_47.dll входит в состав Windows.
if (args.Length < 2)
{
    Console.Error.WriteLine("Ожидались папка вывода и список шейдеров");
    return 2;
}

Directory.CreateDirectory(args[0]);
foreach (var item in args.Skip(1))
{
    // Путь может начинаться с буквы диска, поэтому разбираем с конца
    var profileAt = item.LastIndexOf(':');
    var entryAt = item.LastIndexOf(':', profileAt - 1);
    var (file, entry, profile) = (item[..entryAt], item[(entryAt + 1)..profileAt], item[(profileAt + 1)..]);

    var bytecode = ShaderCompiler.Compile(file, entry, profile, out var messages);
    if (bytecode is null)
    {
        // Такой формат понимают MSBuild и среды разработки
        Console.Error.WriteLine($"{file}: error HLSL: {entry}: {messages}");
        return 1;
    }

    File.WriteAllBytes(Path.Combine(args[0], entry + ".cso"), bytecode);
}

return 0;

internal static unsafe partial class ShaderCompiler
{
    private const uint OptimizationLevel3 = 1 << 15;
    private const uint WarningsAreErrors = 1 << 18;

    [LibraryImport("d3dcompiler_47.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int D3DCompileFromFile(
        string file, nint defines, nint include, byte* entry, byte* target,
        uint flags1, uint flags2, out nint code, out nint errors);

    public static byte[]? Compile(string file, string entry, string profile, out string messages)
    {
        const nint standardInclude = 1; // D3D_COMPILE_STANDARD_FILE_INCLUDE
        int result;
        nint code, errors;
        fixed (byte* entryName = Encoding.ASCII.GetBytes(entry + '\0'))
        fixed (byte* profileName = Encoding.ASCII.GetBytes(profile + '\0'))
        {
            result = D3DCompileFromFile(
                file, 0, standardInclude, entryName, profileName,
                OptimizationLevel3 | WarningsAreErrors, 0, out code, out errors);
        }

        messages = errors != 0 ? Encoding.ASCII.GetString(Take(errors)).TrimEnd('\0', '\n') : $"0x{result:X8}";
        if (result < 0)
        {
            return null;
        }

        return Take(code);
    }

    /// <summary>Копирует содержимое ID3DBlob и освобождает его.</summary>
    private static byte[] Take(nint blob)
    {
        var table = *(nint**)blob;
        var pointer = ((delegate* unmanaged<nint, byte*>)table[3])(blob);
        var size = ((delegate* unmanaged<nint, nuint>)table[4])(blob);
        var data = new ReadOnlySpan<byte>(pointer, (int)size).ToArray();
        Marshal.Release(blob);
        return data;
    }
}
