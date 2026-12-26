using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Studio;

internal static class PortableUpdate
{
    const string Prefix = ".vtool-update-";
    const string CleanupKey = "VTOOL_FINISHED_UPDATE";
    static readonly string Root = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    static readonly string[] Required = ["VTool.exe","VTool.dll","Engine.dll","VTool.runtimeconfig.json","VTool.deps.json",
        "ffmpeg.exe","ffprobe.exe","coreclr.dll","e_sqlite3.dll","PresentationFramework.dll","LibVLCSharp.dll",
        "libvlc/win-x64/libvlc.dll","libvlc/win-x64/libvlccore.dll","libvlc/win-x64/plugins/codec/libavcodec_plugin.dll"];

    internal static string CreateWorkspace()
    {
        if (!string.Equals(Environment.ProcessPath, Path.Combine(Root, "VTool.exe"), StringComparison.OrdinalIgnoreCase)
            || !new[] { "VTool.dll", "VTool.deps.json", "VTool.runtimeconfig.json", "coreclr.dll" }.All(name => File.Exists(Path.Combine(Root, name))))
            throw new InvalidDataException("请在绿色免安装版中使用自动更新。");
        foreach (var other in Process.GetProcessesByName("VTool"))
        {
            using (other)
            {
                try
                {
                    if (other.Id != Environment.ProcessId && string.Equals(other.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("请先关闭同目录的其他 VTool 窗口。");
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
        return Directory.CreateDirectory(Path.Combine(Root, Prefix + Guid.NewGuid().ToString("N"))).FullName;
    }

    internal static void Verify(Stream stream, string digest)
    {
        if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("下载文件校验失败，已停止更新。");
        stream.Position = 0;
    }

    // A Reuse entry contains only the SHA-256 of an unchanged installed file.
    // Validate the same relative paths as full entries, never write reused files.
    static void CheckReuse(ZipArchiveEntry entry, string installed, string[] parts, CancellationToken token)
    {
        if (entry.Length != 32) throw new InvalidDataException("增量清单不完整。");
        var path = installed;
        foreach (var part in parts)
        {
            path = Path.Combine(path, part);
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("不能复用链接文件。");
        }
        using var manifest = entry.Open();
        Span<byte> expectedHash = stackalloc byte[32];
        manifest.ReadExactly(expectedHash);
        using var file = File.OpenRead(path);
        token.ThrowIfCancellationRequested();
        if (!SHA256.HashData(file).AsSpan().SequenceEqual(expectedHash))
            throw new InvalidDataException("本地文件与增量包不匹配。");
    }

    internal static void Extract(Stream stream, string folder, Version expected, CancellationToken token, string? installed = null)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, true);
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            bool reuse = installed != null && name.StartsWith("Reuse/", StringComparison.Ordinal);
            if (!reuse && !name.StartsWith("VTool/", StringComparison.Ordinal)) throw new InvalidDataException();
            var relative = name[6..];
            if (entry.Name.Length == 0) continue;
            var parts = relative.Split('/');
            bool allowed = parts.Length == 1 && (Required.Contains(relative) || relative is "createdump.exe" or "FFmpeg-LICENSE.txt" or "README.md" || relative.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                || parts.Length == 2 && parts[0] is "cs" or "de" or "es" or "fr" or "it" or "ja" or "ko" or "pl" or "pt-BR" or "ru" or "tr" or "zh-Hans" or "zh-Hant" && relative.EndsWith(".resources.dll")
                || relative.StartsWith("libvlc/win-x64/", StringComparison.Ordinal);
            if (!allowed || parts.Any(part => part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                || !names.Add(relative) || names.Count > 5000 || entry.Length > 2_500_000_000L - total)
                throw new InvalidDataException("安装包文件不符合 VTool 目录规范。");
            total += entry.Length;
            if (reuse)
            {
                if (relative.Equals("VTool.exe", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                CheckReuse(entry, installed!, parts, token);
                continue;
            }
            var path = Path.Combine(folder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path);
        }
        if (!Required.All(names.Contains) || FileVersionInfo.GetVersionInfo(Path.Combine(folder, "VTool.exe")).ProductVersion?.Split('+')[0] != expected.ToString())
            throw new InvalidDataException("安装包不完整或版本不符。");
    }

    // Run a private copy so Windows can release the installed executable and native DLLs.
    internal static async Task StartAsync(string work, string digest, CancellationToken token, bool dark = false)
    {
        var runner = Directory.CreateDirectory(Path.Combine(work, "runner")).FullName;
        foreach (var file in Directory.EnumerateFiles(Root))
        {
            if (Path.GetExtension(file).Equals(".dll", StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(file) is "VTool.exe" or "VTool.deps.json" or "VTool.runtimeconfig.json")
                File.Copy(file, Path.Combine(runner, Path.GetFileName(file)));
        }
        token.ThrowIfCancellationRequested();
        using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, Path.GetFileName(work));
        using var accepted = new EventWaitHandle(false, EventResetMode.AutoReset, Path.GetFileName(work) + "-accepted");
        var start = new ProcessStartInfo(Path.Combine(runner, "VTool.exe"))
        {
            WorkingDirectory = runner,
            ArgumentList = { "--install-update", Environment.ProcessId.ToString(), digest }
        };
        start.Environment["VTOOL_UPDATE_DARK"] = dark.ToString();
        using var helper = Process.Start(start) ?? throw new IOException();
        for (int i = 0; i < 1800; i++)
        {
            if (ready.WaitOne(0)) { accepted.Set(); return; }
            if (helper.HasExited) throw new InvalidDataException("更新包验证或解压失败，原版本未更改。");
            await Task.Delay(100);
        }
        if (!helper.HasExited) helper.Kill();
        helper.WaitForExit();
        throw new IOException("准备更新超时。");
    }

    internal static void ReplaceFiles(string source, string target, string backup, Action restart)
    {
        var changed = new Stack<(string Dest, string? Old)>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(source, path);
                var dest = Path.Combine(target, rel);
                var dir = target;
                foreach (var part in rel.Split(Path.DirectorySeparatorChar).SkipLast(1))
                {
                    dir = Path.Combine(dir, part);
                    if (Directory.CreateDirectory(dir).Attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException("更新目录中包含链接。");
                }
                string? old = null;
                if (File.Exists(dest))
                {
                    old = Path.Combine(backup, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(old)!);
                    File.Move(dest, old);
                }
                changed.Push((dest, old));
                File.Move(path, dest);
            }
            restart();
        }
        catch
        {
            var errors = new List<Exception>();
            foreach (var (dest, old) in changed)
            {
                try
                {
                    if (old != null) File.Move(old, dest, true);
                    else File.Delete(dest);
                }
                catch (Exception ex) { errors.Add(ex); }
            }
            if (errors.Count > 0) throw new AggregateException(errors);
            throw;
        }
    }

    internal static int Run(int pid, string digest)
    {
        bool dark = Environment.GetEnvironmentVariable("VTOOL_UPDATE_DARK") == "True";
        Environment.SetEnvironmentVariable("VTOOL_UPDATE_DARK", null);
        var work = Directory.GetParent(Root);
        if (Path.GetFileName(Root) != "runner" || work?.Parent == null || !work.Name.StartsWith(Prefix) || !Guid.TryParseExact(work.Name[Prefix.Length..], "N", out _)) return 1;
        var target = work.Parent.FullName;
        var exe = Path.Combine(target, "VTool.exe");
        var folder = Path.Combine(work.FullName, "new");
        var backup = Path.Combine(work.FullName, "old");
        try
        {
            using var parent = Process.GetProcessById(pid);
            if (!string.Equals(parent.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) return 1;
            using var ready = EventWaitHandle.OpenExisting(work.Name);
            using var accepted = EventWaitHandle.OpenExisting(work.Name + "-accepted");
            using var zip = File.OpenRead(Path.Combine(work.FullName, "package.zip"));
            Verify(zip, digest);
            var expected = Version.Parse(File.ReadAllText(Path.Combine(work.FullName, "version")));
            if (expected <= ReleaseUpdate.Current) return 1;
            Extract(zip, folder, expected, default, target);
            ready.Set();
            if (!accepted.WaitOne(10000) || !parent.WaitForExit(30000)) return 1;
        }
        catch { return 1; }

        void Restart(bool rollback)
        {
            using var launched = new EventWaitHandle(false, EventResetMode.AutoReset, work.Name + "-launched");
            var start = new ProcessStartInfo(exe) { WorkingDirectory = target };
            start.Environment[CleanupKey] = $"{Environment.ProcessId}|{work.Name}|{rollback}";
            using var next = Process.Start(start) ?? throw new IOException();
            for (int i = 0; i < 300; i++)
            {
                if (next.WaitForExit(100)) throw new IOException();
                next.Refresh();
                if (launched.WaitOne(0)) return;
            }
            if (!next.HasExited) { next.Kill(); next.WaitForExit(); }
            throw new IOException("新版启动超时");
        }
        try
        {
            ReplaceFiles(folder, target, backup, () => Restart(false));
            return 0;
        }
        catch (Exception ex)
        {
            if (ex is not AggregateException)
            {
                try { Restart(true); return 2; } catch { }
            }
            MainWindow.ApplyPalette(dark);
            PromptDialog.Notice(null, "更新失败", $"请关闭其他实例后重新打开 VTool。\n备份目录\n{backup}");
            return 3;
        }
    }

    internal static bool RolledBack { get; private set; }
    static (int Pid, string Work)? pendingCleanup;
    internal static void ReadRestartInfo()
    {
        var value = Environment.GetEnvironmentVariable(CleanupKey);
        Environment.SetEnvironmentVariable(CleanupKey, null);
        if (value?.Split('|') is not [var id, var name, var rollback] || !int.TryParse(id, out int pid) ||
            !name.StartsWith(Prefix) || !Guid.TryParseExact(name[Prefix.Length..], "N", out _)) return;
        RolledBack = rollback == "True";
        pendingCleanup = (pid, Path.Combine(Root, name));
    }

    // A rendered window confirms that startup succeeded. An unrelated process handle
    // cannot reliably provide ExitCode after the helper has already terminated.
    internal static void CleanRunner()
    {
        if (pendingCleanup is not { } job) return;
        pendingCleanup = null;
        if (!EventWaitHandle.TryOpenExisting(Path.GetFileName(job.Work) + "-launched", out var signal)) return;
        using (signal) signal.Set();
        _ = Task.Run(() =>
        {
            try { using var helper = Process.GetProcessById(job.Pid); if (!helper.WaitForExit(30000)) return; }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            for (int attempt = 0; attempt < 10 && Directory.Exists(job.Work); attempt++)
            {
                Cleanup(job.Work);
                if (Directory.Exists(job.Work)) Thread.Sleep(500);
            }
        });
    }

    internal static void Cleanup(string work)
    {
        var location = new DirectoryInfo(work);
        if (location.Parent?.FullName != Root || !location.Name.StartsWith(Prefix, StringComparison.Ordinal)
            || !Guid.TryParseExact(location.Name[Prefix.Length..], "N", out _) || !location.Exists
            || location.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
        try { Directory.Delete(location.FullName, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
