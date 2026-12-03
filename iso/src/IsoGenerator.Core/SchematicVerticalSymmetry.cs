namespace IsoGenerator.Core;

internal static class SchematicVerticalSymmetry
{
    const double ModelTolerance=.01;

    public static int[][] Find(PipelineTopology graph,Dictionary<int,List<(int Other,int Edge)>> incident,
        CycleLengthSolver cycles,double[] upperBounds,double[] symbolLengths)
    {
        var groups=new DisjointSets();
        foreach(var edge in graph.Edges)groups.Add();
        ModelPoint Point(int root)=>graph.Nodes[root].Point;
        bool ElbowCorner(int root)=>graph.Nodes[root].Kind==RouteNodeKind.Axis&&
            incident[root].Any(link=>graph.Edges[link.Edge].Kind==ComponentKind.Elbow&&
                graph.Edges[link.Edge].Source==graph.Nodes[root].Source);

        // Follow a single straight path through fittings and joints, ignoring side branches.
        List<(int Other,int Edge)> Follow(int start,ModelPoint direction)
        {
            var path=new List<(int Other,int Edge)>();
            int node=start;
            while(incident.TryGetValue(node,out var links))
            {
                var origin=Point(node);
                var onward=links.Where(link=>
                {
                    var p=Point(link.Other);
                    double x=p.X-origin.X,y=p.Y-origin.Y,z=p.Z-origin.Z;
                    double along=x*direction.X+y*direction.Y+z*direction.Z;
                    return along>ModelTolerance&&new ModelPoint(x,y,z).DistanceTo(
                        new(direction.X*along,direction.Y*along,direction.Z*along))<ModelTolerance;
                }).Take(2).ToArray();
                if(onward.Length!=1)break;
                path.Add(onward[0]);
                node=onward[0].Other;
            }
            return path;
        }

        foreach(int first in incident.Keys.Where(ElbowCorner))
        {
            var start=Point(first);
            foreach(var link in incident[first].Where(link=>graph.Edges[link.Edge].Kind==ComponentKind.Elbow))
            {
                var next=Point(link.Other);
                double dx=next.X-start.X,dy=next.Y-start.Y,span=Math.Sqrt(dx*dx+dy*dy);
                if(span<ModelTolerance||Math.Abs(next.Z-start.Z)>=ModelTolerance)continue;
                var bridge=Follow(first,new(dx/span,dy/span,0));
                if(bridge.Count==0)continue;
                int second=bridge[^1].Other;
                if(second<=first||!ElbowCorner(second)||Math.Abs(Point(second).Z-start.Z)>=ModelTolerance)continue;
                if(graph.Edges[bridge[^1].Edge].Kind!=ComponentKind.Elbow)continue;

                foreach(double sign in new[]{-1d,1d})
                {
                    var dir=new ModelPoint(0,0,sign);
                    var left=Follow(first,dir);
                    var right=Follow(second,dir);
                    if(left.Count==0||left.Count!=right.Count||!ElbowCorner(left[^1].Other)||!ElbowCorner(right[^1].Other))continue;
                    var pairs=left.Zip(right).ToArray();
                    if(pairs.Any(pair=>
                    {
                        var (a,b)=pair;
                        var kind=graph.Edges[a.Edge].Kind;
                        return kind!=graph.Edges[b.Edge].Kind||Math.Abs(Point(a.Other).Z-Point(b.Other).Z)>=ModelTolerance||
                            cycles.UsesEdge(a.Edge)||cycles.UsesEdge(b.Edge)||
                            (kind==ComponentKind.Pipe
                                ?!double.IsPositiveInfinity(upperBounds[a.Edge])||!double.IsPositiveInfinity(upperBounds[b.Edge])
                                :Math.Abs(symbolLengths[a.Edge]-symbolLengths[b.Edge])>1e-8);
                    }))continue;
                    foreach(var (a,b) in pairs.Where(pair=>graph.Edges[pair.First.Edge].Kind==ComponentKind.Pipe))
                        groups.Join(a.Edge,b.Edge);
                }
            }
        }

        return Enumerable.Range(0,graph.Edges.Count).GroupBy(groups.Find)
            .Where(group=>group.Count()>1).Select(group=>group.ToArray()).ToArray();
    }
}
