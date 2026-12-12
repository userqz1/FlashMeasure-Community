using QiVision;
using O = QiVision.QOperatorSet;

namespace FlashMeasure.Core;

public sealed partial class MeasurementEngine
{
    // Roi is the sampling path, not a pre-detected object edge. Width calipers
    // cross that path normally; pitch scans in the path direction.
    private static bool TryMeasureProfiles(QImage image, MeasurementItem item, ItemResult result,
        Func<double,double,ImagePoint> transform, WorldConverter converter, int width, int height)
    {
        if(item.Kind is not (MeasurementKind.EdgeWidth or MeasurementKind.CenterLine or MeasurementKind.LinearPitch or MeasurementKind.CircularPitch))return false;
        if(!double.IsFinite(item.Roi.SearchWidth)||item.Roi.SearchWidth<2||item.Roi.SearchWidth>200)
            throw new ArgumentException("轮廓搜索半宽须为2～200 px。");
        if(!double.IsFinite(item.ProfileSigma)||item.ProfileSigma<.5||item.ProfileSigma>10)
            throw new ArgumentException("轮廓平滑Sigma须为0.5～10。");
        if(!double.IsFinite(item.EdgeThreshold)||item.EdgeThreshold<=0)
            throw new ArgumentException("边缘阈值须大于0。");
        if(item.EdgeTransition is not ("all" or "positive" or "negative"))
            throw new ArgumentException("边缘极性须为任意、暗到明或明到暗。");
        if(item.Kind==MeasurementKind.CircularPitch)
        {
            MeasureCircularPitch(image,item,result,transform,converter,width,height);
            return true;
        }
        var a=transform(item.Roi.X1,item.Roi.Y1);var b=transform(item.Roi.X2,item.Roi.Y2);
        var length=Distance(a,b);
        if(!double.IsFinite(length)||length<8)throw new ArgumentException("轮廓扫描路径至少长8 px。");
        var tx=(b.X-a.X)/length;var ty=(b.Y-a.Y)/length;
        if(item.Kind==MeasurementKind.LinearPitch)
        {
            MeasureLinearPitch(image,item,result,converter,a,b,tx,ty,width,height);
            return true;
        }
        if(item.SampleCount<2||item.SampleCount>256||item.MinimumSamples<2||item.MinimumSamples>item.SampleCount)
            throw new ArgumentException("卡尺数须为2～256，有效卡尺下限须为2至卡尺数。");
        if(item.SelectionMode is not ("first" or "last" or "strongest"))
            throw new ArgumentException("成对边缘选择须为first、last或strongest。");
        var masks=BuildTransformedMasks(item,transform);
        var nx=-ty;var ny=tx;var halfAverage=2d;
        var pairs=new List<(ImagePoint First,ImagePoint Second,ImagePoint WorldMiddle,double Width)>();
        var activeCalipers=0;
        for(var i=0;i<item.SampleCount;i++)
        {
            var phase=item.SampleCount==1?.5:(double)i/(item.SampleCount-1);
            var center=new ImagePoint(a.X+(b.X-a.X)*phase,a.Y+(b.Y-a.Y)*phase);
            // F-P2-08: Exclude masked centers, out-of-bounds calipers, and calipers whose detected pairs all fell inside masks from coverage denominator
            if(IsPointMasked(center,masks))continue;
            if(!ProfileRectangleFits(center,nx,ny,item.Roi.SearchWidth,halfAverage,width,height))continue;
            var phi=Math.Atan2(-ny,nx);
            O.GenMeasureRectangle2(center.Y,center.X,phi,item.Roi.SearchWidth,halfAverage,width,height,"bilinear",out var handle);
            using(handle)
            {
                O.MeasurePairs(image,handle,item.ProfileSigma,item.EdgeThreshold,item.EdgeTransition,"all",
                    out var r1,out var c1,out var amp1,out var r2,out var c2,out var amp2,out var intra,out var inter);
                using(r1)using(c1)using(amp1)using(r2)using(c2)using(amp2)using(intra)using(inter)
                {
                    if(r1.Count!=c1.Count||r1.Count!=r2.Count||r1.Count!=c2.Count||r1.Count!=amp1.Count||r1.Count!=amp2.Count)
                        throw new InvalidDataException("SDK成对边缘输出数量不一致。");
                    var candidates=new List<(ImagePoint First,ImagePoint Second,double Position,double Strength)>();
                    var hadMaskedPair=false;
                    for(var j=0;j<r1.Count;j++)
                    {
                        var first=new ImagePoint(c1.GetDouble(j),r1.GetDouble(j));
                        var second=new ImagePoint(c2.GetDouble(j),r2.GetDouble(j));
                        var position=((first.X+second.X)/2-center.X)*nx+((first.Y+second.Y)/2-center.Y)*ny;
                        var strength=Math.Abs(amp1.GetDouble(j))+Math.Abs(amp2.GetDouble(j));
                        if(!FinitePoint(first)||!FinitePoint(second)||!double.IsFinite(strength)||Distance(first,second)<.25)continue;
                        if(IsPointMasked(first,masks)||IsPointMasked(second,masks)){hadMaskedPair=true;continue;}
                        candidates.Add((first,second,position,strength));
                    }
                    if(candidates.Count==0)
                    {
                        if(!hadMaskedPair) activeCalipers++;
                        continue;
                    }
                    activeCalipers++;
                    var ordered=candidates.OrderBy(p=>p.Position).ToArray();
                    var pair=item.SelectionMode=="last"?ordered[^1]:item.SelectionMode=="strongest"?
                        ordered.OrderByDescending(p=>p.Strength).ThenBy(p=>p.Position).First():ordered[0];
                    // Convert both actual edge positions. A single pixels-to-mm factor
                    // is invalid for anisotropic affine maps or calibrated cameras.
                    var world=converter.Convert([pair.First,pair.Second]);var measured=Distance(world[0],world[1]);
                    if(!double.IsFinite(measured)||measured<=0)continue;
                    pairs.Add((pair.First,pair.Second,new((world[0].X+world[1].X)/2,(world[0].Y+world[1].Y)/2),measured));
                }
            }
        }
        var denom=Math.Max(1,activeCalipers);
        var required=Math.Max(item.MinimumSamples,(int)Math.Ceiling(denom*.5));
        if(pairs.Count<required)throw new InvalidOperationException($"有效成对边缘不足：{pairs.Count}/{denom}（有效未屏蔽卡尺），至少需要{required}个有效卡尺。请检查搜索范围、极性和阈值。");
        result.Samples=pairs.Select(p=>p.Width).ToList();
        result.SampleGeometry=pairs.Select(p=>new List<ImagePoint>{p.First,p.Second}).ToList();
        var mean=result.Samples.Average();
        result.Unit=converter.Unit;
        if(item.Kind==MeasurementKind.CenterLine)
        {
            // Perspective and lens distortion do not preserve image midpoints.
            // Construct the center in the measurement plane from both real edges.
            var worldCenters=pairs.Select(p=>p.WorldMiddle).ToList();
            using var rr=Numbers(worldCenters.Select(p=>p.Y).ToArray());using var cc=Numbers(worldCenters.Select(p=>p.X).ToArray());
            O.GenContourPolygonXld(out var contour,rr,cc);
            using(contour)
            {
                O.FitLineContourXld(contour,out var rb,out var cb,out var re,out var ce,out _,out _,out _);
                if(!double.IsFinite(rb)||!double.IsFinite(cb)||!double.IsFinite(re)||!double.IsFinite(ce)||Distance(new(cb,rb),new(ce,re))<1e-9)
                    throw new InvalidOperationException("真实成对边缘中点不能构成有效中心线。");
                result.Geometry=converter.ImageFromWorld([new(cb,rb),new(ce,re)]);
                result.DisplayContour=converter.ImageFromWorld(Enumerable.Range(0,33).Select(i=>new ImagePoint(
                    cb+(ce-cb)*i/32,rb+(re-rb)*i/32)).ToList());
            }
            result.Value=null;result.IsReference=true;result.EdgePoints=converter.ImageFromWorld(worldCenters);
            result.EvaluationMethod=$"成对边缘中点拟合直线（{pairs.Count}/{item.SampleCount} 有效卡尺，FitLineContourXld）";
            result.Message=$"中心线由{pairs.Count}/{item.SampleCount}个真实边缘对中点拟合；宽度样本均值{mean:0.######} {converter.Unit}。";
        }
        else
        {
            var widthMode = item.ValueMode is "maximum" or "minimum" ? item.ValueMode : "average";
            var chosen = widthMode switch
            {
                "maximum" => pairs.OrderByDescending(p => p.Width).First(),
                "minimum" => pairs.OrderBy(p => p.Width).First(),
                _ => pairs.OrderBy(p => Math.Abs(p.Width - mean)).First()
            };
            result.Value = widthMode switch
            {
                "maximum" => chosen.Width,
                "minimum" => chosen.Width,
                _ => mean
            };
            result.IsReference = false;
            result.Geometry = [chosen.First, chosen.Second];
            result.EdgePoints = pairs.SelectMany(p => new[] { p.First, p.Second }).ToList();
            var modeLabel = widthMode switch { "maximum" => "最大宽度", "minimum" => "最小宽度", _ => "平均宽度" };
            result.EvaluationMethod = $"成对边缘卡尺扫描（MeasurePairs，{pairs.Count}/{item.SampleCount} 有效卡尺，σ={item.ProfileSigma:0.##}，选择 {item.SelectionMode}" + (item.EvaluateEachSample ? "，逐段公差判定" : "") + "）";
            result.Message = $"{modeLabel}：有效卡尺{pairs.Count}/{item.SampleCount}，样本范围{result.Samples.Min():0.######}～{result.Samples.Max():0.######} {converter.Unit}。";
        }
        return true;
    }

    private static bool FinitePoint(ImagePoint p)=>double.IsFinite(p.X)&&double.IsFinite(p.Y);
    private static bool ProfileRectangleFits(ImagePoint center,double ux,double uy,double halfLength,double halfWidth,int width,int height)
    {
        var xExtent=Math.Abs(ux)*halfLength+Math.Abs(uy)*halfWidth;
        var yExtent=Math.Abs(uy)*halfLength+Math.Abs(ux)*halfWidth;
        return center.X-xExtent>=1&&center.Y-yExtent>=1&&center.X+xExtent<width-1&&center.Y+yExtent<height-1;
    }
}
