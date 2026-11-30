# CadBatchTool — AutoCAD 通用批量打印与批量编号工具

基于 [Edwardhehe/batchPrintZWCAD](https://github.com/Edwardhehe/batchPrintZWCAD)（MIT）深度精简与定制，彻底移除无关模块，只保留最干净实用的两大核心功能：

1. **通用型批量打印 (`BPLOT`)**：在 CAD 中批量框选/扫描对象，自动识别**闭合多段线（LWPOLYLINE）+ 四条直线围成的矩形 + 块参照（Block）外框**，自动排序并调整比例进行打印。
2. **逐点批量编号 (`BNUM`)**：自定义**起始值、递增/递减、步长、补零位数、前缀/后缀、字高（含图中量取）、外框样式（无框/圆圈/方框）**，鼠标逐点点击放置并支持撤销。

---

## 版本支持（双版本覆盖 AutoCAD 2004–2024）

| 适用版本 | 实现方式 | 加载方式 | 下载产物 |
| :--- | :--- | :--- | :--- |
| **AutoCAD 2015–2024 (x64)** | C# (.NET Framework 4.8 + WPF) | `NETLOAD` 加载 `CadBatchTool.dll` | `CadBatchTool-AutoCAD2015-2024-Net48.zip` |
| **AutoCAD 2004–2014**（亦兼容更高版本） | AutoLISP + DCL（内置 DCL 兜底） | `APPLOAD` 加载 `lisp/CadBatchTool.lsp` | `CadBatchTool-AutoCAD2004-2014-LISP.zip` |

> 可直接在本仓库的 **Actions**（或 **Releases**）页面下载自动构建好的压缩包，无需本地安装 Visual Studio。

---

## 核心功能特性

### 1. 通用型批量打印 (`BPLOT`)
* **多类型矩形图框识别**：自动识别闭合多段线（LWPOLYLINE/2D/3D）、4 条独立直线/开放多段线围成的矩形、块参照外框，并自动去重、去嵌套和过滤空框。
* **输出方式双支持**：
  * **输出 PDF**：支持单页独立 PDF 输出，或勾选 **合并为单个 PDF（含书签）**。
  * **实体打印机直打**：自动列出本机实体打印机，直接发送打印任务。
* **比例调整双策略**：
  * **自动匹配标准比例**：按内置/自定义标准比例库自动匹配 A0–A4 及加长图幅与比例，可逐行下拉微调或右键批量修改。
  * **布满图纸 (Fit)**：选择统一纸张（如 A3/A4 或任意打印机介质），自动匹配横竖方向居中缩放打印；可选勾选“包含非标比例矩形”。
* **自定义 PDF 编号命名规则**：支持前缀、后缀、起始值、递增/递减、步长、补零位数（如 `A-001.pdf`、`010.pdf → 009.pdf`），实时预览并同步高亮显示在 CAD 图框上。
* **空间排序与原生预览**：支持“从左到右/从上到下”排序、CAD 临时红框高亮以及单张原生打印预览（.NET 版）。

### 2. 逐点批量编号 (`BNUM`)
* **编号规则**：支持自定义起始值、递增（+）/递减（-）、自定义步长、补零位数（0 表示不补零，1–8 位自动补零）、前缀与后缀，提供实时序列预览。
* **文字与外框样式**：支持自定义字高（提供“图中量取”两点定字高），支持 **无外框 / 圆圈外框 / 矩形方框**（纯几何图形，不依赖特殊字体）。
* **流畅交互**：点击一点放置一个编号，命令行支持随时输入 `U` 撤销上一个编号并回退序号，输入 `S` 随时重新打开设置窗体续编，回车或 ESC 结束。

---

## 安装与使用

### AutoCAD 2015–2024（.NET 插件版）
1. 解压 `CadBatchTool-AutoCAD2015-2024-Net48.zip` 到固定目录（不要删掉同级依赖 DLL 和 `Plotters` 目录）。
2. 在 AutoCAD 中输入 `NETLOAD`，选择 `CadBatchTool.dll`。
3. 加载后会自动添加顶部菜单/功能区选项卡 **CAD批打编号**，也可直接输入命令：
   * `BPLOT` — 打开通用批量打印面板
   * `BNUM` — 启动逐点批量编号
   * `BPLOT_SHORTCUTS` — 自定义快捷命令别名（写入 `acad.pgp`）
   * `BPLOT_AUTOLOAD` / `BPLOT_UNAUTOLOAD` — 一键安装/卸载当前 AutoCAD 自动加载
   * `BPLOT_RIBBON` — 手动刷新功能区选项卡

### AutoCAD 2004–2014（AutoLISP 兼容版）
1. 解压 `CadBatchTool-AutoCAD2004-2014-LISP.zip`（`CadBatchTool.lsp` 内置 DCL 兜底，单文件也能直接运行）。
2. 在 AutoCAD 中输入 `APPLOAD`（简写 `AP`），选择 `CadBatchTool.lsp` 点击加载（可加入启动组实现开机自启）。
3. 直接输入命令：
   * `BPLOT` — 框选图框后弹出对话框，配置设备/纸张/比例/PDF 编号规则后批量打印
   * `BNUM` — 弹出编号设置对话框，配置后在图纸上逐点点击放置

---

## 本地从源码编译（Windows）

```powershell
dotnet build src/AcadBatchPlot/AcadBatchPlot.csproj -c Release
```
编译产物位于 `bin-acad/` 目录（`CadBatchTool.dll` 及其依赖项）。

## 致谢与许可
本项目基于 MIT 协议开源，模板源自 [Edwardhehe/batchPrintZWCAD](https://github.com/Edwardhehe/batchPrintZWCAD)，详见 [LICENSE](LICENSE)。
