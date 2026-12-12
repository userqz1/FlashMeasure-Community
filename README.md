# 闪测工作台（FlashMeasure）

面向二维光学影像尺寸检测的 Windows x64 桌面计量软件（`.NET 8.0` + `WPF`），底层基于锁定的 **QiVision SDK 2.2.0**（`.sdk/qivision/`）。

正式运行程序输出至 `artifacts/Release/FlashMeasure.exe`，根目录提供快捷启动脚本 `启动闪测工作台.cmd`。完整操作手册请参见 **[docs/使用说明书.md](docs/使用说明书.md)**（可通过 `scripts/build-manual-pdf.ps1` 本地导出 PDF）。

---

## 核心功能一览

### 1. 测量设定与交互画布
- **智能亚像素交互画布**：
  - **1 键边缘吸附与模板实时绿线预览**：支持直线 / 基准线 / 圆孔 / 圆弧 / 定位模板悬停自动吸附（单击即确认，按住 `Alt` 临时切手动），**2 点画线**（按住 `Shift` 锁定 0°/45°/90°）、**3 点定圆 / 3 点定圆弧**、**拖拽手绘**；注册定位图样时悬停或拖框均可实时预览框内绿色模板特征边缘；用户搜索框与实测拟合边分离显示，拖动直线/圆 ROI 句柄不再被自动吸附回弹。
  - **高对比粉红搜索带、扫描方向箭头与 ROI 局部屏蔽（Mask）**：双层深色描边 + 半透明品红搜索带直观显示底层卡尺范围与扫描法线，**整条粉红虚线外框均可直接拖动**调整搜索半宽；选中要素可直接框选多个红色斜线屏蔽区，自动排除毛刺/缺口/倒角干扰点并随模板位姿刚体随动；支持圆弧起止角句柄、标注框拖拽与持久化、红 `×` 离群/屏蔽点可视化。
  - **全高纯净光学视口 + 右侧上下文属性面板**：画布无任何遮挡浮条；选中要素后右侧自动展开上下文属性面板（极性切换、`⇄反转` 扫描方向、首边缘/最强/中心附近优先、局部屏蔽区、嵌入式实时边缘强度图与黄色可拖动阈值线、距离模式切换与 `调A / 调B` 跳转、就地快捷公差与 `←实测`）。
  - **分层参数设定窗口**：测量项完整参数窗采用 `① 基本与公差 / ② 边缘检测 / ③ 专家算法` 三标签页 + 3 组场景预设 + 嵌入式实时边缘梯度图 + 实时防抖预览（单值项自动隐藏空明细表，重画同步支持自动吸附）；模板参数窗内置 4 组场景预设、常用/高级分层折叠与右侧 WYSIWYG 绿色特征轮廓 + 屏蔽区画布。
  - **所画即所得与效率手势**：设定/单品模式下画完或拖句柄自动静默刷新实时测量值；支持 **`手动测量`** 与 **`连续添加`** 快捷开关、**文件拖拽打开**（图片、`.fmprog/.fmint/.fmrec` 程序与 `.fmcal` 标定文件）、右键自动选中与 **重叠要素挑选子菜单**、引导流程第 2 步右键回退、双击编辑、`Ctrl+C / Ctrl+V / Ctrl+D` 复制粘贴、智能级联/孤立辅助线清理、`Ctrl+Z / Ctrl+Y` 40 步撤销重做、中键双击适应窗口、`M` 4× 放大镜、`G` 坐标网格。
