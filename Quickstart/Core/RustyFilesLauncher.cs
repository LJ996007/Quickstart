namespace Quickstart.Core;

using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;
using Quickstart.Utils;

internal static class RustyFilesLauncher
{
    private static string? _executable;

    public static bool TryOpen(string path, bool selectItem = false)
    {
        try
        {
            if (!File.Exists(_executable))
                _executable = FindExecutable();
            if (_executable == null) return false;

            var start = new ProcessStartInfo(_executable) { UseShellExecute = false };
            start.ArgumentList.Add(selectItem ? "/select," + path : path);
            WindowActivator.AllowAnyForeground();
            using var process = Process.Start(start);
            return process != null;
        }
        catch (Win32Exception) { _executable = null; return false; }
    }

    private static string? FindExecutable()
    {
        // RustyFiles registers its current executable here even for custom install paths.
        using var key = Registry.ClassesRoot.OpenSubKey(@"Folder\shell\open\command");
        if (key?.GetValue(null) is string command && command.StartsWith('"'))
        {
            int end = command.IndexOf('"', 1);
            if (end > 1)
            {
                var exe = command[1..end];
                if (string.Equals(Path.GetFileName(exe), "rustyfiles.exe", StringComparison.OrdinalIgnoreCase)
                    && Path.IsPathFullyQualified(exe) && File.Exists(exe))
                    return exe;
            }
        }

        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "rustyfiles", "current", "rustyfiles.exe");
        return File.Exists(installed) ? installed : null;
    }
}
