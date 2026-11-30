using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace ZwcadBatchPlot;

public sealed class DwgCleanFileResult
{
    public bool Success { get; set; }
    public string SourcePath { get; set; } = "";
    public string OutputPath { get; set; } = "";
    public string BackupPath { get; set; } = "";
    public long OriginalSizeBytes { get; set; }
    public long CleanedSizeBytes { get; set; }
    public int PurgedObjectCount { get; set; }
    public string Message { get; set; } = "";
}

/// <summary>
/// 图纸自动清洗命令（BCLEAN）：
/// 基于 AutoCAD 标准接口执行 DWG → [Purge] → [Audit] → DXF → [Purge] → [Audit] → DWG 往返重建，
/// 支持当前图纸一键清洗与多文件/文件夹批量后台清洗。
/// </summary>
public static class DrawingCleanCommands
{
    private static readonly string[] PurgeableNamedDictionaries =
    {
        "ACAD_MLINESTYLE",
        "ACAD_TABLESTYLE",
        "ACAD_MLEADERSTYLE",
        "ACAD_MATERIAL",
        "ACAD_VISUALSTYLE",
        "ACAD_DETAILVIEWSTYLE",
        "ACAD_SECTIONVIEWSTYLE"
    };

    public static void Execute()
    {
        var settings = AppSettingsStore.Load();
        var options = settings.DwgClean.Clone();
        options.Normalize();

        var dialog = new DrawingCleanDialog(options);
        CadDialog.ShowModal(dialog);

        var saved = dialog.ResultOptions.Clone();
        saved.Normalize();
        settings.DwgClean = saved;
        AppSettingsStore.TrySave(settings);
    }

    public static string? GetActiveDocumentFilePath()
    {
        try
        {
            var doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                return null;
            }

            var path = doc.Database?.Filename;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return null;
            }

