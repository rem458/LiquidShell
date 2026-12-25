using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LiquidShell.Native.Shell;

/// <summary>
/// Запускает процесс от имени Проводника, а не текущей программы. Такой процесс переживает
/// «Завершить дерево процессов» и закрытие группы, в которую входит программа.
/// </summary>
public static unsafe partial class DetachedProcess
{
    private const uint CreateProcessAccess = 0x0080;
    private const uint ExtendedStartup = 0x00080000;
    private const nuint ParentProcess = 0x00020000;

    /// <param name="path">Путь к программе.</param>
    /// <param name="arguments">Готовая строка параметров.</param>
    /// <returns>null, если запустить процесс таким способом нельзя.</returns>
    public static Process? TryStart(string path, string arguments)
    {
        // От Проводника процесс получил бы и его права, то есть потерял бы права администратора
        if (Environment.IsPrivilegedProcess)
        {
            return null;
        }

        _ = Win32.GetWindowThreadProcessId(GetShellWindow(), out var shellId);
        var shell = shellId == 0 ? 0 : Win32.OpenProcess(CreateProcessAccess, inherit: false, shellId);
        if (shell == 0)
        {
            return null;
        }

        try
        {
            nuint size = 0;
            _ = InitializeProcThreadAttributeList(0, 1, 0, ref size);
            var buffer = stackalloc byte[(int)size];
            var attributes = (nint)buffer;
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size))
            {
                return null;
            }

            try
            {
                if (!UpdateProcThreadAttribute(attributes, 0, ParentProcess, &shell, (nuint)sizeof(nint), 0, 0))
                {
                    return null;
                }

                var startup = new StartupInfo { Size = (uint)sizeof(StartupInfo), Attributes = attributes };
                var command = $"\"{path}\" {arguments}\0".ToCharArray(); // Windows может менять эту строку
                ProcessInfo created;
                fixed (char* line = command)
                {
                    if (!CreateProcess(path, line, 0, 0, false, ExtendedStartup, 0, null, &startup, &created))
                    {
                        return null;
                    }
                }

                try
                {
                    return Process.GetProcessById(created.ProcessId);
                }
                catch (Exception error) when (error is ArgumentException or Win32Exception)
                {
                    return null; // процесс уже завершился
                }
                finally
                {
                    Win32.CloseHandle(created.Thread);
                    Win32.CloseHandle(created.Process);
                }
            }
            finally
            {
                DeleteProcThreadAttributeList(attributes);
            }
        }
        finally
        {
            Win32.CloseHandle(shell);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public uint Size;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public uint X;
        public uint Y;
        public uint Width;
        public uint Height;
        public uint Columns;
        public uint Rows;
        public uint Fill;
        public uint Flags;
        public ushort Show;
        public ushort ExtraSize;
        public nint Extra;
        public nint Input;
        public nint Output;
        public nint Error;
        public nint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public nint Process;
        public nint Thread;
        public int ProcessId;
        public int ThreadId;
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetShellWindow();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InitializeProcThreadAttributeList(nint list, int count, uint flags, ref nuint size);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateProcThreadAttribute(
        nint list, uint flags, nuint attribute, void* value, nuint size, nint previous, nint returned);

    [LibraryImport("kernel32.dll")]
    private static partial void DeleteProcThreadAttributeList(nint list);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateProcessW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcess(
        string application, char* command, nint processSecurity, nint threadSecurity,
        [MarshalAs(UnmanagedType.Bool)] bool inherit, uint flags, nint environment, string? folder,
        StartupInfo* startup, ProcessInfo* created);
}
