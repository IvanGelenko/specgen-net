namespace IsoGenerator.Core;

internal static class ContinuationClearance
{
    public static int Count(Annotation label,IReadOnlyList<DimensionRouting.Segment> dimensions)=>
        label is {Role:"continuation",Anchor:{} anchor,LeaderKnee:{} knee}?Count(anchor,knee,dimensions):0;

    public static int Count(SheetPoint anchor,SheetPoint knee,IReadOnlyList<DimensionRouting.Segment> dimensions)
    {
        double dx=knee.X-anchor.X,dy=knee.Y-anchor.Y;
        double length=Math.Sqrt(dx*dx+dy*dy);
        if(length<4)return 0;
        double ux=dx/length,uy=dy/length;
        double Along(SheetPoint point)=>(point.X-anchor.X)*ux+(point.Y-anchor.Y)*uy;
        double Across(SheetPoint point)=>(point.Y-anchor.Y)*ux-(point.X-anchor.X)*uy;
        const double clearance=2;
        const double minimumOverlap=4;
        int count=0;
        foreach(var dimension in dimensions)
        {
            double a=Along(dimension.A),b=Along(dimension.B),p=Across(dimension.A),q=Across(dimension.B);
            double squaredSpan=(b-a)*(b-a)+(q-p)*(q-p);
            if(squaredSpan>1e-8)
            {
                // A neighbouring witness may pass through the start of a leader without
                // sharing its anchor. Reorienting that leader cannot clear the junction.
                double t=-(a*(b-a)+p*(q-p))/squaredSpan;
                double first=a+t*(b-a),second=p+t*(q-p);
                if(t>.001&&t<.999&&first*first+second*second<clearance*clearance)
                {count++;continue;}
            }
            if(a>b){(a,b)=(b,a);(p,q)=(q,p);}
            double start=Math.Max(0,a),end=Math.Min(length,b);
            if(end-start<minimumOverlap)continue;
            double slope=(q-p)/(b-a);
            if(Math.Abs(slope)>.3)continue;
            if(Math.Abs(slope)>1e-8)
            {
                double lo=a+(-clearance-p)/slope,hi=a+(clearance-p)/slope;
                start=Math.Max(start,Math.Min(lo,hi));
                end=Math.Min(end,Math.Max(lo,hi));
            }
            else if(Math.Abs(p)>clearance)continue;
            if(end-start>=minimumOverlap)count++;
        }
        return count;
    }

    public static int Count(SheetScene scene)
    {
        if(!scene.Annotations.Any(label=>label.Role=="continuation"))return 0;
        var segments=DimensionRouting.GetSegments(scene.Dimensions);
        return scene.Annotations.Sum(label=>Count(label,segments));
    }
}
