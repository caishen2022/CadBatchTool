using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.PlottingServices;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
#if ACAD_CORE
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
#else
using CadApp = Autodesk.AutoCAD.ApplicationServices.Application;
#endif

/**
 * @file PlotterService.cs（AutoCAD）
 * @description 出图服务入口：批量/单张打印与预览的编排层。
 *
 * 主要功能：
 * - PlotMany / Plot / Preview：对外 API
 * - 按文档分组调度（当前打开图 / 外部多文件）
 * - 文本转几何、介质目录缓存等跨任务共享状态
 *
 * 核心代码：
 * - GetGroupKey：当前图走 PlotDocumentJobs，外部图走 PlotExternalFileJobs
 * - PlotDocumentJobs：单文件路径；PlotExternalFileJobs：多文件独立路径
 *
 * 注意：本文件不做 PlotSettings 细节配置；窗口、比例、介质见同目录其他 partial。
 */

namespace ZwcadBatchPlot;

public static partial class PlotterService
{
    private const double MediaMatchToleranceMm = 3d;
    private const double ExactMediaToleranceMm = 0.05d;

    /** PlotJobResult：单次出图任务结果：关联作业与异常；Succeeded 表示无 Error。 */
    public sealed class PlotJobResult
    {
        public PlotJob Job { get; set; } = new();
        public Exception? Error { get; set; }
        public bool Succeeded => Error == null;
    }

    /** MediaChoice：介质选择结果：名称、毫米尺寸、旋转偏好及是否要求精确尺寸。 */
    private sealed class MediaChoice
    {
        public string Name { get; set; } = "";
        public double WidthMm { get; set; }
        public double HeightMm { get; set; }
        public double Error { get; set; }
        public bool IsFullBleed { get; set; }
        public bool UseClosestBySize { get; set; }
        public bool RequiresExactSize { get; set; }
        public double SizeToleranceMm { get; set; } = MediaMatchToleranceMm;
        public bool FromCachedCatalog { get; set; }
        public PlotRotation PreferredRotation { get; set; }
    }

    /** MediaCatalogItem：介质目录缓存项：名称与物理宽高（毫米）。 */
    private sealed class MediaCatalogItem
    {
        public string Name { get; set; } = "";
        public double WidthMm { get; set; }
        public double HeightMm { get; set; }
        public bool IsFullBleed { get; set; }
    }

    /** CachedMediaCatalogException：缓存的介质目录失效时抛出，触发清缓存并重读 PC3。 */
    private sealed class CachedMediaCatalogException : Exception
    {
        public CachedMediaCatalogException(Exception innerException)
            : base("缓存的打印纸张配置已失效。", innerException)
        {
        }
    }

    private static readonly object MediaCatalogCacheLock = new();
    private static readonly Dictionary<string, IReadOnlyList<MediaCatalogItem>> MediaCatalogCache =
        new(StringComparer.OrdinalIgnoreCase);

    /** ValidatedPlot：已通过 PlotInfoValidator 的打印包：Info / Settings / Media / Rotation。 */
    private sealed class ValidatedPlot : IDisposable
    {
        public PlotInfo Info { get; set; } = new();
        public PlotSettings Settings { get; set; } = null!;
        public MediaChoice Media { get; set; } = new();
        public PlotRotation Rotation { get; set; }

        /** Dispose：释放 PlotSettings。 */
        public void Dispose()
        {
            Settings.Dispose();
        }
    }

    /** PlotDeviceEntry：可用绘图仪/实体打印机条目。 */
    public sealed class PlotDeviceEntry
    {
        public string Name { get; set; } = "";
        public bool IsPdfDevice { get; set; }
        public override string ToString() => Name;
    }

    /** DeviceMediaEntry：指定设备可用的纸张介质条目。 */
    public sealed class DeviceMediaEntry
    {
        public string CanonicalName { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public double WidthMm { get; set; }
        public double HeightMm { get; set; }
        public override string ToString() => DisplayName;
    }

