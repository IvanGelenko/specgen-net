namespace IsoGenerator.Core;

internal readonly record struct LeaderDimensionBand(SheetPoint Origin,SheetPoint Along,SheetPoint Across)
{
    internal static bool IsReference(string role)=>role is "continuation" or "external-line";
    internal static bool UsesNativeKnee(string role)=>role is "elevation" or "flange-position"||IsReference(role);

    internal static LeaderDimensionBand[] Build(IReadOnlyList<PipeDimension> dimensions)=>
        dimensions.Select(row=>
        {
            var baseline=DimensionRouting.GetSegments(new[]{row})[0];
            return new LeaderDimensionBand(row.Start,new(row.End.X-row.Start.X,row.End.Y-row.Start.Y),
                new(baseline.A.X-row.Start.X,baseline.A.Y-row.Start.Y));
        }).Where(band=>Math.Abs(band.Determinant)>1e-8).ToArray();

    double Determinant=>Along.X*Across.Y-Along.Y*Across.X;

    internal bool Intersects(SheetPoint left,SheetPoint right,AnnotationPlacement.Box text)
    {
        double det=Determinant;
        double alongMargin=Math.Sqrt(Across.X*Across.X+Across.Y*Across.Y)/Math.Abs(det);
        double acrossMargin=Math.Sqrt(Along.X*Along.X+Along.Y*Along.Y)/Math.Abs(det);
        var bounds=new AnnotationPlacement.Box(-alongMargin,-acrossMargin,1+alongMargin,1+acrossMargin);
        var (origin,along,across)=this;
        SheetPoint Local(SheetPoint p)
        {
            double x=p.X-origin.X,y=p.Y-origin.Y;
            return new((x*across.Y-y*across.X)/det,(along.X*y-along.Y*x)/det);
        }
        if(AnnotationPlacement.Hits(Local(left),Local(right),bounds))return true;
        if(Origin.X>=text.Left&&Origin.X<=text.Right&&Origin.Y>=text.Bottom&&Origin.Y<=text.Top)return true;
        var a=Local(new(text.Left,text.Bottom));var b=Local(new(text.Right,text.Bottom));
        var c=Local(new(text.Right,text.Top));var d=Local(new(text.Left,text.Top));
        return AnnotationPlacement.Hits(a,b,bounds)||AnnotationPlacement.Hits(b,c,bounds)||
            AnnotationPlacement.Hits(c,d,bounds)||AnnotationPlacement.Hits(d,a,bounds);
    }
}