- **完整 2D 测量工具集**：
  - **基础尺寸**：`线-线`、`圆-圆`、`圆-线`、`线-点`、`点-点`、`圆-点`、圆直径/半径（支持稳健拟合、最大内切圆 `MIC`、外轴最小外接圆 `MCC`）、圆弧半径、两线夹角、基准 X/Y 坐标、运算公式。
  - **工业专项特征**：**角 R**（倒圆角亚像素曲率分离拟合）、**C 面**（倒角 C 值 / 斜边长 / 倒角角度）、**槽孔**（腰形孔总长 / 槽宽 / 圆心距 / 端 R）、**面积 / 周长**（亚像素闭合轮廓 Shoelace 面积与周长）。
  - **辅助几何与结合要素**：**最大 / 最小极值点**（最上 / 最下 / 最左 / 最右，随工件旋转自适应）、**线的结合**（跨缺口合并 2～3 段直边）、**圆的结合**（跨开口合并 2～3 段同心圆弧/圆）、中点、两线交点、圆/弧中心、平行线、垂直线、切线（点到圆 / 两圆内外公切线）、相切圆、中心线。
  - **轮廓与节距**：平均/最大/最小边缘宽度（支持逐段公差）、直线节距与圆周节距（7 种图样、缺齿检测、齿数判定、累积/部分累积误差 $F_p$）。
  - **几何公差（GD&T）与 DXF 轮廓度比对**：真直度（默认最小区域 `MZ`）、真圆度（默认 `MZ`，配套 **真圆度极坐标放大图** 窗口，支持 `自动 / 10×～500×` 倍率、公差带环与极值角标注）、平行度、直角度、位置度、同心度、对称度，支持 **内孔 / 外轴 `MMC Ⓜ / LMC Ⓛ` 实体补偿** 与 **单边公差（仅上限或仅下限）**；新增 **DXF 轮廓度比对**（基于实测亚像素轮廓与理论 `.dxf` 的 2D 刚体最佳匹配 Best-Fit ICP / 固定比对，画布实时渲染绿/红彩色偏差针与最大正负偏差）。
  - **标定、公差表与 CAD 双向互转**：棋盘格 & 圆点阵自动单应标定（`.fmcal` 物理 `mm` 测量）、点对仿射与相机位姿标定、多图层分组显隐、**标准/自定义公差表管理**（内置 ISO 2768-f/m/c/v 与精密电子件表，支持 `.fmtol` 读写与一键分段套用）、**DXF 导入叠加/转要素 + 实测几何 DXF 导出**（输出标准 ASCII AutoCAD DXF，支持 `LINE / CIRCLE / ARC / POINT / LWPOLYLINE` 世界坐标导出）。

### 2. 连续测量、多工件与自动化
- **定位随动与一图多工件**：支持形状模板自动参数优化、多工件同框逐件判定与自动跳过超出画面的残件。
- **多模板自动型号识别（`.fmrec`）**：单次采图同时匹配多个型号模板，自动派发对应 `.fmprog` 测量。
- **多程序整合（`.fmint`）**：支持同图串行与逐面换图整合，跨面公式与综合判定。
- **自动连测**：支持批量检图、**热目录监控（`FileSystemWatcher` 新图自动加载连测）**、扫码枪自动切程与批次/串行号自增、OLED 误差条显示与误差排序、取消上次保存。

### 3. 自动测量、单品测量、统计 SPC 与报告
- **智能亚像素自动测量**：自动识别图像中的圆孔、直边、圆弧与圆心距，支持载入 `.fmcal` 输出毫米尺寸、画布移除不需要的项，并支持 **一键「转为测量程序」** 直接进入测量设定继续加公差与模板。
- **统计与 SPC 分析**：真实记录趋势图、直方图、`Cp / Cpk`（支持单边公差 `Cpu / Cpl`）、按日期/批号/最近件数筛选与全项目 SPC CSV / Excel / DFQ（Q-DAS）导出。
- **专业检验报告**：支持 HTML、XPS、打印、OpenXML `.xlsx` 与套打模板填充，**自动生成并嵌入高清带标注工件图**（HTML 内联 + Excel DrawingML 嵌图），并在含真圆度项目时自动嵌入**真圆度极坐标放大图**。
- **本机安全、品牌标识与多语言**：单密码 / 多角色账号（RBAC）+ 不可篡改审计日志；统一经典仪器灰工业视觉，支持自定义品牌标识与中英切换。

---

## 目录结构

