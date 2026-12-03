using System.Diagnostics;

namespace IsoGenerator.Core;

public sealed record LineLayoutOptions(bool AutomaticView,int QuarterTurns,bool ExcludeFlangeHardware,
    bool IgnoreBreakPoints,bool InstrumentCalloutsOnly,double MinimumPipeLength,IsoAdvancedSettings Advanced);
public sealed record LineLayoutResult(int QuarterTurns,IReadOnlyList<PlannedSheet> Sheets,RememberedLayout? Remembered);

public static class LineViewPlanner
{
    public static LineLayoutResult Plan(PipelineSnapshot snapshot,IsoSymbolMap map,LineLayoutOptions options,
        RememberedLayout? remembered=null,int? rememberedView=null,bool saveLayout=false,
        CancellationToken token=default,IProgress<PlanningProgress>? progress=null,
        Action<int>? tryingView=null,Action<int,string>? failedView=null)
    {
        var clock=Stopwatch.StartNew();
        bool manualBreaks=!options.IgnoreBreakPoints&&(
            snapshot.RequiredCuts is {Count:>0}||
            snapshot.IsoMarkers?.Any(marker=>marker.InformationType==BreakPointPreparation.BreakPointInformationType)==true);
        var views=(options.AutomaticView?AutomaticView.Rank(snapshot,token):manualBreaks
            ?Enumerable.Range(0,4).Select(offset=>(options.QuarterTurns+offset)%4):new[]{options.QuarterTurns}).ToList();
        if(rememberedView is int previous&&views.Remove(previous))views.Insert(0,previous);

        var total=TimeSpan.FromSeconds(options.Advanced.TotalViewTimeSeconds);
        var perView=TimeSpan.FromSeconds(options.Advanced.ViewTimeSeconds);
        var failures=new List<string>();
        LineLayoutResult? best=null;
        foreach(int turn in views)
        {
            token.ThrowIfCancellationRequested();
            var remaining=total-clock.Elapsed;
            if(remaining<=TimeSpan.Zero)break;
            tryingView?.Invoke(turn);
            try
            {
                RememberedLayout? cache=null;
                var sheets=SheetSetPlanner.Build(snapshot,map,turn,options.ExcludeFlangeHardware,token,progress,
                    options.IgnoreBreakPoints,options.InstrumentCalloutsOnly,
                    rememberedView==turn?remembered:null,saveLayout?value=>cache=value:null,
                    remaining<perView?remaining:perView,options.MinimumPipeLength,options.Advanced);

                // Sheet integrity already verifies each required cut and both references for every boundary.
                if(manualBreaks)
                {
                    int required=sheets.SelectMany(sheet=>sheet.Snapshot.RequiredCuts??Array.Empty<Connection>())
                        .Select(CutPreferences.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                    int actual=sheets.Sum(sheet=>sheet.Scene.Annotations.Count(label=>label.Role=="continuation"))/2;
                    if(actual!=required)
                        throw new SheetCapacityException($"Для этого ракурса нужны дополнительные разрывы ({actual-required}).");
                }

                if(best is null||LayoutQuality.Compare(sheets,best.Sheets)<0)
                {
                    best=new(turn,sheets,cache);
                }
                if(!options.AutomaticView||rememberedView==turn)break;
            }
            catch(Exception error) when((options.AutomaticView||manualBreaks)&&error is
                (SheetCapacityException or PlanningLimitException or LayoutProjectionException))
            {
                string message=$"Ракурс {turn+1}: {error.Message}";
                failures.Add(message);
                failedView?.Invoke(turn,message);
            }
        }
        return best??throw new InvalidDataException((manualBreaks
            ?"Не удалось разместить изометрию только по заданным точкам разрыва.":"Не удалось подобрать ракурс.")+
            (failures.Count==0?"":Environment.NewLine+string.Join(Environment.NewLine,failures)));
    }
}

