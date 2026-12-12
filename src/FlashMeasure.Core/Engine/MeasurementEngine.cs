using System.Diagnostics;
using FlashMeasure.Core.Hardware;
using QiVision;
using O = QiVision.QOperatorSet;

namespace FlashMeasure.Core;

/// <summary>Every native handle is created, used and disposed on one dedicated worker via QiVisionSession.</summary>
public sealed partial class MeasurementEngine : IDisposable
{
    private readonly QiVisionSession _session = new();
    private Task<T> Schedule<T>(Func<T> work) => _session.Schedule(work);
    private static QTuple Numbers(params double[] values) => QiVisionSession.Numbers(values);
    private static QTuple Integers(params long[] values) => QiVisionSession.Integers(values);
    private static QTuple Strings(params string[] values) => QiVisionSession.Strings(values);
    private static T WithNativePath<T>(string path, Func<string, T> operation) => QiVisionSession.WithNativePath(path, operation);
    private static QImage ReadImage(string path) => QiVisionSession.ReadImage(path);
    private static QImage ReadGrayImage(string path) => QiVisionSession.ReadGrayImage(path);
    private static QGenericShapeModel ReadGenericModel(string path) => QiVisionSession.ReadGenericModel(path);

    public Task<ImageInfo> ReadImageAsync(string path) => Schedule(() =>
    {
        var image = ReadImage(path);
        using (image) { O.GetImageSize(image, out var width, out var height); return new ImageInfo(path, checked((int)width), checked((int)height)); }
    });

    public Task<TemplateContrastEstimate> DetermineTemplateParamsAsync(string imagePath, MeasurementRoi roi) => Schedule(() =>
    {
        using var image = ReadGrayImage(imagePath);
        O.GetImageSize(image, out var width, out var height);
        var left = Math.Min(roi.X1, roi.X2); var right = Math.Max(roi.X1, roi.X2);
        var top = Math.Min(roi.Y1, roi.Y2); var bottom = Math.Max(roi.Y1, roi.Y2);
        if (left < 0 || top < 0 || right >= width || bottom >= height || right - left < 16 || bottom - top < 16)
            throw new ArgumentException("定位模板区域须在图像内，且宽高至少 16 px。");
        O.GenRectangle1(out var region, top, left, bottom, right);
        using (region)
        {
            O.ReduceDomain(image, region, out var domainImage);
            using (domainImage)
            {
                O.DetermineShapeModelParams(domainImage, 0.5, "balanced", out var low, out var high, out var minComp, out var minC);
                return new TemplateContrastEstimate(low, high, minComp, minC);
            }
        }
    });

    public Task TrainTemplateAsync(MeasurementProgram program, string imagePath, MeasurementRoi roi) => Schedule(() =>
    {
        var draft = ProgramStorage.Snapshot(program).Template;
        draft.Roi = roi;
        draft.SourceKind = "image";
        draft.Metric = ResolveMetric(draft, isXld: false);
        draft.ContrastMode = string.Equals(draft.ContrastMode, "auto", StringComparison.OrdinalIgnoreCase) ? "auto" : "fixed";
        draft.SubPixel = ResolveSubPixel(draft);
        draft.ScaleMode = ResolveScaleMode(draft);
        draft.EnableScaleSearch = draft.ScaleMode != "none";

        using var image = ReadGrayImage(imagePath);
        using var model = CreateAndTrainGenericModelFromImage(image, draft, out var left, out var top, out var right, out var bottom);

        // Read the authoritative trained image origin directly from QiVision (commit edcab9ec1+)
        // so multi-part trays, 180°-symmetric parts, and non-1.0 scale models never lock onto the wrong instance.
        double refX, refY, refAngle = 0.0;
        if (TryGetTrainedImageOrigin(model, out var origRow, out var origCol))
        {
            refX = origCol;
            refY = origRow;
        }
        else
        {
            refX = 0.5 * (left + right) + (double.IsFinite(draft.OriginColumn) ? draft.OriginColumn : 0.0);
            refY = 0.5 * (top + bottom) + (double.IsFinite(draft.OriginRow) ? draft.OriginRow : 0.0);
            var probe = ProgramStorage.Snapshot(program).Template;
            probe.AngleStartDegrees = -10.0;
            probe.AngleExtentDegrees = 20.0;
            probe.MinScore = Math.Min(Math.Clamp(draft.MinScore, 0.1, 0.95), 0.35);
            probe.MaxOverlap = 0.5;
            probe.Greediness = 0.75;
            probe.SubPixel = draft.SubPixel;
            probe.ScaleMode = draft.ScaleMode;
            probe.EnableScaleSearch = draft.EnableScaleSearch;
            var pose = FindTemplateMatches(image, model, probe, 1)[0];
            refX = pose.X;
            refY = pose.Y;
            refAngle = pose.Angle;
        }

        // Persist final user search settings into the .qgsm file
        ApplyGenericSearchParams(model, draft);
        var folder = QiVisionSession.GetAsciiTempDirectory("FlashMeasure", "models");
        var modelPath = Path.Combine(folder, program.Id + "-" + Guid.NewGuid().ToString("N") + ".qgsm");
        QiVisionSession.WriteGenericModel(model, modelPath);

        draft.Enabled = true;
        draft.SourceKind = "image";
        draft.Roi = roi;
        draft.ModelPath = modelPath;
        draft.ReferenceX = refX;
        draft.ReferenceY = refY;
        draft.ReferenceAngle = refAngle;
        draft.Revision = Guid.NewGuid().ToString("N");
        program.Template = draft;
        program.ReferenceImagePath = Path.GetFullPath(imagePath);
        return true;
    });

