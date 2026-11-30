using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;

namespace CadBatchToolSetup;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<AutoCadInstallation> _items = new();
    private readonly bool _autoUninstall;
    private bool _scheduleSelfCleanup;

    public MainWindow(bool autoUninstall = false)
    {
        _autoUninstall = autoUninstall;
        InitializeComponent();

        _cadGrid.ItemsSource = _items;
        _installDirText.Text = $"插件安装位置：{SetupEngine.DefaultInstallDir}（无需管理员权限）";

        Loaded += MainWindow_Loaded;
        Closed += (_, _) =>
        {
            if (_scheduleSelfCleanup)
            {
                SetupEngine.LaunchDeferredCleanup();
            }
        };
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        RefreshDetectedCads();

        if (_autoUninstall)
        {
            Uninstall_Click(this, new RoutedEventArgs());
        }
    }

    private void RefreshDetectedCads()
    {
        _items.Clear();
        var detected = AutoCadDetector.DetectAll();
        foreach (var item in detected)
        {
            _items.Add(item);
        }

        if (_items.Count == 0)
        {
            AppendLog("未在当前用户注册表中检测到 AutoCAD 2004–2024。请先至少启动一次 AutoCAD，再点击「重新检测 CAD」。");
        }
        else
        {
            AppendLog($"检测到 {_items.Count} 个 AutoCAD 安装版本，可直接点击「一键安装 / 更新」或「一键卸载插件」。");
        }

        if (!SetupEngine.HasEmbeddedPayload())
        {
            AppendLog("提示：当前为开发态构建，未内嵌 Payload.zip；请使用打包后的正式版 CadBatchToolSetup.exe 进行安装。");
        }
    }

    private void AppendLog(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        if (_logBox.Text.Length > 0)
        {
            _logBox.AppendText(Environment.NewLine);
        }

        _logBox.AppendText(line);
        _logBox.ScrollToEnd();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshDetectedCads();
    }

    private void Install_Click(object sender, RoutedEventArgs e)
    {
        var selected = _items.Where(x => x.Selected).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("请至少勾选一个要安装的 AutoCAD 版本。", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            SetupEngine.Install(selected, AppendLog);
            MessageBox.Show(
                "安装成功！\n\n请重新启动 AutoCAD，插件将自动加载并显示「CAD批打编号」菜单栏与功能区。\n\n可用命令：\n• BPLOT — 通用批量打印\n• BNUM — 逐点批量编号\n• BCOORD — 坐标引线标注\n• BSTAT — 长度与闭合面积统计\n• BPLOT_UNINSTALL — 卸载插件",
                Title,
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppendLog("安装失败：" + ex.Message);
            MessageBox.Show("安装失败：\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            "确定要彻底卸载「CadBatchTool」插件吗？\n\n卸载将清理：\n1. 所有 AutoCAD 2004–2024 的自动加载配置与信任路径\n2. Windows 控制面板卸载项\n3. 本地插件安装目录",
            "一键卸载插件",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            SetupEngine.UninstallAll(AppendLog, out var deferCleanup);
            if (deferCleanup)
            {
                _scheduleSelfCleanup = true;
            }

            foreach (var item in _items)
            {
                item.IsPluginInstalled = false;
            }

            MessageBox.Show(
                "卸载完成！所有 AutoCAD 自动加载项已清除。\n重新启动 AutoCAD 后将不再加载本插件。",
                "一键卸载插件",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            if (_autoUninstall)
            {
                Close();
            }
        }
        catch (Exception ex)
        {
            AppendLog("卸载失败：" + ex.Message);
            MessageBox.Show("卸载失败：\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
