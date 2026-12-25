using LiquidShell.Core.Rules;
using Microsoft.Win32;

namespace LiquidShell.Native.Shell;

/// <summary>Список «Установленные приложения»: по нему находится, чем удаляется программа.</summary>
public static class AppRemoval
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>Запись о программе или null, если уверенно её не найти.</summary>
    public static UninstallEntry? Find(InstalledApp app) =>
        app.Target is { } target && Path.IsPathRooted(target) ? UninstallEntry.Find(Read(), app.Name, target) : null;

    /// <summary>Запускает удаление. Дальше спрашивает и работает установщик самой программы.</summary>
    public static (string File, string Arguments) CommandOf(UninstallEntry entry) =>
        UninstallEntry.Split(Environment.ExpandEnvironmentVariables(entry.Command), File.Exists);

    public static IReadOnlyList<UninstallEntry> Read()
    {
        var entries = new List<UninstallEntry>();
        foreach (var (hive, view) in ((RegistryHive, RegistryView)[])
            [(RegistryHive.CurrentUser, RegistryView.Default), (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32)])
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var list = root.OpenSubKey(Key);
            foreach (var name in list?.GetSubKeyNames() ?? [])
            {
                using var item = list!.OpenSubKey(name);
                if (item is null || item.GetValue("SystemComponent") is 1)
                {
                    continue;
                }

                entries.Add(new UninstallEntry(Text("DisplayName"), Text("InstallLocation"), Text("DisplayIcon"), Text("UninstallString")));

                string Text(string value) => item.GetValue(value) as string ?? "";
            }
        }

        return entries;
    }
}