```text
LICENSE                      # Apache License 2.0（仅覆盖本仓库开源上层代码）
NOTICE                       # Open-Core 版权与闭源 SDK 边界声明
src/
  FlashMeasure.Core/         # 核心测量编排、QiVision 封装、标定（单应+多姿态畸变）、DXF 模板、GD&T、ISO 286/2768、SPC、报告与授权接口
  FlashMeasure.App/          # 纯净商业版 WPF 桌面工作台（不含任何验收测试代码）
tests/
  FlashMeasure.UnitTests/    # 零外部依赖秒级 Core 单元测试（纯几何/GD&T/ISO 286/2768/标注布局）
  FlashMeasure.Verification/ # 独立隔离的端到端自动化验收工程
samples/                     # 可再发行内置演示工件（stamped-part、bearing CC0）
scripts/                     # i18n 校验、独立验收脚本与商业安装包构建脚本
docs/                        # 完整 Markdown 操作说明书
.sdk/qivision/               # 锁定的 QiVision SDK 2.2.0 清单（sdk.lock.json）与许可文本（不含 DLL）
```

---

## 开源协议与闭源 SDK 说明（Open-Core）

- **上层工作台源码（本仓库）**：采用 **[Apache License 2.0](LICENSE)** 开源（另见 [NOTICE](NOTICE)），涵盖 `src/`、`tests/`、`scripts/`、`locales/` 及自建/CC0 示例素材。
- **底层算法引擎（QiVision SDK 2.2.0）**：`QiVision.dll`、`qivision_c.dll`、`QiVision.Native.dll` 属于**闭源商业组件**，**不包含**在本 Git 仓库中，亦不受 Apache-2.0 协议覆盖；其使用、试用与商业再发行须单独获取官方授权并遵守 [.sdk/qivision/QiVision-LICENSE.txt](.sdk/qivision/QiVision-LICENSE.txt)。
- **本地私有验证样图**：可选的本地端到端回归样图统一放置在 `.gitignore` 忽略的 `samples/local-fixtures/` 目录，不会随开源仓库分发；公开克隆仅包含可再发行的 `samples/stamped-part/` 与 `samples/bearing/`（CC0）。

---

## 构建与自动化验证

### 首次克隆后准备闭源 QiVision SDK 运行库
本仓库仅追踪 `.sdk/qivision/sdk.lock.json` 与第三方许可文本，不提交 `.dll` 二进制。获取授权的 QiVision Form B SDK（`QiVision.dll`、`qivision_c.dll`、`QiVision.Native.dll`）后，执行以下命令同步并自动校验 SHA-256：
```powershell
# 从离线授权 SDK 目录同步（推荐）：
powershell -ExecutionPolicy Bypass -File tools\sync-qivision-sdk.ps1 -SdkArchiveDir <sdk_dll_dir>
# 或从本地同级 QiVision 源码构建目录同步：
# powershell -ExecutionPolicy Bypass -File tools\sync-qivision-sdk.ps1 -QiVisionRepo <qivision_repo_dir>
```

### 运行秒级核心单元测试（零外部样图依赖）
```powershell
dotnet test tests\FlashMeasure.UnitTests\FlashMeasure.UnitTests.csproj -c Release
```

### 发布纯净商业版 Release（零测试代码）
```powershell
dotnet publish src\FlashMeasure.App\FlashMeasure.App.csproj -c Release -r win-x64 -o artifacts\Release
```

### 一键运行独立自动化验收（`tests/FlashMeasure.Verification`）
```powershell
powershell -ExecutionPolicy Bypass -File scripts\run-verification.ps1
```
验收通过独立可执行程序 `artifacts/Verification/FlashMeasure.Verification.exe` 在屏幕外无干扰运行，结果与渲染截图写入 `artifacts/Verification/acceptance/<timestamp>/`，不污染正式程序与正常测量记录（注：部分端到端回归套件需本地已授权的 `.gitignore` 验证样图；外部开源克隆可直接运行 `FlashMeasure.UnitTests` 及 `stamped-part` / `bearing` 演示流程）。

---

## 当前边界说明
- 已预留标准化工业硬件接口（`ICameraDevice` / `ILightingController` / `IStageController`）并内置完整光学仿真闭环，待实机硬件到位后直接填入厂商驱动实现即可。
- 标定已同时支持 **远心镜头（2D 平面单应）** 与 **普通/大视野镜头（多姿态内参 + 径向畸变校正）**，并内置标准量块实测校验档案；正式计量出厂前仍建议结合实物玻璃标准件完成现场 GR&R 验证。
- Core 层已预留 `ILicenseProvider` 及纯 `.NET 8` ECDSA P-256 离线授权校验实现，默认开发/演示模式无弹窗拦截，出货时按需切换开关启用。
