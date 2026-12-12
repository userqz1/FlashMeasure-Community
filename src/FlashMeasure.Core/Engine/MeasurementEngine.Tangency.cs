using QiVision;
using O = QiVision.QOperatorSet;

namespace FlashMeasure.Core;

public sealed partial class MeasurementEngine
{
    // The measured edges belong to QiVision. These helpers construct explicit
    // auxiliary geometry from those measured features in the calibrated plane.
    private readonly record struct TangencyCircle(ImagePoint Center, double Radius);
    private readonly record struct TangencyLine(ImagePoint Begin, ImagePoint End);

    private static bool TryDeriveTangency(MeasurementItem item, ItemResult result,
        ItemResult a, ItemResult? b, ItemResult? c, WorldConverter converter)
    {
        if(item.Kind is not (MeasurementKind.TangentLine or MeasurementKind.TangentCircle))return false;
        if(b is null)throw new InvalidOperationException("相切构造需要两个有效引用要素。");
        RequireTangencySource(a);RequireTangencySource(b);
        result.IsReference=true;result.Value=null;
        result.EdgePoints=[];result.DisplayContour=[];
        if(item.Kind==MeasurementKind.TangentLine)
        {
            if(item.ValueMode is not ("" or "default" or "external" or "internal"))throw new ArgumentException("切线方式只支持外切线或内切线。");
            if(!double.IsFinite(item.LineLength)||item.LineLength<=0)throw new ArgumentException("辅助切线长度必须为有限正数，单位与当前测量平面一致。");
            if(!TangencyIsCircle(a.Kind)&&TangencyIsCircle(b.Kind)) (a,b)=(b,a);
            var first=TangencyWorldCircle(a,converter);
            var secondIsCircle=TangencyIsCircle(b.Kind);
            var second=secondIsCircle?TangencyWorldCircle(b,converter):TangencyPointCircle(b,converter);
            if(!secondIsCircle&&item.ValueMode=="internal")throw new ArgumentException("圆与点仅支持点到圆的切线，不存在内公切线方式。");
            var (tangent,t1,t2)=TangencyCommonLine(first,second,item.ValueMode=="internal",item.SolutionIndex,item.LineLength);
            var world=new List<ImagePoint>{tangent.Begin,tangent.End};
            result.Geometry=converter.ImageFromWorld(world);
            result.DisplayContour=converter.ImageFromWorld(Enumerable.Range(0,33).Select(i=>new ImagePoint(
                tangent.Begin.X+(tangent.End.X-tangent.Begin.X)*i/32,
                tangent.Begin.Y+(tangent.End.Y-tangent.Begin.Y)*i/32)).ToList());
            result.EdgePoints=Distance(t1,t2)>TangencyTolerance([t1,t2])
                ? converter.ImageFromWorld([t1,t2])
                : converter.ImageFromWorld([t1]);
            var modeName=secondIsCircle?(item.ValueMode=="internal"?"内公切线":"外公切线"):"点圆切线";
            result.EvaluationMethod=$"{modeName}（位置 {item.SolutionIndex+1}/2 · 「{a.Name}」—「{b.Name}」）";
            result.Message=secondIsCircle?$"{modeName}（位置 {item.SolutionIndex+1}/2）；连接两实测圆切点，不作实体边长判定。":$"点圆切线（位置 {item.SolutionIndex+1}/2）；连接实测圆切点与指定点，不作实体边长判定。";
        }
        else
        {
            if(item.ValueMode is not ("" or "default" or "fixed-radius" or "reference-radius"))throw new ArgumentException("相切圆方式只支持数值半径或引用测量结果半径。");
            var first=TangencyWorldLine(a,converter);var second=TangencyWorldLine(b,converter);
            var radius=item.ConstructionRadius;
            if(item.ValueMode=="reference-radius")
            {
                if(c is null||c.Verdict!="OK"&&c.Verdict!="NG"||c.Value is not double value||!double.IsFinite(value))throw new InvalidOperationException("相切圆的半径引用未产生有效标量结果。");
                if(!string.Equals(c.Unit,converter.Unit,StringComparison.Ordinal))throw new InvalidOperationException("半径引用的单位必须与当前测量平面相同，角度或混合单位不能作为半径。");
                radius=value;
            }
            if(!double.IsFinite(radius)||radius<=0)throw new ArgumentException("相切圆半径必须为有限正数，单位与当前测量平面一致。");
            var constructed=TangencyCircleForLines(first,second,radius,item.SolutionIndex);
            var samples=Enumerable.Range(0,129).Select(i=>new ImagePoint(
                constructed.Center.X+radius*Math.Cos(Math.Tau*i/128),
                constructed.Center.Y+radius*Math.Sin(Math.Tau*i/128))).ToList();
            result.Geometry=converter.ImageFromWorld([constructed.Center]);
            result.DisplayContour=converter.ImageFromWorld(samples);
            result.Radius=Distance(result.Geometry[0],result.DisplayContour[0]);
            result.StartAngleDegrees=0;result.EndAngleDegrees=360;
            // Record exact tangency contact points & dashed extension lines if a contact lies outside its parent segment
            var (foot1,ext1)=TangencyFootAndExtension(constructed.Center,first);
            var (foot2,ext2)=TangencyFootAndExtension(constructed.Center,second);
            result.EdgePoints=converter.ImageFromWorld([foot1,foot2]);
            var exts=new List<List<ImagePoint>>();
            if(ext1 is { } e1)exts.Add(converter.ImageFromWorld([e1.Begin,e1.End]));
            if(ext2 is { } e2)exts.Add(converter.ImageFromWorld([e2.Begin,e2.End]));
            result.ExtensionLines=exts;
            result.EvaluationMethod=$"两线相切圆（象限 {item.SolutionIndex+1}/4 · R={radius:0.###} {converter.Unit}）";
            result.Message=$"辅助相切圆（象限 {item.SolutionIndex+1}/4 · R={radius:0.###} {converter.Unit}）；与两条实际直线相切，未测量新的实体圆。";
        }
        if(result.Geometry.Count==0||result.Geometry.Concat(result.DisplayContour).Any(p=>!double.IsFinite(p.X)||!double.IsFinite(p.Y)))throw new InvalidOperationException("相切构造产生无效或无法反投影的几何。");
        return true;
    }

