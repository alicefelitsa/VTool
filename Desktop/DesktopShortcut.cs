using System.IO;
using System.Runtime.InteropServices;
using Serilog;

namespace Studio;

internal static class DesktopShortcut
{
    internal static void EnsureCurrent()
    {
        try
        {
            if (Environment.ProcessPath is not string exe ||
                !Path.GetFileName(exe).Equals("VTool.exe", StringComparison.OrdinalIgnoreCase)) return;
            Ensure(exe, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
        }
        catch (Exception ex) { Log.Warning(ex, "无法检查或创建桌面快捷方式"); }
    }

    internal static void Ensure(string exe, string desktop, string shared)
    {
        if (!Directory.Exists(desktop)) return;
        object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
        try
        {
            var occupied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in new[] { desktop, shared }.Where(Directory.Exists))
            foreach (var path in Directory.EnumerateFileSystemEntries(dir, "*.lnk"))
            {
                occupied.Add(Path.GetFileName(path));
                try
                {
                    object shortcut = ((dynamic)shell).CreateShortcut(path);
                    try
                    {
                        string target = ((dynamic)shortcut).TargetPath;
                        if (string.Equals(target, exe, StringComparison.OrdinalIgnoreCase)) return;
                    }
                    finally { Marshal.ReleaseComObject(shortcut); }
                }
                catch (COMException) { /* Ignore unreadable links without modifying them. */ }
            }

            string name = "VTool.lnk";
            for (int n = 2; occupied.Contains(name); n++) name = $"VTool ({n}).lnk";
            // Publish without replacing a file created after enumeration.
            string temp = Path.Combine(desktop, $".vtool-{Guid.NewGuid():N}.lnk");
            try
            {
                object shortcut = ((dynamic)shell).CreateShortcut(temp);
                try
                {
                    dynamic link = shortcut;
                    link.TargetPath = exe;
                    link.WorkingDirectory = Path.GetDirectoryName(exe);
                    link.IconLocation = exe + ",0";
                    link.Description = "VTool 视频处理工具";
                    link.Save();
                }
                finally { Marshal.ReleaseComObject(shortcut); }
                File.Move(temp, Path.Combine(desktop, name));
            }
            finally { File.Delete(temp); }
        }
        finally { Marshal.ReleaseComObject(shell); }
    }
}
