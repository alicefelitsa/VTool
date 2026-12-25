using System.IO;

namespace Studio;

public partial class MainWindow
{
    static void TestShortcut(string folder)
    {
        string desktop = Directory.CreateDirectory(Path.Combine(folder, "用户 桌面")).FullName;
        string shared = Directory.CreateDirectory(Path.Combine(folder, "公共桌面")).FullName;
        string exe = Environment.ProcessPath!;
        void Ensure() => DesktopShortcut.Ensure(exe, desktop, shared);
        void Count(int n)
        {
            if (Directory.GetFileSystemEntries(desktop).Length != n) throw new Exception("快捷方式数量异常");
        }
        Ensure();
        string path = Path.Combine(desktop, "VTool.lnk");
        var written = File.GetLastWriteTimeUtc(path);
        Ensure();
        Count(1);
        if (File.GetLastWriteTimeUtc(path) != written) throw new Exception("重复写入快捷方式");
        string renamed = Path.Combine(desktop, "我的工具.lnk");
        File.Move(path, renamed);
        Ensure();
        Count(1);
        string common = Path.Combine(shared, "公共.lnk");
        File.Move(renamed, common);
        Ensure();
        Count(0);
        File.Delete(common);
        Ensure();
        Count(1);
        File.Delete(path);
        DesktopShortcut.Ensure(Path.Combine(Environment.SystemDirectory,"notepad.exe"), desktop, shared);
        byte[] original = File.ReadAllBytes(path);
        Ensure();
        Ensure();
        Count(2);
        if (!File.ReadAllBytes(path).SequenceEqual(original) || !File.Exists(Path.Combine(desktop,"VTool (2).lnk")))
            throw new Exception("同名快捷方式保护失败");
    }
}
