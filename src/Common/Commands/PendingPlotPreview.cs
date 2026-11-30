using System;
using System.Windows.Threading;
using Autodesk.AutoCAD.ApplicationServices;

namespace ZwcadBatchPlot;

/// <summary>
/// 非模态批打窗把预览请求交给内部命令执行时的暂存区。
/// AutoCAD PlotEngine 交互预览必须在文档命令上下文中启动。
/// </summary>
internal static class PendingPlotPreview
{
    private static readonly object Gate = new();
    private static Request? _pending;

    internal sealed class Request
    {
        public PlotJob Job { get; set; } = null!;
        public string DeviceName { get; set; } = "";
        public string StyleSheet { get; set; } = "";
        public Document Document { get; set; } = null!;
        public Action? OnFinally { get; set; }
        public Action<Exception>? OnError { get; set; }
    }

    public static void Start(Request request, Dispatcher dispatcher)
    {
        try
        {
            Queue(request);
            request.Document.SendStringToExecute("_CBT_INTERNAL_PREVIEW ", true, false, false);
        }
        catch
        {
            Take();
            throw;
        }
    }

    public static void Queue(Request request)
    {
        lock (Gate)
        {
            _pending = request;
        }
    }

    public static Request? Take()
    {
        lock (Gate)
        {
            var request = _pending;
            _pending = null;
            return request;
        }
    }
}
