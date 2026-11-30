using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Microsoft.Win32;

namespace CadBatchToolSetup;

public sealed class AutoCadInstallation : INotifyPropertyChanged
{
    private bool _selected = true;
    private bool _isPluginInstalled;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string ReleaseKey { get; set; } = "";
    public string ProductKey { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public int Year { get; set; }
    /// <summary>true = AutoCAD 2015–2024 (.NET 插件), false = AutoCAD 2004–2014 (AutoLISP)。</summary>
    public bool UseDotNetPlugin { get; set; }

    public string ModeLabel => UseDotNetPlugin ? ".NET 插件 (2015-2024)" : "AutoLISP 兼容版 (2004-2014)";
    public string StatusLabel => IsPluginInstalled ? "已安装" : "未安装";

    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
        }
    }

    public bool IsPluginInstalled
    {
        get => _isPluginInstalled;
        set
        {
            if (_isPluginInstalled == value) return;
            _isPluginInstalled = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPluginInstalled)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusLabel)));
        }
    }

    public string FullProductRegistryPath => $@"Software\Autodesk\AutoCAD\{ReleaseKey}\{ProductKey}";
}

public static class AutoCadDetector
{
    private static readonly Dictionary<string, (int Year, bool IsDotNet)> KnownReleases =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["R16.0"] = (2004, false),
            ["R16.1"] = (2005, false),
            ["R16.2"] = (2006, false),
            ["R17.0"] = (2007, false),
            ["R17.1"] = (2008, false),
            ["R17.2"] = (2009, false),
            ["R18.0"] = (2010, false),
            ["R18.1"] = (2011, false),
            ["R18.2"] = (2012, false),
            ["R19.0"] = (2013, false),
            ["R19.1"] = (2014, false),
            ["R20.0"] = (2015, true),
            ["R20.1"] = (2016, true),
            ["R21.0"] = (2017, true),
            ["R22.0"] = (2018, true),
            ["R23.0"] = (2019, true),
            ["R23.1"] = (2020, true),
            ["R24.0"] = (2021, true),
            ["R24.1"] = (2022, true),
            ["R24.2"] = (2023, true),
            ["R24.3"] = (2024, true),
        };

    public static List<AutoCadInstallation> DetectAll()
    {
        var found = new Dictionary<string, AutoCadInstallation>(StringComparer.OrdinalIgnoreCase);

        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, view);
                using var acadRoot = hkcu.OpenSubKey(@"Software\Autodesk\AutoCAD");
                if (acadRoot == null) continue;

                foreach (var release in acadRoot.GetSubKeyNames())
                {
                    if (!KnownReleases.TryGetValue(release, out var info))
                    {
                        continue;
                    }

                    using var releaseKey = acadRoot.OpenSubKey(release);
                    if (releaseKey == null) continue;

                    foreach (var product in releaseKey.GetSubKeyNames())
                    {
                        if (!product.StartsWith("ACAD-", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var uniqueKey = release + "|" + product;
                        if (found.ContainsKey(uniqueKey)) continue;

                        using var productKey = releaseKey.OpenSubKey(product);
                        if (productKey == null) continue;

                        var productName = ReadFriendlyProductName(release, product, info.Year);
                        var isInstalled = info.IsDotNet
                            ? CheckDotNetInstalled(productKey)
                            : CheckLispInstalled(productKey);

                        found[uniqueKey] = new AutoCadInstallation
                        {
                            ReleaseKey = release,
                            ProductKey = product,
                            Year = info.Year,
                            DisplayName = productName,
                            UseDotNetPlugin = info.IsDotNet,
                            IsPluginInstalled = isInstalled,
                            Selected = true
                        };
                    }
                }
            }
            catch
            {
            }
        }

        return found.Values
            .OrderByDescending(x => x.Year)
            .ThenBy(x => x.ProductKey, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string ReadFriendlyProductName(string release, string product, int year)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = hklm.OpenSubKey($@"SOFTWARE\Autodesk\AutoCAD\{release}\{product}");
                var name = key?.GetValue("ProductName")?.ToString();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    return $"{name} ({release})";
                }
            }
            catch
            {
            }
        }

        return $"AutoCAD {year} ({release} / {product})";
    }

    private static bool CheckDotNetInstalled(RegistryKey productKey)
    {
        try
        {
            using var appKey = productKey.OpenSubKey(@"Applications\CadBatchTool");
            var loader = appKey?.GetValue("LOADER")?.ToString();
            return !string.IsNullOrWhiteSpace(loader);
        }
        catch
        {
            return false;
        }
    }

    private static bool CheckLispInstalled(RegistryKey productKey)
    {
        try
        {
            using var profiles = productKey.OpenSubKey("Profiles");
            if (profiles == null) return false;
            foreach (var profile in profiles.GetSubKeyNames())
            {
                using var startup = profiles.OpenSubKey($@"{profile}\Dialogs\Appload\Startup");
                if (startup == null) continue;
                var numObj = startup.GetValue("NumStartup");
                if (numObj == null || !int.TryParse(numObj.ToString(), out var count)) continue;
                for (var i = 1; i <= count; i++)
                {
                    var val = startup.GetValue(i + "Startup")?.ToString() ?? "";
                    if (val.IndexOf("CadBatchTool.lsp", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
            }
        }
        catch
        {
        }

        return false;
    }
}