            return Path.GetFullPath(path);
        }
        catch
        {
            return null;
        }
    }

    public static bool PrepareActiveDocumentForClean(out string? filePath, out string? errorMessage)
    {
        filePath = null;
        errorMessage = null;

        var doc = CadApp.DocumentManager.MdiActiveDocument;
        if (doc == null)
        {
            errorMessage = "当前没有打开的图纸。";
            return false;
        }

        var titled = 0;
        try
        {
            titled = Convert.ToInt32(CadApp.GetSystemVariable("DWGTITLED"));
        }
        catch
        {
            titled = 1;
        }

        var rawPath = doc.Database?.Filename ?? "";
        if (titled == 0 || string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath))
        {
            errorMessage = "当前图纸尚未保存到磁盘，请先保存图纸后再执行清洗。";
            return false;
        }

        var fullPath = Path.GetFullPath(rawPath);

        var dbMod = 0;
        try
        {
            dbMod = Convert.ToInt32(CadApp.GetSystemVariable("DBMOD"));
        }
        catch
        {
            dbMod = 0;
        }

        if (dbMod != 0)
        {
            var choice = MessageBox.Show(
                "当前图纸存在未保存的修改。\n\n点击「是」：先保存当前图纸再执行清洗\n点击「否」：直接清洗磁盘上已保存的版本\n点击「取消」：中止本次清洗",
                "图纸清洗 (BCLEAN)",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (choice == MessageBoxResult.Cancel)
            {
                return false;
            }

            if (choice == MessageBoxResult.Yes)
            {
                try
                {
                    using (doc.LockDocument())
                    {
                        var saveVer = NormalizeSupportedVersion(doc.Database.OriginalFileVersion, DwgVersion.Current);
                        doc.Database.SaveAs(fullPath, true, saveVer, doc.Database.SecurityParameters);
                    }
                }
                catch (Exception ex)
                {
                    errorMessage = "保存当前图纸失败：" + ex.Message;
                    return false;
                }
            }
        }

        filePath = fullPath;
        return true;
    }

    public static DwgCleanFileResult CleanSingleFile(
        string sourcePath,
        DwgCleanOptions options,
        bool isCurrentDrawingAction = false)
    {
        var result = new DwgCleanFileResult
        {
            SourcePath = sourcePath
        };

        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            result.Message = "源文件不存在";
            return result;
        }

        var fullSourcePath = Path.GetFullPath(sourcePath);
        result.SourcePath = fullSourcePath;

        try
        {
            result.OriginalSizeBytes = new FileInfo(fullSourcePath).Length;
        }
        catch
        {
            result.OriginalSizeBytes = 0;
        }

        var normalizedOptions = options.Clone();
        normalizedOptions.Normalize();

        var outputPath = ResolveOutputPath(fullSourcePath, normalizedOptions, out var pathError);
        if (outputPath == null)
        {
            result.Message = pathError ?? "输出路径无效";
            return result;
        }

        var baseName = Path.GetFileNameWithoutExtension(fullSourcePath);
        var tempRoot = Path.Combine(
            Path.GetTempPath(),
            "CadBatchTool_Clean",
            Guid.NewGuid().ToString("N"));

        var prevWorkingDb = HostApplicationServices.WorkingDatabase;
        try
        {
            Directory.CreateDirectory(tempRoot);
            var tempDxfPath = Path.Combine(tempRoot, baseName + ".dxf");
            var tempDxfLogPath = Path.Combine(tempRoot, baseName + "_dxfin.log");
            var tempOutDwgPath = Path.Combine(tempRoot, baseName + "_rebuilt.dwg");

            DwgVersion targetDwgVersion;
            DwgVersion dxfVersion;
            var purgedCount = 0;
            var auditSkipped = false;

            // 1. 读入源 DWG -> 可选 Purge/Audit -> 导出标准 DXF
            using (var srcDb = new Database(false, true))
            {
                srcDb.ReadDwgFile(fullSourcePath, FileOpenMode.OpenForReadAndAllShare, true, "");
                srcDb.CloseInput(true);

                targetDwgVersion = ResolveTargetDwgVersion(normalizedOptions.TargetVersion, srcDb.OriginalFileVersion);
                dxfVersion = NormalizeDxfVersion(targetDwgVersion);

                HostApplicationServices.WorkingDatabase = srcDb;

                if (normalizedOptions.RunPurge)
                {
                    purgedCount += RunDeepPurge(srcDb);
                }

                if (normalizedOptions.RunAudit && !TryAuditDatabase(srcDb))
                {
                    auditSkipped = true;
                }

                srcDb.DxfOut(tempDxfPath, 16, dxfVersion);
            }

            if (!File.Exists(tempDxfPath) || new FileInfo(tempDxfPath).Length == 0)
            {
                result.Message = "导出中间 DXF 文件失败";
                return result;
            }

            // 2. 从 DXF 重建全新数据库 -> 可选 Purge/Audit -> 保存为目标版本 DWG
            using (var rebuiltDb = new Database(false, true))
            {
                HostApplicationServices.WorkingDatabase = rebuiltDb;
                rebuiltDb.DxfIn(tempDxfPath, tempDxfLogPath);

                if (normalizedOptions.RunPurge)
                {
                    purgedCount += RunDeepPurge(rebuiltDb);
                }

                if (normalizedOptions.RunAudit && !TryAuditDatabase(rebuiltDb))
                {
                    auditSkipped = true;
                }

                rebuiltDb.SaveAs(tempOutDwgPath, targetDwgVersion);
            }

            // 及时恢复 WorkingDatabase 再处理文档打开/关闭与文件落盘
            HostApplicationServices.WorkingDatabase = prevWorkingDb;

            if (!File.Exists(tempOutDwgPath) || new FileInfo(tempOutDwgPath).Length == 0)
            {
                result.Message = "重建目标 DWG 文件失败";
                return result;
            }

            result.PurgedObjectCount = purgedCount;

            // 3. 安全落盘（覆盖模式自动先备份，并兼容已打开文档的关闭与重载）
            var outDir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outDir))
            {
                Directory.CreateDirectory(outDir);
            }

            var finalOutputPath = outputPath;
            var backupPath = "";
            var fallbackNote = "";

            if (normalizedOptions.OutputMode == DwgCleanOutputMode.OverwriteWithBackup)
            {
                var backupDir = Path.Combine(Path.GetDirectoryName(fullSourcePath) ?? "", "Backup");
                Directory.CreateDirectory(backupDir);
                var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                backupPath = Path.Combine(backupDir, $"{baseName}_{stamp}.dwg");
                if (File.Exists(backupPath))
                {
                    backupPath = Path.Combine(backupDir, $"{baseName}_{stamp}_{Guid.NewGuid().ToString("N").Substring(0, 4)}.dwg");
                }

                File.Copy(fullSourcePath, backupPath, overwrite: false);
                result.BackupPath = backupPath;

                var openDoc = FindOpenDocument(fullSourcePath);
                var reopenAfterReplace = false;
                if (openDoc != null)
                {
                    try
                    {
                        openDoc.CloseAndDiscard();
                        reopenAfterReplace = true;
                    }
                    catch
                    {
                        reopenAfterReplace = false;
                    }
                }

                try
                {
                    CopyWithOverwrite(tempOutDwgPath, finalOutputPath);
                }
                catch (IOException)
                {
                    // 文件被其他程序占用时，自动回退为 _clean 后缀保存，避免丢失清洗成果
                    finalOutputPath = MakeUniqueFilePath(
                        Path.Combine(Path.GetDirectoryName(fullSourcePath) ?? "", baseName + "_clean.dwg"));
                    CopyWithOverwrite(tempOutDwgPath, finalOutputPath);
                    fallbackNote = "（原图被占用，已改存为新文件）";
                    reopenAfterReplace = false;
                }

                if (reopenAfterReplace)
                {
                    try
                    {
                        CadApp.DocumentManager.Open(finalOutputPath, false);
                    }
                    catch
                    {
                    }
                }
            }
            else
            {
                // 后缀模式或指定目录模式：若目标文件恰好已在 CAD 中打开，自动避让重命名
                if (FindOpenDocument(finalOutputPath) != null)
                {
                    finalOutputPath = MakeUniqueFilePath(finalOutputPath);
                }

                CopyWithOverwrite(tempOutDwgPath, finalOutputPath);

                if (isCurrentDrawingAction && normalizedOptions.OpenCurrentOutputAfterClean)
                {
                    try
                    {
                        CadApp.DocumentManager.Open(finalOutputPath, false);
                    }
                    catch
                    {
                    }
                }
            }

            // 若用户选择保留中间 DXF，复制到输出文件同目录
            if (!normalizedOptions.DeleteTempDxf)
            {
                try
                {
                    var keepDxfPath = Path.ChangeExtension(finalOutputPath, ".dxf");
                    File.Copy(tempDxfPath, keepDxfPath, overwrite: true);
                }
                catch
                {
                }
            }

            result.OutputPath = finalOutputPath;
            try
            {
                result.CleanedSizeBytes = new FileInfo(finalOutputPath).Length;
            }
            catch
            {
                result.CleanedSizeBytes = 0;
            }

            result.Success = true;
            var details = new List<string> { "成功" };
            if (normalizedOptions.RunPurge && purgedCount > 0)
            {
                details.Add($"清理 {purgedCount} 项");
            }
            if (auditSkipped)
            {
                details.Add("Audit已跳过");
            }
            if (!string.IsNullOrEmpty(backupPath))
            {
                details.Add("已备份");
            }
            if (!string.IsNullOrEmpty(fallbackNote))
            {
                details.Add(fallbackNote);
            }

            result.Message = string.Join(" · ", details);
            return result;
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = "失败: " + ex.Message;
            return result;
        }
        finally
        {
            try
            {
                HostApplicationServices.WorkingDatabase = prevWorkingDb;
            }
            catch
            {
            }

            TryDeleteDirectory(tempRoot);
        }
    }

    public static string FormatFileSize(long bytes)
    {
        if (bytes < 0) return "-";
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("F1") + " KB";
        return (bytes / (1024.0 * 1024.0)).ToString("F2") + " MB";
    }

    private static string? ResolveOutputPath(string fullSourcePath, DwgCleanOptions options, out string? error)
    {
        error = null;
        var srcDir = Path.GetDirectoryName(fullSourcePath) ?? "";
        var baseName = Path.GetFileNameWithoutExtension(fullSourcePath);
        var safeSuffix = SanitizeFileNameFragment(options.FileNameSuffix);

        switch (options.OutputMode)
        {
            case DwgCleanOutputMode.OverwriteWithBackup:
                return fullSourcePath;

            case DwgCleanOutputMode.CustomDirectory:
                if (string.IsNullOrWhiteSpace(options.CustomOutputDirectory))
                {
                    error = "请先指定输出文件夹";
                    return null;
                }

                var customDir = Path.GetFullPath(options.CustomOutputDirectory);
                var candidate = Path.Combine(customDir, baseName + safeSuffix + ".dwg");
                // 若自定义目录就是源目录且后缀为空，避免误覆盖
                if (string.Equals(Path.GetFullPath(candidate), fullSourcePath, StringComparison.OrdinalIgnoreCase))
                {
                    candidate = Path.Combine(customDir, baseName + "_clean.dwg");
                }
                return candidate;

            default:
                if (string.IsNullOrEmpty(safeSuffix))
                {
                    safeSuffix = "_clean";
                }
                return Path.Combine(srcDir, baseName + safeSuffix + ".dwg");
        }
    }

    private static string SanitizeFileNameFragment(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var chars = text!.Trim().ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(invalid, chars[i]) >= 0)
            {
                chars[i] = '_';
            }
        }

        return new string(chars);
    }

    private static DwgVersion ResolveTargetDwgVersion(DwgCleanTargetVersion target, DwgVersion originalVersion)
    {
        switch (target)
        {
            case DwgCleanTargetVersion.AutoCad2004:
                return DwgVersion.AC1800;
            case DwgCleanTargetVersion.AutoCad2007:
                return DwgVersion.AC1021;
            case DwgCleanTargetVersion.AutoCad2010:
                return DwgVersion.AC1024;
            case DwgCleanTargetVersion.AutoCad2013:
                return DwgVersion.AC1027;
            case DwgCleanTargetVersion.AutoCad2018:
                return Enum.TryParse("AC1032", out DwgVersion v2018) ? v2018 : DwgVersion.Current;
            case DwgCleanTargetVersion.KeepOriginal:
                return NormalizeSupportedVersion(originalVersion, DwgVersion.AC1800);
            default:
                return DwgVersion.AC1800;
        }
    }

    private static DwgVersion NormalizeSupportedVersion(DwgVersion version, DwgVersion fallback)
    {
        if ((int)version < (int)DwgVersion.AC1015)
        {
            return fallback;
        }

        return version;
    }

    private static DwgVersion NormalizeDxfVersion(DwgVersion targetDwgVersion)
    {
        // DxfOut 支持 AC1800 及以上标准 DwgVersion；若遇未知值回退 AC1800
        return NormalizeSupportedVersion(targetDwgVersion, DwgVersion.AC1800);
    }

    private static int RunDeepPurge(Database db)
    {
        var totalPurged = 0;

        for (var pass = 0; pass < 10; pass++)
        {
            var removedThisPass = 0;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var candidates = new ObjectIdCollection();

                CollectSymbolTableIds(tr, db.BlockTableId, candidates, skipLayoutBlocks: true);
                CollectSymbolTableIds(tr, db.LayerTableId, candidates, skipLayoutBlocks: false);
                CollectSymbolTableIds(tr, db.LinetypeTableId, candidates, skipLayoutBlocks: false);
                CollectSymbolTableIds(tr, db.TextStyleTableId, candidates, skipLayoutBlocks: false);
                CollectSymbolTableIds(tr, db.DimStyleTableId, candidates, skipLayoutBlocks: false);
                CollectSymbolTableIds(tr, db.RegAppTableId, candidates, skipLayoutBlocks: false);
                CollectNamedDictionaryIds(tr, db.NamedObjectsDictionaryId, candidates);

                if (candidates.Count > 0)
                {
                    db.Purge(candidates);
                }

                foreach (ObjectId id in candidates)
                {
                    if (id.IsNull || id.IsErased) continue;
                    try
                    {
                        var obj = tr.GetObject(id, OpenMode.ForWrite, false);
                        if (obj != null && !obj.IsErased)
                        {
                            obj.Erase(true);
                            removedThisPass++;
                        }
                    }
                    catch
                    {
                    }
                }

                tr.Commit();
            }

            totalPurged += removedThisPass;
            if (removedThisPass == 0)
            {
                break;
            }
        }

        return totalPurged;
    }

    private static void CollectSymbolTableIds(
        Transaction tr,
        ObjectId tableId,
        ObjectIdCollection target,
        bool skipLayoutBlocks)
    {
        if (tableId.IsNull || tableId.IsErased) return;
        try
        {
            if (tr.GetObject(tableId, OpenMode.ForRead, false) is not SymbolTable table)
            {
                return;
            }

            foreach (ObjectId id in table)
            {
                if (id.IsNull || id.IsErased) continue;
                if (skipLayoutBlocks)
                {
                    try
                    {
                        if (tr.GetObject(id, OpenMode.ForRead, false) is BlockTableRecord btr && btr.IsLayout)
                        {
                            continue;
                        }
                    }
                    catch
                    {
                        continue;
                    }
                }

                target.Add(id);
            }
        }
        catch
        {
        }
    }

    private static void CollectNamedDictionaryIds(
        Transaction tr,
        ObjectId nodId,
        ObjectIdCollection target)
    {
        if (nodId.IsNull || nodId.IsErased) return;
        try
        {
            if (tr.GetObject(nodId, OpenMode.ForRead, false) is not DBDictionary nod)
            {
                return;
            }

            foreach (var dictName in PurgeableNamedDictionaries)
            {
                if (!nod.Contains(dictName)) continue;
                try
                {
                    var subId = nod.GetAt(dictName);
                    if (subId.IsNull || subId.IsErased) continue;
                    if (tr.GetObject(subId, OpenMode.ForRead, false) is not DBDictionary subDict) continue;

                    foreach (DBDictionaryEntry entry in subDict)
                    {
                        if (!entry.Value.IsNull && !entry.Value.IsErased)
                        {
                            target.Add(entry.Value);
                        }
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    private static bool TryAuditDatabase(Database db)
    {
        try
        {
            db.Audit(true, false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Document? FindOpenDocument(string filePath)
    {
        try
        {
            var target = Path.GetFullPath(filePath);
            foreach (Document doc in CadApp.DocumentManager)
            {
                var name = doc.Database?.Filename;
                if (!string.IsNullOrWhiteSpace(name)
                    && string.Equals(Path.GetFullPath(name), target, StringComparison.OrdinalIgnoreCase))
                {
                    return doc;
                }
            }
        }
        catch
        {
        }

        return null;
    }

    private static string MakeUniqueFilePath(string desiredPath)
    {
        var dir = Path.GetDirectoryName(desiredPath) ?? "";
        var name = Path.GetFileNameWithoutExtension(desiredPath);
        var ext = Path.GetExtension(desiredPath);
        var idx = 1;
        var candidate = desiredPath;
        while (File.Exists(candidate) || FindOpenDocument(candidate) != null)
        {
            candidate = Path.Combine(dir, $"{name}_{idx}{ext}");
            idx++;
        }

        return candidate;
    }

    private static void CopyWithOverwrite(string src, string dst)
    {
        if (File.Exists(dst))
        {
            var attrs = File.GetAttributes(dst);
            if ((attrs & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(dst, attrs & ~FileAttributes.ReadOnly);
            }
        }

        File.Copy(src, dst, overwrite: true);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }
}
