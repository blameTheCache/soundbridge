using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using SoundBridge.Core.Diagnostics;

namespace SoundBridge.Platform;

/// <summary>
/// The state of the session when this copy started. Faults seen only after sign-in cannot be reproduced on
/// demand, so the log has to say on its own how early the start was and what else was already running.
/// </summary>
internal static class StartupReport
{
    private const string Category = "App";

    public static void Write(ILog log, string[] arguments)
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            log.Info(Category, $"Process {self.Id} in session {self.SessionId}: '{Shorten(Environment.ProcessPath)}', arguments [{string.Join(' ', arguments)}], activation {AppIdentity.Activation?.ToString() ?? "none"}.");

            var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
            var taskbar = FindWindow("Shell_TrayWnd", null) != 0;
            log.Info(Category, $"Windows up for {uptime:d\\.hh\\:mm\\:ss}; taskbar {(taskbar ? "present" : "not there yet")}; {ShellAge(self.SessionId)}.");

            log.Info(Category, $"Bluetooth drivers: {BluetoothDrivers()}.");

            foreach (var other in Process.GetProcessesByName(self.ProcessName))
            {
                using (other)
                {
                    if (other.Id != self.Id)
                    {
                        log.Warn(Category, $"Another {self.ProcessName} is running: process {other.Id} in session {other.SessionId}, {Describe(other)}.");
                    }
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException
            or IOException or SecurityException or UnauthorizedAccessException)
        {
            log.Warn(Category, $"The start-up report is incomplete: {ex.Message}");
        }
    }

    /// <summary>
    /// The versions that decide how the phone's audio behaves: Windows' A2DP driver and the adapter's own
    /// driver. Microsoft's other entries in the Bluetooth class are left out.
    /// </summary>
    private static string BluetoothDrivers()
    {
        var a2dp = Path.Combine(Environment.SystemDirectory, "drivers", "BthA2dp.sys");
        var drivers = new List<string>
        {
            $"BthA2dp.sys {(File.Exists(a2dp) ? FileVersionInfo.GetVersionInfo(a2dp).FileVersion : "missing")}",
        };

        using var bluetooth = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}");
        foreach (var name in bluetooth?.GetSubKeyNames() ?? [])
        {
            // The class key also holds a "Properties" subkey that only the system may open.
            if (!int.TryParse(name, out _))
            {
                continue;
            }

            using var driver = bluetooth!.OpenSubKey(name);
            if (driver?.GetValue("ProviderName") is string provider && provider != "Microsoft")
            {
                var entry = $"{driver.GetValue("DriverDesc")} {driver.GetValue("DriverVersion")}";
                if (!drivers.Contains(entry))
                {
                    drivers.Add(entry);
                }
            }
        }

        return string.Join("; ", drivers);
    }

    /// <summary>How long ago the desktop appeared, which tells a start at sign-in from a later one.</summary>
    private static string ShellAge(int session)
    {
        DateTime? earliest = null;
        foreach (var shell in Process.GetProcessesByName("explorer"))
        {
            using (shell)
            {
                try
                {
                    if (shell.SessionId == session && (earliest is null || shell.StartTime < earliest))
                    {
                        earliest = shell.StartTime;
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    // It exited, or belongs to someone else.
                }
            }
        }

        return earliest is { } started
            ? $"Explorer started {(DateTime.Now - started).TotalSeconds:F0} s ago"
            : "Explorer is not running";
    }

    private static string Describe(Process process)
    {
        try
        {
            return $"started {process.StartTime:HH:mm:ss}, '{Shorten(process.MainModule?.FileName)}'";
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            return "details not readable";
        }
    }

    /// <summary>People post these logs, and the profile folder carries their Windows user name.</summary>
    private static string Shorten(string? path)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return path is null ? "unknown"
            : profile.Length > 0 ? path.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase)
            : path;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string className, string? windowName);
}