    /** GetAvailablePlotDevices：枚举 AutoCAD 中所有可用绘图仪和系统实体打印机。 */
    public static IReadOnlyList<PlotDeviceEntry> GetAvailablePlotDevices()
    {
        var result = new List<PlotDeviceEntry>();
        try
        {
            var validator = PlotSettingsValidator.Current;
            using var settings = new PlotSettings(true);
            validator.RefreshLists(settings);
            foreach (var raw in validator.GetPlotDeviceList().Cast<string>())
            {
                var name = (raw ?? "").Trim();
                if (name.Length == 0
                    || string.Equals(name, "None", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "无", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // 排除非 PDF/非实体打印的纯虚拟光栅/DWF/PostScript PC3
                if (name.EndsWith(".pc3", StringComparison.OrdinalIgnoreCase)
                    && !IsPdfDeviceName(name))
                {
                    continue;
                }

                result.Add(new PlotDeviceEntry
                {
                    Name = name,
                    IsPdfDevice = IsPdfDeviceName(name)
                });
            }
        }
        catch
        {
        }

        return result;
    }

    /** IsPdfDeviceName：判断设备名是否为 PDF 输出设备（包含插件自带 LA_pdf.pc3、DWG To PDF.pc3 及 AutoCAD PDF 系列）。 */
    public static bool IsPdfDeviceName(string deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return false;
        }

        return deviceName.IndexOf("PDF", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /** GetDeviceMediaEntries：获取指定设备支持的纸张列表（含可读显示名与物理尺寸）。 */
    public static IReadOnlyList<DeviceMediaEntry> GetDeviceMediaEntries(string deviceName)
    {
        var entries = new List<DeviceMediaEntry>();
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return entries;
        }

        try
        {
            var validator = PlotSettingsValidator.Current;
            var catalog = GetMediaCatalog(validator, modelType: true, deviceName, forceDeviceReload: false, out _);
            using var settings = new PlotSettings(true);
            validator.SetPlotConfigurationName(settings, deviceName, null);
            validator.RefreshLists(settings);

            foreach (var item in catalog)
            {
                string localeName = item.Name;
                try
                {
                    var localized = validator.GetLocaleMediaName(settings, item.Name);
                    if (!string.IsNullOrWhiteSpace(localized))
                    {
                        localeName = localized;
                    }
                }
                catch
                {
                }

                var display = item.WidthMm > 0 && item.HeightMm > 0
                    ? $"{localeName} ({item.WidthMm:0.##}×{item.HeightMm:0.##}mm)"
                    : localeName;
                entries.Add(new DeviceMediaEntry
                {
                    CanonicalName = item.Name,
                    DisplayName = display,
                    WidthMm = item.WidthMm,
                    HeightMm = item.HeightMm
                });
            }
        }
        catch
        {
        }

        return entries;
    }

    /** PlotMany：批量出图入口（支持 PDF 文件输出与实体打印机直打）。 */
    public static List<PlotJobResult> PlotMany(
        IReadOnlyList<PlotJob> jobs,
        string deviceName,
        string styleSheet,
        Document currentDocument,
        AppSettings settings,
        Action<PlotJob>? beforeJob = null,
        CancellationToken cancellationToken = default,
        bool plotToFile = true)
    {
        var results = new List<PlotJobResult>();
        var oldActive = CadApp.DocumentManager.MdiActiveDocument;

        if (plotToFile)
        {
            EnsureTextGeometryMode(deviceName, settings.ConvertTextToGeometryWhenPlotting);
        }

        using var variables = PlotSystemVariables.Apply(settings.PlotTransparency);
        WarmUpPlotPipeline(deviceName, styleSheet);
        try
        {
            var jobList = jobs.ToList();
            try
            {
                PlotDocumentJobs(
                    currentDocument,
                    jobList,
                    deviceName,
                    styleSheet,
                    settings,
                    beforeJob,
                    results,
                    cancellationToken,
                    plotToFile);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                foreach (var job in jobList.Where(job => !results.Any(x => ReferenceEquals(x.Job, job))))
                {
                    results.Add(new PlotJobResult { Job = job, Error = ex });
                }
            }
        }
        finally
        {
            if (oldActive != null && !oldActive.IsDisposed)
            {
                CadApp.DocumentManager.MdiActiveDocument = oldActive;
            }
        }

        return results;
    }

    /** Plot：单张出图。 */
    public static void Plot(PlotJob job, string deviceName, string styleSheet, Document currentDocument, AppSettings settings, bool plotToFile = true)
    {
        var result = PlotMany(new[] { job }, deviceName, styleSheet, currentDocument, settings, plotToFile: plotToFile).FirstOrDefault();
        if (result?.Error != null)
        {
            throw result.Error;
        }
    }

    /** Preview：在当前文档中打开 CAD 原生打印预览。 */
    public static void Preview(PlotJob job, string deviceName, string styleSheet, Document currentDocument)
    {
        var settings = AppSettingsStore.Load();
        if (IsPdfDeviceName(deviceName))
        {
            EnsureTextGeometryMode(deviceName, settings.ConvertTextToGeometryWhenPlotting);
        }

        using var variables = PlotSystemVariables.Apply(settings.PlotTransparency);
        var active = CadApp.DocumentManager.MdiActiveDocument;
        if (active != null && IsCurrentDocumentJob(job, active))
        {
            currentDocument = active;
        }

        using (currentDocument.LockDocument())
        {
            string? lastSpaceKey = null;
            EnsureSpaceRegenerated(currentDocument, job, ref lastSpaceKey);
            if (!job.IsPaperSpace && !job.IsDcsWindow)
            {
                PrepareEditorViewForPlot(currentDocument, job);
            }

            PreviewDatabase(currentDocument.Database, currentDocument.Name, job, deviceName, styleSheet, currentDocument);
        }
    }

    /** EnsureTextGeometryMode：PDF 出图前按设置切换文本转几何相关模式。 */
    private static void EnsureTextGeometryMode(string deviceName, bool convertToGeometry)
    {
        WaitForPlotIdle();
        var result = AcadPlotterInstaller.ApplyTextGeometryMode(deviceName, convertToGeometry);
        if (!result.Success)
        {
            throw new InvalidOperationException(result.Message);
        }

        if (result.Changed)
        {
            InvalidateMediaCatalog(deviceName);
        }
    }

    /** PlotDocumentJobs：当前文档逐张出图。 */
    private static void PlotDocumentJobs(
        Document doc,
        IReadOnlyList<PlotJob> jobs,
        string deviceName,
        string styleSheet,
        AppSettings settings,
        Action<PlotJob>? beforeJob,
        List<PlotJobResult> results,
        CancellationToken cancellationToken,
        bool plotToFile)
    {
        string? lastSpaceKey = null;
        foreach (var job in jobs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                beforeJob?.Invoke(job);
                using (doc.LockDocument())
                {
                    EnsureSpaceRegenerated(doc, job, ref lastSpaceKey);
                    if (!job.IsPaperSpace && !job.IsDcsWindow)
                    {
                        PrepareEditorViewForPlot(doc, job);
                    }

                    PlotDatabase(doc.Database, doc.Name, job, deviceName, styleSheet, settings, doc, plotToFile);
                }

                results.Add(new PlotJobResult { Job = job });
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                results.Add(new PlotJobResult { Job = job, Error = ex });
            }
        }
    }
}