    public Task SaveProgramAsync(MeasurementProgram program, string path) => Schedule(() => { ProgramStorage.Save(program, path); return true; });
    public Task<MeasurementProgram> LoadProgramAsync(string path) => Schedule(() => ProgramStorage.Load(path));
    public Task<string> ValidateCalibrationAsync(CalibrationSettings settings) => Schedule(() =>
    {
        using var calibration = new WorldConverter(settings);
        var cx = settings.ImageWidth > 0 ? settings.ImageWidth * 0.5 : 320.0;
        var cy = settings.ImageHeight > 0 ? settings.ImageHeight * 0.5 : 240.0;
        var span = settings.ImageWidth > 0 && settings.ImageHeight > 0
            ? Math.Clamp(Math.Min(settings.ImageWidth, settings.ImageHeight) * 0.15, 20.0, 100.0)
            : 100.0;
        var centerProbes = new List<ImagePoint> { new(cx, cy), new(cx + span, cy), new(cx, cy + span) };
        var points = settings.ImagePoints.Count >= 3 ? settings.ImagePoints : centerProbes;
        var converted = calibration.Convert(points);
        if (converted.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))) throw new InvalidDataException("标定产生非有限世界坐标。");
        var probes = calibration.Convert(centerProbes);
        var dx1 = probes[1].X - probes[0].X; var dy1 = probes[1].Y - probes[0].Y;
        var dx2 = probes[2].X - probes[0].X; var dy2 = probes[2].Y - probes[0].Y;
        var norm = Math.Sqrt((dx1 * dx1 + dy1 * dy1) * (dx2 * dx2 + dy2 * dy2));
        if (!double.IsFinite(norm) || norm <= 1e-20 || Math.Abs(dx1 * dy2 - dy1 * dx2) <= norm * 1e-10) throw new InvalidDataException("标定变换退化或世界点共线。");
        var rmsText = settings.ReprojectionRmsPx is double rpx ? $" · RMS {rpx:0.###} px" : "";
        return settings.Method == "none" ? "未标定 · px" : $"标定有效 ({settings.Method}) · {settings.Unit}{rmsText}";
    });

    /// <summary>Converts image points to calibrated world coordinates on the dedicated QiVision worker thread.</summary>
    public Task<List<ImagePoint>> ConvertImagePointsToWorldAsync(CalibrationSettings calibration, IReadOnlyList<ImagePoint> points) => Schedule(() =>
    {
        using var conv = new WorldConverter(calibration);
        return conv.Convert([.. points]);
    });

    /// <summary>Exports a measurement run to DXF on the dedicated QiVision worker thread (required for camera distortion models).</summary>
    public Task<int> ExportRunToDxfAsync(RunResult run, MeasurementProgram? program, string path, bool flipYForCad = true) =>
        Schedule(() => DxfExporter.ExportRunToDxf(run, program, path, flipYForCad));

    public Task<RunResult> RunAsync(MeasurementProgram program, string imagePath)
    {
        var snapshot = ProgramStorage.Snapshot(program);
        return Schedule(() => RunWithImage(snapshot, () => ReadGrayImage(imagePath), imagePath));
    }

    /// <summary>Zero-disk-I/O measurement entry point accepting an in-memory CameraFrame directly (zero-copy wrapped via Form-B QImage.FromExternalBuffer).</summary>
    public Task<RunResult> RunFrameAsync(MeasurementProgram program, CameraFrame frame)
    {
        var snapshot = ProgramStorage.Snapshot(program);
        var label = string.IsNullOrWhiteSpace(frame.SourceDescription) ? "<live-frame>" : frame.SourceDescription;
        return Schedule(() => RunWithImage(snapshot, () => QiVisionSession.ReadGrayImage(frame), label));
    }

    /// <summary>
    /// Zero-copy measurement entry point wrapping an unmanaged 8-bit grayscale buffer (e.g. camera SDK callback or
    /// pinned memory with arbitrary non-compact row stride) via Form-B <c>QV_ImageCreateFromExternalBuffer</c>.
    /// <paramref name="onRelease"/> fires once when the native handle drops (never invoked on creation failure).
    /// </summary>
    public Task<RunResult> RunExternalGrayBufferAsync(
        MeasurementProgram program,
        IntPtr data,
        nuint dataSize,
        nuint rowStride,
        int width,
        int height,
        Action? onRelease = null,
        string sourceName = "<external-buffer>")
    {
        var snapshot = ProgramStorage.Snapshot(program);
        var label = string.IsNullOrWhiteSpace(sourceName) ? "<external-buffer>" : sourceName;
        return Schedule(() => RunWithImage(snapshot,
            () => QiVisionSession.CreateGrayImageFromExternalBuffer(data, dataSize, rowStride, width, height, onRelease),
            label));
    }

    /// <summary>
    /// Synchronously reclaims pooled output image buffers via <c>set_system("global_mem_cache", "idle")</c>,
    /// returning <c>get_system("global_mem_cache_used")</c> immediately after reclamation (guaranteed 0) and
    /// optionally restoring default <c>"shared"</c> pooling for steady-state production runs.
    /// </summary>
    public Task<long> ReleaseMemoryCacheAsync(bool keepSharedMode = true) =>
        Schedule(() => QiVisionSession.ReleaseMemoryCache(keepSharedMode));

    /// <summary>Gets the active QiVision Operator API version string via <c>get_system("version")</c>.</summary>
    public Task<string> GetSdkVersionAsync() => Schedule(QiVisionSession.GetVersion);

    /// <summary>Configures full-stack parallelism via <c>set_system("thread_num", N)</c> (&lt;= 0 restores default).</summary>
    public Task<int> SetThreadNumAsync(int threadNum) => Schedule(() => QiVisionSession.SetThreadNum(threadNum));

    /// <summary>Reads active <c>get_system("thread_num")</c>.</summary>
    public Task<int> GetThreadNumAsync() => Schedule(QiVisionSession.GetThreadNum);

    /// <summary>Reads current pooled frame buffer usage via <c>get_system("global_mem_cache_used")</c>.</summary>
    public Task<long> GetGlobalMemCacheUsedAsync() => Schedule(QiVisionSession.GetGlobalMemCacheUsed);

    /// <summary>Sets thread-specific GPU/CPU compute policy (<c>"auto"</c> | <c>"force"</c> | <c>"off"</c> | <c>"default"</c>).</summary>
    public Task<string> SetComputeDevicePolicyAsync(string policy) => Schedule(() => QiVisionSession.SetComputeDevicePolicy(policy));

    /// <summary>Reads global <c>get_system("compute_device_policy")</c> (default: <c>"off"</c>).</summary>
    public Task<string> GetGlobalComputeDevicePolicyAsync() => Schedule(QiVisionSession.GetGlobalComputeDevicePolicy);

    /// <summary>Sets cooperative operator timeout in milliseconds (&lt;= 0 disables timeout via <c>"off"</c>).</summary>
    public Task SetOperatorTimeoutMsAsync(long timeoutMs) => Schedule(() => { QiVisionSession.SetOperatorTimeoutMs(timeoutMs); return true; });

    /// <summary>Requests or clears cooperative cancellation across threads via <c>set_system("cancel_requested", ...)</c>.</summary>
    public void RequestCancel() => QiVisionSession.SetCancelRequested(true);
    public void ClearCancel() => QiVisionSession.SetCancelRequested(false);
    public bool IsCancelRequested() => QiVisionSession.GetCancelRequested();

    /// <summary>Discovers and lists QiVision Extension Packages (ABI v2: <c>qivision_ext_*.dll</c>).</summary>
    public Task<(string[] Packages, string[] Operators)> DiscoverExtensionsAsync(string? directoryOverride = null) =>
        Schedule(() => QiVisionSession.DiscoverExtensions(directoryOverride));

    private RunResult Run(MeasurementProgram program, string imagePath) =>
        RunWithImage(program, () => ReadGrayImage(imagePath), imagePath);

    private RunResult RunWithImage(MeasurementProgram program, Func<QImage> openImage, string imagePath)
    {
        var timer = Stopwatch.StartNew();
        var run = new RunResult
        {
            ProgramName = program.Name,
            ImagePath = imagePath,
            Provenance = ProvenanceTracker.BuildForProgram(program, imagePath)
        };
        try
        {
            if (program.Items.Any(i => string.IsNullOrWhiteSpace(i.Id)) || program.Items.Select(i => i.Id).Distinct(StringComparer.Ordinal).Count() != program.Items.Count)
                throw new InvalidDataException("测量项目ID必须非空且唯一。");
            using var image = openImage();
            using var converter = new WorldConverter(program.Calibration);
            O.GetImageSize(image, out var width, out var height);
            run.ImageWidth = checked((int)width); run.ImageHeight = checked((int)height);
            converter.CheckImageSize(run.ImageWidth, run.ImageHeight);
            run.Unit = converter.Unit;
            if (program.Template.Enabled)
            {
                if (!File.Exists(program.Template.ModelPath)) throw new FileNotFoundException("定位模型文件不存在，请重新注册模板。", program.Template.ModelPath);
                var model = GetOrLoadGenericModel(program.Template.ModelPath);
                var maxMatches = program.Template.MultiWorkpiece && program.Template.MaxWorkpieces != 1
                    ? program.Template.MaxWorkpieces
                    : 1;
                var poses = FindTemplateMatches(image, model, program.Template, maxMatches);
                if (program.Template.MultiWorkpiece && program.Template.MaxWorkpieces != 1)
                {
                    var skipped = 0;
                    foreach (var pose in poses)
                    {
                        if (program.Template.SkipOutOfBoundsWorkpieces && !AreDirectRoisInsideImage(program, pose, run.ImageWidth, run.ImageHeight))
                        {
                            skipped++;
                            continue;
                        }
                        var single = EvaluatePose(image, program, converter, run.ImageWidth, run.ImageHeight, pose, true);
                        run.Workpieces.Add(new WorkpieceRunResult
                        {
                            Index = run.Workpieces.Count + 1,
                            ProgramName = program.Name,
                            Verdict = single.Verdict,
                            HasWarning = single.HasWarning,
                            LocationScore = single.LocationScore,
                            AngleDegrees = single.AngleDegrees,
                            LocationX = single.LocationX,
                            LocationY = single.LocationY,
                            Items = single.Items
                        });
                    }
                    run.SkippedIncompleteWorkpieces = skipped;
                    if (run.Workpieces.Count == 0)
                        throw new InvalidOperationException($"检出 {skipped} 个超出画面边界的不完整工件并已跳过，画面内无完整可测工件。");
                    var first = run.Workpieces[0];
                    run.Located = true;
                    run.LocationScore = first.LocationScore;
                    run.LocationX = first.LocationX;
                    run.LocationY = first.LocationY;
                    run.AngleDegrees = first.AngleDegrees;
                    run.Items = first.Items;
                    run.Verdict = run.Workpieces.Any(w => w.Verdict == "未测出") ? "未测出"
                                : run.Workpieces.Any(w => w.Verdict == "NG") ? "NG" : "OK";
                    run.HasWarning = run.Verdict == "OK" && run.Workpieces.Any(w => w.HasWarning);
                    var okN = run.Workpieces.Count(w => w.Verdict == "OK");
                    var ngN = run.Workpieces.Count(w => w.Verdict == "NG");
                    var failN = run.Workpieces.Count(w => w.Verdict == "未测出");
                    var skipNote = skipped > 0 ? $"，跳过超画面残件 {skipped} 件" : "";
                    run.Message = $"多工件同时检测 · 测得 {run.Workpieces.Count} 件（OK {okN} / NG {ngN}" + (failN > 0 ? $" / 未测出 {failN}" : "") + "）" + skipNote;
                }
                else
                {
                    var single = EvaluatePose(image, program, converter, run.ImageWidth, run.ImageHeight, poses[0], true);
                    CopyPoseResult(run, single);
                    run.Message = $"工件定位成功 · 相似度 {run.LocationScore:0.000}";
                }
            }
            else
            {
                var fixedPose = new MatchPose(program.Template.ReferenceX, program.Template.ReferenceY, program.Template.ReferenceAngle, 0d);
                var single = EvaluatePose(image, program, converter, run.ImageWidth, run.ImageHeight, fixedPose, false);
                CopyPoseResult(run, single);
                run.Message = "固定位置测量 · 未启用工件定位";
            }
        }
        catch (Exception e)
        {
            run.Message = e.Message;
            run.Items.Clear();
            run.Workpieces.Clear();
            foreach (var item in program.Items) { var failed = NewResult(item, run.Unit); failed.Message = e.Message; run.Items.Add(failed); }
        }
        run.ElapsedMilliseconds = timer.Elapsed.TotalMilliseconds;
        return run;
    }

    private readonly record struct MatchPose(
        double X,
        double Y,
        double Angle,
        double Score,
        double ScaleRow = 1.0,
        double ScaleColumn = 1.0);

    private static QMatrix CreateFixtureMatrix(TemplateSettings template, MatchPose pose)
    {
        var sr = double.IsFinite(pose.ScaleRow) && pose.ScaleRow > 1e-4 ? pose.ScaleRow : 1.0;
        var sc = double.IsFinite(pose.ScaleColumn) && pose.ScaleColumn > 1e-4 ? pose.ScaleColumn : 1.0;
        if (Math.Abs(sr - 1.0) <= 1e-9 && Math.Abs(sc - 1.0) <= 1e-9)
        {
            O.VectorAngleToRigid(template.ReferenceY, template.ReferenceX, template.ReferenceAngle,
                pose.Y, pose.X, pose.Angle, out var rigid);
            return rigid;
        }
        O.VectorAngleToRigid(template.ReferenceY, template.ReferenceX, template.ReferenceAngle, 0.0, 0.0, 0.0, out var toModel);
        using (toModel)
        {
            O.HomMat2dScale(toModel, sr, sc, 0.0, 0.0, out var scaled);
            using (scaled)
            {
                O.VectorAngleToRigid(0.0, 0.0, 0.0, pose.Y, pose.X, pose.Angle, out var toLive);
                using (toLive)
                {
                    O.HomMat2dCompose(toLive, scaled, out var fixture);
                    return fixture;
                }
            }
        }
    }

    private static (double Radius, double SearchWidth, double Scale) TransformCircularRoi(
        MeasurementRoi roi, Func<double, double, ImagePoint> transform)
    {
        if (!double.IsFinite(roi.Radius) || roi.Radius <= 0)
            return (roi.Radius, roi.SearchWidth, 1.0);
        var c = transform(roi.CenterX, roi.CenterY);
        var rx = Distance(c, transform(roi.CenterX + roi.Radius, roi.CenterY));
        var ry = Distance(c, transform(roi.CenterX, roi.CenterY + roi.Radius));
        var r = 0.5 * (rx + ry);
        if (!double.IsFinite(r) || r <= 0)
            return (roi.Radius, roi.SearchWidth, 1.0);
        var scale = r / roi.Radius;
        if (Math.Abs(scale - 1.0) <= 1e-6)
            return (roi.Radius, roi.SearchWidth, 1.0);
        var sw = double.IsFinite(roi.SearchWidth) ? Math.Clamp(roi.SearchWidth * scale, 2.0, 200.0) : roi.SearchWidth;
        return (r, sw, scale);
    }

    private static double TransformSearchWidth(MeasurementRoi roi, Func<double, double, ImagePoint> transform)
    {
        if (!double.IsFinite(roi.SearchWidth)) return roi.SearchWidth;
        var a = transform(roi.X1, roi.Y1);
        var b = transform(roi.X2, roi.Y2);
        var refLen = double.Hypot(roi.X2 - roi.X1, roi.Y2 - roi.Y1);
        double scale;
        if (refLen >= 1.0)
        {
            scale = Distance(a, b) / refLen;
        }
        else
        {
            var p0 = transform(roi.X1, roi.Y1);
            var sx = Distance(p0, transform(roi.X1 + 10.0, roi.Y1)) / 10.0;
            var sy = Distance(p0, transform(roi.X1, roi.Y1 + 10.0)) / 10.0;
            scale = 0.5 * (sx + sy);
        }
        if (!double.IsFinite(scale) || scale <= 1e-4 || Math.Abs(scale - 1.0) <= 1e-6)
            return roi.SearchWidth;
        return Math.Clamp(roi.SearchWidth * scale, 2.0, 200.0);
    }

    private static bool AreDirectRoisInsideImage(MeasurementProgram program, MatchPose pose, int width, int height)
    {
        using var fixture = CreateFixtureMatrix(program.Template, pose);
        {
            ImagePoint Transform(double x, double y)
            {
                using var r = Numbers(y); using var c = Numbers(x);
                O.AffineTransPoint2d(fixture, r, c, out var rr, out var cc);
                using (rr) using (cc) return new ImagePoint(cc.GetDouble(0), rr.GetDouble(0));
            }
            static bool Inside(ImagePoint p, double margin, int w, int h) =>
                double.IsFinite(p.X) && double.IsFinite(p.Y) &&
                p.X - margin >= 0 && p.Y - margin >= 0 && p.X + margin < w && p.Y + margin < h;

            if (!Inside(new ImagePoint(pose.X, pose.Y), 0, width, height)) return false;

            foreach (var item in program.Items.Where(i => MeasurementCatalog.IsDirect(i.Kind)))
            {
                if (IsDeferredCompositeItem(item)) continue;
                var roi = item.Roi;
                if (item.Kind is MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.CircularPitch or MeasurementKind.PeakCircle)
                {
                    var c = Transform(roi.CenterX, roi.CenterY);
                    var (scaledR, scaledSw, _) = TransformCircularRoi(roi, Transform);
                    var isPartialArc = item.Kind == MeasurementKind.Arc || (item.Kind == MeasurementKind.CircularPitch && !item.CircularFullCircle);
                    if (isPartialArc)
                    {
                        var span = (roi.EndAngleDegrees - roi.StartAngleDegrees) * Math.PI / 180.0;
                        if (!double.IsFinite(span) || span <= 0 || span > Math.Tau) return false;
                        var initial = roi.StartAngleDegrees * Math.PI / 180.0;
                        var startPt = Transform(roi.CenterX + roi.Radius * Math.Cos(initial), roi.CenterY - roi.Radius * Math.Sin(initial));
                        var a = Math.Atan2(c.Y - startPt.Y, startPt.X - c.X);
                        if (!IsArcEnvelopeInside(c, scaledR, a, span, scaledSw + 3, width, height)) return false;
                    }
                    else if (!Inside(c, scaledR + scaledSw + 3, width, height))
                    {
                        return false;
                    }
                }
                else if (item.Kind == MeasurementKind.LinearPitch)
                {
                    var a = Transform(roi.X1, roi.Y1); var b = Transform(roi.X2, roi.Y2);
                    var len = Distance(a, b); if (len < 1) return false;
                    var sw = TransformSearchWidth(roi, Transform);
                    var center = new ImagePoint((a.X + b.X) / 2, (a.Y + b.Y) / 2);
                    if (!ProfileRectangleFits(center, (b.X - a.X) / len, (b.Y - a.Y) / len, len / 2, sw, width, height)) return false;
                }
                else if (item.Kind == MeasurementKind.Point)
                {
                    var a = Transform(roi.X1, roi.Y1); var b = Transform(roi.X2, roi.Y2);
                    var len = Distance(a, b);
                    var sw = TransformSearchWidth(roi, Transform);
                    var halfBand = Math.Max(3.0, sw * 0.5);
                    if (len < 1)
                    {
                        if (!Inside(a, halfBand, width, height)) return false;
                    }
                    else
                    {
                        var center = new ImagePoint((a.X + b.X) / 2, (a.Y + b.Y) / 2);
                        if (!ProfileRectangleFits(center, (b.X - a.X) / len, (b.Y - a.Y) / len, len * 0.5, halfBand, width, height)) return false;
                    }
                }
                else if (MeasurementCatalog.IsRectDirect(item.Kind))
                {
                    var l = Math.Min(roi.X1, roi.X2); var r = Math.Max(roi.X1, roi.X2);
                    var t = Math.Min(roi.Y1, roi.Y2); var b = Math.Max(roi.Y1, roi.Y2);
                    if (!Inside(Transform(l, t), 1, width, height) || !Inside(Transform(r, t), 1, width, height) ||
                        !Inside(Transform(r, b), 1, width, height) || !Inside(Transform(l, b), 1, width, height))
                        return false;
                }
                else
                {
                    var a = Transform(roi.X1, roi.Y1); var b = Transform(roi.X2, roi.Y2);
                    var margin = TransformSearchWidth(roi, Transform) + 3;
                    if (!Inside(a, margin, width, height) || !Inside(b, margin, width, height)) return false;
                }
            }
            return true;
        }
    }

    private static void CopyPoseResult(RunResult target, RunResult single)
    {
        target.Located = single.Located;
        target.LocationScore = single.LocationScore;
        target.LocationX = single.LocationX;
        target.LocationY = single.LocationY;
        target.AngleDegrees = single.AngleDegrees;
        target.Items = single.Items;
        target.Verdict = single.Verdict;
        target.HasWarning = single.HasWarning;
    }

    private static RunResult EvaluatePose(QImage image, MeasurementProgram program, WorldConverter converter, int imageWidth, int imageHeight, MatchPose pose, bool located)
    {
        var single = new RunResult
        {
            ProgramName = program.Name,
            Unit = converter.Unit,
            ImageWidth = imageWidth,
            ImageHeight = imageHeight,
            Located = located,
            LocationScore = pose.Score,
            LocationX = pose.X,
            LocationY = pose.Y,
            AngleDegrees = (pose.Angle - program.Template.ReferenceAngle) * 180 / Math.PI
        };
        using var fixture = CreateFixtureMatrix(program.Template, pose);
        {
            ImagePoint Transform(double x, double y)
            {
                using var r = Numbers(y); using var c = Numbers(x);
                O.AffineTransPoint2d(fixture, r, c, out var rr, out var cc);
                using (rr) using (cc) return new ImagePoint(cc.GetDouble(0), rr.GetDouble(0));
            }
            foreach (var item in program.Items.Where(i => MeasurementCatalog.IsDirect(i.Kind) && !IsDeferredCompositeItem(i)))
            {
                var result = NewResult(item, converter.Unit);
                try { MeasurementCatalog.ValidateMode(item); Measure(image, program, item, result, Transform, converter, imageWidth, imageHeight); Judge(item, result); ApplyBurrNotchCheck(program, item, result, Transform, converter); }
                catch (Exception e) { result.Value = null; result.Message = e.Message; result.Verdict = "未测出"; }
                single.Items.Add(result);
            }
            var pitchDatumApplied = ProcessExtendedDerivedItems(program, single, converter, image, Transform, imageWidth, imageHeight);
            if (program.Datum.Enabled)
            {
                var origin = TransformDatum(program, single, converter);
                if (origin is not null && !pitchDatumApplied) ApplyDatumToLinearPitchAngles(program, single, origin.Value.Angle);
                foreach (var item in single.Items.Where(r => r.Verdict != "未测出" && r.Geometry.Count > 0))
                {
                    if (origin is null)
                    {
                        var progItem = program.Items.FirstOrDefault(p => p.Id == item.ItemId);
                        var needsDatum = item.Kind is MeasurementKind.CoordinateX or MeasurementKind.CoordinateY or MeasurementKind.Position or MeasurementKind.PointAngleLine
                            || (item.Kind == MeasurementKind.Distance && progItem?.ValueMode is "x" or "y")
                            || (item.Kind == MeasurementKind.LinearPitch && progItem?.PitchMeasureType == "angle");
                        if (needsDatum)
                        {
                            item.Value = null;
                            item.Verdict = "未测出";
                            item.Message = program.Datum.Mode == "two-lines"
                                ? "二直线基准未建立（基准线未测出或夹角偏离 90° 超出 5°）。"
                                : program.Datum.Mode == "best-fit"
                                    ? "最佳拟合基准定位特征不足（多特征最佳拟合至少需 2 个有效特征）。"
                                    : "基准未测出，无法建立工件坐标系。";
                        }
                        continue;
                    }
                    // F-P1-15: Compute line midpoint directly in calibrated world space (consistent with CoordinateX/Y)
                    var worldGeom = converter.Convert(item.Geometry);
                    var converted = worldGeom.Count == 1
                        ? worldGeom[0]
                        : new ImagePoint((worldGeom[0].X + worldGeom[1].X) * 0.5, (worldGeom[0].Y + worldGeom[1].Y) * 0.5);
                    var dx = converted.X - origin.Value.X; var dy = converted.Y - origin.Value.Y;
                    item.DatumX = dx * Math.Cos(origin.Value.Angle) + dy * Math.Sin(origin.Value.Angle);
                    item.DatumY = -dx * Math.Sin(origin.Value.Angle) + dy * Math.Cos(origin.Value.Angle);
                }
            }
        }
        single.Items = program.Items.Select(i => single.Items.First(r => r.ItemId == i.Id)).ToList();
        var judged = single.Items.Where(r => r.Visible).ToList();
        if (judged.Count == 0) judged = single.Items;
        single.Verdict = judged.Count == 0
            ? (located ? "OK" : "未测出")
            : judged.Any(r => r.Verdict == "未测出") ? "未测出"
            : judged.Any(r => r.Verdict == "NG") ? "NG" : "OK";
        single.HasWarning = single.Verdict == "OK" && judged.Any(r => r.IsWarning);
        return single;
    }

    private static ItemResult NewResult(MeasurementItem item, string unit)
    {
        var isPitch = MeasurementCatalog.IsPitchKind(item.Kind);
        var pitchType = isPitch && item.PitchMeasureType is "cumulative" or "partial-cumulative" or "angle" ? item.PitchMeasureType : "single";
        double lowerLimit = item.Nominal + item.LowerTolerance;
        double upperLimit = item.Nominal + item.UpperTolerance;
        double? warnLow = item.WarningLowerTolerance is double wl ? item.Nominal + wl : null;
        double? warnHigh = item.WarningUpperTolerance is double wu ? item.Nominal + wu : null;
        if (isPitch && pitchType == "cumulative")
        {
            // instrument layout spec: Total cumulative pitch error >= 0, evaluated against [0, UpperTolerance]
            lowerLimit = 0;
            upperLimit = Math.Abs(item.UpperTolerance);
            warnLow = null;
            warnHigh = item.WarningUpperTolerance is double cwu ? Math.Abs(cwu) : null;
        }
        else if (isPitch && pitchType == "partial-cumulative")
        {
            // instrument layout spec: Partial cumulative pitch error is signed deviation evaluated against [LowerTolerance, UpperTolerance]
            lowerLimit = item.LowerTolerance;
            upperLimit = item.UpperTolerance;
            warnLow = item.WarningLowerTolerance;
            warnHigh = item.WarningUpperTolerance;
        }
        var hasLower = item.EvaluateTolerance && (pitchType == "cumulative" || item.EvaluateLowerTolerance);
        var hasUpper = item.EvaluateTolerance && (pitchType == "cumulative" || item.EvaluateUpperTolerance);
        var isRef = MeasurementCatalog.IsReferenceKind(item.Kind)
            && !(item.Kind == MeasurementKind.Line && item.ManualMeasurement)
            && !(item.Kind == MeasurementKind.GaugeLine && item.ValueMode == "width");
        return new()
        {
            ItemId = item.Id, Name = item.Name, Kind = item.Kind, IsReference = isRef, Nominal = item.Nominal,
            LowerLimit = lowerLimit, UpperLimit = upperLimit,
            HasLowerLimit = hasLower, HasUpperLimit = hasUpper,
            WarningLowerLimit = hasLower ? warnLow : null, WarningUpperLimit = hasUpper ? warnHigh : null,
            Visible = item.ShowInResults, Unit = isPitch && pitchType == "angle" ? "°" : unit,
            EvaluatesEachSample = ((isPitch && pitchType != "cumulative") || item.Kind == MeasurementKind.EdgeWidth) && item.EvaluateEachSample,
            MeasurementMode = isPitch
                ? (string.IsNullOrEmpty(item.PitchPattern) ? "legacy-" + item.EdgeTransition : item.PitchPattern) + (pitchType != "single" ? ":" + pitchType : "")
                : item.ValueMode
        };
    }

    private static (double X, double Y, double Angle)? TransformDatum(MeasurementProgram program, RunResult run, WorldConverter converter)
    {
        var datum = program.Datum;
        if (datum.Mode == "best-fit") return TransformBestFitDatum(program, run, converter);
        if (datum.Mode is not ("line" or "two-lines" or "line-point")) return null; var angle = datum.AngleDegrees * Math.PI / 180; var delta = run.AngleDegrees * Math.PI / 180;
        var x = datum.OriginX - program.Template.ReferenceX; var y = datum.OriginY - program.Template.ReferenceY;
        var imageOrigin = new ImagePoint(run.LocationX + Math.Cos(delta) * x + Math.Sin(delta) * y, run.LocationY - Math.Sin(delta) * x + Math.Cos(delta) * y);
        var imageAxis = new ImagePoint(imageOrigin.X + 100 * Math.Cos(angle - delta), imageOrigin.Y + 100 * Math.Sin(angle - delta));
        if (!string.IsNullOrEmpty(datum.LineItemId))
        {
            var line = run.Items.FirstOrDefault(r => r.ItemId == datum.LineItemId && MeasurementCatalog.IsLineKind(r.Kind) && r.Verdict != "未测出");
            if (line is null || line.Geometry.Count != 2) return null;
            var u = converter.Convert(line.Geometry);
            var uLen = Distance(u[0], u[1]);
            if (!double.IsFinite(uLen) || uLen < 1e-12) return null;
            var worldOrigin = u[0];
            if (datum.Mode == "two-lines")
            {
                var other = run.Items.FirstOrDefault(r => r.ItemId == datum.SecondLineItemId && MeasurementCatalog.IsLineKind(r.Kind) && r.Verdict != "未测出");
                if (other is null || other.Geometry.Count != 2) return null;
                var v = converter.Convert(other.Geometry);
                var vLen = Distance(v[0], v[1]);
                var dot = (u[1].X - u[0].X) * (v[1].X - v[0].X) + (u[1].Y - u[0].Y) * (v[1].Y - v[0].Y);
                var norms = uLen * vLen;
                if (!double.IsFinite(norms) || norms < 1e-12 || Math.Abs(dot / norms) > Math.Sin(5 * Math.PI / 180)) return null;
                if (!TryIntersectWorldLines(u[0], u[1], v[0], v[1], out worldOrigin)) return null;
            }
            else if (datum.Mode == "line-point")
            {
                var point = run.Items.FirstOrDefault(r => r.ItemId == datum.PointItemId && r.Verdict != "未测出" && r.Geometry.Count > 0);
                if (point is null) return null;
                worldOrigin = Center(converter.Convert(point.Geometry));
            }
            var axisOffset = string.Equals(datum.Axis, "y", StringComparison.OrdinalIgnoreCase) ? -Math.PI * 0.5 : 0.0;
            var worldAngle = Math.Atan2(u[1].Y - u[0].Y, u[1].X - u[0].X) + axisOffset + (datum.ReverseXAxis ? Math.PI : 0);
            if (!FinitePoint(worldOrigin) || !double.IsFinite(worldAngle)) return null;
            return (worldOrigin.X, worldOrigin.Y, worldAngle);
        }
        var points = converter.Convert([imageOrigin, imageAxis]);
        var resultAngle = Math.Atan2(points[1].Y - points[0].Y, points[1].X - points[0].X) + (datum.ReverseXAxis ? Math.PI : 0);
        return (points[0].X, points[0].Y, resultAngle);
    }

    private static bool TryIntersectWorldLines(ImagePoint a1, ImagePoint a2, ImagePoint b1, ImagePoint b2, out ImagePoint intersection)
    {
        intersection = new ImagePoint();
        var dax = a2.X - a1.X; var day = a2.Y - a1.Y;
        var dbx = b2.X - b1.X; var dby = b2.Y - b1.Y;
        var denom = dax * dby - day * dbx;
        if (!double.IsFinite(denom) || Math.Abs(denom) < 1e-12) return false;
        var t = ((b1.X - a1.X) * dby - (b1.Y - a1.Y) * dbx) / denom;
        var ix = a1.X + t * dax;
        var iy = a1.Y + t * day;
        if (!double.IsFinite(ix) || !double.IsFinite(iy)) return false;
        intersection = new ImagePoint(ix, iy);
        return true;
    }

    private static void Judge(MeasurementItem item, ItemResult result)
    {
        var diagnostic = result.Message;
        if (item.Kind is MeasurementKind.ApproxLine or MeasurementKind.PointAngleLine or MeasurementKind.PeakLine
            || (item.Kind == MeasurementKind.GaugeLine && item.ValueMode != "width"))
        {
            if (result.Geometry.Count == 0) throw new InvalidOperationException("未生成有效参考要素。");
            result.IsReference = true;
            result.Verdict = "参考";
            result.Message = "参考要素 · 不参与尺寸公差判定" + (diagnostic.Length > 0 ? " · " + diagnostic : "");
            return;
        }
        if (MeasurementCatalog.IsReferenceKind(item.Kind) && item.Kind != MeasurementKind.Line && item.Kind != MeasurementKind.GaugeLine)
        {
            if (result.Geometry.Count == 0) throw new InvalidOperationException("未生成有效参考要素。");
            result.Verdict = "OK"; result.Message = "参考要素 · 不参与尺寸公差判定" + (diagnostic.Length > 0 ? " · " + diagnostic : ""); return;
        }
        if (result.Value is not double rawValue || !double.IsFinite(rawValue)) throw new InvalidOperationException("算法未返回有效测量值。");
        if (!double.IsFinite(item.ValueOffset)) throw new InvalidDataException("测量值补偿必须为有限数字。");
        result.RawValue = rawValue;
        var v = rawValue + item.ValueOffset;
        result.Value = v;
        if (item.ValueOffset != 0 && result.Samples.Count > 0) result.Samples = result.Samples.Select(s => s + item.ValueOffset).ToList();
        var isPitch = MeasurementCatalog.IsPitchKind(item.Kind);
        var pitchType = isPitch && item.PitchMeasureType is "cumulative" or "partial-cumulative" or "angle" ? item.PitchMeasureType : "single";
        var checkLower = pitchType == "cumulative" || item.EvaluateLowerTolerance;
        var checkUpper = pitchType == "cumulative" || item.EvaluateUpperTolerance;
        result.HasLowerLimit = checkLower;
        result.HasUpperLimit = checkUpper;
        if (item.EvaluateTolerance && !checkLower && !checkUpper)
            throw new InvalidDataException("启用公差判定时至少须勾选下限或上限之一。");
        if (pitchType != "cumulative" && checkLower && checkUpper && item.LowerTolerance > item.UpperTolerance)
            throw new InvalidDataException("公差下限不得大于上限。");
        if ((checkLower && !double.IsFinite(result.LowerLimit)) || (checkUpper && !double.IsFinite(result.UpperLimit)))
            throw new InvalidDataException("设计值和公差必须为有限数字。");
        if (pitchType != "cumulative")
        {
            if (checkLower && item.WarningLowerTolerance is double wlt && (!double.IsFinite(wlt) || wlt < item.LowerTolerance || (checkUpper && wlt > item.UpperTolerance)))
                throw new InvalidDataException("警报下限须位于公差上下限范围内。");
            if (checkUpper && item.WarningUpperTolerance is double wut && (!double.IsFinite(wut) || (checkLower && wut < item.LowerTolerance) || wut > item.UpperTolerance))
                throw new InvalidDataException("警报上限须位于公差上下限范围内。");
            if (checkLower && checkUpper && item.WarningLowerTolerance is double wlVal && item.WarningUpperTolerance is double wuVal && wlVal > wuVal)
                throw new InvalidDataException("警报下限不得大于警报上限。");
        }
        if (result.Samples.Any(sample => !double.IsFinite(sample))) throw new InvalidDataException("测量段含无效数值。");
        if (result.EvaluatesEachSample && result.Samples.Count == 0) throw new InvalidDataException("逐段判定缺少实际测量段。");

        var missingMask = isPitch && item.DetectMissingTooth && item.Nominal > 0 && pitchType == "single"
            ? result.Samples.Select(s => s > item.Nominal * Math.Max(1.1, item.MissingToothRatio)).ToArray()
            : null;
        if (missingMask is not null) result.MissingToothCount = missingMask.Count(x => x);

        if (item.Kind != MeasurementKind.Profile)
        {
            result.SampleResults = result.Samples.Select((sample, index) =>
            {
                var isMissing = missingMask is not null && missingMask[index];
                var sampleOk = (!checkLower || sample >= result.LowerLimit) && (!checkUpper || sample <= result.UpperLimit);
                var sampleVerdict = isMissing ? "NG"
                    : result.EvaluatesEachSample ? (sampleOk ? "OK" : "NG")
                    : "未评估";
                return new SampleResult { Index = index + 1, Value = sample, LowerLimit = result.LowerLimit, UpperLimit = result.UpperLimit, HasLowerLimit = checkLower, HasUpperLimit = checkUpper, Verdict = sampleVerdict };
            }).ToList();
        }

        var upperValue = v;
        if (result.ValueUpperBound is double bound)
        {
            upperValue = bound + item.ValueOffset;
            if (!double.IsFinite(upperValue) || upperValue < v)
                throw new InvalidDataException("最大内切圆直径区间无效。");
            result.ValueUpperBound = upperValue;
            var lowerText = v.ToString("G8");
            var upperText = upperValue.ToString("G8");
            if (upperValue > v && lowerText == upperText)
            {
                lowerText = v.ToString("G17");
                upperText = upperValue.ToString("G17");
            }
            diagnostic = $"孔壁测点 {result.EdgePoints.Count} · 直径范围 [{lowerText}, {upperText}] {result.Unit}";
            var overlapsTolerance = (!checkLower || upperValue >= result.LowerLimit) && (!checkUpper || v <= result.UpperLimit);
            var withinTolerance = (!checkLower || v >= result.LowerLimit) && (!checkUpper || upperValue <= result.UpperLimit);
            if (item.EvaluateTolerance && overlapsTolerance && !withinTolerance)
            {
                result.Value = null;
                result.Verdict = "未测出";
                result.Message = diagnostic + " · 区间跨越公差边界，请提高求解精度或复测。";
                return;
            }
        }

        var meanPassed = !item.EvaluateTolerance || ((!checkLower || v >= result.LowerLimit) && (!checkUpper || upperValue <= result.UpperLimit));
        var samplesPassed = (!result.EvaluatesEachSample && result.MissingToothCount == 0) || result.SampleResults.All(sample => sample.Verdict != "NG");
        var countPassed = !isPitch || !item.EvaluateCount || item.ExpectedPitchCount <= 0 || result.DetectedCount == item.ExpectedPitchCount;
        var missingPassed = result.MissingToothCount == 0;

        var isAutoRefLine = item.Kind == MeasurementKind.Line && !item.ManualMeasurement;
        result.Verdict = meanPassed && samplesPassed && countPassed && missingPassed ? "OK" : "NG";
        var meanWarn = item.EvaluateTolerance && ((checkLower && result.WarningLowerLimit is double wlo && v < wlo) || (checkUpper && result.WarningUpperLimit is double whi && upperValue > whi));
        var sampleWarn = result.EvaluatesEachSample && result.Samples.Any(sample => (checkLower && result.WarningLowerLimit is double swlo && sample < swlo) || (checkUpper && result.WarningUpperLimit is double swhi && sample > swhi));
        result.IsWarning = !isAutoRefLine && result.Verdict == "OK" && (meanWarn || sampleWarn);

        if (isPitch)
        {
            var parts = new List<string>();
            if (pitchType == "cumulative")
                parts.Add(item.EvaluateTolerance ? $"累积节距误差 {(meanPassed ? "OK" : "NG")}（上限 {result.UpperLimit:0.####}）" : "累积节距误差未评估");
            else if (pitchType == "partial-cumulative")
            {
                parts.Add(item.EvaluateTolerance ? $"最终部分累积误差 {(meanPassed ? "OK" : "NG")}" : "最终部分累积未评估");
                if (result.EvaluatesEachSample) parts.Add($"各段累积误差：{result.SampleResults.Count(s => s.Verdict == "NG")} 段 NG / {result.Samples.Count} 段");
            }
            else if (pitchType == "angle")
            {
                parts.Add(item.EvaluateTolerance ? "角度均值 " + (meanPassed ? "OK" : "NG") : "角度均值未评估");
                parts.Add(result.EvaluatesEachSample ? $"各段角度逐段判定：{result.SampleResults.Count(s => s.Verdict == "NG")} 段 NG / {result.Samples.Count} 段" : "各段角度未评估");
            }
            else
            {
                parts.Add(item.EvaluateTolerance ? "平均值 " + (meanPassed ? "OK" : "NG") : "平均值未评估");
                parts.Add(result.EvaluatesEachSample ? $"最大/最小值逐段判定：{result.SampleResults.Count(s => s.Verdict == "NG")} 段 NG / {result.Samples.Count} 段" : "最大/最小值未评估");
            }
            if (item.EvaluateCount && item.ExpectedPitchCount > 0)
                parts.Add($"根数/齿数 {(countPassed ? "OK" : "NG")}（实测 {result.DetectedCount} / 设定 {item.ExpectedPitchCount}）");
            if (result.MissingToothCount > 0)
                parts.Add($"检出缺齿 {result.MissingToothCount} 处");
            result.Message = string.Join("；", parts);
        }
        else if (item.Kind == MeasurementKind.EdgeWidth && result.EvaluatesEachSample)
        {
            var ngSegs = result.SampleResults.Count(s => s.Verdict == "NG");
            result.Message = (item.EvaluateTolerance ? "整体宽度 " + (meanPassed ? "OK" : "NG") : "整体宽度未评估") + $"；逐卡尺判定：{ngSegs} 段 NG / {result.Samples.Count} 段";
        }
        else
        {
            var sideNote = item.EvaluateTolerance && (!checkLower || !checkUpper)
                ? (!checkLower ? "（单边仅限上限）" : "（单边仅限下限）")
                : "";
            result.Message = isAutoRefLine
                ? "拟合跨度（参考），不作实体边长判定"
                : result.IsWarning ? "带警告 OK（超出警报阈值）" + sideNote
                : item.EvaluateTolerance ? sideNote
                : "仅测量 · 不参与尺寸公差判定";
        }
        if (item.ValueOffset != 0 && !isAutoRefLine) result.Message += (result.Message.Length > 0 ? " · " : "") + $"补偿 {item.ValueOffset:+0.####;-0.####;0}";
        if (diagnostic.Length > 0) result.Message += (result.Message.Length > 0 ? " · " : "") + diagnostic;
        if (isAutoRefLine) result.Verdict = "OK";
    }

    internal static string DescribeFitMethod(string fitMethod, MeasurementKind kind)
    {
        var methodName = fitMethod switch
        {
            "huber" => "Huber 加权稳健拟合",
            "tukey" => "Tukey 双权稳健拟合",
            _ => "RANSAC 稳健拟合"
        };
        return kind switch
        {
            MeasurementKind.Circle => $"{methodName}（非最小区域圆 / 非最大内切圆 MIC）",
            MeasurementKind.Arc => $"{methodName}（扇区圆弧拟合）",
            MeasurementKind.Line => $"{methodName}（非最小区域直线）",
            _ => methodName
        };
    }

    private static bool TryMeasureManual(MeasurementItem item, ItemResult result, Func<double, double, ImagePoint> transform, WorldConverter converter)
    {
        var roi = item.Roi;
        if (item.Kind == MeasurementKind.Point)
        {
            var p = transform(roi.X1, roi.Y1);
            result.Geometry = [p];
            result.EdgePoints = [p];
            result.Value = null;
            result.IsReference = true;
            result.EvaluationMethod = "手动指定点（不提取边缘）";
            return true;
        }
        if (item.Kind == MeasurementKind.Line)
        {
            var a = transform(roi.X1, roi.Y1);
            var b = transform(roi.X2, roi.Y2);
            if (Distance(a, b) < 1.0) throw new ArgumentException("手动测量线段两点间距须至少 1 px。");
            result.Geometry = [a, b];
            result.EdgePoints = [a, b];
            var world = converter.Convert(result.Geometry);
            result.Value = Distance(world[0], world[1]);
            result.IsReference = false;
            result.EvaluationMethod = "手动测量 · 线段直接长度（两点指定）";
            return true;
        }
        if (item.Kind is MeasurementKind.Circle or MeasurementKind.Arc)
        {
            var c = transform(roi.CenterX, roi.CenterY);
            if (!double.IsFinite(roi.Radius) || roi.Radius < 2) throw new ArgumentException("手动指定圆/弧半径须至少 2 px。");
            // F-P2-04: Evaluate 4 cardinal perimeter directions (0/90/180/270 deg) for unbiased equivalent radius under anisotropic calibration or scaling
            var rimE = transform(roi.CenterX + roi.Radius, roi.CenterY);
            var rimW = transform(roi.CenterX - roi.Radius, roi.CenterY);
            var rimS = transform(roi.CenterX, roi.CenterY + roi.Radius);
            var rimN = transform(roi.CenterX, roi.CenterY - roi.Radius);
            result.Geometry = [c];
            result.Radius = 0.25 * (Distance(c, rimE) + Distance(c, rimW) + Distance(c, rimS) + Distance(c, rimN));
            var wPts = converter.Convert([c, rimE, rimW, rimS, rimN]);
            var wRad = 0.25 * (Distance(wPts[0], wPts[1]) + Distance(wPts[0], wPts[2]) + Distance(wPts[0], wPts[3]) + Distance(wPts[0], wPts[4]));
            if (item.Kind == MeasurementKind.Arc)
            {
                var span = (roi.EndAngleDegrees - roi.StartAngleDegrees) * Math.PI / 180;
                if (!double.IsFinite(span) || span <= 0 || span > Math.Tau) throw new ArgumentException("圆弧终止角必须大于开始角，范围不超过360°。");
                var initial = roi.StartAngleDegrees * Math.PI / 180;
                var start = transform(roi.CenterX + roi.Radius * Math.Cos(initial), roi.CenterY - roi.Radius * Math.Sin(initial));
                var a = Math.Atan2(c.Y - start.Y, start.X - c.X);
                result.StartAngleDegrees = a * 180 / Math.PI;
                result.EndAngleDegrees = (a + span) * 180 / Math.PI;
                result.Value = wRad;
                result.EvaluationMethod = "手动指定圆弧（不提取边缘）";
            }
            else
            {
                result.Value = item.ValueMode == "radius" ? wRad : 2 * wRad;
                result.EvaluationMethod = "手动指定圆（不提取边缘）";
            }
            return true;
        }
        return false;
    }

    private static void Measure(QImage image, MeasurementProgram program, MeasurementItem item, ItemResult result, Func<double, double, ImagePoint> transform, WorldConverter converter, int width, int height)
    {
        var roi = item.Roi;
        if (item.ManualMeasurement && TryMeasureManual(item, result, transform, converter)) return;
        if (TryMeasureAdvanced2D(image, program, item, result, transform, converter, width, height)) return;
        if (TryMeasureExtendedDirect(image, item, result, transform, converter, width, height)) return;
        if (TryMeasureProfiles(image, item, result, transform, converter, width, height)) return;
        if (item.Kind == MeasurementKind.Point) { MeasurePoint(image, item, result, transform, converter, width, height); return; }
        if (item.Kind == MeasurementKind.Circle && item.ValueMode == "maximum-inscribed")
        {
            MeasureInscribedCircle(image, item, result, transform, converter, width, height);
            return;
        }
        if (item.Kind == MeasurementKind.Circle && item.ValueMode == "minimum-circumscribed")
        {
            MeasureCircumscribedCircle(image, item, result, transform, converter, width, height);
            return;
        }
        var qi = FlashMeasure.Core.Instrument.ImEdgeCondition.ResolveQiVisionParams(item);
        var caliperCount = qi.CaliperCount;
        var caliperWidth = qi.CaliperWidth;
        var edgeSigma = qi.EdgeSigma;
        var measureSelect = qi.MeasureSelect;
        var fitMethod = qi.FitMethod;
        var outlierDist = qi.OutlierDistanceThreshold;
        var ignoreCount = qi.IgnorePointCount;
        var minScore = qi.MinScore;
        var minCoverage = qi.MinCoverage;

        // QiVision 8a684f9eb+ natively supports cross-0/360° and negative-angle partial arcs in AddMetrologyObjectArcMeasure.
        if (measureSelect is "nearest" or "strongest" || item.Masks.Count > 0)
        {
            MeasureWithPrioritySelection(image, item, result, transform, converter, width, height,
                caliperCount, caliperWidth, edgeSigma, measureSelect, fitMethod, outlierDist, ignoreCount, minCoverage);
            return;
        }

        O.CreateMetrologyModel(out var model);
        using (model)
        using (var names = Strings("num_measures", "measure_transition", "measure_select", "measure_interpolation", "fit_method", "distance_threshold", "ignore_point_count", "ignore_point_policy", "min_score", "min_coverage", "random_seed"))
        using (var values = new QTuple())
        {
            values.Append((long)caliperCount);
            values.Append(item.EdgeTransition);
            values.Append(measureSelect);
            values.Append("bilinear");
            values.Append(fitMethod);
            values.Append(outlierDist);
            values.Append((long)ignoreCount);
            values.Append("residual");
            values.Append(minScore);
            values.Append(minCoverage);
            values.Append(42L);
            int index;
            ImagePoint? roiCenter = null;
            var scaledRadius = roi.Radius;
            var scaledSearchWidth = roi.SearchWidth;
            if (item.Kind == MeasurementKind.Line)
            {
                var a = transform(roi.X1, roi.Y1); var b = transform(roi.X2, roi.Y2);
                scaledSearchWidth = TransformSearchWidth(roi, transform);
                if (Distance(a, b) < 8) throw new ArgumentException("直线测量区域至少长 8 px。");
                CheckEnvelope(a, scaledSearchWidth + 3, width, height); CheckEnvelope(b, scaledSearchWidth + 3, width, height);
                O.AddMetrologyObjectLineMeasure(model, a.Y, a.X, b.Y, b.X, scaledSearchWidth, caliperWidth, edgeSigma, item.EdgeThreshold, names, values, out index);
            }
            else
            {
                var c = transform(roi.CenterX, roi.CenterY);
                roiCenter = c;
                if (roi.Radius < 3) throw new ArgumentException("圆半径至少为 3 px。");
                (scaledRadius, scaledSearchWidth, _) = TransformCircularRoi(roi, transform);
                if (scaledRadius < 3) throw new ArgumentException("缩放后的圆半径至少为 3 px。");
                if (item.Kind == MeasurementKind.Arc)
                {
                    var span = (roi.EndAngleDegrees - roi.StartAngleDegrees) * Math.PI / 180;
                    if (!double.IsFinite(span) || span <= 0 || span > Math.Tau) throw new ArgumentException("圆弧终止角必须大于开始角，范围不超过360°。");
                    var initial = roi.StartAngleDegrees * Math.PI / 180;
                    var start = transform(roi.CenterX + roi.Radius * Math.Cos(initial), roi.CenterY - roi.Radius * Math.Sin(initial));
                    var a = Math.Atan2(c.Y - start.Y, start.X - c.X);
                    // Normalize angleStart into [0, 2*PI) so QiVision partial-arc calipers use exact measureLength2/radius end alignment instead of (i+1)/(N+1) end skipping!
                    if (a < 0) a += Math.Tau;
                    CheckArcEnvelope(c, scaledRadius, a, span, scaledSearchWidth + 3, width, height);
                    O.AddMetrologyObjectArcMeasure(model, c.Y, c.X, scaledRadius, a, a + span, scaledSearchWidth, caliperWidth, edgeSigma, item.EdgeThreshold, names, values, out index);
                    result.StartAngleDegrees = a * 180 / Math.PI; result.EndAngleDegrees = (a + span) * 180 / Math.PI;
                }
                else
                {
                    CheckEnvelope(c, scaledRadius + scaledSearchWidth + 3, width, height);
                    O.AddMetrologyObjectCircleMeasure(model, c.Y, c.X, scaledRadius, scaledSearchWidth, caliperWidth, edgeSigma, item.EdgeThreshold, names, values, out index);
                }
            }
            O.ApplyMetrologyModel(image, model);
            ExtractMetrologyCaliperBoxes(model, index, result.CaliperBoxes);
            O.GetMetrologyObjectResult(model, index, 0, "all_param", out var parameters);
            using (parameters)
            {
                if (parameters.Count == 0) throw new InvalidOperationException("有效边缘不足，未完成拟合；请检查区域、极性、卡尺与边缘阈值。");
                O.GetMetrologyObjectMeasures(model, index, out var rows, out var columns, out var amplitudes, out var residuals, out var weights, out var inliers, out var calipers, out var instances);
                var totalDetected = rows.Count;
                var allDetectedPts = new List<ImagePoint>(totalDetected);
                var allDetectedCalipers = new List<int>(totalDetected);
                var firstCaliperHit = false;
                var lastCaliperHit = false;
                using (rows) using (columns) using (amplitudes) using (residuals) using (weights) using (inliers) using (calipers) using (instances)
                    for (var i = 0; i < rows.Count; i++)
                    {
                        var pt = new ImagePoint(columns.GetDouble(i), rows.GetDouble(i));
                        var calIdx = calipers.Count > i ? (int)Math.Round(calipers.GetDouble(i)) : -1;
                        allDetectedPts.Add(pt);
                        allDetectedCalipers.Add(calIdx);
                        var isInlier = inliers.Count <= i || inliers.GetDouble(i) > 0;
                        if (isInlier) result.EdgePoints.Add(pt);
                        else result.RejectedEdgePoints.Add(pt);
                        var withinTol = isInlier || (residuals.Count > i && Math.Abs(residuals.GetDouble(i)) <= outlierDist);
                        if (withinTol && calIdx >= 0)
                        {
                            if (calIdx == 0) firstCaliperHit = true;
                            if (calIdx == caliperCount - 1) lastCaliperHit = true;
                        }
                    }
                var isCalibrated = !string.Equals(converter.Unit, "px", StringComparison.OrdinalIgnoreCase);
                result.EvaluationMethod = DescribeFitMethod(fitMethod, item.Kind) + $" · 内点 {result.EdgePoints.Count}/{totalDetected}（卡尺 {caliperCount}，σ={edgeSigma:0.##}，选择 {measureSelect}）";
                if (item.Kind == MeasurementKind.Line)
                {
                    if (parameters.Count < 4) throw new InvalidDataException("SDK直线输出字段不完整。");
                    var roiA = transform(roi.X1, roi.Y1);
                    var roiB = transform(roi.X2, roi.Y2);
                    if (isCalibrated && allDetectedPts.Count >= 3)
                    {
                        // F-P1-11: Refit directly in undistorted world coordinates using robust outlier gating & weights
                        var worldAll = converter.Convert(allDetectedPts);
                        var worldPerPx = EstimateLocalWorldPerPixel(new ImagePoint(0.5 * (roiA.X + roiB.X), 0.5 * (roiA.Y + roiB.Y)), converter);
                        var (wInliers, _, wp1, wp2, inlierMask) = RobustFitLineWithMask(worldAll, Math.Max(1e-6, outlierDist * worldPerPx), ignoreCount, fitMethod);
                        if (wInliers.Count >= 2)
                        {
                            result.EdgePoints.Clear();
                            result.RejectedEdgePoints.Clear();
                            firstCaliperHit = false;
                            lastCaliperHit = false;
                            for (var k = 0; k < allDetectedPts.Count; k++)
                            {
                                if (inlierMask[k])
                                {
                                    result.EdgePoints.Add(allDetectedPts[k]);
                                    if (allDetectedCalipers[k] == 0) firstCaliperHit = true;
                                    if (allDetectedCalipers[k] == caliperCount - 1) lastCaliperHit = true;
                                }
                                else result.RejectedEdgePoints.Add(allDetectedPts[k]);
                            }
                            var roiW = converter.Convert([roiA, roiB]);
                            (wp1, wp2) = SnapFittedLineEndpointsToRoi(wp1, wp2, roiW[0], roiW[1],
                                scaledSearchWidth * worldPerPx, caliperCount, caliperWidth * worldPerPx, firstCaliperHit, lastCaliperHit);
                            result.Geometry = converter.ImageFromWorld([wp1, wp2]);
                            result.Value = Distance(wp1, wp2);
                            result.EvaluationMethod = DescribeFitMethod(fitMethod, item.Kind) + $" → 世界坐标稳健直线拟合 · 内点 {result.EdgePoints.Count}/{totalDetected}（卡尺 {caliperCount}，σ={edgeSigma:0.##}，选择 {measureSelect}）";
                        }
                        else
                        {
                            var (lp1, lp2) = SnapFittedLineEndpointsToRoi(
                                new(parameters.GetDouble(1), parameters.GetDouble(0)),
                                new(parameters.GetDouble(3), parameters.GetDouble(2)),
                                roiA, roiB, scaledSearchWidth, caliperCount, caliperWidth, firstCaliperHit, lastCaliperHit);
                            result.Geometry = [lp1, lp2];
                            var world = converter.Convert(result.Geometry);
                            result.Value = Distance(world[0], world[1]);
                        }
                    }
                    else
                    {
                        var (lp1, lp2) = SnapFittedLineEndpointsToRoi(
                            new(parameters.GetDouble(1), parameters.GetDouble(0)),
                            new(parameters.GetDouble(3), parameters.GetDouble(2)),
                            roiA, roiB, scaledSearchWidth, caliperCount, caliperWidth, firstCaliperHit, lastCaliperHit);
                        result.Geometry = [lp1, lp2];
                        result.Value = Distance(lp1, lp2);
                    }
                }
                else
                {
                    if (parameters.Count < 3) throw new InvalidDataException("SDK圆输出字段不完整。");
                    var fitCenter = new ImagePoint(parameters.GetDouble(1), parameters.GetDouble(0));
                    result.Geometry = [fitCenter]; result.Radius = parameters.GetDouble(2);
                    if (!isCalibrated)
                    {
                        if (item.Kind == MeasurementKind.Arc)
                        {
                            (result.StartAngleDegrees, result.EndAngleDegrees) = SnapFittedArcAnglesToInliers(
                                result.StartAngleDegrees, result.EndAngleDegrees, fitCenter, result.Radius,
                                roiCenter ?? fitCenter, scaledRadius, scaledSearchWidth,
                                result.EdgePoints, caliperCount, caliperWidth, firstCaliperHit, lastCaliperHit);
                        }
                        result.Value = (item.ValueMode == "radius" || item.Kind == MeasurementKind.Arc) ? result.Radius : 2 * result.Radius;
                    }
                    else
                    {
                        // F-P1-11: Convert ALL detected edges to world plane before robust outlier rejection & Huber/Tukey/RANSAC circle fit
                        var worldSrc = allDetectedPts.Count >= 6 ? allDetectedPts : result.EdgePoints;
                        if (worldSrc.Count < 6) throw new InvalidOperationException("世界坐标圆拟合至少需要 6 个有效边缘点。");
                        var worldPts = converter.Convert(worldSrc);
                        var worldPerPx = EstimateLocalWorldPerPixel(roiCenter ?? fitCenter, converter);
                        var (wInliers, _, wCenter, wRad, inlierMask) = RobustFitCircleWithMask(worldPts, Math.Max(1e-6, outlierDist * worldPerPx), ignoreCount, fitMethod, isFullCircle: item.Kind == MeasurementKind.Circle);
                        if (wInliers.Count < 5 || !double.IsFinite(wRad) || wRad <= 0)
                            throw new InvalidOperationException("世界坐标稳健圆拟合失败，有效内点不足。");

                        if (ReferenceEquals(worldSrc, allDetectedPts))
                        {
                            result.EdgePoints.Clear();
                            result.RejectedEdgePoints.Clear();
                            firstCaliperHit = false;
                            lastCaliperHit = false;
                            for (var k = 0; k < allDetectedPts.Count; k++)
                            {
                                if (inlierMask[k])
                                {
                                    result.EdgePoints.Add(allDetectedPts[k]);
                                    if (allDetectedCalipers[k] == 0) firstCaliperHit = true;
                                    if (allDetectedCalipers[k] == caliperCount - 1) lastCaliperHit = true;
                                }
                                else result.RejectedEdgePoints.Add(allDetectedPts[k]);
                            }
                        }
                        var (backImg, backRadius) = WorldCircleToImage(wCenter, wRad, converter, result.EdgePoints);
                        result.Geometry = [backImg];
                        result.Radius = backRadius;
                        result.Value = (item.ValueMode == "radius" || item.Kind == MeasurementKind.Arc) ? wRad : 2.0 * wRad;
                        if (item.Kind == MeasurementKind.Arc)
                        {
                            (result.StartAngleDegrees, result.EndAngleDegrees) = SnapFittedArcAnglesToInliers(
                                result.StartAngleDegrees, result.EndAngleDegrees, backImg, backRadius,
                                roiCenter ?? backImg, scaledRadius, scaledSearchWidth,
                                result.EdgePoints, caliperCount, caliperWidth, firstCaliperHit, lastCaliperHit);
                        }
                        result.EvaluationMethod = DescribeFitMethod(fitMethod, item.Kind) + $" → 世界坐标稳健圆拟合 · 内点 {result.EdgePoints.Count}/{totalDetected}（卡尺 {caliperCount}，σ={edgeSigma:0.##}，选择 {measureSelect}）";
                    }
                }
            }
        }
    }

    private static double EstimateLocalWorldPerPixel(ImagePoint imgAnchor, WorldConverter converter)
    {
        if (string.Equals(converter.Unit, "px", StringComparison.OrdinalIgnoreCase)) return 1.0;
        try
        {
            var probe = converter.Convert([imgAnchor, new(imgAnchor.X + 5.0, imgAnchor.Y), new(imgAnchor.X, imgAnchor.Y + 5.0)]);
            var sx = Distance(probe[0], probe[1]) / 5.0;
            var sy = Distance(probe[0], probe[2]) / 5.0;
            var avg = 0.5 * (sx + sy);
            return double.IsFinite(avg) && avg > 1e-9 ? avg : 1.0;
        }
        catch { return 1.0; }
    }

    private static (ImagePoint CenterImg, double RadiusImg) WorldCircleToImage(
        ImagePoint wCenter, double wRadius, WorldConverter converter, IReadOnlyList<ImagePoint> fallbackInliers)
    {
        var backPts = converter.ImageFromWorld([
            wCenter,
            new(wCenter.X + wRadius, wCenter.Y),
            new(wCenter.X - wRadius, wCenter.Y),
            new(wCenter.X, wCenter.Y + wRadius),
            new(wCenter.X, wCenter.Y - wRadius)
        ]);
        var cImg = backPts[0];
        var rImg = 0.25 * (Distance(cImg, backPts[1]) + Distance(cImg, backPts[2]) + Distance(cImg, backPts[3]) + Distance(cImg, backPts[4]));
        if (!double.IsFinite(rImg) || rImg <= 0)
            rImg = fallbackInliers.Count > 0 ? fallbackInliers.Average(p => Distance(p, cImg)) : 1.0;
        return (cImg, rImg);
    }

    /// <summary>F-P1-10: Computes the exact axis-aligned bounding box of a circular arc span [startRad, startRad + spanRad] expanded by margin.</summary>
    private static bool IsArcEnvelopeInside(ImagePoint center, double radius, double startRad, double spanRad, double margin, int width, int height)
    {
        if (!FinitePoint(center) || !double.IsFinite(radius) || !double.IsFinite(startRad) || !double.IsFinite(spanRad) || !double.IsFinite(margin))
            return false;
        var endRad = startRad + spanRad;
        double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
        void AddAngle(double th)
        {
            var x = center.X + radius * Math.Cos(th);
            var y = center.Y - radius * Math.Sin(th);
            if (x < minX) minX = x; if (x > maxX) maxX = x;
            if (y < minY) minY = y; if (y > maxY) maxY = y;
        }
        AddAngle(startRad);
        AddAngle(endRad);
        // Check all cardinal angles k * PI/2 inside [startRad, endRad]
        var kStart = (int)Math.Ceiling(startRad / (Math.PI * 0.5));
        var kEnd = (int)Math.Floor(endRad / (Math.PI * 0.5));
        for (var k = kStart; k <= kEnd; k++)
            AddAngle(k * Math.PI * 0.5);

        return minX - margin >= 0 && minY - margin >= 0 && maxX + margin < width && maxY + margin < height;
    }

    private static void CheckArcEnvelope(ImagePoint center, double radius, double startRad, double spanRad, double margin, int width, int height)
    {
        if (!IsArcEnvelopeInside(center, radius, startRad, spanRad, margin, width, height))
            throw new ArgumentException("测量搜索区域超出图像，已停止该项目以避免边界伪测量。");
    }

    private static void CheckEnvelope(ImagePoint center, double margin, int width, int height)
    {
        if (center.X - margin < 0 || center.Y - margin < 0 || center.X + margin >= width || center.Y + margin >= height)
            throw new ArgumentException("测量搜索区域超出图像，已停止该项目以避免边界伪测量。");
    }

    private static double CircleWorldRadius(ItemResult item, ImagePoint centerW, WorldConverter converter)
    {
        if (converter.Unit == "px") return item.Radius;
        // F-P1-16: Always use un-offset RawValue so ValueOffset only adjusts display output and never corrupts derived geometry
        var unoffset = item.RawValue ?? item.Value;
        if (unoffset is double v && double.IsFinite(v) && v > 0)
            return (item.MeasurementMode == "radius" || item.Kind is MeasurementKind.Arc or MeasurementKind.CornerRadius) ? v : v * 0.5;
        if (item.DisplayContour.Count >= 4)
            return converter.Convert(item.DisplayContour).Average(p => Distance(p, centerW));
        if (item.EdgePoints.Count >= 6)
            return converter.Convert(item.EdgePoints).Average(p => Distance(p, centerW));
        var probe = converter.Convert([
            new(item.Geometry[0].X + item.Radius, item.Geometry[0].Y),
            new(item.Geometry[0].X - item.Radius, item.Geometry[0].Y),
            new(item.Geometry[0].X, item.Geometry[0].Y + item.Radius),
            new(item.Geometry[0].X, item.Geometry[0].Y - item.Radius)
        ]);
        return 0.25 * (Distance(centerW, probe[0]) + Distance(centerW, probe[1]) + Distance(centerW, probe[2]) + Distance(centerW, probe[3]));
    }

    private readonly record struct WorldArcSpec(ImagePoint Center, double Radius, double StartRad, double SpanRad, bool IsFullCircle);

    private static WorldArcSpec BuildWorldArcSpec(ItemResult item, ImagePoint centerW, double radiusW, WorldConverter converter)
    {
        var rawSpanDeg = Math.Abs(item.EndAngleDegrees - item.StartAngleDegrees);
        var isPartial = MeasurementCatalog.IsArcKind(item.Kind) && double.IsFinite(rawSpanDeg) && rawSpanDeg > 1e-4 && rawSpanDeg < 359.5;
        if (!isPartial || item.Geometry.Count == 0 || !double.IsFinite(item.Radius) || item.Radius <= 0)
            return new WorldArcSpec(centerW, radiusW, 0.0, Math.Tau, true);

        var sDeg = item.StartAngleDegrees;
        var eDeg = item.EndAngleDegrees;
        if (eDeg < sDeg) eDeg += 360.0;
        var mDeg = 0.5 * (sDeg + eDeg);
        var cImg = item.Geometry[0];
        ImagePoint ImgArcPt(double deg) => new(cImg.X + item.Radius * Math.Cos(deg * Math.PI / 180.0), cImg.Y - item.Radius * Math.Sin(deg * Math.PI / 180.0));
        var wPts = converter.Convert([ImgArcPt(sDeg), ImgArcPt(mDeg), ImgArcPt(eDeg)]);
        var a1 = Math.Atan2(wPts[0].Y - centerW.Y, wPts[0].X - centerW.X);
        var a2 = Math.Atan2(wPts[1].Y - centerW.Y, wPts[1].X - centerW.X);
        var a3 = Math.Atan2(wPts[2].Y - centerW.Y, wPts[2].X - centerW.X);
        static double Norm2Pi(double r) { r %= Math.Tau; return r < 0 ? r + Math.Tau : r; }
        var dMid = Norm2Pi(a2 - a1);
        var dEnd = Norm2Pi(a3 - a1);
        if (dMid <= dEnd + 1e-6)
            return new WorldArcSpec(centerW, radiusW, a1, Math.Max(1e-6, dEnd), false);
        var revEnd = Norm2Pi(a1 - a3);
        return new WorldArcSpec(centerW, radiusW, a3, Math.Max(1e-6, revEnd), false);
    }

    private static bool IsAngleOnWorldArc(double angleRad, WorldArcSpec arc)
    {
        if (arc.IsFullCircle) return true;
        var diff = (angleRad - arc.StartRad) % Math.Tau;
        if (diff < 0) diff += Math.Tau;
        return diff <= arc.SpanRad + 1e-6 || diff >= Math.Tau - 1e-6;
    }

    private static ImagePoint PointOnWorldArc(WorldArcSpec arc, double angleRad) =>
        new(arc.Center.X + arc.Radius * Math.Cos(angleRad), arc.Center.Y + arc.Radius * Math.Sin(angleRad));

    private static List<ImagePoint> SampleWorldArcCandidates(WorldArcSpec arc, IEnumerable<double> extraAngles)
    {
        var pts = new List<ImagePoint>();
        if (!arc.IsFullCircle)
        {
            pts.Add(PointOnWorldArc(arc, arc.StartRad));
            pts.Add(PointOnWorldArc(arc, arc.StartRad + arc.SpanRad));
        }
        foreach (var ang in extraAngles)
        {
            if (double.IsFinite(ang) && IsAngleOnWorldArc(ang, arc))
                pts.Add(PointOnWorldArc(arc, ang));
        }
        if (pts.Count == 0)
            pts.Add(PointOnWorldArc(arc, arc.StartRad));
        return pts;
    }

    private static ImagePoint ProjectPointToLine(ImagePoint pt, ImagePoint lineStart, ImagePoint lineEnd, bool clampToSegment)
    {
        var dx = lineEnd.X - lineStart.X;
        var dy = lineEnd.Y - lineStart.Y;
        var lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-18) return lineStart;
        var t = ((pt.X - lineStart.X) * dx + (pt.Y - lineStart.Y) * dy) / lenSq;
        if (clampToSegment) t = Math.Clamp(t, 0.0, 1.0);
        return new ImagePoint(lineStart.X + t * dx, lineStart.Y + t * dy);
    }

    private static (double Dist, ImagePoint P1, ImagePoint P2) SegmentSegmentMinimum(ImagePoint a0, ImagePoint a1, ImagePoint b0, ImagePoint b1)
    {
        // Check proper segment intersection first
        double dax = a1.X - a0.X, day = a1.Y - a0.Y;
        double dbx = b1.X - b0.X, dby = b1.Y - b0.Y;
        var denom = dax * dby - day * dbx;
        if (Math.Abs(denom) > 1e-12)
        {
            double rx = b0.X - a0.X, ry = b0.Y - a0.Y;
            var t = (rx * dby - ry * dbx) / denom;
            var u = (rx * day - ry * dax) / denom;
            if (t >= 0 && t <= 1 && u >= 0 && u <= 1)
            {
                var hit = new ImagePoint(a0.X + t * dax, a0.Y + t * day);
                return (0.0, hit, hit);
            }
        }
        var candidates = new (ImagePoint P1, ImagePoint P2)[]
        {
            (a0, ProjectPointToLine(a0, b0, b1, clampToSegment: true)),
            (a1, ProjectPointToLine(a1, b0, b1, clampToSegment: true)),
            (ProjectPointToLine(b0, a0, a1, clampToSegment: true), b0),
            (ProjectPointToLine(b1, a0, a1, clampToSegment: true), b1)
        };
        var best = candidates.MinBy(c => Distance(c.P1, c.P2));
        return (Distance(best.P1, best.P2), best.P1, best.P2);
    }

    private static void AppendLineExtensionIfOutside(List<List<ImagePoint>> exts, ImagePoint footImg, List<ImagePoint> lineImg)
    {
        if (lineImg.Count != 2) return;
        var s0 = lineImg[0]; var s1 = lineImg[1];
        var dx = s1.X - s0.X; var dy = s1.Y - s0.Y;
        var lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-9) return;
        var t = ((footImg.X - s0.X) * dx + (footImg.Y - s0.Y) * dy) / lenSq;
        if (t < -1e-3)
        {
            if (Distance(s0, footImg) > 1.5) exts.Add([s0, footImg]);
        }
        else if (t > 1.0 + 1e-3)
        {
            if (Distance(s1, footImg) > 1.5) exts.Add([s1, footImg]);
        }
    }

    private static (double Value, List<ImagePoint> Geometry, string Method, List<List<ImagePoint>> ExtensionLines) ElementDistance(
        ItemResult a, ItemResult b, WorldConverter converter, string valueMode = "euclidean", (double X, double Y, double Angle)? datumFrame = null)
    {
        var ga = converter.Convert(a.Geometry); var gb = converter.Convert(b.Geometry);
        static ImagePoint Middle(List<ImagePoint> g) => g.Count == 1 ? g[0] : new((g[0].X + g[1].X) / 2, (g[0].Y + g[1].Y) / 2);
        var exts = new List<List<ImagePoint>>();

        // Orthogonal X / Y Projection Distance along Datum (or Image) Axes:
        // For Point/Circle-to-Line when the line is not near-parallel to the projection axis (>= 5 deg),
        // intersect the projection ray from the point/circle center with the infinite line (extension) per instrument!
        // For Line-Line or near-parallel (< 5 deg) pairs, stay singularity-free & symmetric via midpoint projection.
        if (valueMode is "x" or "y")
        {
            var angle = datumFrame?.Angle ?? 0.0;
            var isX = valueMode == "x";
            var axX = isX ? Math.Cos(angle) : -Math.Sin(angle);
            var axY = isX ? Math.Sin(angle) : Math.Cos(angle);

            var oneLineOnePoint = (ga.Count == 2 && gb.Count == 1) || (ga.Count == 1 && gb.Count == 2);
            if (oneLineOnePoint)
            {
                var projLineSrc = ga.Count == 2 ? a : b;
                var lineW = ga.Count == 2 ? ga : gb;
                var ptW = ga.Count == 2 ? gb[0] : ga[0];
                var ldx = lineW[1].X - lineW[0].X;
                var ldy = lineW[1].Y - lineW[0].Y;
                var llen = Math.Sqrt(ldx * ldx + ldy * ldy);
                if (llen > 1e-12)
                {
                    var lux = ldx / llen;
                    var luy = ldy / llen;
                    // Ray from ptW along (axX, axY) intersecting infinite line lineW[0] + u*(lux, luy):
                    // ptW + t*ax = lineW[0] + u*lu  =>  det = axX * (-luy) - axY * (-lux) = axY*lux - axX*luy
                    var det = axY * lux - axX * luy;
                    if (Math.Abs(det) >= Math.Sin(5.0 * Math.PI / 180.0))
                    {
                        var rx = lineW[0].X - ptW.X;
                        var ry = lineW[0].Y - ptW.Y;
                        // t = (rx * (-luy) - ry * (-lux)) / det = (ry * lux - rx * luy) / det
                        var tHit = (ry * lux - rx * luy) / det;
                        var hitOnLineW = new ImagePoint(ptW.X + tHit * axX, ptW.Y + tHit * axY);
                        var rayImg = converter.ImageFromWorld([ptW, hitOnLineW]);
                        AppendLineExtensionIfOutside(exts, rayImg[1], projLineSrc.Geometry);
                        return (Math.Abs(tHit), rayImg, isX ? "沿基准 X 轴到直线延长线距离" : "沿基准 Y 轴到直线延长线距离", exts);
                    }
                }
            }

            var p1 = Middle(ga);
            var p2 = Middle(gb);
            var proj = (p2.X - p1.X) * axX + (p2.Y - p1.Y) * axY;
            var arrowEndW = new ImagePoint(p1.X + proj * axX, p1.Y + proj * axY);
            var val = Math.Abs(proj);
            var imgPts = converter.ImageFromWorld([p1, arrowEndW, p2]);
            if (Distance(imgPts[2], imgPts[1]) > 2.0) exts.Add([imgPts[2], imgPts[1]]);
            return (val, [imgPts[0], imgPts[1]], isX ? "沿基准 X 轴投影距离" : "沿基准 Y 轴投影距离", exts);
        }

        var mode = valueMode is "minimum" or "maximum" ? valueMode : "euclidean";
        var aIsCirc = (MeasurementCatalog.IsCircleKind(a.Kind) || MeasurementCatalog.IsArcKind(a.Kind)) && ga.Count >= 1 && a.Radius > 0;
        var bIsCirc = (MeasurementCatalog.IsCircleKind(b.Kind) || MeasurementCatalog.IsArcKind(b.Kind)) && gb.Count >= 1 && b.Radius > 0;

        // Circle/Arc - Circle/Arc: Center / Minimum (gap or nested wall thickness) / Maximum (outer span)
        if (aIsCirc && bIsCirc)
        {
            var caW = ga[0]; var cbW = gb[0];
            var rA = CircleWorldRadius(a, caW, converter);
            var rB = CircleWorldRadius(b, cbW, converter);
            var arcA = BuildWorldArcSpec(a, caW, rA, converter);
            var arcB = BuildWorldArcSpec(b, cbW, rB, converter);
            var dx = cbW.X - caW.X; var dy = cbW.Y - caW.Y;
            var centerDist = Math.Sqrt(dx * dx + dy * dy);
            var ux = centerDist > 1e-12 ? dx / centerDist : 1.0;
            var uy = centerDist > 1e-12 ? dy / centerDist : 0.0;

            if (mode is "minimum" or "maximum" && (!arcA.IsFullCircle || !arcB.IsFullCircle))
            {
                // F-P1-16: Clamped partial-arc min/max distance (never picks ghost points outside [StartAngle, EndAngle])
                var candA = new List<ImagePoint>();
                var candB = new List<ImagePoint>();
                var lineAngAB = Math.Atan2(dy, dx);
                var lineAngBA = lineAngAB + Math.PI;
                if (arcA.IsFullCircle) { candA.Add(PointOnWorldArc(arcA, lineAngAB)); candA.Add(PointOnWorldArc(arcA, lineAngBA)); }
                else
                {
                    var stepsA = Math.Max(24, (int)Math.Ceiling(arcA.SpanRad * 36.0 / Math.PI));
                    for (var s = 0; s <= stepsA; s++) candA.Add(PointOnWorldArc(arcA, arcA.StartRad + arcA.SpanRad * s / stepsA));
                    if (IsAngleOnWorldArc(lineAngAB, arcA)) candA.Add(PointOnWorldArc(arcA, lineAngAB));
                    if (IsAngleOnWorldArc(lineAngBA, arcA)) candA.Add(PointOnWorldArc(arcA, lineAngBA));
                }
                if (arcB.IsFullCircle) { candB.Add(PointOnWorldArc(arcB, lineAngAB)); candB.Add(PointOnWorldArc(arcB, lineAngBA)); }
                else
                {
                    var stepsB = Math.Max(24, (int)Math.Ceiling(arcB.SpanRad * 36.0 / Math.PI));
                    for (var s = 0; s <= stepsB; s++) candB.Add(PointOnWorldArc(arcB, arcB.StartRad + arcB.SpanRad * s / stepsB));
                    if (IsAngleOnWorldArc(lineAngAB, arcB)) candB.Add(PointOnWorldArc(arcB, lineAngAB));
                    if (IsAngleOnWorldArc(lineAngBA, arcB)) candB.Add(PointOnWorldArc(arcB, lineAngBA));
                }

                // Exact circle-circle intersections for minimum mode
                if (mode == "minimum" && centerDist > 1e-12 && centerDist <= rA + rB + 1e-9 && centerDist >= Math.Abs(rA - rB) - 1e-9)
                {
                    var aProj = (rA * rA - rB * rB + centerDist * centerDist) / (2.0 * centerDist);
                    var h = Math.Sqrt(Math.Max(0.0, rA * rA - aProj * aProj));
                    var mx = caW.X + aProj * ux; var my = caW.Y + aProj * uy;
                    foreach (var sgn in new[] { 1.0, -1.0 })
                    {
                        var ix = mx - sgn * h * uy; var iy = my + sgn * h * ux;
                        if (IsAngleOnWorldArc(Math.Atan2(iy - caW.Y, ix - caW.X), arcA) &&
                            IsAngleOnWorldArc(Math.Atan2(iy - cbW.Y, ix - cbW.X), arcB))
                        {
                            var hit = new ImagePoint(ix, iy);
                            return (0.0, converter.ImageFromWorld([hit, hit]), "圆弧最小距离（已相交）", exts);
                        }
                    }
                }

                // Also evaluate exact closest/farthest point on full circle (or clamped arc) for every endpoint of the opposite arc
                ImagePoint bestPa = candA[0], bestPb = candB[0];
                var bestDist = mode == "minimum" ? double.PositiveInfinity : double.NegativeInfinity;
                void TestPair(ImagePoint pa, ImagePoint pb)
                {
                    var d = Distance(pa, pb);
                    if ((mode == "minimum" && d < bestDist) || (mode == "maximum" && d > bestDist))
                    {
                        bestDist = d; bestPa = pa; bestPb = pb;
                    }
                }
                foreach (var pa in candA)
                {
                    if (arcB.IsFullCircle)
                    {
                        var ang = Math.Atan2(pa.Y - cbW.Y, pa.X - cbW.X);
                        TestPair(pa, PointOnWorldArc(arcB, mode == "minimum" ? ang : ang + Math.PI));
                    }
                    else
                    {
                        foreach (var pb in candB) TestPair(pa, pb);
                    }
                }
                if (arcA.IsFullCircle && !arcB.IsFullCircle)
                {
                    foreach (var pb in candB)
                    {
                        var ang = Math.Atan2(pb.Y - caW.Y, pb.X - caW.X);
                        TestPair(PointOnWorldArc(arcA, mode == "minimum" ? ang : ang + Math.PI), pb);
                    }
                }
                return (bestDist, converter.ImageFromWorld([bestPa, bestPb]), mode == "minimum" ? "圆弧最小距离（约束弧段）" : "圆弧最大跨距（约束弧段）", exts);
            }

            if (mode == "minimum")
            {
                if (centerDist + rA < rB)
                {
                    // Circle A is nested inside Circle B -> minimum ring wall thickness
                    var nx = centerDist > 1e-12 ? -ux : 1.0;
                    var ny = centerDist > 1e-12 ? -uy : 0.0;
                    var pA = new ImagePoint(caW.X + nx * rA, caW.Y + ny * rA);
                    var pB = new ImagePoint(cbW.X + nx * rB, cbW.Y + ny * rB);
                    return (Math.Max(0, rB - rA - centerDist), converter.ImageFromWorld([pA, pB]), "两圆最小壁厚（内嵌最小距）", exts);
                }
                if (centerDist + rB < rA)
                {
                    var pA = new ImagePoint(caW.X + ux * rA, caW.Y + uy * rA);
                    var pB = new ImagePoint(cbW.X + ux * rB, cbW.Y + uy * rB);
                    return (Math.Max(0, rA - rB - centerDist), converter.ImageFromWorld([pA, pB]), "两圆最小壁厚（内嵌最小距）", exts);
                }
                var minGap = Math.Max(0, centerDist - rA - rB);
                var rimA = new ImagePoint(caW.X + ux * rA, caW.Y + uy * rA);
                var rimB = new ImagePoint(cbW.X - ux * rB, cbW.Y - uy * rB);
                if (centerDist < rA + rB)
                {
                    var mid = new ImagePoint((caW.X + cbW.X) / 2, (caW.Y + cbW.Y) / 2);
                    return (0, converter.ImageFromWorld([mid, mid]), "两圆最小距离（壁厚 / 间隙，已相交）", exts);
                }
                return (minGap, converter.ImageFromWorld([rimA, rimB]), "两圆最小距离（壁厚 / 最小间隙）", exts);
            }
            if (mode == "maximum")
            {
                var maxSpan = centerDist + rA + rB;
                var rimA = new ImagePoint(caW.X - ux * rA, caW.Y - uy * rA);
                var rimB = new ImagePoint(cbW.X + ux * rB, cbW.Y + uy * rB);
                return (maxSpan, converter.ImageFromWorld([rimA, rimB]), "两圆最大跨距（外径跨距）", exts);
            }
            return (centerDist, [a.Geometry[0], b.Geometry[0]], "两圆中心距", exts);
        }

        // Circle/Arc - Line: Center / Minimum (wall/gap) / Maximum (far rim)
        if ((aIsCirc && gb.Count == 2) || (bIsCirc && ga.Count == 2))
        {
            var circItem = aIsCirc ? a : b;
            var lineItem = aIsCirc ? b : a;
            var lineW = aIsCirc ? gb : ga;
            var cW = aIsCirc ? ga[0] : gb[0];
            var rW = CircleWorldRadius(circItem, cW, converter);
            var arcSpec = BuildWorldArcSpec(circItem, cW, rW, converter);
            var ldx = lineW[1].X - lineW[0].X; var ldy = lineW[1].Y - lineW[0].Y;
            var lenSq = ldx * ldx + ldy * ldy;
            if (lenSq < 1e-18) throw new InvalidOperationException("引用直线退化，无法计算圆到线距离。");
            var t = ((cW.X - lineW[0].X) * ldx + (cW.Y - lineW[0].Y) * ldy) / lenSq;
            var footW = new ImagePoint(lineW[0].X + t * ldx, lineW[0].Y + t * ldy);
            var centerDist = Distance(cW, footW);
            var len = Math.Sqrt(lenSq);
            var nx = centerDist > 1e-12 ? (footW.X - cW.X) / centerDist : -ldy / len;
            var ny = centerDist > 1e-12 ? (footW.Y - cW.Y) / centerDist : ldx / len;

            if (mode is "minimum" or "maximum" && !arcSpec.IsFullCircle)
            {
                // F-P1-16: Clamped arc-to-line min/max (only line-arc intersections & normals strictly within [StartAngle, EndAngle])
                var lineUx = ldx / len; var lineUy = ldy / len;
                if (mode == "minimum" && centerDist <= rW + 1e-9)
                {
                    var h = Math.Sqrt(Math.Max(0.0, rW * rW - centerDist * centerDist));
                    foreach (var sgn in new[] { 1.0, -1.0 })
                    {
                        var ix = footW.X + sgn * h * lineUx;
                        var iy = footW.Y + sgn * h * lineUy;
                        if (IsAngleOnWorldArc(Math.Atan2(iy - cW.Y, ix - cW.X), arcSpec))
                        {
                            var hit = new ImagePoint(ix, iy);
                            var zeroImg = converter.ImageFromWorld([hit, hit]);
                            AppendLineExtensionIfOutside(exts, zeroImg[1], lineItem.Geometry);
                            return (0.0, zeroImg, "圆弧到线最小距离（直线穿过弧段，间隙为 0）", exts);
                        }
                    }
                }
                var normAng = Math.Atan2(ny, nx);
                var cands = SampleWorldArcCandidates(arcSpec, [normAng, normAng + Math.PI]);
                ImagePoint bestRim = cands[0], bestFoot = ProjectPointToLine(cands[0], lineW[0], lineW[1], clampToSegment: false);
                var bestD = Distance(bestRim, bestFoot);
                for (var k = 1; k < cands.Count; k++)
                {
                    var f = ProjectPointToLine(cands[k], lineW[0], lineW[1], clampToSegment: false);
                    var d = Distance(cands[k], f);
                    if ((mode == "minimum" && d < bestD) || (mode == "maximum" && d > bestD))
                    {
                        bestD = d; bestRim = cands[k]; bestFoot = f;
                    }
                }
                var arcLineImg = converter.ImageFromWorld([bestRim, bestFoot]);
                AppendLineExtensionIfOutside(exts, arcLineImg[1], lineItem.Geometry);
                return (bestD, arcLineImg, mode == "minimum" ? "圆弧到线最小距离（约束弧段）" : "圆弧到线最大跨距（约束弧段）", exts);
            }

            if (mode == "minimum")
            {
                if (centerDist < rW)
                {
                    var lineUx = ldx / len;
                    var lineUy = ldy / len;
                    var chordHalf = Math.Sqrt(Math.Max(0.0, rW * rW - centerDist * centerDist));
                    var hitW = new ImagePoint(footW.X + chordHalf * lineUx, footW.Y + chordHalf * lineUy);
                    var zeroImg = converter.ImageFromWorld([hitW, hitW]);
                    AppendLineExtensionIfOutside(exts, zeroImg[1], lineItem.Geometry);
                    return (0.0, zeroImg, "圆到线最小距离（直线穿过圆，间隙为 0）", exts);
                }
                var val = centerDist - rW;
                var rimW = new ImagePoint(cW.X + nx * rW, cW.Y + ny * rW);
                var minImg = converter.ImageFromWorld([rimW, footW]);
                AppendLineExtensionIfOutside(exts, minImg[1], lineItem.Geometry);
                return (val, minImg, "圆到线最小距离（壁厚 / 最小间隙）", exts);
            }
            if (mode == "maximum")
            {
                var val = centerDist + rW;
                var rimW = new ImagePoint(cW.X - nx * rW, cW.Y - ny * rW);
                var maxImg = converter.ImageFromWorld([rimW, footW]);
                AppendLineExtensionIfOutside(exts, maxImg[1], lineItem.Geometry);
                return (val, maxImg, "圆到线最大跨距", exts);
            }
            var ctrImg = converter.ImageFromWorld([cW, footW]);
            AppendLineExtensionIfOutside(exts, ctrImg[1], lineItem.Geometry);
            return (centerDist, ctrImg, "圆心到线垂直距离", exts);
        }

        // Circle/Arc - Point: Center / Minimum / Maximum
        if ((aIsCirc && gb.Count == 1) || (bIsCirc && ga.Count == 1))
        {
            var circItem = aIsCirc ? a : b;
            var cW = aIsCirc ? ga[0] : gb[0];
            var ptW = aIsCirc ? gb[0] : ga[0];
            var rW = CircleWorldRadius(circItem, cW, converter);
            var arcSpec = BuildWorldArcSpec(circItem, cW, rW, converter);
            var d = Distance(cW, ptW);
            var ux = d > 1e-12 ? (ptW.X - cW.X) / d : 1.0;
            var uy = d > 1e-12 ? (ptW.Y - cW.Y) / d : 0.0;

            if (mode is "minimum" or "maximum" && !arcSpec.IsFullCircle)
            {
                // F-P1-16: Clamped arc-to-point min/max (only candidate angles strictly inside [StartAngle, EndAngle] + endpoints)
                var toPtAng = Math.Atan2(uy, ux);
                var cands = SampleWorldArcCandidates(arcSpec, [toPtAng, toPtAng + Math.PI]);
                var bestRim = (mode == "minimum" ? cands.MinBy(p => Distance(p, ptW)) : cands.MaxBy(p => Distance(p, ptW)))!;
                return (Distance(bestRim, ptW), converter.ImageFromWorld([bestRim, ptW]),
                    mode == "minimum" ? "圆弧到点最小距离（约束弧段）" : "圆弧到点最大距离（约束弧段）", exts);
            }

            if (mode == "minimum")
            {
                var rimW = new ImagePoint(cW.X + ux * rW, cW.Y + uy * rW);
                return (Math.Abs(d - rW), converter.ImageFromWorld([rimW, ptW]), d < rW ? "圆内点到圆周最小距离" : "圆到点最小距离", exts);
            }
            if (mode == "maximum")
            {
                var rimW = new ImagePoint(cW.X - ux * rW, cW.Y - uy * rW);
                return (d + rW, converter.ImageFromWorld([rimW, ptW]), "圆到点最大距离", exts);
            }
            return (d, [a.Geometry[0], b.Geometry[0]], "圆心到点距离", exts);
        }

        // Point-Point
        if (ga.Count == 1 && gb.Count == 1)
            return (Distance(ga[0], gb[0]), [a.Geometry[0], b.Geometry[0]], "两点欧氏距离", exts);

        // Line-Line (supports parallel exact overlap distance, non-parallel midpoint perpendicular, and segment min/max!)
        if (ga.Count == 2 && gb.Count == 2)
        {
            var dx = ga[1].X - ga[0].X; var dy = ga[1].Y - ga[0].Y;
            var dx2 = gb[1].X - gb[0].X; var dy2 = gb[1].Y - gb[0].Y;
            var len1 = Math.Sqrt(dx * dx + dy * dy);
            var len2 = Math.Sqrt(dx2 * dx2 + dy2 * dy2);
            if (len1 < 1e-12 || len2 < 1e-12) throw new InvalidOperationException("引用直线退化，无法计算线间距离。");

            if (mode == "minimum")
            {
                var (minD, p1, p2) = SegmentSegmentMinimum(ga[0], ga[1], gb[0], gb[1]);
                return (minD, converter.ImageFromWorld([p1, p2]), minD <= 1e-9 ? "两线最小距离（已相交）" : "两线最小距离", exts);
            }
            if (mode == "maximum")
            {
                var maxCandidates = new (ImagePoint P1, ImagePoint P2)[]
                {
                    (ga[0], ProjectPointToLine(ga[0], gb[0], gb[1], clampToSegment: false)),
                    (ga[1], ProjectPointToLine(ga[1], gb[0], gb[1], clampToSegment: false)),
                    (ProjectPointToLine(gb[0], ga[0], ga[1], clampToSegment: false), gb[0]),
                    (ProjectPointToLine(gb[1], ga[0], ga[1], clampToSegment: false), gb[1])
                };
                var bestMax = maxCandidates.MaxBy(c => Distance(c.P1, c.P2));
                var maxImg = converter.ImageFromWorld([bestMax.P1, bestMax.P2]);
                AppendLineExtensionIfOutside(exts, maxImg[0], a.Geometry);
                AppendLineExtensionIfOutside(exts, maxImg[1], b.Geometry);
                return (Distance(bestMax.P1, bestMax.P2), maxImg, "两线最大距离", exts);
            }

            var cosine = Math.Clamp(Math.Abs((dx * dx2 + dy * dy2) / (len1 * len2)), 0.0, 1.0);
            var ux = dx / len1; var uy = dy / len1;
            var tb0 = (gb[0].X - ga[0].X) * ux + (gb[0].Y - ga[0].Y) * uy;
            var tb1 = (gb[1].X - ga[0].X) * ux + (gb[1].Y - ga[0].Y) * uy;
            var ovLo = Math.Max(0, Math.Min(tb0, tb1));
            var ovHi = Math.Min(len1, Math.Max(tb0, tb1));
            if (cosine >= Math.Cos(0.5 * Math.PI / 180) && ovHi >= ovLo)
            {
                // Strictly parallel (< 0.5°) & longitudinally overlapping: draw centered in overlap
                var tAnchor = (ovLo + ovHi) * 0.5;
                var pOnA = new ImagePoint(ga[0].X + tAnchor * ux, ga[0].Y + tAnchor * uy);
                var pOnB = ProjectPointToLine(pOnA, gb[0], gb[1], clampToSegment: false);
                var parImg = converter.ImageFromWorld([pOnA, pOnB]);
                AppendLineExtensionIfOutside(exts, parImg[0], a.Geometry);
                AppendLineExtensionIfOutside(exts, parImg[1], b.Geometry);
                return (Distance(pOnA, pOnB), parImg, "平行线间垂直距离", exts);
            }
            // instrument layout spec continuous convention: project Line B midpoint perpendicularly onto infinite Line A
            var midB = Middle(gb);
            var footOnA = ProjectPointToLine(midB, ga[0], ga[1], clampToSegment: false);
            var angleDeg = Math.Acos(cosine) * 180.0 / Math.PI;
            var tiltImg = converter.ImageFromWorld([footOnA, midB]);
            AppendLineExtensionIfOutside(exts, tiltImg[0], a.Geometry);
            return (Distance(midB, footOnA), tiltImg, angleDeg < 0.5 ? "平行线间垂直距离" : $"两线中点垂距（夹角 {angleDeg:0.0}°）", exts);
        }

        // Point-Line
        var lineSrc = ga.Count == 2 ? a : b;
        var line = ga.Count == 2 ? ga : gb;
        var point = Middle(ga.Count == 2 ? gb : ga);
        var footPointLine = ProjectPointToLine(point, line[0], line[1], clampToSegment: false);
        var plImg = converter.ImageFromWorld([footPointLine, point]);
        AppendLineExtensionIfOutside(exts, plImg[0], lineSrc.Geometry);
        return (Distance(point, footPointLine), plImg, "点到线垂直距离", exts);
    }

    private static double Distance(ImagePoint a, ImagePoint b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    public void Dispose()
    {
        try { Schedule(() => { ClearModelCachesOnWorker(); return true; }).GetAwaiter().GetResult(); } catch { }
        _session.Dispose();
    }

    internal sealed class WorldConverter : IDisposable
    {
        private readonly CalibrationSettings _settings;
        private QMatrix? _affine;
        private QProjHomMat2d? _projective;
        private QTuple? _camera;
        private QTuple? _pose;
        public string Unit => _settings.Method == "none" ? "px" : _settings.Unit;
        public WorldConverter(CalibrationSettings settings)
        {
            _settings = settings;
            if (settings.Method == "none") return;
            if (string.IsNullOrWhiteSpace(settings.Unit) || settings.Unit == "px") throw new ArgumentException("有效标定必须注明世界坐标单位。");
            if (settings.Method == "affine")
            {
                if (settings.ImagePoints.Count < 3 || settings.ImagePoints.Count != settings.WorldPoints.Count) throw new ArgumentException("仿射标定至少需要三组不共线的图像/世界坐标；建议九点覆盖视场。");
                using var x = Numbers(settings.ImagePoints.Select(p => p.X).ToArray()); using var y = Numbers(settings.ImagePoints.Select(p => p.Y).ToArray());
                using var wx = Numbers(settings.WorldPoints.Select(p => p.X).ToArray()); using var wy = Numbers(settings.WorldPoints.Select(p => p.Y).ToArray());
                O.VectorToHomMat2d(x, y, wx, wy, out _affine);
            }
            else if (settings.Method == "projective")
            {
                if (settings.ProjectiveMatrix is null || settings.ProjectiveMatrix.Length != 9)
                    throw new ArgumentException("平面投影标定需要 9 个 3×3 单应矩阵元素（请通过自动标定板求解生成）。");
                using var elems = Numbers(settings.ProjectiveMatrix);
                O.GenProjHomMat2d(elems, out _projective);
            }
            else if (settings.Method == "camera")
            {
                if (settings.ImageWidth <= 0 || settings.ImageHeight <= 0 || settings.CameraParameters.Length == 0 || settings.WorldInCameraPose.Length != 12) throw new ArgumentException("相机标定需要型号、参数、图像尺寸和世界到相机的 3×4 变换矩阵（按行排列的 12 个数字）。");
                _camera = new QTuple(); _camera.Append(settings.CameraModel); foreach (var n in settings.CameraParameters) _camera.Append(n); _camera.Append((long)settings.ImageWidth); _camera.Append((long)settings.ImageHeight);
                using var matrix = Numbers(settings.WorldInCameraPose);
                O.HomMat3dToPose(matrix, out _pose);
            }
            else throw new ArgumentException("不支持的标定方法；请选择 none、affine、projective 或 camera。");
        }
        public void CheckImageSize(int width, int height)
        {
            if (_settings.Method != "none" && _settings.ImageWidth > 0 && _settings.ImageHeight > 0 && (width != _settings.ImageWidth || height != _settings.ImageHeight)) throw new InvalidDataException("当前图像尺寸与标定尺寸不一致，无法应用标定。");
        }
        public List<ImagePoint> Convert(List<ImagePoint> points)
        {
            if (points.Count == 0) return [];
            if (_settings.Method == "none") return points;
            if (_projective is not null)
            {
                using var r = Numbers(points.Select(p => p.Y).ToArray());
                using var c = Numbers(points.Select(p => p.X).ToArray());
                using var ones = Numbers(Enumerable.Repeat(1.0, points.Count).ToArray());
                O.ProjectiveTransPoint2d(_projective, r, c, ones, out var wy, out var wx, out var w);
                using (wy) using (wx) using (w)
                {
                    if (wy.Count != points.Count || wx.Count != points.Count || w.Count != points.Count) throw new InvalidDataException("投影标定返回的坐标数量不完整。");
                    var res = new List<ImagePoint>(points.Count);
                    for (var i = 0; i < points.Count; i++)
                    {
                        var denom = w.GetDouble(i);
                        if (!double.IsFinite(denom) || Math.Abs(denom) < 1e-12) throw new InvalidDataException("投影标定出现无穷远点。");
                        var xOut = wx.GetDouble(i) / denom; var yOut = wy.GetDouble(i) / denom;
                        if (!double.IsFinite(xOut) || !double.IsFinite(yOut)) throw new InvalidDataException("投影标定返回非有限世界坐标。");
                        res.Add(new ImagePoint(xOut, yOut));
                    }
                    return res;
                }
            }
            using var x = Numbers(points.Select(p => p.X).ToArray()); using var y = Numbers(points.Select(p => p.Y).ToArray());
            QTuple wx2, wy2;
            if (_affine is not null) O.AffineTransPoint2d(_affine, x, y, out wx2, out wy2);
            else O.ImagePointsToWorldPlane(y, x, _camera!, _pose!, _settings.PlaneZ, out wx2, out wy2);
            using (wx2) using (wy2)
            {
                if (wx2.Count != points.Count || wy2.Count != points.Count) throw new InvalidDataException("标定返回的坐标数量不完整。");
                var result = Enumerable.Range(0, wx2.Count).Select(i => new ImagePoint(wx2.GetDouble(i), wy2.GetDouble(i))).ToList();
                if (result.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))) throw new InvalidDataException("标定返回非有限世界坐标。");
                return result;
            }
        }
        public List<ImagePoint> ImageFromWorld(List<ImagePoint> points)
        {
            if (points.Count == 0) return [];
            if (_settings.Method == "none") return points;
            if (_projective is not null)
            {
                using var wy = Numbers(points.Select(p => p.Y).ToArray());
                using var wx = Numbers(points.Select(p => p.X).ToArray());
                using var ones = Numbers(Enumerable.Repeat(1.0, points.Count).ToArray());
                O.ProjHomMat2dInvert(_projective, out var inv);
                using (inv)
                {
                    O.ProjectiveTransPoint2d(inv, wy, wx, ones, out var rows, out var cols, out var w);
                    using (rows) using (cols) using (w)
                    {
                        var res = new List<ImagePoint>(points.Count);
                        for (var i = 0; i < points.Count; i++)
                        {
                            var denom = w.GetDouble(i);
                            if (!double.IsFinite(denom) || Math.Abs(denom) < 1e-12) throw new InvalidDataException("投影反投影出现无效点。");
                            res.Add(new ImagePoint(cols.GetDouble(i) / denom, rows.GetDouble(i) / denom));
                        }
                        return res;
                    }
                }
            }
            using var x = Numbers(points.Select(p => p.X).ToArray()); using var y = Numbers(points.Select(p => p.Y).ToArray());
            QTuple rows2, columns2;
            if (_affine is not null)
            {
                O.HomMat2dInvert(_affine, out var inverse);
                using (inverse) O.AffineTransPoint2d(inverse, x, y, out columns2, out rows2);
            }
            else
            {
                using var z = Numbers(points.Select(_ => _settings.PlaneZ).ToArray());
                O.Project3dPointPose(x, y, z, _pose!, _camera!, out rows2, out columns2);
            }
            using (rows2) using (columns2)
            {
                if (rows2.Count != points.Count || columns2.Count != points.Count) throw new InvalidDataException("世界坐标反投影数量不完整。");
                var result = Enumerable.Range(0, rows2.Count).Select(i => new ImagePoint(columns2.GetDouble(i), rows2.GetDouble(i))).ToList();
                if (result.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))) throw new InvalidDataException("世界坐标反投影返回无效点。");
                return result;
            }
        }
        public void Dispose() { _affine?.Dispose(); _projective?.Dispose(); _camera?.Dispose(); _pose?.Dispose(); }
    }
}
