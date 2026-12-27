using System.Runtime.InteropServices;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace LiquidShell.Native.Shell;

/// <summary>Уведомление из центра уведомлений Windows.</summary>
public sealed record SystemNotification(uint Id, string AppId, string AppName, string Title, string Text, DateTime Time);

/// <summary>Центр уведомлений Windows. Методы медленные, вызывать в фоне.</summary>
public static unsafe partial class Notifications
{
    /// <summary>Спрашивает у Windows доступ, если пользователь ещё не решил.</summary>
    /// <returns>false, если доступ запрещён в параметрах конфиденциальности.</returns>
    public static bool RequestAccess()
    {
        var listener = UserNotificationListener.Current;
        var status = listener.GetAccessStatus();
        if (status == UserNotificationListenerAccessStatus.Unspecified)
        {
            status = listener.RequestAccessAsync().AsTask().GetAwaiter().GetResult();
        }

        return status == UserNotificationListenerAccessStatus.Allowed;
    }

    /// <summary>Доступ уже есть. Ничего не спрашивает.</summary>
    public static bool IsAllowed => UserNotificationListener.Current.GetAccessStatus() == UserNotificationListenerAccessStatus.Allowed;

    /// <summary>Уведомления, начиная с последнего.</summary>
    public static IReadOnlyList<SystemNotification> Read()
    {
        var result = new List<SystemNotification>();
        foreach (var item in UserNotificationListener.Current.GetNotificationsAsync(NotificationKinds.Toast).AsTask().GetAwaiter().GetResult())
        {
            try
            {
                var lines = item.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric)?.GetTextElements()
                    .Select(line => line.Text.Trim()).Where(line => line.Length > 0).ToArray() ?? [];
                var app = item.AppInfo;
                result.Add(new SystemNotification(
                    item.Id, app?.AppUserModelId ?? "", app?.DisplayInfo?.DisplayName ?? Tr("Программа"),
                    lines.FirstOrDefault() ?? Tr("Новое уведомление"), string.Join("\n", lines.Skip(1)), item.CreationTime.LocalDateTime));
            }
            catch (COMException)
            {
                // Программу удалили, а её уведомление осталось
            }
        }

        return [.. result.OrderByDescending(item => item.Time)];
    }

    public static void Remove(IEnumerable<uint> ids)
    {
        foreach (var id in ids)
        {
            try
            {
                UserNotificationListener.Current.RemoveNotification(id);
            }
            catch (Exception error) when (error is COMException or ArgumentException)
            {
                // Уже удалено самой программой
            }
        }
    }

    /// <summary>Убирает все уведомления. Если Windows не может сделать это разом, убирает по одному.</summary>
    public static void Clear()
    {
        try
        {
            UserNotificationListener.Current.ClearNotifications();
        }
        catch (COMException)
        {
            Remove(Read().Select(item => item.Id));
        }
    }

    /// <summary>
    /// Включает или выключает «Не беспокоить» в самой Windows: уведомления не всплывают и не звучат, но собираются в центре.
    /// Описания у этой возможности нет, поэтому после обновления Windows она может отказать.
    /// </summary>
    /// <param name="log">Записывает причину неудачи.</param>
    /// <returns>false, если Windows не послушалась.</returns>
    public static bool SetDoNotDisturb(bool on, Action<string>? log = null)
    {
        try
        {
            var settings = (IQuietHours)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid("F53321FA-34F8-4B7F-B9A3-361877CB94CF"), throwOnError: true)!)!;
            var profile = "Microsoft.QuietHoursProfile." + (on ? "PriorityOnly" : "Unrestricted");
            var result = settings.SetProfile(profile);
            if (result < 0)
            {
                log?.Invoke($"«Не беспокоить»: код {result:X8}");
            }

            return result >= 0;
        }
        catch (Exception error) when (error is COMException or InvalidCastException)
        {
            log?.Invoke($"«Не беспокоить»: {error.Message}");
            return false;
        }
    }

    /// <summary>Включён ли режим «Не беспокоить». Отвечает мгновенно.</summary>
    public static bool IsDoNotDisturb
    {
        get
        {
            ulong name = 0x0D83063EA3BF1C75; // WNF_SHEL_QUIET_MOMENT_SHELL_MODE_CHANGED
            uint stamp = 0;
            uint mode = 0;
            uint size = sizeof(uint);
            return NtQueryWnfStateData(&name, null, null, &stamp, &mode, &size) >= 0 && mode is 1 or 2;
        }
    }

    [ComImport, Guid("6BFF4732-81EC-4FFB-AE67-B6C1BC29631F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IQuietHours
    {
        [PreserveSig]
        int GetProfile([MarshalAs(UnmanagedType.LPWStr)] out string profile);

        [PreserveSig]
        int SetProfile([MarshalAs(UnmanagedType.LPWStr)] string profile);
    }

    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryWnfStateData(ulong* name, void* type, void* scope, uint* stamp, void* buffer, uint* size);
}