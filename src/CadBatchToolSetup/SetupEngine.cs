using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using Microsoft.Win32;

namespace CadBatchToolSetup;

public static class SetupEngine
{
    public const string AppKeyName = "CadBatchTool";
    public const string DisplayName = "CadBatchTool - AutoCAD 批量打印、编号、坐标标注、统计与图纸清洗插件";
    public const string AppVersion = "1.4.0";
    private const string PayloadResourceName = "CadBatchToolSetup.Payload.zip";

    public static string DefaultInstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppKeyName);

    public static string InstalledSetupExePath => Path.Combine(DefaultInstallDir, "CadBatchToolSetup.exe");
    public static string Net48Dir => Path.Combine(DefaultInstallDir, "net48");
    public static string Net48DllPath => Path.Combine(Net48Dir, "CadBatchTool.dll");
    public static string LispDir => Path.Combine(DefaultInstallDir, "lisp");
    public static string LispFilePath => Path.Combine(LispDir, "CadBatchTool.lsp");

    public static bool HasEmbeddedPayload()
    {
        var asm = Assembly.GetExecutingAssembly();
        return asm.GetManifestResourceInfo(PayloadResourceName) != null;
    }

    public static void Install(IEnumerable<AutoCadInstallation> targets, Action<string> log)
    {
        var targetList = targets.ToList();
        if (targetList.Count == 0)
        {
            throw new InvalidOperationException("请至少勾选一个要安装的 AutoCAD 版本。");
        }

        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream(PayloadResourceName)
            ?? throw new InvalidOperationException("当前安装程序缺少内嵌插件资源包（Payload.zip），请从 Releases 重新下载正式构建版本。");

        log($"准备部署插件文件到：{DefaultInstallDir}");
        Directory.CreateDirectory(DefaultInstallDir);

        // 解压内嵌 Payload.zip 到 %LocalAppData%\CadBatchTool
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
        {
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                {
                    continue;
                }

                var relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                var destPath = Path.GetFullPath(Path.Combine(DefaultInstallDir, relative));
                if (!destPath.StartsWith(Path.GetFullPath(DefaultInstallDir), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var destDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(destDir))
                {
                    Directory.CreateDirectory(destDir);
                }

                try
                {
                    entry.ExtractToFile(destPath, overwrite: true);
                }
                catch (IOException)
                {
                    throw new IOException($"无法覆盖文件 {entry.Name}，请先关闭正在运行的 AutoCAD 后再重试安装。");
                }
            }
        }

        // 复制安装器自身到安装目录，供控制面板与 CAD 内部“卸载插件”调用
        try
        {
            var currentExe = Assembly.GetExecutingAssembly().Location;
            if (!string.Equals(Path.GetFullPath(currentExe), Path.GetFullPath(InstalledSetupExePath), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(currentExe, InstalledSetupExePath, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            log($"警告：复制卸载程序副本失败（不影响插件使用）：{ex.Message}");
        }

        log("插件核心文件解压完成。");

        var successCount = 0;
        foreach (var cad in targetList)
        {
            try
            {
                if (cad.UseDotNetPlugin)
                {
                    RegisterDotNetPlugin(cad, log);
                }
                else
                {
                    RegisterLispPlugin(cad, log);
                }

                cad.IsPluginInstalled = true;
                successCount++;
            }
            catch (Exception ex)
            {
                log($"[失败] {cad.DisplayName}：{ex.Message}");
            }
        }

        RegisterWindowsUninstaller(log);
        log($"安装完成！已成功配置 {successCount}/{targetList.Count} 个 AutoCAD 版本。重启 AutoCAD 即可自动加载「CAD批打编号」菜单。");
    }

    public static void UninstallAll(Action<string> log, out bool scheduleSelfCleanup)
    {
        scheduleSelfCleanup = false;
        var removedCount = 0;
        const string acadRoot = @"Software\Autodesk\AutoCAD";

        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, view);
                using var root = hkcu.OpenSubKey(acadRoot);
                if (root == null) continue;

                foreach (var release in root.GetSubKeyNames())
                {
                    using var releaseKey = root.OpenSubKey(release);
                    if (releaseKey == null) continue;

                    foreach (var product in releaseKey.GetSubKeyNames())
                    {
                        var productPath = $@"{acadRoot}\{release}\{product}";

                        // 1. 删除 .NET Applications\CadBatchTool
                        try
                        {
                            using var appsKey = hkcu.OpenSubKey(productPath + @"\Applications", writable: true);
                            if (appsKey != null && appsKey.OpenSubKey(AppKeyName) != null)
                            {
                                appsKey.DeleteSubKeyTree(AppKeyName, throwOnMissingSubKey: false);
                                removedCount++;
                                log($"已移除 .NET 自动加载项：{release}\\{product}");
                            }
                        }
                        catch
                        {
                        }

                        // 2. 删除各 Profile 下的 Appload Startup、TRUSTEDPATHS 和 ACAD 搜索路径
                        try
                        {
                            using var profilesKey = hkcu.OpenSubKey(productPath + @"\Profiles");
                            if (profilesKey == null) continue;
                            foreach (var profile in profilesKey.GetSubKeyNames())
                            {
                                var profilePath = $@"{productPath}\Profiles\{profile}";
                                var r = RemoveLispStartup(hkcu, profilePath + @"\Dialogs\Appload\Startup");
                                if (r > 0)
                                {
                                    removedCount += r;
                                    log($"已移除 AutoLISP 启动组项：{release}\\{product} ({profile})");
                                }

                                RemovePathFromRegistryList(hkcu, profilePath + @"\Variables", "TRUSTEDPATHS", Net48Dir);
                                RemovePathFromRegistryList(hkcu, profilePath + @"\Variables", "TRUSTEDPATHS", LispDir);
                                RemovePathFromRegistryList(hkcu, profilePath + @"\General", "ACAD", LispDir);
                            }
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
            }
        }

        // 删除控制面板卸载项
        try
        {
            using var uninst = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall", writable: true);
            if (uninst != null && uninst.OpenSubKey(AppKeyName) != null)
            {
                uninst.DeleteSubKeyTree(AppKeyName, throwOnMissingSubKey: false);
                log("已清理 Windows 控制面板卸载项。");
            }
        }
        catch
        {
        }

        // 清理本地安装目录
        if (Directory.Exists(DefaultInstallDir))
        {
            var currentExe = Path.GetFullPath(Assembly.GetExecutingAssembly().Location);
            var runningInsideInstallDir = currentExe.StartsWith(
                Path.GetFullPath(DefaultInstallDir) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);

            if (runningInsideInstallDir)
            {
                scheduleSelfCleanup = true;
                log("卸载程序关闭后将自动清理本地安装目录。");
            }
            else
            {
                try
                {
                    Directory.Delete(DefaultInstallDir, recursive: true);
                    log($"已删除安装目录：{DefaultInstallDir}");
                }
                catch
                {
                    scheduleSelfCleanup = true;
                    log("部分插件文件正被 AutoCAD 占用，将在后台尝试清理；关闭 AutoCAD 后即彻底清除。");
                }
            }
        }

        log($"卸载完成！共清理 {removedCount} 处 AutoCAD 自动加载配置。重启 AutoCAD 后生效。");
    }

    public static void LaunchDeferredCleanup()
    {
        try
        {
            if (!Directory.Exists(DefaultInstallDir)) return;
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c ping 127.0.0.1 -n 3 > nul & rd /s /q \"{DefaultInstallDir}\"",
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = false
            });
        }
        catch
        {
        }
    }

    private static void RegisterDotNetPlugin(AutoCadInstallation cad, Action<string> log)
    {
        using var appsKey = Registry.CurrentUser.CreateSubKey(cad.FullProductRegistryPath + @"\Applications\" + AppKeyName)
            ?? throw new InvalidOperationException("无法写入 AutoCAD Applications 注册表键。");

        appsKey.SetValue("DESCRIPTION", DisplayName, RegistryValueKind.String);
        appsKey.SetValue("LOADCTRLS", 2, RegistryValueKind.DWord);
        appsKey.SetValue("LOADER", Net48DllPath, RegistryValueKind.String);
        appsKey.SetValue("MANAGED", 1, RegistryValueKind.DWord);

        // 加入信任路径，避免 AutoCAD 启动时弹出安全加载提示
        AddPathToAllProfiles(cad.FullProductRegistryPath, "Variables", "TRUSTEDPATHS", Net48Dir);
        log($"[成功] {cad.DisplayName} 已配置 .NET 自动加载与信任路径。");
    }

    private static void RegisterLispPlugin(AutoCadInstallation cad, Action<string> log)
    {
        var profilesRoot = cad.FullProductRegistryPath + @"\Profiles";
        using var profilesKey = Registry.CurrentUser.OpenSubKey(profilesRoot);
        if (profilesKey == null)
        {
            throw new InvalidOperationException("未找到该版本的 AutoCAD Profiles 配置项（请先至少运行一次该版本 AutoCAD）。");
        }

        var profileNames = profilesKey.GetSubKeyNames();
        if (profileNames.Length == 0)
        {
            throw new InvalidOperationException("该版本 AutoCAD 尚无用户配置（Profile）。");
        }

        foreach (var profile in profileNames)
        {
            var startupPath = $@"{profilesRoot}\{profile}\Dialogs\Appload\Startup";
            using var startupKey = Registry.CurrentUser.CreateSubKey(startupPath);
            if (startupKey == null) continue;

            var existing = new List<string>();
            var numObj = startupKey.GetValue("NumStartup");
            if (numObj != null && int.TryParse(numObj.ToString(), out var count) && count > 0)
            {
                for (var i = 1; i <= count; i++)
                {
                    var val = startupKey.GetValue(i + "Startup")?.ToString() ?? "";
                    if (!string.IsNullOrWhiteSpace(val)
                        && val.IndexOf("CadBatchTool.lsp", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        existing.Add(val);
                    }
                }
            }

            existing.Add(LispFilePath);
            for (var i = 0; i < existing.Count; i++)
            {
                startupKey.SetValue((i + 1) + "Startup", existing[i], RegistryValueKind.String);
            }

            startupKey.SetValue("NumStartup", existing.Count.ToString(), RegistryValueKind.String);
        }

        // 添加支持文件搜索路径（便于加载 DCL）与信任路径（对 2014 生效）
        AddPathToAllProfiles(cad.FullProductRegistryPath, "General", "ACAD", LispDir);
        AddPathToAllProfiles(cad.FullProductRegistryPath, "Variables", "TRUSTEDPATHS", LispDir);
        log($"[成功] {cad.DisplayName} 已配置 AutoLISP 启动组自动加载与搜索路径。");
    }

    private static void AddPathToAllProfiles(string productPath, string subKeyName, string valueName, string dirToAdd)
    {
        try
        {
            using var profiles = Registry.CurrentUser.OpenSubKey(productPath + @"\Profiles");
            if (profiles == null) return;

            foreach (var profile in profiles.GetSubKeyNames())
            {
                var fullSubKey = $@"{productPath}\Profiles\{profile}\{subKeyName}";
                using var key = Registry.CurrentUser.CreateSubKey(fullSubKey);
                if (key == null) continue;

                var current = key.GetValue(valueName)?.ToString() ?? "";
                var parts = current.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => p.Trim())
                    .Where(p => p.Length > 0)
                    .ToList();

                if (!parts.Any(p => string.Equals(p.TrimEnd('\\'), dirToAdd.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
                {
                    parts.Add(dirToAdd);
                    key.SetValue(valueName, string.Join(";", parts), RegistryValueKind.String);
                }
            }
        }
        catch
        {
        }
    }

    private static void RemovePathFromRegistryList(RegistryKey hkcu, string subKeyPath, string valueName, string dirToRemove)
    {
        try
        {
            using var key = hkcu.OpenSubKey(subKeyPath, writable: true);
            if (key == null) return;
            var current = key.GetValue(valueName)?.ToString();
            if (string.IsNullOrWhiteSpace(current)) return;

            var parts = current!.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim())
                .Where(p => p.Length > 0)
                .ToList();
            var filtered = parts.Where(p =>
                !string.Equals(p.TrimEnd('\\'), dirToRemove.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)).ToList();

            if (filtered.Count != parts.Count)
            {
                key.SetValue(valueName, string.Join(";", filtered), RegistryValueKind.String);
            }
        }
        catch
        {
        }
    }

    private static int RemoveLispStartup(RegistryKey hkcu, string startupPath)
    {
        try
        {
            using var key = hkcu.OpenSubKey(startupPath, writable: true);
            if (key == null) return 0;

            var numObj = key.GetValue("NumStartup");
            if (numObj == null || !int.TryParse(numObj.ToString(), out var count) || count <= 0)
            {
                return 0;
            }

            var kept = new List<string>();
            var removed = 0;
            for (var i = 1; i <= count; i++)
            {
                var val = key.GetValue(i + "Startup")?.ToString() ?? "";
                if (val.IndexOf("CadBatchTool.lsp", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    removed++;
                }
                else if (!string.IsNullOrWhiteSpace(val))
                {
                    kept.Add(val);
                }
            }

            if (removed == 0) return 0;

            for (var i = 1; i <= count; i++)
            {
                key.DeleteValue(i + "Startup", throwOnMissingValue: false);
            }

            for (var i = 0; i < kept.Count; i++)
            {
                key.SetValue((i + 1) + "Startup", kept[i], RegistryValueKind.String);
            }

            key.SetValue("NumStartup", kept.Count.ToString(), RegistryValueKind.String);
            return removed;
        }
        catch
        {
            return 0;
        }
    }

    private static void RegisterWindowsUninstaller(Action<string> log)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppKeyName);
            if (key == null) return;

            key.SetValue("DisplayName", DisplayName, RegistryValueKind.String);
            key.SetValue("DisplayVersion", AppVersion, RegistryValueKind.String);
            key.SetValue("Publisher", "caishen2022", RegistryValueKind.String);
            key.SetValue("InstallLocation", DefaultInstallDir, RegistryValueKind.String);
            key.SetValue("UninstallString", $"\"{InstalledSetupExePath}\" --uninstall", RegistryValueKind.String);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            log("已注册 Windows「应用和功能」卸载入口。");
        }
        catch (Exception ex)
        {
            log($"警告：写入控制面板卸载项失败：{ex.Message}");
        }
    }
}