    private static bool TangencyIsCircle(MeasurementKind kind)=>MeasurementCatalog.IsCircleKind(kind)||MeasurementCatalog.IsArcKind(kind);
    private static void RequireTangencySource(ItemResult source)
    {
        if(source.Verdict is not ("OK" or "NG" or "参考")||source.Geometry.Count==0)throw new InvalidOperationException("相切构造引用的要素未测出。");
    }
    private static TangencyCircle TangencyPointCircle(ItemResult point,WorldConverter converter)
    {
        if(!MeasurementCatalog.IsPointKind(point.Kind)||point.Geometry.Count!=1)throw new InvalidOperationException("切线第二要素必须为圆/圆弧或实际点要素。");
        return new(converter.Convert(point.Geometry)[0],0);
    }
    private static TangencyCircle TangencyWorldCircle(ItemResult source,WorldConverter converter)
    {
        if(!TangencyIsCircle(source.Kind)||source.Geometry.Count!=1||!double.IsFinite(source.Radius)||source.Radius<=0)throw new InvalidOperationException("相切构造需要有效圆或圆弧。");
        // F-P1-21: Envelope circles (PeakCircle, MIC, MCC), constructed circles (TangentCircle, CornerRadius),
        // and manual circles must construct tangencies from their envelope/constructed circle rather than LSQ-refitting raw irregular edges.
        var isEnvelopeOrConstructed=source.Kind is MeasurementKind.TangentCircle or MeasurementKind.PeakCircle or MeasurementKind.CornerRadius
            || source.MeasurementMode is "maximum-inscribed" or "minimum-circumscribed"
            || source.EdgePoints.Count<6;
        if(isEnvelopeOrConstructed)
        {
            if(converter.Unit=="px") return new TangencyCircle(source.Geometry[0],source.Radius);
            var cW=converter.Convert(source.Geometry)[0];
            var rW=CircleWorldRadius(source,cW,converter);
            if(double.IsFinite(rW)&&rW>0) return new TangencyCircle(cW,rW);
            if(source.DisplayContour.Count>=6)
            {
                var dw=converter.Convert(source.DisplayContour);
                using var dRows=Numbers(dw.Select(p=>p.Y).ToArray());using var dCols=Numbers(dw.Select(p=>p.X).ToArray());
                O.GenContourPolygonXld(out var dCont,dRows,dCols);
                using(dCont)
                {
                    O.FitCircleContourXld(dCont,"geometric",out var dr,out var dc,out var drad,out _,out _);
                    if(double.IsFinite(dr)&&double.IsFinite(dc)&&double.IsFinite(drad)&&drad>0)
                        return new TangencyCircle(new(dc,dr),drad);
                }
            }
            throw new InvalidOperationException("世界坐标相切构造未能获取有效包络圆半径。");
        }
        var support=source.EdgePoints.Count>=6?source.EdgePoints:source.DisplayContour;
        if(converter.Unit=="px")
        {
            var pixelCircle=new TangencyCircle(source.Geometry[0],source.Radius);
            if(support.Count>=6)TangencyCheckCircleConsistency(pixelCircle,support,source);
            return pixelCircle;
        }
        // A pixel-space radius is never scaled by one guessed calibration factor.
        // Refit the actual accepted edge points in world coordinates.
        var pixels=support;
        if(pixels.Count<6)throw new InvalidOperationException("世界坐标相切构造至少需要6个实际圆边缘点，不能由像素半径直接换算。");
        var world=converter.Convert(pixels);
        using var rows=Numbers(world.Select(p=>p.Y).ToArray());using var columns=Numbers(world.Select(p=>p.X).ToArray());
        O.GenContourPolygonXld(out var contour,rows,columns);
        using(contour)
        {
            O.FitCircleContourXld(contour,"geometric",out var row,out var column,out var radius,out _,out _);
            if(!double.IsFinite(row)||!double.IsFinite(column)||!double.IsFinite(radius)||radius<=0)throw new InvalidOperationException("世界坐标圆拟合无有效结果。");
            var circle=new TangencyCircle(new(column,row),radius);
            TangencyCheckCircleConsistency(circle,world,source);
            return circle;
        }
    }
    private static void TangencyCheckCircleConsistency(TangencyCircle circle,List<ImagePoint> support,ItemResult source)
    {
        // Construction-consistency gate, not a dimensional tolerance or a claim
        // about the instrument. A badly anisotropic circle-to-ellipse mapping
        // cannot be silently replaced by an arbitrary best-fit world circle.
        var residuals=support.Select(p=>Math.Abs(Distance(p,circle.Center)-circle.Radius)).ToArray();
        var rms=Math.Sqrt(residuals.Sum(r=>r*r)/residuals.Length);
        if(!double.IsFinite(rms)||rms>Math.Max(1e-8,circle.Radius*.01))throw new InvalidOperationException("圆的几何一致性不足：径向RMS超过半径1%，不能把非圆轮廓当作圆进行相切构造。");
        if(source.Kind==MeasurementKind.Circle&&source.EdgePoints.Count>0)
        {
            var total=source.EdgePoints.Count+source.RejectedEdgePoints.Count;
            if(total>=12&&source.RejectedEdgePoints.Count>total*.45)
                throw new InvalidOperationException("圆的几何一致性不足：超过45%检测边缘偏离圆周，不能把非圆轮廓当作圆进行相切构造。");
        }
    }
    private static TangencyLine TangencyWorldLine(ItemResult source,WorldConverter converter)
    {
        if(!MeasurementCatalog.IsLineKind(source.Kind)||source.Geometry.Count!=2)throw new InvalidOperationException("相切圆需要两条实际直线或已构造的辅助直线。");
        var world=converter.Convert(source.Geometry);
        var measuredLength=Distance(world[0],world[1]);
        if(!double.IsFinite(measuredLength)||measuredLength<=TangencyTolerance(world))throw new InvalidOperationException("相切圆引用的直线退化。");
        return new(world[0],world[1]);
    }
    private static double TangencyTolerance(IEnumerable<ImagePoint> points,double extra=0)
    {
        var scale=points.SelectMany(p=>new[]{Math.Abs(p.X),Math.Abs(p.Y)}).Append(Math.Abs(extra)).DefaultIfEmpty(1).Max();
        return Math.Max(1e-10,scale*2e-12);
    }
    private static (TangencyLine Line,ImagePoint T1,ImagePoint T2) TangencyCommonLine(TangencyCircle first,TangencyCircle second,bool internalLine,int index,double length)
    {
        if(index<0||index>1)throw new ArgumentException("切线解编号须为0或1。");
        var dx=second.Center.X-first.Center.X;var dy=second.Center.Y-first.Center.Y;var distance=Math.Sqrt(dx*dx+dy*dy);
        var tolerance=TangencyTolerance([first.Center,second.Center],Math.Max(first.Radius,second.Radius));
        if(!double.IsFinite(distance))throw new InvalidOperationException("引用圆的坐标尺度超出相切构造数值范围。");
        if(distance<=tolerance)throw new InvalidOperationException("同心或重合圆不能确定唯一公切线。");
        var sign=internalLine?-1d:1d;var numerator=first.Radius-sign*second.Radius;
        if(Math.Abs(numerator)>distance+tolerance)throw new InvalidOperationException(second.Radius==0?"点在圆内，不存在实切线。":"所选圆在此方式下不存在实公切线。");
        var k=Math.Clamp(numerator/distance,-1,1);var root=Math.Sqrt(Math.Max(0,1-k*k));
        if(root<=1e-10&&index!=0)throw new InvalidOperationException("此退化相切位置只有一个唯一切线，请选择解0。");
        var ux=dx/distance;var uy=dy/distance;var side=index==0?1d:-1d;
        var nx=k*ux-side*root*uy;var ny=k*uy+side*root*ux;
        var t1=new ImagePoint(first.Center.X+first.Radius*nx,first.Center.Y+first.Radius*ny);
        var t2=new ImagePoint(second.Center.X+sign*second.Radius*nx,second.Center.Y+sign*second.Radius*ny);
        var center=new ImagePoint((t1.X+t2.X)/2,(t1.Y+t2.Y)/2);
        var span=Distance(t1,t2);
        double vx,vy,effectiveLength;
        if(span>tolerance)
        {
            vx=(t2.X-t1.X)/span;
            vy=(t2.Y-t1.Y)/span;
            var baseRef=Math.Max(first.Radius,second.Radius);
            var pad=Math.Clamp(span*0.12,Math.Max(baseRef*0.25,span*0.06),Math.Max(baseRef*0.55,span*0.18));
            // Always connect both tangency contact points cleanly with slight instrument overshoot,
            // while respecting any explicitly longer user-specified LineLength.
            effectiveLength=Math.Max(span+2.0*pad,length);
        }
        else
        {
            vx=-ny;vy=nx;
            effectiveLength=length;
        }
        var line=new TangencyLine(new(center.X-vx*effectiveLength/2,center.Y-vy*effectiveLength/2),new(center.X+vx*effectiveLength/2,center.Y+vy*effectiveLength/2));
        if(Math.Abs(TangencyLineDistance(first.Center,line)-first.Radius)>Math.Max(tolerance*20,1e-8)||Math.Abs(TangencyLineDistance(second.Center,line)-second.Radius)>Math.Max(tolerance*20,1e-8))throw new InvalidOperationException("切线构造残差超过数值容差。");
        return (line,t1,t2);
    }
    private static (ImagePoint Foot,TangencyLine? Extension) TangencyFootAndExtension(ImagePoint center,TangencyLine line)
    {
        var dx=line.End.X-line.Begin.X;var dy=line.End.Y-line.Begin.Y;
        var len=Math.Sqrt(dx*dx+dy*dy);
        if(len<=1e-12)return (line.Begin,null);
        var ux=dx/len;var uy=dy/len;
        var t=(center.X-line.Begin.X)*ux+(center.Y-line.Begin.Y)*uy;
        var foot=new ImagePoint(line.Begin.X+t*ux,line.Begin.Y+t*uy);
        if(t<-len*0.01)return (foot,new TangencyLine(line.Begin,foot));
        if(t>len*1.01)return (foot,new TangencyLine(line.End,foot));
        return (foot,null);
    }
    private static double TangencyLineDistance(ImagePoint p,TangencyLine line)
    {
        var dx=line.End.X-line.Begin.X;var dy=line.End.Y-line.Begin.Y;
        var length=Math.Sqrt(dx*dx+dy*dy);var value=Math.Abs(dx*(p.Y-line.Begin.Y)-dy*(p.X-line.Begin.X))/length;
        if(!double.IsFinite(length)||length<=0||!double.IsFinite(value))throw new InvalidOperationException("相切构造坐标尺度退化，无法核验点线距离。");
        return value;
    }
    private static TangencyCircle TangencyCircleForLines(TangencyLine first,TangencyLine second,double radius,int index)
    {
        if(index<0||index>3)throw new ArgumentException("两直线相切圆的解编号须为0～3。");
        static (double X,double Y,double H) Normal(TangencyLine l)
        {var dx=l.End.X-l.Begin.X;var dy=l.End.Y-l.Begin.Y;var length=Math.Sqrt(dx*dx+dy*dy);var nx=-dy/length;var ny=dx/length;return(nx,ny,nx*l.Begin.X+ny*l.Begin.Y);}
        var n1=Normal(first);var n2=Normal(second);var determinant=n1.X*n2.Y-n1.Y*n2.X;
        if(Math.Abs(determinant)<1e-10)throw new InvalidOperationException("平行或重合直线对应无解或无限解，不能唯一构造指定半径的相切圆。");
        var sign1=index<2?1d:-1d;var sign2=index%2==0?1d:-1d;
        var h1=n1.H+sign1*radius;var h2=n2.H+sign2*radius;
        var center=new ImagePoint((h1*n2.Y-n1.Y*h2)/determinant,(n1.X*h2-h1*n2.X)/determinant);
        var tolerance=TangencyTolerance([first.Begin,first.End,second.Begin,second.End,center],radius);
        if(Math.Abs(TangencyLineDistance(center,first)-radius)>Math.Max(tolerance*20,1e-8)||Math.Abs(TangencyLineDistance(center,second)-radius)>Math.Max(tolerance*20,1e-8))throw new InvalidOperationException("相切圆构造残差超过数值容差。");
        return new(center,radius);
    }
}
