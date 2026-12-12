using QiVision;
using O = QiVision.QOperatorSet;
using static FlashMeasure.Core.QiVisionSession;

namespace FlashMeasure.Core;

public sealed record PoseObservationSummary(
    string ImagePath,
    int PointCount,
    double ReprojectionRmsPx,
    bool IsReferencePlane);

public sealed record MultiPoseCalibrationResult(
    CalibrationSettings Settings,
    List<PoseObservationSummary> Poses,
    double GlobalRmsPx,
    double ReferencePlaneRmsWorld,
    int ReferencePointCount,
    List<ImagePoint> ReferenceDetectedPoints);

/// <summary>
/// Dedicated multi-pose camera intrinsic &amp; Brown radial/tangential distortion calibrator
/// for standard / wide-FOV lenses (native CreateCalibData + CalibrateCameras + VectorToPose).
/// </summary>
public static class MultiPoseCameraCalibrator
{
    internal static MultiPoseCalibrationResult SolveNative(
        IReadOnlyList<string> imagePaths,
        int referencePoseIndex,
        string pattern,
        int columns,
        int rows,
        double spacingMm,
        string unit)
    {
        if (imagePaths is null || imagePaths.Count < 3)
            throw new ArgumentException("多姿态镜头畸变标定至少需要 3 张不同倾角/位置的标定板图像（推荐 5～12 张）。");
        if (pattern is not ("chessboard" or "circle-symmetric" or "circle-asymmetric"))
            throw new ArgumentException("标定板类型须为 chessboard、circle-symmetric 或 circle-asymmetric。");
        if (columns < 3 || rows < 3 || columns > 60 || rows > 60)
            throw new ArgumentException("标定板列数与行数须为 3～60。");
        if (!double.IsFinite(spacingMm) || spacingMm <= 0 || spacingMm > 1000)
            throw new ArgumentException($"标定板物理间距须为正数（单位 {unit}）。");
        if (string.IsNullOrWhiteSpace(unit) || unit == "px")
            throw new ArgumentException("标定世界单位不能为 px，请输入实际物理单位（如 mm）。");

        var refIdx = Math.Clamp(referencePoseIndex, 0, imagePaths.Count - 1);
        var expectedCount = columns * rows;

        // Generate 3D board object points (Z = 0 plane)
        QTuple worldX, worldY, worldZ;
        if (pattern == "chessboard")
            O.GenChessboardObjectPoints(columns, rows, spacingMm, out worldX, out worldY, out worldZ);
        else
            O.GenCircleGridObjectPoints(columns, rows, spacingMm, pattern == "circle-asymmetric" ? "asymmetric" : "symmetric", out worldX, out worldY, out worldZ);

        using (worldX) using (worldY) using (worldZ)
        {
            if (worldX.Count != expectedCount)
                throw new InvalidOperationException("标定板理论点数与行列数不一致。");

            int width = 0, height = 0;
            var obsRowsList = new List<double[]>(imagePaths.Count);
            var obsColsList = new List<double[]>(imagePaths.Count);
            var fullPaths = new List<string>(imagePaths.Count);

            for (var pi = 0; pi < imagePaths.Count; pi++)
            {
                var p = imagePaths[pi];
                if (string.IsNullOrWhiteSpace(p) || !File.Exists(p))
                    throw new FileNotFoundException($"第 {pi + 1} 张标定板图像不存在。", p);
                var full = Path.GetFullPath(p);
                fullPaths.Add(full);

                using var gray = ReadGrayImage(full);
                O.GetImageSize(gray, out var imgW, out var imgH);
                int w = checked((int)imgW), h = checked((int)imgH);
                if (pi == 0) { width = w; height = h; }
                else if (w != width || h != height)
                    throw new InvalidOperationException($"第 {pi + 1} 张图像尺寸 ({w}×{h}) 与首张 ({width}×{height}) 不一致。");

                QTuple rT, cT;
                if (pattern == "chessboard")
                {
                    using var pre = new QTuple();
                    O.FindChessboardCorners(gray, columns, rows, pre, out var rawR, out var rawC, out var found);
                    if (!found || rawR.Count != expectedCount)
                    {
                        var cnt = rawR.Count;
                        rawR.Dispose(); rawC.Dispose();
                        throw new InvalidOperationException($"第 {pi + 1} 张图（{Path.GetFileName(full)}）未完整检出 {columns}×{rows} 棋盘格角点（实检 {cnt}）。");
                    }
                    try
                    {
                        O.RefineGridPointsSubPix(gray, rawR, rawC, 7, 50, 0.01, out rT, out cT);
                        rawR.Dispose(); rawC.Dispose();
                    }
                    catch (QiVisionException)
                    {
                        rT = rawR;
                        cT = rawC;
                    }
                }
                else
                {
                    var gridType = pattern == "circle-asymmetric" ? "asymmetric" : "symmetric";
                    O.FindCircleGrid(gray, columns, rows, gridType, out rT, out cT, out var found);
                    if (!found || rT.Count != expectedCount)
                    {
                        rT.Dispose(); cT.Dispose();
                        throw new InvalidOperationException($"第 {pi + 1} 张图（{Path.GetFileName(full)}）未完整检出 {columns}×{rows} 圆点阵。");
                    }
                }

                using (rT) using (cT)
                {
                    var rArr = new double[expectedCount];
                    var cArr = new double[expectedCount];
                    for (var i = 0; i < expectedCount; i++)
                    {
                        rArr[i] = rT.GetDouble(i);
                        cArr[i] = cT.GetDouble(i);
                    }
                    obsRowsList.Add(rArr);
                    obsColsList.Add(cArr);
                }
            }

            // Build initial Brown camera model estimate [area_scan_brown, fx, fy, cx, cy, k1, k2, k3, p1, p2, w, h]
            var initF = Math.Max(width, height) * 1.25;
            using var initCam = new QTuple();
            initCam.Append("area_scan_brown");
            initCam.Append(initF); initCam.Append(initF);
            initCam.Append(width * 0.5); initCam.Append(height * 0.5);
            initCam.Append(0.0); initCam.Append(0.0); initCam.Append(0.0); initCam.Append(0.0); initCam.Append(0.0);
            initCam.Append((long)width); initCam.Append((long)height);

            // Non-interleaved 3D board point descriptor [x0..xn, y0..yn, z0..zn]
            using var objDesc = new QTuple();
            for (var i = 0; i < expectedCount; i++) objDesc.Append(worldX.GetDouble(i));
            for (var i = 0; i < expectedCount; i++) objDesc.Append(worldY.GetDouble(i));
            for (var i = 0; i < expectedCount; i++) objDesc.Append(worldZ.GetDouble(i));

            O.CreateCalibData("calibration_object", 1L, 1L, out var calibData);
            using (calibData)
            {
                using var camIdx = Integers(0L);
                O.SetCalibDataCamParam(calibData, 0L, initCam);
                // Constrain 6th-order radial term k3 = 0 by default to prevent severe polynomial blowup near FOV corners
                using (var exclK3 = Strings("k3"))
                    O.SetCalibData(calibData, "camera", camIdx, "excluded_settings", exclK3);
                O.SetCalibDataCalibObject(calibData, 0L, objDesc);

                using var ptIndices = Integers(Enumerable.Range(0, expectedCount).Select(i => (long)i).ToArray());
                for (var pi = 0; pi < obsRowsList.Count; pi++)
                {
                    using var rT = Numbers(obsRowsList[pi]);
                    using var cT = Numbers(obsColsList[pi]);
                    O.VectorToPose(worldX, worldY, worldZ, rT, cT, initCam, "iterative", out var initPose);
                    using (initPose)
                        O.SetCalibDataObservPoints(calibData, 0L, 0L, pi, rT, cT, ptIndices, initPose);
                }

                O.CalibrateCameras(calibData, out var globalRmsPx);

                O.GetCalibData(calibData, "camera", camIdx, "params", out var solvedCam);
                using (solvedCam)
                {
                    if (solvedCam.Count != 12)
                        throw new InvalidDataException($"底层标定返回的内参长度异常：{solvedCam.Count}（预期 12）。");

                    var camParams = new double[9];
                    for (var i = 0; i < 9; i++) camParams[i] = solvedCam.GetDouble(i + 1);

                    // Compute refined pose & per-pose reprojection RMS across every pose
                    var poseSummaries = new List<PoseObservationSummary>(obsRowsList.Count);
                    double[] refPoseHom = new double[12];
                    double refWorldRms = 0;

                    for (var pi = 0; pi < obsRowsList.Count; pi++)
                    {
                        using var rT = Numbers(obsRowsList[pi]);
                        using var cT = Numbers(obsColsList[pi]);
                        O.VectorToPose(worldX, worldY, worldZ, rT, cT, solvedCam, "iterative", out var solvedPose);
                        using (solvedPose)
                        {
                            O.Project3dPointPose(worldX, worldY, worldZ, solvedPose, solvedCam, out var projR, out var projC);
                            double sumSq = 0;
                            using (projR) using (projC)
                            {
                                for (var i = 0; i < expectedCount; i++)
                                {
                                    var dr = projR.GetDouble(i) - obsRowsList[pi][i];
                                    var dc = projC.GetDouble(i) - obsColsList[pi][i];
                                    sumSq += dr * dr + dc * dc;
                                }
                            }
                            var poseRms = Math.Sqrt(sumSq / expectedCount);
                            poseSummaries.Add(new PoseObservationSummary(fullPaths[pi], expectedCount, poseRms, pi == refIdx));

                            if (pi == refIdx)
                            {
                                O.PoseToHomMat3d(solvedPose, out var hom3d);
                                using (hom3d)
                                {
                                    if (hom3d.Count != 12) throw new InvalidDataException("外参 3×4 矩阵长度不为 12。");
                                    for (var k = 0; k < 12; k++) refPoseHom[k] = hom3d.GetDouble(k);
                                }
                                O.ImagePointsToWorldPlane(rT, cT, solvedCam, solvedPose, 0.0, out var outWx, out var outWy);
                                double sumSqW = 0;
                                using (outWx) using (outWy)
                                {
                                    for (var i = 0; i < expectedCount; i++)
                                    {
                                        var dx = outWx.GetDouble(i) - worldX.GetDouble(i);
                                        var dy = outWy.GetDouble(i) - worldY.GetDouble(i);
                                        sumSqW += dx * dx + dy * dy;
                                    }
                                }
                                refWorldRms = Math.Sqrt(sumSqW / expectedCount);
                            }
                        }
                    }

                    var refDetected = new List<ImagePoint>(expectedCount);
                    var refWorlds = new List<ImagePoint>(expectedCount);
                    for (var i = 0; i < expectedCount; i++)
                    {
                        refDetected.Add(new ImagePoint(obsColsList[refIdx][i], obsRowsList[refIdx][i]));
                        refWorlds.Add(new ImagePoint(worldX.GetDouble(i), worldY.GetDouble(i)));
                    }

                    var patLabel = pattern == "chessboard" ? "棋盘格" : pattern == "circle-asymmetric" ? "非对称圆点阵" : "对称圆点阵";
                    var settings = new CalibrationSettings
                    {
                        Method = "camera",
                        LensType = "standard",
                        Unit = unit.Trim(),
                        Description = $"多姿态大视野畸变标定（{imagePaths.Count} 姿态 {patLabel} {columns}×{rows}, 间距 {spacingMm:0.###} {unit} · 重投影 RMS {globalRmsPx:0.####} px / {refWorldRms:0.#####} {unit}, k1={camParams[4]:0.####}）",
                        CameraModel = "area_scan_brown",
                        ImageWidth = width,
                        ImageHeight = height,
                        CameraParameters = camParams,
                        WorldInCameraPose = refPoseHom,
                        PlaneZ = 0.0,
                        BoardPattern = pattern,
                        BoardColumns = columns,
                        BoardRows = rows,
                        BoardSpacingMm = spacingMm,
                        MultiPoseCount = imagePaths.Count,
                        ReprojectionRmsPx = globalRmsPx,
                        ReprojectionRmsWorld = refWorldRms,
                        ImagePoints = refDetected,
                        WorldPoints = refWorlds
                    };

                    return new MultiPoseCalibrationResult(settings, poseSummaries, globalRmsPx, refWorldRms, expectedCount, refDetected);
                }
            }
        }
    }
}
