using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace ZwcadBatchPlot;

public sealed partial class BatchPlotCommands : IExtensionApplication
{
    private static RectangleBatchPlotForm? _rectangleBatchPlotForm;

    static BatchPlotCommands()
    {
        LoadedAssemblyResolver.Register();
    }

    public void Initialize()
    {
        LoadedAssemblyResolver.Register();
        if (IsCoreConsole())
        {
            return;
        }

        var pdfInstall = AcadPlotterInstaller.InstallBundledPlotter();
        AcadPlotterInstaller.RefreshPlotterDevicesIfNeeded(pdfInstall.Written);
        CadMenuInstaller.Install();
        CommandAliasManager.Apply(AppSettingsStore.Load().CommandAliases, out _);
    }

    public void Terminate()
    {
    }

    private static bool IsCoreConsole()
    {
        try
        {
            var processName = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
            return string.Equals(processName, "accoreconsole", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    // ---- 核心命令入口 ----

    [CommandMethod("BPLOT", CommandFlags.Session)]
    public void BatchPlot() => ShowRectangleBatchPlotCore();

    [CommandMethod("BNUM")]
    public void BatchNumber()
    {
        var doc = CadApp.DocumentManager.MdiActiveDocument;
        if (doc == null)
        {
            return;
        }

        BatchNumberCommands.Execute(doc);
    }

    [CommandMethod("BCOORD")]
    public void BatchCoordLabel()
    {
        var doc = CadApp.DocumentManager.MdiActiveDocument;
        if (doc == null)
        {
            return;
        }

        CoordLabelCommands.Execute(doc);
    }

    [CommandMethod("_CBT_INTERNAL_PREVIEW", CommandFlags.NoHistory)]
    public void InternalPreview()
    {
        var request = PendingPlotPreview.Take();
        if (request == null)
        {
            return;
        }

        try
        {
            PlotterService.Preview(request.Job, request.DeviceName, request.StyleSheet, request.Document);
        }
        catch (System.Exception ex)
        {
            request.OnError?.Invoke(ex);
        }
        finally
        {
            request.OnFinally?.Invoke();
        }
    }

    [CommandMethod("BPLOT_SHORTCUTS", CommandFlags.Session)]
    public void ShortcutSettings()
    {
        var settings = AppSettingsStore.Load();
        var form = new ShortcutSettingsDialog(settings.CommandAliases);
        if (CadDialog.ShowModal(form) != true)
        {
            return;
        }

        settings.CommandAliases = CommandAliasManager.NormalizeAliases(
            form.Aliases.ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase));

        try
        {
            AppSettingsStore.Save(settings);
        }
        catch (System.Exception ex)
        {
            MessageBox.Show(AppSettingsStore.FormatSaveError(ex), "快捷键设置", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var applied = CommandAliasManager.Apply(settings.CommandAliases, out var message);
        MessageBox.Show(message, "快捷键设置", MessageBoxButton.OK, applied ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    [CommandMethod("BPLOT_RIBBON")]
    public void InstallRibbonTab() => CadRibbonInstaller.InstallNow();

    [CommandMethod("BPLOT_AUTOLOAD")]
    public void InstallAutoload()
    {
        try
        {
            var roots = AutoloadManager.Install();
            MessageBox.Show(
                "已安装自动加载。\n\n仅对当前这套 AutoCAD 生效，下次启动后将自动加载本插件。\n\n写入位置:\n" + string.Join("\n", roots),
                "CAD 批量打印与编号",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (System.Exception ex)
        {
            MessageBox.Show("安装自动加载失败: " + ex.Message, "CAD 批量打印与编号", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [CommandMethod("BPLOT_UNAUTOLOAD")]
    public void UninstallAutoload()
    {
        try
        {
            var removed = AutoloadManager.Uninstall();
            MessageBox.Show(
                removed > 0
                    ? "已卸载当前 AutoCAD 的自动加载项。当前会话插件仍可继续使用，重启后不再自动加载。"
                    : "没有找到已安装的自动加载项。",
                "CAD 批量打印与编号",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (System.Exception ex)
        {
            MessageBox.Show("卸载自动加载失败: " + ex.Message, "CAD 批量打印与编号", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static void ShowRectangleBatchPlotCore()
    {
        var doc = CadApp.DocumentManager.MdiActiveDocument;
        if (doc == null)
        {
            return;
        }

        if (_rectangleBatchPlotForm is { IsLoaded: true })
        {
            _rectangleBatchPlotForm.Activate();
            return;
        }

        var form = new RectangleBatchPlotForm(doc);
        _rectangleBatchPlotForm = form;
        form.Closed += (_, _) =>
        {
            if (ReferenceEquals(_rectangleBatchPlotForm, form))
            {
                _rectangleBatchPlotForm = null;
            }
        };

        CadDialog.ShowModeless(form);
    }

    internal static TitleBlockScanScope? PromptScanScope(Window? owner = null)
    {
        TitleBlockScanScope? chosen = null;
        var dialog = new Window
        {
            Title = "选择扫描范围",
            Width = 340,
            MinWidth = 320,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            WindowStyle = WindowStyle.ToolWindow,
            FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI"),
            FontSize = 11
        };

        var panel = new StackPanel { Margin = new Thickness(16, 14, 16, 16) };
        panel.Children.Add(new TextBlock { Text = "请选择要扫描矩形图框的空间范围：", Margin = new Thickness(0, 0, 0, 10) });

        void AddScopeButton(string label, TitleBlockScanScope scope)
        {
            var btn = new Button
            {
                Content = label,
                Height = 30,
                Margin = new Thickness(0, 0, 0, 6)
            };
            btn.Click += (_, _) =>
            {
                chosen = scope;
                dialog.DialogResult = true;
                dialog.Close();
            };
            panel.Children.Add(btn);
        }

        AddScopeButton("当前空间（当前模型或当前布局）", TitleBlockScanScope.CurrentSpace);
        AddScopeButton("模型空间", TitleBlockScanScope.ModelSpace);
        AddScopeButton("全部布局空间", TitleBlockScanScope.PaperLayouts);
        AddScopeButton("全部空间（模型 + 所有布局）", TitleBlockScanScope.AllSpaces);

        dialog.Content = panel;
        if (owner != null)
        {
            dialog.Owner = owner;
        }

        CadDialog.ShowModal(dialog);
        return chosen;
    }
}
