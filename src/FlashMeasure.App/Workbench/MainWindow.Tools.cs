using System.Windows;
using System.Windows.Controls;
using System.Text.Json;
using FlashMeasure.Core;

namespace FlashMeasure.App;

public partial class MainWindow
{
    void Library_Click(object sender, RoutedEventArgs e) => ShowToolEditor(null);

    async void QuickTool_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || !_setupProgramReady) return;
        if (sender is Button clickedBtn && ReferenceEquals(_activeToolButton, clickedBtn))
        {
            ClearActiveTool("已取消当前测量工具。");
            return;
        }
        if (!await PromptImageIfMissingAsync()) return;
        SetStageViewMode(StageViewMode.Photo, syncInspector: false);
        if (sender is not Button btn || btn.Tag is not string tag || !tag.StartsWith("kind:", StringComparison.Ordinal) ||
            !Enum.TryParse<MeasurementKind>(tag[5..], out var kind)) return;

        var geomCount = _program.Items.Count(i => MeasurementCatalog.CanReferenceGeometry(i.Kind));
        GuidedFlow? flow = kind switch
        {
            MeasurementKind.Angle => new GuidedFlow
            {
                Title = "两线夹角", ItemNamePrefix = "两线夹角", ResultKind = kind,
                Step1Accept = "line", Step2Accept = "line",
                Step1Prompt = "在图上拖出第 1 条直线（或直接单击已有直线）",
                Step2Prompt = "继续拖出第 2 条直线（或直接单击已有直线）"
            },
            MeasurementKind.CoordinateX => new GuidedFlow
            {
                Title = "基准 X 坐标", ItemNamePrefix = "基准X", ResultKind = kind,
                Step1Accept = "any", Step2Accept = null,
                Step1Prompt = "在图上直接单击要读取 X 坐标的圆、点或直线"
            },
            MeasurementKind.CoordinateY => new GuidedFlow
            {
                Title = "基准 Y 坐标", ItemNamePrefix = "基准Y", ResultKind = kind,
                Step1Accept = "any", Step2Accept = null,
                Step1Prompt = "在图上直接单击要读取 Y 坐标的圆、点或直线"
            },
            MeasurementKind.Midpoint => new GuidedFlow
            {
                Title = "构造中点", ItemNamePrefix = "中点", ResultKind = kind,
                Step1Accept = "circle-or-point", Step2Accept = "circle-or-point",
                PreferPointForCircleOrPoint = true,
                Step1Prompt = "单击已有交点/点/圆，或悬停/穿过边缘新建第 1 个点（上方可切「找圆心」）",
                Step2Prompt = "继续单击已有交点/点/圆，或悬停/穿过边缘新建第 2 个点（上方可切「找圆心」）"
            },
            MeasurementKind.Intersection => new GuidedFlow
            {
                Title = "两线交点", ItemNamePrefix = "交点", ResultKind = kind,
                Step1Accept = "line", Step2Accept = "line",
                Step1Prompt = "在图上拖出第 1 条直线（或单击已有直线）",
                Step2Prompt = "继续拖出第 2 条直线（或单击已有直线）"
            },
            MeasurementKind.CircleCenter => new GuidedFlow
            {
                Title = "圆 / 弧中心点", ItemNamePrefix = "圆心点", ResultKind = kind,
                Step1Accept = "circle", Step2Accept = null,
                Step1Prompt = "在图上拖出一个圆（或单击已有圆/圆弧）"
            },
            MeasurementKind.ParallelLine => new GuidedFlow
            {
                Title = "构造平行线", ItemNamePrefix = "平行线", ResultKind = kind,
                Step1Accept = "line", Step2Accept = "circle-or-point", AllowEitherOrder = true,
                PreferPointForCircleOrPoint = true,
                Step1Prompt = "单击或拖出基准直线（也可先单击已有交点/点/圆）",
                Step2Prompt = "单击已有交点/点/圆，或吸附/拖出平行线经过的点（上方可切「找圆心」）"
            },
            MeasurementKind.PerpendicularLine => new GuidedFlow
            {
                Title = "构造垂直线", ItemNamePrefix = "垂直线", ResultKind = kind,
                Step1Accept = "line", Step2Accept = "circle-or-point", AllowEitherOrder = true,
                PreferPointForCircleOrPoint = true,
                Step1Prompt = "单击或拖出基准直线（也可先单击已有交点/点/圆）",
                Step2Prompt = "单击已有交点/点/圆，或吸附/拖出垂直线经过的点（上方可切「找圆心」）"
            },
            MeasurementKind.TangentLine => new GuidedFlow
            {
                Title = "构造切线", ItemNamePrefix = "切线", ResultKind = kind,
                Step1Accept = "circle", Step2Accept = "circle-or-point",
                Step1Prompt = "在图上拖出第 1 个圆（或单击已有圆/圆弧）",
                Step2Prompt = "继续拖出第 2 个圆（或单击已有圆/点）"
            },
            MeasurementKind.TangentCircle => new GuidedFlow
            {
                Title = "构造相切圆", ItemNamePrefix = "相切圆", ResultKind = kind,
                Step1Accept = "line", Step2Accept = "line",
                Step1Prompt = "在图上拖出第 1 条切边直线（或单击已有直线）",
                Step2Prompt = "继续拖出第 2 条切边直线（或单击已有直线；半径可在列表双击微调）"
            },
            MeasurementKind.CombineLine => new GuidedFlow
            {
                Title = "线的结合", ItemNamePrefix = "结合直线", ResultKind = kind,
                Step1Accept = "line", Step2Accept = "line",
                Step1Prompt = "单击或画出第 1 段直线（跳过中间缺口）",
                Step2Prompt = "继续单击或画出第 2 段同一直线"
            },
            MeasurementKind.CombineCircle => new GuidedFlow
            {
                Title = "圆的结合", ItemNamePrefix = "结合圆", ResultKind = kind,
                Step1Accept = "circle", Step2Accept = "circle",
                Step1Prompt = "单击或画出第 1 段同心圆弧 / 圆",
                Step2Prompt = "继续单击或画出第 2 段同心圆弧 / 圆"
            },
            MeasurementKind.Straightness => new GuidedFlow
            {
                Title = "真直度", ItemNamePrefix = "真直度", ResultKind = kind,
                Step1Accept = "line", Step2Accept = null,
                Step1Prompt = "在图上沿待测直边拖出直线（或单击已有直线）"
            },
            MeasurementKind.Circularity => new GuidedFlow
            {
                Title = "真圆度", ItemNamePrefix = "真圆度", ResultKind = kind,
                Step1Accept = "circle", Step2Accept = null,
                Step1Prompt = "在图上从圆心拖到圆周（或单击已有圆/圆弧）"
            },
            MeasurementKind.Parallelism => new GuidedFlow
            {
                Title = "平行度", ItemNamePrefix = "平行度", ResultKind = kind,
                Step1Accept = "line", Step2Accept = "line",
                Step1Prompt = "在图上拖出被测直线 A（或单击已有直线）",
                Step2Prompt = "继续拖出基准直线 B（或单击已有直线）"
            },
            MeasurementKind.Perpendicularity => new GuidedFlow
            {
                Title = "直角度", ItemNamePrefix = "直角度", ResultKind = kind,
                Step1Accept = "line", Step2Accept = "line",
                Step1Prompt = "在图上拖出被测直线 A（或单击已有直线）",
                Step2Prompt = "继续拖出基准直线 B（或单击已有直线）"
            },
            MeasurementKind.Position => new GuidedFlow
            {
                Title = "位置度", ItemNamePrefix = "位置度", ResultKind = kind,
                Step1Accept = "circle-or-point", Step2Accept = null,
                Step1Prompt = "在图上拖出被测圆（或单击已有圆/点；理论坐标可在列表双击设定）"
            },
            MeasurementKind.Concentricity => new GuidedFlow
            {
                Title = "同心度", ItemNamePrefix = "同心度", ResultKind = kind,
                Step1Accept = "circle", Step2Accept = "circle-or-point",
                Step1Prompt = "在图上拖出被测圆 A（或单击已有圆/圆弧）",
                Step2Prompt = "继续拖出基准圆 B（或单击已有圆/点）"
            },
            MeasurementKind.Symmetry => new GuidedFlow
            {
                Title = "对称度", ItemNamePrefix = "对称度", ResultKind = kind,
                Step1Accept = "circle-or-point", Step2Accept = "line",
                Step1Prompt = "在图上单击或拖出被测圆/点 A",
                Step2Prompt = "继续拖出基准中心直线 B（或单击已有直线）"
            },
            MeasurementKind.MidCircle => new GuidedFlow
            {
                Title = "中间圆", ItemNamePrefix = "中间圆", ResultKind = kind,
                Step1Accept = "circle", Step2Accept = "circle",
                Step1Prompt = "在图上拖出第 1 个圆（或单击已有圆/圆弧）",
                Step2Prompt = "继续拖出第 2 个圆（或单击已有圆/圆弧）"
            },
            MeasurementKind.PointAngleLine => new GuidedFlow
            {
                Title = "点通过线", ItemNamePrefix = "点通过线", ResultKind = kind,
                Step1Accept = "circle-or-point", Step2Accept = null,
                PreferPointForCircleOrPoint = true,
                Step1Prompt = "单击已有交点/点/圆，或吸附/拖出直线经过的点（上方可切「找圆心」，右侧可改角度）"
            },
            MeasurementKind.Thickness => new GuidedFlow
            {
                Title = "粗细 / 内外径差", ItemNamePrefix = "内外径差", ResultKind = kind,
                Step1Accept = "circle|line", Step2Accept = "circle|line",
                Step1Prompt = "在图上单击或拖出第 1 个圆，或单击已有直边",
                Step2Prompt = "继续单击或拖出同类型的第 2 个要素（同心圆或对边直线）"
            },
            MeasurementKind.CircleCross => new GuidedFlow
            {
                Title = "圆径十字", ItemNamePrefix = "圆径十字", ResultKind = kind,
                Step1Accept = "circle", Step2Accept = null,
                Step1Prompt = "在图上单击已有圆或拖出圆（双击可设定定向跨距角度）"
            },
            MeasurementKind.CornerRadius => new GuidedFlow
            {
                Title = "角 R 测量", ItemNamePrefix = "角R", ResultKind = kind,
                Step1Accept = "line", Step2Accept = "line",
                Step1Prompt = "单击吸附或拖出构成角 R 的第 1 条直线（或直接单击已有直线）",
                Step2Prompt = "继续单击吸附或拖出构成角 R 的第 2 条直线（自动拟合拐角圆弧 R）"
            },
            MeasurementKind.Chamfer => new GuidedFlow
            {
                Title = "C 面测量", ItemNamePrefix = "C面", ResultKind = kind,
                Step1Accept = "line", Step2Accept = "line",
                Step1Prompt = "单击吸附或拖出构成 C 面的第 1 条直线（或直接单击已有直线）",
                Step2Prompt = "继续单击吸附或拖出构成 C 面的第 2 条直线（自动拟合倒角斜面与 C 值）"
            },
            MeasurementKind.Slot => new GuidedFlow
            {
                Title = "槽孔测量", ItemNamePrefix = "槽孔", ResultKind = kind,
                Step1Accept = "line", Step2Accept = "line",
                Step1Prompt = "单击吸附或拖出槽孔第 1 条平行直边（或直接单击已有直线）",
                Step2Prompt = "继续单击吸附或拖出槽孔对侧第 2 条平行直边（自动检测两端半圆）"
            },
            _ => null
        };

        if (flow is null)
        {
            ShowToolEditor(null, kind);
            return;
        }
        var minNeed = flow.Step1Accept == "any"
            ? (flow.Step2Accept == "any" ? 2 : 1)
            : (flow.Step2Accept == "any" ? 1 : 0);
        if (minNeed > 0 && geomCount < minNeed)
        {
            if (!_diagnostic)
                UiDialog.Show(this, $"「{flow.Title}」需要在图上选取已有几何要素。\n请先在图像上画出至少 {minNeed} 个圆、直线或边缘点，再点「{flow.Title}」在图上直接单击它们。", $"{flow.Title}使用提示", MessageBoxButton.OK, MessageBoxImage.Information);
            Status($"请先在图上画出至少 {minNeed} 个要素，再使用「{flow.Title}」。");
            return;
        }
        StartGuidedFlow(flow, btn);
    }

    void EditTool_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } selected) { Status("请先在项目列表选中一个项目。"); return; }
        if (selected.Kind == MeasurementKind.Calculation) { ShowFormulaEditor(selected); return; }
        ShowToolEditor(selected);
    }

    void Formula_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || !_setupProgramReady) return;
        if (_program.Items.Count == 0)
        {
            if (!_diagnostic)
                UiDialog.Show(this, "「运算公式」用于对已测出的尺寸做加减乘除、平均、三角函数等计算。\n请先在图像上添加至少 1 个测量项（如圆直径、距离），再点此按钮。", "运算公式使用提示", MessageBoxButton.OK, MessageBoxImage.Information);
            Status("请先添加至少一个测量项目，再建立运算公式。");
            return;
        }
        ShowFormulaEditor(null);
    }

    async void ShowFormulaEditor(MeasurementItem? edit)
    {
        var dialog = new FormulaEditorWindow(_program, _lastRun, edit) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        CommitToolDraft(dialog.Item);
        await AutoMeasureIfSingleAsync();
    }

    void TemplateState_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_busy || _production || _singleMode || !_setupProgramReady) return;
        TemplateSettings_Click(sender, new RoutedEventArgs());
    }

    void RedrawTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || _singleMode || !_setupProgramReady) return;
        if (_setupImagePath.Length == 0)
        {
            Status("请先导入参考图像，再重画定位模板区域。");
            return;
        }
        SetStageViewMode(StageViewMode.Photo, syncInspector: false);
        Tool_Click(BtnTemplate, e);
    }

    async void TemplateSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || _singleMode || !_setupProgramReady) return;
        var tplImagePath = !string.IsNullOrWhiteSpace(_program.ReferenceImagePath) && System.IO.File.Exists(_program.ReferenceImagePath)
            ? _program.ReferenceImagePath
            : _setupImagePath;
        var isDxfTpl = string.Equals(_program.Template.SourceKind, "dxf", StringComparison.OrdinalIgnoreCase);

        // instrument layout spec: Guide operator to load a reference image first before opening an empty template editor
        if ((string.IsNullOrWhiteSpace(tplImagePath) || !System.IO.File.Exists(tplImagePath)) && !isDxfTpl && !_diagnostic)
        {
            var choice = UiDialog.Show(
                this,
                "尚未载入工件参考图像，无法框选图像定位图样。\n\n• 点「是」立即选择一张工件参考图像\n• 点「否」进入窗口使用「导入 DXF…」离线建模",
                "定位模板设置",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Information);
            if (choice == MessageBoxResult.Cancel) return;
            if (choice == MessageBoxResult.Yes)
            {
                await ChooseImage();
                tplImagePath = !string.IsNullOrWhiteSpace(_program.ReferenceImagePath) && System.IO.File.Exists(_program.ReferenceImagePath)
                    ? _program.ReferenceImagePath
                    : _setupImagePath;
                if (string.IsNullOrWhiteSpace(tplImagePath) || !System.IO.File.Exists(tplImagePath)) return;
            }
        }

        System.Windows.Media.Imaging.BitmapSource? tplImageSource = IsOnSetupReferenceImage() ? CanvasView.ImageSource : null;
        if (tplImageSource is null && !string.IsNullOrWhiteSpace(tplImagePath) && System.IO.File.Exists(tplImagePath))
        {
            try
            {
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(System.IO.Path.GetFullPath(tplImagePath));
                bmp.EndInit();
                bmp.Freeze();
                tplImageSource = bmp;
            }
            catch { }
        }
        var dialog = new TemplateSettingsWindow(_program.Template, _engine, tplImagePath, tplImageSource, _program.CadOverlay) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        if (!string.IsNullOrWhiteSpace(dialog.SelectedReferenceImagePath) && System.IO.File.Exists(dialog.SelectedReferenceImagePath))
        {
            tplImagePath = dialog.SelectedReferenceImagePath;
            await Guard(() => LoadImage(tplImagePath));
        }
        if (dialog.RequestedAction == TemplateDialogAction.RedrawOnCanvas)
        {
            if (_setupImagePath.Length > 0) Tool_Click(BtnTemplate, new RoutedEventArgs());
            else Status("请先导入参考图像，再在画布框选定位模板区域。");
            return;
        }
        if (dialog.RequestedAction == TemplateDialogAction.ImportFromDxf)
        {
            await OpenCadImportAsync(forceDefaultTrainTemplate: true);
            return;
        }
        if (dialog.RequestedAction == TemplateDialogAction.ClearTemplate)
        {
            CaptureUndo();
            _program.Template = new TemplateSettings();
            Changed("已清除定位模板（当前回退为固定位置检测，按 Ctrl+Z 可撤销）。");
            return;
        }
        CaptureUndo();
        if (dialog.ResultTemplate is { } next)
        {
            var prev = _program.Template;
            next.Enabled = prev.Enabled;
            next.SourceKind = prev.SourceKind;
            next.ModelPath = prev.ModelPath;
            next.ReferenceX = prev.ReferenceX;
            next.ReferenceY = prev.ReferenceY;
            next.ReferenceAngle = prev.ReferenceAngle;
            next.Revision = prev.Revision;
            if (!dialog.RoiChanged || string.Equals(prev.SourceKind, "dxf", StringComparison.OrdinalIgnoreCase))
                next.Roi = prev.Roi;
            _program.Template = next;
        }
        if (dialog.RetrainRequested || dialog.RoiChanged)
        {
            if (string.Equals(_program.Template.SourceKind, "dxf", StringComparison.OrdinalIgnoreCase) &&
                _program.CadOverlay.Enabled && System.IO.File.Exists(_program.CadOverlay.DxfPath))
            {
                await Guard(async () =>
                {
                    var res = await _engine.TrainTemplateFromDxfAsync(
                        _program, _program.CadOverlay.DxfPath, _program.CadOverlay,
                        System.IO.File.Exists(tplImagePath) ? tplImagePath : null, dialog.Metric);
                    Changed(res.Message);
                });
                return;
            }
            if (!string.IsNullOrWhiteSpace(tplImagePath) && System.IO.File.Exists(tplImagePath))
            {
                await Guard(async () =>
                {
                    await _engine.TrainTemplateAsync(_program, tplImagePath, _program.Template.Roi);
                    var scaleNote = _program.Template.ScaleMode switch
                    {
                        "isotropic" => $"，等比缩放 [{_program.Template.ScaleMin:0.##}～{_program.Template.ScaleMax:0.##}]",
                        "anisotropic" => $"，各向异性缩放 R[{_program.Template.ScaleRowMin:0.##}～{_program.Template.ScaleRowMax:0.##}] C[{_program.Template.ScaleColumnMin:0.##}～{_program.Template.ScaleColumnMax:0.##}]",
                        _ => ""
                    };
                    Changed($"定位图样已注册（angle [{dialog.AngleStartDegrees:0.#}°, +{dialog.AngleExtentDegrees:0.#}°]，min_score {dialog.MinScore:0.##}{scaleNote}）；可点「换图验证…」或「执行图样搜索」检验定位贴合。");
                });
                return;
            }
        }
        Changed(dialog.MultiWorkpiece
            ? $"已更新图样搜索参数（查找 {dialog.MaxWorkpieces} 件，min_score={dialog.MinScore:0.##}，max_overlap={dialog.MaxOverlap:0.##}，greediness={dialog.Greediness:0.##}）。"
            : $"已更新图样搜索参数（min_score={dialog.MinScore:0.##}，greediness={dialog.Greediness:0.##}，subpixel={dialog.SubPixel}，max_deformation={_program.Template.MaxDeformation}）。");
    }

    /// <summary>instrument layout spec: Execute pattern search (+ measurements) directly on the current main-workbench image.</summary>
    async void RunPatternSearch_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || _singleMode || !_setupProgramReady) return;
        if (!_program.Template.Enabled)
        {
            Status("尚未注册定位图样，请先点击「定位模板 → 设置…」注册图样。");
            return;
        }
        if (string.IsNullOrWhiteSpace(_setupImagePath) || !System.IO.File.Exists(_setupImagePath))
        {
            Status("当前画布无工件图像，请先载入或拍摄图像后再执行图样搜索。");
            return;
        }
        SetStageViewMode(StageViewMode.Photo, syncInspector: false);
        await Guard(RunPatternSearchOnCurrentImageAsync);
    }

    /// <summary>instrument layout spec: Load a verification sample image onto the main workbench (preserving ReferenceImagePath) and run pattern search + overlay fit.</summary>
    async void VerifyTemplateImage_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || _singleMode || !_setupProgramReady) return;
        if (!_program.Template.Enabled)
        {
            Status("尚未注册定位图样，请先注册定位图样后再换图验证。");
            return;
        }
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = UiStrings.L("选择待验证工件图像（不覆盖参考图）", "Select Sample Image to Verify Pattern Alignment"),
            Filter = UiStrings.L("图像文件|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|所有文件|*.*", "Images|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|All|*.*")
        };
        var baseDir = !string.IsNullOrWhiteSpace(_program.ReferenceImagePath)
            ? System.IO.Path.GetDirectoryName(_program.ReferenceImagePath)
            : System.IO.Path.GetDirectoryName(_setupImagePath);
        if (!string.IsNullOrWhiteSpace(baseDir) && System.IO.Directory.Exists(baseDir))
            dlg.InitialDirectory = baseDir;
        if (dlg.ShowDialog(this) != true) return;
        await Guard(() => VerifyTemplateOnImageAsync(dlg.FileName));
    }

    internal async Task<RunResult?> VerifyTemplateOnImageAsync(string sampleImagePath)
    {
        if (!_program.Template.Enabled)
            throw new InvalidOperationException("尚未注册定位图样。");
        await LoadImage(sampleImagePath);
        SetStageViewMode(StageViewMode.Photo, syncInspector: false);
        return await RunPatternSearchOnCurrentImageAsync();
    }

    private async Task<RunResult?> RunPatternSearchOnCurrentImageAsync()
    {
        if (string.IsNullOrWhiteSpace(_setupImagePath) || !System.IO.File.Exists(_setupImagePath)) return null;
        Status("正在主工作台执行图样搜索与贴合验证…");
        VerdictText.Text = "定位中";
        VerdictText.Foreground = Hex("#38BDF8");
        _lastIntegrationRun = null;
        _lastRun = await _engine.RunAsync(_program, _setupImagePath);
        DisplayResult(_lastRun, isFinalCycle: false);
        UpdateControls();
        var onRef = IsOnSetupReferenceImage();
        if (_lastRun.Located)
        {
            var wpCount = Math.Max(1, _lastRun.Workpieces.Count);
            var returnHint = onRef ? "" : " · 点上方「返回参考图」切回基准图编辑";
            Status($"图样搜索成功：检出 {wpCount} 件 · 相似度 {_lastRun.LocationScore:0.000} · 角度 {_lastRun.AngleDegrees:+0.0;-0.0;0.0}° · {_lastRun.ElapsedMilliseconds:0.0} ms{returnHint}");
        }
        else
        {
            Status("图样搜索未检出匹配：" + _lastRun.Message);
        }
        return _lastRun;
    }

    async void ShowToolEditor(MeasurementItem? edit, MeasurementKind? initialKind = null)
    {
        if (_busy || _production || !_setupProgramReady) return;
        if (!await PromptImageIfMissingAsync()) return;
        if (!string.IsNullOrEmpty(_program.ReferenceImagePath) && !System.IO.Path.GetFullPath(_setupImagePath).Equals(System.IO.Path.GetFullPath(_program.ReferenceImagePath), StringComparison.OrdinalIgnoreCase))
        {
            await Guard(() => LoadImage(_program.ReferenceImagePath));
            if (!System.IO.Path.GetFullPath(_setupImagePath).Equals(System.IO.Path.GetFullPath(_program.ReferenceImagePath), StringComparison.OrdinalIgnoreCase)) return;
            Status("已切换到设定参考图像，可编辑区域并应用预览。");
        }
        var dialog = CreateToolEditor(edit);
        if (edit is null && initialKind is { } kind)
        {
            var draft = JsonSerializer.Deserialize<MeasurementItem>(JsonSerializer.Serialize(dialog.Item, ProgramStorage.JsonOptions), ProgramStorage.JsonOptions)!;
            draft.Kind = kind;
            draft.Name = NextUserItemName(MeasurementCatalog.KindLabel(kind).Split('（')[0].Split('·')[0].Trim());
            if (MeasurementCatalog.IsGeometricTolerance(kind))
            {
                draft.Nominal = 0;
                draft.LowerTolerance = 0;
                draft.UpperTolerance = 1.0;
                draft.EvaluateTolerance = true;
                draft.EvaluateLowerTolerance = false;
                draft.EvaluateUpperTolerance = true;
                if (kind is MeasurementKind.Straightness or MeasurementKind.Circularity)
                    draft.ValueMode = "minimum-zone";
            }
            dialog.SetDraftForVerification(draft);
        }
        if (dialog.ShowDialog() != true) return;
        CommitToolDraft(dialog.Item);
        await AutoMeasureIfSingleAsync();
    }

    ToolLibraryWindow CreateToolEditor(MeasurementItem? edit)
    {
        if (!string.IsNullOrEmpty(_program.ReferenceImagePath) && !System.IO.Path.GetFullPath(_setupImagePath).Equals(System.IO.Path.GetFullPath(_program.ReferenceImagePath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请在设定参考图像上编辑测量区域。");
        var image = CanvasView.ImageSource ?? throw new InvalidOperationException("请先选择设定参考图像。");
        var context = new ToolPreviewContext(image, PreviewToolDraftAsync, CommitToolDraft, SampleToolEdgeProfileAsync, CanvasView.SmartEdges);
        return new ToolLibraryWindow(_program, edit, image.PixelWidth, image.PixelHeight, context) { Owner = this };
    }

    async Task<EdgeProfileData?> SampleToolEdgeProfileAsync(MeasurementItem draft)
    {
        if (string.IsNullOrWhiteSpace(_setupImagePath) || !System.IO.File.Exists(_setupImagePath)) return null;
        if (draft.ManualMeasurement || draft.Kind is not (MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc))
            return null;
        try { return await _engine.SampleEdgeProfileAsync(_setupImagePath, draft); }
        catch { return null; }
    }

    async Task<RunResult> PreviewToolDraftAsync(MeasurementItem draft)
    {
        if (string.IsNullOrWhiteSpace(_setupImagePath)) throw new InvalidOperationException("当前没有设定图像，不能预览。");
        var candidate = ProgramStorage.Snapshot(_program);
        var index = candidate.Items.FindIndex(item => item.Id == draft.Id);
        var item = JsonSerializer.Deserialize<MeasurementItem>(JsonSerializer.Serialize(draft, ProgramStorage.JsonOptions), ProgramStorage.JsonOptions)!;
        if (index >= 0) candidate.Items[index] = item; else candidate.Items.Add(item);
        if (string.IsNullOrEmpty(candidate.ReferenceImagePath)) candidate.ReferenceImagePath = _setupImagePath;
        return await _engine.RunAsync(candidate, _setupImagePath);
    }

    void CommitToolDraft(MeasurementItem draft)
    {
        CaptureUndo();
        var item = JsonSerializer.Deserialize<MeasurementItem>(JsonSerializer.Serialize(draft, ProgramStorage.JsonOptions), ProgramStorage.JsonOptions)!;
        var index = _program.Items.FindIndex(existing => existing.Id == item.Id);
        if (index >= 0)
        {
            var oldName = _program.Items[index].Name;
            _program.Items[index] = item;
            RewriteFormulasForRename(oldName, item.Name);
        }
        else _program.Items.Add(item);
        if (string.IsNullOrEmpty(_program.ReferenceImagePath)) _program.ReferenceImagePath = _setupImagePath;
        Changed("测量工具已提交；可继续添加或主动试测后保存。"); SelectItem(item.Id);
    }

    void BatchTolerance_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || !_setupProgramReady || _program.Items.Count == 0) return;
        var before = JsonSerializer.Serialize(_program, ProgramStorage.JsonOptions);
        var dialog = new BatchToleranceWindow(_program, _lastRun, _dataDir) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        _undoStack.Push(before); _redoStack.Clear();
        Changed("公差与警报阈值已批量应用。");
        _ = AutoMeasureAfterInteractiveEditAsync();
    }

    void OverviewEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || !_setupProgramReady || _program.Items.Count == 0) return;
        var before = JsonSerializer.Serialize(_program, ProgramStorage.JsonOptions);
        var dialog = new OverviewEditWindow(_program, _lastRun) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        _undoStack.Push(before); _redoStack.Clear();
        Changed("要素一览与显示顺序已更新。");
        _ = AutoMeasureAfterInteractiveEditAsync();
    }

    void MeasurementDetails_Click(object sender, RoutedEventArgs e) => ShowMeasurementDetails();

    void Results_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ResultsGrid.SelectedItem is not ResultRow r) return;
        SelectItem(r.Id);
        if (!_production && Selected is not null) EditTool_Click(sender, e);
        else
        {
            int? wpIdx = null;
            if (r.Name.StartsWith("[#", StringComparison.Ordinal))
            {
                var close = r.Name.IndexOf(']');
                if (close > 2 && int.TryParse(r.Name[2..close], out var parsedWp) && parsedWp > 0)
                    wpIdx = parsedWp;
            }
            ShowMeasurementDetails(r.Id, wpIdx ?? (_selectedViewIndex > 0 ? _selectedViewIndex : null));
        }
    }

    void ShowMeasurementDetails(string? explicitItemId = null, int? explicitWorkpieceIndex = null)
    {
        if (_lastRun == null) { Status("请先执行测量，再选择项目查看明细。"); return; }
        var selectedId = explicitItemId ?? (OledResultList.SelectedItem as OledResultRow)?.Id ?? (ResultsGrid.SelectedItem as ResultRow)?.Id ?? Selected?.Id;
        if (string.IsNullOrWhiteSpace(selectedId)) { Status("请先在结果列表选择一个测量项目。"); return; }

        ItemResult? item = null;
        if (explicitWorkpieceIndex is int expWp && expWp > 0 && expWp <= _lastRun.Workpieces.Count)
            item = _lastRun.Workpieces[expWp - 1].Items.FirstOrDefault(r => r.ItemId == selectedId);
        else if (_lastRun.Workpieces.Count > 1 && _selectedViewIndex > 0 && _selectedViewIndex <= _lastRun.Workpieces.Count)
            item = _lastRun.Workpieces[_selectedViewIndex - 1].Items.FirstOrDefault(r => r.ItemId == selectedId);
        else if (_lastIntegrationRun is { Steps.Count: > 1 } integ && _selectedViewIndex > 0 && _selectedViewIndex <= integ.Steps.Count)
            item = integ.Steps[_selectedViewIndex - 1].Result.Items.FirstOrDefault(r => r.ItemId == selectedId);

        item ??= _lastRun.Items.FirstOrDefault(r => r.ItemId == selectedId);
        if (item is null && _lastRun.Workpieces.Count > 1)
            item = _lastRun.Workpieces.SelectMany(w => w.Items).FirstOrDefault(r => r.ItemId == selectedId);
        if (item is null && _lastIntegrationRun is { Steps.Count: > 0 } integAll)
            item = integAll.Steps.SelectMany(s => s.Result.Items).FirstOrDefault(r => r.ItemId == selectedId);

        if (item == null) { Status("请先在结果列表选择一个测量项目。"); return; }
        new MeasurementDetailsWindow(item, CanvasView.ImageSource) { Owner = this }.ShowDialog();
    }

    void DatumSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || !_setupProgramReady) return;
        var dialog = new DatumWindow(_program, _lastRun) { Owner = this }; if (dialog.ShowDialog() != true) return;
        CaptureUndo();
        _program.Datum = dialog.Settings; Changed("基准构造已更新。");
        _ = AutoMeasureAfterInteractiveEditAsync();
    }
}
