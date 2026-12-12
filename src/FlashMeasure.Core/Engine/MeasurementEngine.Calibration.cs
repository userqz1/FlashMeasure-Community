using QiVision;
using O = QiVision.QOperatorSet;

namespace FlashMeasure.Core;

public sealed partial class MeasurementEngine
{
    /// <summary>Automatic planar calibration via QiVision FindChessboardCorners / FindCircleGrid + RefineProjHomMat2d.</summary>
    public Task<BoardCalibrationResult> SolveBoardCalibrationAsync(
        string imagePath, string pattern, int columns, int rows, double spacingMm, string unit = "mm") => Schedule(() =>
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            throw new FileNotFoundException("标定板图像文件不存在。", imagePath);
        if (pattern is not ("chessboard" or "circle-symmetric" or "circle-asymmetric"))
            throw new ArgumentException("标定板类型须为 chessboard、circle-symmetric 或 circle-asymmetric。");
        if (columns < 3 || rows < 3 || columns > 60 || rows > 60)
            throw new ArgumentException("标定板内角点/圆点列数与行数须为 3～60。");
        if (!double.IsFinite(spacingMm) || spacingMm <= 0 || spacingMm > 1000)
            throw new ArgumentException("标定板物理间距须为正数（单位 " + unit + "）。");
        if (string.IsNullOrWhiteSpace(unit) || unit == "px")
            throw new ArgumentException("自动标定世界单位不能为 px，请输入实际长度单位（如 mm）。");

        using var gray = ReadGrayImage(imagePath);
        O.GetImageSize(gray, out var imgW, out var imgH);
        int width = checked((int)imgW), height = checked((int)imgH);

        QTuple imgRows, imgCols, worldX, worldY, worldZ;
        if (pattern == "chessboard")
        {
            using var pre = new QTuple();
            O.FindChessboardCorners(gray, columns, rows, pre, out var rawR, out var rawC, out var found);
            if (!found || rawR.Count != columns * rows)
            {
                var detectedCount = rawR.Count;
                rawR.Dispose(); rawC.Dispose();
                throw new InvalidOperationException($"未完整识别 {columns}×{rows} 棋盘格内角点（实际检出 {detectedCount} 点）；请核对内角点行列数与光照对比度。");
            }
            // F-P2-01: Two-tier subpixel refinement fallback matching MultiPoseCameraCalibrator so a single blurry corner never aborts calibration
            try
            {
                O.RefineGridPointsSubPix(gray, rawR, rawC, 5, 30, 0.001, out imgRows, out imgCols);
                rawR.Dispose(); rawC.Dispose();
            }
            catch (QiVisionException)
            {
                try
                {
                    O.RefineGridPointsSubPix(gray, rawR, rawC, 7, 50, 0.01, out imgRows, out imgCols);
                    rawR.Dispose(); rawC.Dispose();
                }
                catch (QiVisionException)
                {
                    imgRows = rawR;
                    imgCols = rawC;
                }
            }
            O.GenChessboardObjectPoints(columns, rows, spacingMm, out worldX, out worldY, out worldZ);
        }
        else
        {
            var gridType = pattern == "circle-asymmetric" ? "asymmetric" : "symmetric";
            O.FindCircleGrid(gray, columns, rows, gridType, out imgRows, out imgCols, out var found);
            if (!found || imgRows.Count != columns * rows)
            {
                imgRows.Dispose(); imgCols.Dispose();
                throw new InvalidOperationException($"未完整识别 {columns}×{rows} {(gridType == "symmetric" ? "对称" : "非对称")}圆点阵；请核对圆点行列数与图像质量。");
            }
            O.GenCircleGridObjectPoints(columns, rows, spacingMm, gridType, out worldX, out worldY, out worldZ);
        }

        using (imgRows) using (imgCols) using (worldX) using (worldY) using (worldZ)
        {
            var count = imgRows.Count;
            if (count != worldX.Count || count < 4)
                throw new InvalidOperationException("提取的特征点数与标定板理论点数不匹配。");

            O.VectorToProjHomMat2d(imgRows, imgCols, worldY, worldX, out var initialH);
            using (initialH)
            {
                O.RefineProjHomMat2d(imgRows, imgCols, worldY, worldX, initialH, 60, out var refinedH, out _, out var rmsWorld);
                using (refinedH)
                {
                    O.GetProjHomMat2dElements(refinedH, out var elems);
                    double[] matrix = new double[9];
                    using (elems)
                    {
                        if (elems.Count != 9) throw new InvalidDataException("SDK 返回的单应矩阵元素数量不为 9。");
                        for (var i = 0; i < 9; i++) matrix[i] = elems.GetDouble(i);
                    }

                    // Compute exact image-space reprojection RMS (px) by back-projecting world points via inverse homography
                    double sumSqPx = 0, sumSqWorld = 0;
                    using var ones = Numbers(Enumerable.Repeat(1.0, count).ToArray());
                    O.ProjectiveTransPoint2d(refinedH, imgRows, imgCols, ones, out var fwY, out var fwX, out var fwW);
                    using (fwY) using (fwX) using (fwW)
                    {
                        for (var i = 0; i < count; i++)
                        {
                            var dw = fwW.GetDouble(i);
                            var pxW = fwX.GetDouble(i) / dw - worldX.GetDouble(i);
                            var pyW = fwY.GetDouble(i) / dw - worldY.GetDouble(i);
                            sumSqWorld += pxW * pxW + pyW * pyW;
                        }
                    }
                    O.ProjHomMat2dInvert(refinedH, out var invH);
                    using (invH)
                    {
                        O.ProjectiveTransPoint2d(invH, worldY, worldX, ones, out var repR, out var repC, out var repW);
                        using (repR) using (repC) using (repW)
                        {
                            for (var i = 0; i < count; i++)
                            {
                                var dw = repW.GetDouble(i);
                                var dx = repC.GetDouble(i) / dw - imgCols.GetDouble(i);
                                var dy = repR.GetDouble(i) / dw - imgRows.GetDouble(i);
                                sumSqPx += dx * dx + dy * dy;
                            }
                        }
                    }

                    var rmsPx = Math.Sqrt(sumSqPx / count);
                    var rmsMm = double.IsFinite(rmsWorld) ? rmsWorld : Math.Sqrt(sumSqWorld / count);
                    var detected = new List<ImagePoint>(count);
                    var worlds = new List<ImagePoint>(count);
                    for (var i = 0; i < count; i++)
                    {
                        detected.Add(new ImagePoint(imgCols.GetDouble(i), imgRows.GetDouble(i)));
                        worlds.Add(new ImagePoint(worldX.GetDouble(i), worldY.GetDouble(i)));
                    }

                    var patLabel = pattern == "chessboard" ? "棋盘格" : pattern == "circle-asymmetric" ? "非对称圆点阵" : "对称圆点阵";
                    var settings = new CalibrationSettings
                    {
                        Method = "projective",
                        LensType = "telecentric",
                        Unit = unit.Trim(),
                        Description = $"远心平面单应标定（{patLabel} {columns}×{rows}, 间距 {spacingMm:0.###} {unit} · 重投影 RMS {rmsPx:0.####} px / {rmsMm:0.#####} {unit}）",
                        ImageWidth = width,
                        ImageHeight = height,
                        ProjectiveMatrix = matrix,
                        BoardPattern = pattern,
                        BoardColumns = columns,
                        BoardRows = rows,
                        BoardSpacingMm = spacingMm,
                        ReprojectionRmsPx = rmsPx,
                        ReprojectionRmsWorld = rmsMm,
                        ImagePoints = detected,
                        WorldPoints = worlds
                    };
                    return new BoardCalibrationResult(settings, detected, rmsPx, rmsMm, count);
                }
            }
        }
    });

    /// <summary>Multi-pose intrinsic + Brown radial/tangential distortion calibration for standard / wide-FOV lenses.</summary>
    public Task<MultiPoseCalibrationResult> SolveMultiPoseCameraCalibrationAsync(
        IReadOnlyList<string> imagePaths,
        int referencePoseIndex,
        string pattern,
        int columns,
        int rows,
        double spacingMm,
        string unit = "mm") => Schedule(() =>
        MultiPoseCameraCalibrator.SolveNative(imagePaths, referencePoseIndex, pattern, columns, rows, spacingMm, unit));
}
