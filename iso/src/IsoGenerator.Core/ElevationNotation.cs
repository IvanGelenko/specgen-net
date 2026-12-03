using System.Globalization;
namespace IsoGenerator.Core;
internal static class ElevationNotation
{
    internal static string Format(double millimeters)=>
        "ОТМ. "+(millimeters/1000).ToString("+0.000;-0.000;0.000",CultureInfo.InvariantCulture)+"*";

    static string LevelKey(string text)=>text is "ОТМ. +0.000*" or "ОТМ. -0.000*"?"ОТМ. 0.000*":text;

    public static void Add(PipelineSnapshot snapshot,Func<ModelPoint,SheetPoint> project,List<Annotation> labels,Func<ModelPoint,string,SheetPoint>? projectSource=null,PipelineTopology? topology=null)
    {
        var graph=topology??PipelineTopology.Build(snapshot);
        var degree=new Dictionary<int,int>();
        foreach(var edge in graph.Edges)foreach(int root in new[]{graph.Root(edge.A),graph.Root(edge.B)})degree[root]=degree.GetValueOrDefault(root)+1;
        var supports=snapshot.Parts.Where(p=>BomCategories.Classify(p)==BomCategory.Supports).Select(p=>p.Handle).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var devices=snapshot.Parts.Where(p=>BomCategories.Classify(p) is BomCategory.Valves or BomCategory.Instruments)
            .Select(p=>p.Handle).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var deviceStations=graph.Nodes.Select((node,index)=>(node,index)).Where(item=>devices.Contains(item.node.Source))
            .Select(item=>graph.Root(item.index)).ToHashSet();
        // The gasket has two distinct model stations. Its opposite face is still part of the valve connection.
        var jointNeighbors=graph.Edges.Where(edge=>edge.Kind==ComponentKind.Joint)
            .SelectMany(edge=>new[]{(From:graph.Root(edge.A),To:graph.Root(edge.B)),(From:graph.Root(edge.B),To:graph.Root(edge.A))})
            .ToLookup(link=>link.From,link=>link.To);
        var pending=new Queue<int>(deviceStations);
        while(pending.TryDequeue(out int station))
            foreach(int neighbor in jointNeighbors[station])
                if(deviceStations.Add(neighbor))pending.Enqueue(neighbor);
        bool SupportStation(PipelineTopology.Node node)=>node.Kind==RouteNodeKind.TapAxis&&snapshot.Connections.Any(c=>
            c.FirstHandle==node.Source&&c.FirstPort==node.PortName&&supports.Contains(c.SecondHandle)||c.SecondHandle==node.Source&&c.SecondPort==node.PortName&&supports.Contains(c.FirstHandle));
        bool TapSurface(PipelineTopology.Node node)=>node.Kind!=RouteNodeKind.TapAxis&&snapshot.Parts.Any(p=>p.Handle==node.Source&&p.Ports.Any(port=>port.Name==node.PortName&&port.EndCondition.Trim().Equals("TAP",StringComparison.OrdinalIgnoreCase)));
        var candidates=graph.Nodes.Select((n,i)=>(Node:n,Root:graph.Root(i))).Where(x=>x.Node.Kind is RouteNodeKind.Axis or RouteNodeKind.TapAxis||degree.GetValueOrDefault(x.Root)==1)
            .Where(x=>!deviceStations.Contains(x.Root)&&!supports.Contains(x.Node.Source)&&
                !SupportStation(x.Node)&&!TapSurface(x.Node)&&snapshot.Parts.Any(p=>p.Handle==x.Node.Source&&!p.IsConnector))
            .OrderBy(x=>x.Node.Kind==RouteNodeKind.Axis&&snapshot.Parts.Any(p=>p.Handle==x.Node.Source&&p.Component==ComponentKind.Elbow)
                ?0:degree.GetValueOrDefault(x.Root)==1?1:x.Node.Kind==RouteNodeKind.Axis?2:3).ThenBy(x=>x.Node.Source,StringComparer.Ordinal);
        var displayedLevels=labels.Where(label=>label.Role is "continuation" or "external-line" or "equipment-connection" or "elevation")
            .SelectMany(label=>label.Text.Split('\n')).Where(line=>line.StartsWith("ОТМ. ",StringComparison.Ordinal))
            .Select(LevelKey).ToHashSet(StringComparer.Ordinal);
        foreach(var (node,_) in candidates)
        {
            string text=Format(node.Point.Z);
            if(!displayedLevels.Add(LevelKey(text)))continue;
            var anchor=projectSource is null?project(node.Point):projectSource(node.Point,node.Source);
            labels.Add(new(node.Source,"elevation",anchor,text,Anchor:anchor));
        }
    }
}
