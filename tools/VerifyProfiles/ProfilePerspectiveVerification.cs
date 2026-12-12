using System.Text.Json;
using FlashMeasure.Core;
using QiVision;
using O = QiVision.QOperatorSet;

internal static class ProfilePerspectiveVerification
{
    public static async Task RunAsync(string root)
    {
        var output=Path.Combine(root,"artifacts","validation","profiles");Directory.CreateDirectory(output);
        var image=Path.Combine(root,"samples","local-fixtures","plate-ref","reference.png");
        using var engine=new MeasurementEngine();
        var info=await engine.ReadImageAsync(image);
        var angle=Math.PI/6;var cosine=Math.Cos(angle);var sine=Math.Sin(angle);
        // This deliberate tilted plane and Brown distortion expose the midpoint
        // regression; these are test parameters, not a calibration of this part.
        var calibration=new CalibrationSettings
        {
            Method="camera",Unit="mm",ImageWidth=info.Width,ImageHeight=info.Height,
            CameraModel="area_scan_brown",CameraParameters=[900,950,640,512,.08,-.02,.001,-.001,0],
            WorldInCameraPose=[cosine,0,sine,0,0,1,0,0,-sine,0,cosine,1000]
        };
        MeasurementItem Profile(MeasurementKind kind)=>new()
        {
            Kind=kind,Name=kind.ToString(),Roi=new(){X1=278,Y1=565,X2=278,Y2=630,SearchWidth=70},
            SampleCount=24,MinimumSamples=12,SelectionMode="first",ProfileSigma=1,EdgeThreshold=20,EvaluateTolerance=false
        };
        var program=new MeasurementProgram{Name="真实圆孔板透视中心线回归",ReferenceImagePath=image,Calibration=calibration,
            Items=[Profile(MeasurementKind.EdgeWidth),Profile(MeasurementKind.CenterLine)]};
        var result=await engine.RunAsync(program,image);
        File.WriteAllText(Path.Combine(output,"perspective-result.json"),JsonSerializer.Serialize(result,ProgramStorage.JsonOptions));
        Require(result.Verdict=="OK",$"透视路线应完成测量：{string.Join("；",result.Items.Select(i=>i.Message))}");
        var width=result.Items[0];var line=result.Items[1];
        Require(line.IsReference&&line.Value==null&&line.SampleGeometry.Count==24&&line.EdgePoints.Count==24,
            "透视中心线应保留24组成对边缘和24个世界中点的反投影。");
        Require(line.DisplayContour.Count==33,"透视/畸变中心线须有33点反投影显示轮廓。");

        using var camera=new QTuple();camera.Append(calibration.CameraModel);
        foreach(var value in calibration.CameraParameters)camera.Append(value);
        camera.Append((long)info.Width);camera.Append((long)info.Height);
        using var matrix=Numbers(calibration.WorldInCameraPose);O.HomMat3dToPose(matrix,out var pose);
        using(pose)
        {
            List<ImagePoint> ToWorld(List<ImagePoint> pixels)
            {
                using var rows=Numbers(pixels.Select(p=>p.Y).ToArray());using var columns=Numbers(pixels.Select(p=>p.X).ToArray());
                O.ImagePointsToWorldPlane(rows,columns,camera,pose,0,out var x,out var y);
                using(x)using(y)return Enumerable.Range(0,x.Count).Select(i=>new ImagePoint(x.GetDouble(i),y.GetDouble(i))).ToList();
            }
            List<ImagePoint> ToImage(List<ImagePoint> world)
            {
                using var x=Numbers(world.Select(p=>p.X).ToArray());using var y=Numbers(world.Select(p=>p.Y).ToArray());using var z=Numbers(world.Select(_=>0d).ToArray());
                O.Project3dPointPose(x,y,z,pose,camera,out var rows,out var columns);
                using(rows)using(columns)return Enumerable.Range(0,rows.Count).Select(i=>new ImagePoint(columns.GetDouble(i),rows.GetDouble(i))).ToList();
            }
            var actualWorldPairs=line.SampleGeometry.Select(ToWorld).ToList();
            var expectedCenters=actualWorldPairs.Select(p=>new ImagePoint((p[0].X+p[1].X)/2,(p[0].Y+p[1].Y)/2)).ToList();
            var oldPixelCenters=line.SampleGeometry.Select(p=>new ImagePoint((p[0].X+p[1].X)/2,(p[0].Y+p[1].Y)/2)).ToList();
            var oldWorldCenters=ToWorld(oldPixelCenters);
            var oldMidpointError=expectedCenters.Zip(oldWorldCenters,Distance).Max();
            Require(oldMidpointError>.1,"透视测试必须显著区分世界端点中点和像素中点的标定结果。");
            var centerError=expectedCenters.Zip(ToWorld(line.EdgePoints),Distance).Max();
            Require(centerError<1e-6,"图上中点须反投影自两个实际世界边缘端点的中点。");
            var expectedWidths=actualWorldPairs.Select(p=>Distance(p[0],p[1])).ToList();
            var widthError=expectedWidths.Zip(width.Samples,(a,b)=>Math.Abs(a-b)).Max();
            Require(widthError<1e-7&&Math.Abs(width.Value!.Value-expectedWidths.Average())<1e-7,
                "透视宽度须由同一实际边缘对的世界端点距离平均得到。");
            using var rr=Numbers(expectedCenters.Select(p=>p.Y).ToArray());using var cc=Numbers(expectedCenters.Select(p=>p.X).ToArray());
            O.GenContourPolygonXld(out var contour,rr,cc);
            using(contour)
            {
                O.FitLineContourXld(contour,out var rb,out var cb,out var re,out var ce,out _,out _,out _);
                var expectedLine=new List<ImagePoint>{new(cb,rb),new(ce,re)};
                var lineError=expectedLine.Zip(ToWorld(line.Geometry),Distance).Max();
                Require(lineError<1e-6,"中心线应拟合同一实际边缘对的世界中点。");
                var expectedContour=ToImage(Enumerable.Range(0,33).Select(i=>new ImagePoint(cb+(ce-cb)*i/32,rb+(re-rb)*i/32)).ToList());
                var contourError=expectedContour.Zip(line.DisplayContour,Distance).Max();
                Require(contourError<1e-7,"33点显示轮廓须逐点反投影世界拟合线。");
                var sag=expectedContour.Select(p=>LineDistance(p,expectedContour[0],expectedContour[^1])).Max();
                Require(sag>1e-5,"畸变测试应实际产生不能仅用两端点表示的显示曲线。");
                var receipt=new
                {
                    Input=image,CameraModel=calibration.CameraModel,TiltDegrees=30,calibration.CameraParameters,
                    calibration.WorldInCameraPose,ValidCalipers=line.Samples.Count,WorldWidth=width.Value,
                    OldPixelMidpointWorldErrorMax=oldMidpointError,WorldMidpointReprojectionErrorMax=centerError,
                    WorldWidthErrorMax=widthError,WorldLineFitErrorMax=lineError,DisplayContourPoints=line.DisplayContour.Count,
                    DisplayContourErrorMax=contourError,DistortedContourSagPixels=sag,NativeSdkModified=false,
                    Scope="真实圆孔板边缘；人为透视/畸变相机参数仅核验世界几何与显示路线，不代表实物标定或精度。"
                };
                File.WriteAllText(Path.Combine(output,"perspective-receipt.json"),JsonSerializer.Serialize(receipt,ProgramStorage.JsonOptions));
                Console.WriteLine(JsonSerializer.Serialize(receipt,ProgramStorage.JsonOptions));
            }
        }
        Console.WriteLine("PROFILES_PERSPECTIVE_OK");
    }

    private static QTuple Numbers(params double[] values){var tuple=new QTuple();tuple.Assign(values);return tuple;}
    private static double Distance(ImagePoint a,ImagePoint b)=>Math.Sqrt((a.X-b.X)*(a.X-b.X)+(a.Y-b.Y)*(a.Y-b.Y));
    private static double LineDistance(ImagePoint p,ImagePoint a,ImagePoint b)=>Math.Abs((b.X-a.X)*(p.Y-a.Y)-(b.Y-a.Y)*(p.X-a.X))/Distance(a,b);
    private static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
}
