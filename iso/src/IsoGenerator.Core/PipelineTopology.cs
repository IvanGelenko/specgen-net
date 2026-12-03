namespace IsoGenerator.Core;

internal enum RouteNodeKind {Port,Axis,TapAxis}

// Physical stations and connections, in model millimeters. Drawing layout only reads this graph.
internal sealed class PipelineTopology
{
    internal sealed record Node(ModelPoint Point,RouteNodeKind Kind,ComponentKind Component,string Source,string PortName = "");
    internal sealed record Edge(int A,int B,string Source,ComponentKind Kind);
    readonly record struct PortKey(string Handle,string Name);

    sealed class PortKeyComparer:IEqualityComparer<PortKey>
    {
        public static readonly PortKeyComparer Instance=new();
        public bool Equals(PortKey a,PortKey b)=>StringComparer.OrdinalIgnoreCase.Equals(a.Handle,b.Handle)&&
            StringComparer.OrdinalIgnoreCase.Equals(a.Name,b.Name);
        public int GetHashCode(PortKey key)=>HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(key.Handle),
            StringComparer.OrdinalIgnoreCase.GetHashCode(key.Name));
    }

    static ModelPoint Sub(ModelPoint a,ModelPoint b)=>new(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
    static ModelPoint Add(ModelPoint a,ModelPoint b)=>new(a.X+b.X,a.Y+b.Y,a.Z+b.Z);
    static ModelPoint Mul(ModelPoint a,double k)=>new(a.X*k,a.Y*k,a.Z*k);
    static double Dot(ModelPoint a,ModelPoint b)=>a.X*b.X+a.Y*b.Y+a.Z*b.Z;
    static ModelPoint Unit(ModelPoint a)=>Mul(a,1/Math.Sqrt(Dot(a,a)));
    internal static (Port First,Port Second,Port Branch,ModelPoint Center)? TeeAxes(Port[] ports)
    {
        if(ports.Length!=3)return null;
        var pair=(from i in Enumerable.Range(0,3) from j in Enumerable.Range(i+1,2-i)
            where Dot(Unit(ports[i].Direction),Unit(ports[j].Direction))<-.999 select (i,j)).FirstOrDefault((-1,-1));
        if(pair.Item1<0)return null;
        var a=ports[pair.Item1];var b=ports[pair.Item2];
        var branch=ports[Enumerable.Range(0,3).Single(index=>index!=pair.Item1&&index!=pair.Item2)];
        var direction=Unit(Sub(b.Position,a.Position));
        return (a,b,branch,Add(a.Position,Mul(direction,Dot(Sub(branch.Position,a.Position),direction))));
    }
    // Parallel axes have no single corner and use the return-bend path.
    internal static ModelPoint? ElbowCorner(Part part,Port a,Port b)
    {
        var w=Sub(a.Position,b.Position);var u=a.Direction;var v=b.Direction;
        double aa=Dot(u,u),bb=Dot(u,v),cc=Dot(v,v),dd=Dot(u,w),ee=Dot(v,w),den=aa*cc-bb*bb;
        if(!(aa>0&&cc>0&&double.IsFinite(aa*cc)))
            throw new InvalidDataException($"{part.Handle}: invalid elbow port direction");
        if(Math.Abs(den)<1e-10*aa*cc)return null;
        var p=Add(a.Position,Mul(u,(bb*ee-cc*dd)/den));var q=Add(b.Position,Mul(v,(aa*ee-bb*dd)/den));
        if(p.DistanceTo(q)<1)return Mul(Add(p,q),.5);
        throw new InvalidDataException($"{part.Handle}: cannot dimension elbow without intersecting port axes");
    }
    public IReadOnlyList<Node> Nodes {get;}
    public IReadOnlyList<Edge> Edges {get;}
    public IReadOnlySet<string> CappedVentDrainPipes {get;}
    public IReadOnlyDictionary<string,ModelPoint> VentDrainHostAxes {get;}
    readonly int[] roots;
    readonly IReadOnlyDictionary<string,ModelPoint> connectedElbowCorners;
    PipelineTopology(IReadOnlyList<Node> nodes,IReadOnlyList<Edge> edges,int[] roots,IReadOnlySet<string> cappedVentDrainPipes,
        IReadOnlyDictionary<string,ModelPoint> connectedElbowCorners,IReadOnlyDictionary<string,ModelPoint> ventDrainHostAxes)
    {
        Nodes=nodes;
        Edges=edges;
        this.roots=roots;
        CappedVentDrainPipes=cappedVentDrainPipes;
        this.connectedElbowCorners=connectedElbowCorners;
        VentDrainHostAxes=ventDrainHostAxes;
    }

    public int Root(int node)=>roots[node];
    public ModelPoint? CornerOf(Part part,Port a,Port b)=>connectedElbowCorners.TryGetValue(part.Handle,out var corner)
        ?corner:ElbowCorner(part,a,b);

    public static PipelineTopology Build(PipelineSnapshot snapshot,IReadOnlySet<string>? cappedVentDrainPipes=null)
    {
        var nodes=new List<Node>();var edges=new List<Edge>();var sets=new DisjointSets();var keys=new Dictionary<PortKey,int>(PortKeyComparer.Instance);
        var nominalRightElbows=new List<(Part Part,Port First,Port Second,int Center)>();
        var supportHandles=snapshot.Parts.Where(part=>BomCategories.Classify(part)==BomCategory.Supports)
            .Select(part=>part.Handle).ToHashSet(StringComparer.Ordinal);
        var supportPorts=new HashSet<PortKey>();
        foreach(var connection in snapshot.Connections)
        {
            if(supportHandles.Contains(connection.FirstHandle))supportPorts.Add(new(connection.SecondHandle,connection.SecondPort));
            if(supportHandles.Contains(connection.SecondHandle))supportPorts.Add(new(connection.FirstHandle,connection.FirstPort));
        }
        int NodeAt(ModelPoint point,RouteNodeKind tag,string source,string portName="",ComponentKind component=ComponentKind.Other){int id=sets.Add();nodes.Add(new(point,tag,component,source,portName));return id;}
        void EdgeBetween(int a,int b,string source,ComponentKind kind){if(nodes[a].Point.DistanceTo(nodes[b].Point)<.01)sets.Join(a,b);else edges.Add(new(a,b,source,kind));}
        foreach(var p in snapshot.Parts)
        {
            var kind=p.Component;
            foreach(var port in p.Ports)keys[new(p.Handle,port.Name)]=NodeAt(port.Position,RouteNodeKind.Port,p.Handle,port.Name,kind);
            var ends=p.Ports.Where(q=>q.Name.StartsWith("S",StringComparison.OrdinalIgnoreCase)).ToArray();
            int Id(Port port)=>keys[new(p.Handle,port.Name)];
            if(ends.Length<2)continue;
            if(kind==ComponentKind.Elbow)
            {
                var corner=ElbowCorner(p,ends[0],ends[1]);
                if(corner is null)
                {
                    var dir=Unit(ends[0].Direction);
                    double r=ends[0].Position.DistanceTo(ends[1].Position)/2;
                    var c0=Sub(ends[0].Position,Mul(dir,r));
                    var c1=Sub(ends[1].Position,Mul(dir,r));
                    int n0=NodeAt(c0,RouteNodeKind.Axis,p.Handle);
                    int n1=NodeAt(c1,RouteNodeKind.Axis,p.Handle);
                    EdgeBetween(Id(ends[0]),n0,p.Handle,kind);
                    EdgeBetween(n0,n1,p.Handle,kind);
                    EdgeBetween(n1,Id(ends[1]),p.Handle,kind);
                    foreach(var port in p.Ports.Except(ends))
                        if(supportPorts.Contains(new(p.Handle,port.Name)))
                            sets.Join(n0,Id(port));
                }
                else
                {
                    int center=NodeAt(corner.Value,RouteNodeKind.Axis,p.Handle);
                    foreach(var end in ends)EdgeBetween(Id(end),center,p.Handle,kind);
                    if(p.CatalogClass=="Elbow"&&ends.Length==2&&double.TryParse(p.Properties.GetValueOrDefault("PathAngle"),
                        System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double angle)&&angle==90)
                        nominalRightElbows.Add((p,ends[0],ends[1],center));
                    foreach(var port in p.Ports.Except(ends))
                        if(supportPorts.Contains(new(p.Handle,port.Name)))
                            sets.Join(center,Id(port));
                }
            }
            else if(kind==ComponentKind.Tee&&ends.Length==3)
            {
                var (_,_,_,center)=TeeAxes(ends)??throw new InvalidDataException($"{p.Handle}: tee has no opposite run ports");
                int centerId=NodeAt(center,RouteNodeKind.Axis,p.Handle);
                foreach(var end in ends)EdgeBetween(Id(end),centerId,p.Handle,kind);
            }
            else if(kind==ComponentKind.Pipe)
            {
                var a=ends[0];var b=ends[1];var dir=Unit(Sub(b.Position,a.Position));double length=a.Position.DistanceTo(b.Position);
                var stations=new List<(double T,int Id)>{(0,Id(a)),(length,Id(b))};
                foreach(var dynamicPort in p.Ports.Except(ends))
                {
                    double t=Dot(Sub(dynamicPort.Position,a.Position),dir);
                    if(t<-.01||t>length+.01)throw new InvalidDataException($"{p.Handle}: dynamic port outside pipe length");
                    var axisPoint=Add(a.Position,Mul(dir,Math.Clamp(t,0,length)));
                    int center=NodeAt(axisPoint,RouteNodeKind.TapAxis,p.Handle,dynamicPort.Name);stations.Add((Math.Clamp(t,0,length),center));
                    EdgeBetween(center,Id(dynamicPort),p.Handle,ComponentKind.TapOffset);
                }
                var sorted=stations.OrderBy(s=>s.T).ToArray();
                for(int i=1;i<sorted.Length;i++)EdgeBetween(sorted[i-1].Id,sorted[i].Id,p.Handle,kind);
            }
            else if(ends.Length>2)
            {
                var center=new ModelPoint(ends.Average(e=>e.Position.X),ends.Average(e=>e.Position.Y),ends.Average(e=>e.Position.Z));
                int centerId=NodeAt(center,RouteNodeKind.Axis,p.Handle);foreach(var end in ends)EdgeBetween(Id(end),centerId,p.Handle,kind);
            }
            else if(ends.Length==2)EdgeBetween(Id(ends[0]),Id(ends[1]),p.Handle,kind);
        }
        foreach(var reference in snapshot.BoundaryTapAxes??Array.Empty<BoundaryTapAxis>())
            if(keys.TryGetValue(new(reference.Handle,reference.Port),out int surface))
            {
                int axis=NodeAt(reference.Axis,RouteNodeKind.TapAxis,reference.Handle);
                EdgeBetween(axis,surface,reference.Handle,ComponentKind.TapOffset);
            }
        foreach(var c in snapshot.Connections)
            if(keys.TryGetValue(new(c.FirstHandle,c.FirstPort),out int a)&&keys.TryGetValue(new(c.SecondHandle,c.SecondPort),out int b))
            {
                if(supportHandles.Contains(c.FirstHandle))sets.Join(b,a);
                else sets.Join(a,b);
            }
        var roots=Enumerable.Range(0,nodes.Count).Select(sets.Find).ToArray();
        var connectedElbowCorners=new Dictionary<string,ModelPoint>(StringComparer.OrdinalIgnoreCase);
        if(nominalRightElbows.Count>0)
        {
            var pipeAxes=edges.Where(edge=>edge.Kind==ComponentKind.Pipe)
                .SelectMany(edge=>new[]{(Near:edge.A,Far:edge.B),(Near:edge.B,Far:edge.A)})
                .ToLookup(pair=>roots[pair.Near]);
            ModelPoint? ConnectedAxis(Part elbow,Port port)
            {
                var axes=pipeAxes[roots[keys[new(elbow.Handle,port.Name)]]].Take(2).ToArray();
                if(axes.Length!=1)return null;
                var (near,far)=axes[0];
                if(port.Position.DistanceTo(nodes[near].Point)>.01)return null;
                var axis=Unit(Sub(nodes[far].Point,nodes[near].Point));
                return Dot(axis,Unit(port.Direction))>=Math.Cos(2*Math.PI/180)?axis:null;
            }
            foreach(var (elbow,first,second,center) in nominalRightElbows)
            {
                if(ConnectedAxis(elbow,first) is not {} u||ConnectedAxis(elbow,second) is not {} v||
                    Math.Abs(Dot(u,v))>Math.Sin(.01*Math.PI/180))continue;
                var w=Sub(first.Position,second.Position);double uv=Dot(u,v),uw=Dot(u,w),vw=Dot(v,w);
                double denominator=1-uv*uv;
                double a=(uv*vw-uw)/denominator,b=(vw-uv*uw)/denominator;
                if(a>=-.01||b>=-.01)continue;
                var p=Add(first.Position,Mul(u,a));var q=Add(second.Position,Mul(v,b));
                // Some Plant elbows rotate both port directions to connect even when the pipe axes are square.
                // Use their verified intersection for the schematic while preserving the physical weld positions.
                if(p.DistanceTo(q)>.01)continue;
                var corner=Mul(Add(p,q),.5);
                nodes[center]=nodes[center] with{Point=corner};
                connectedElbowCorners.Add(elbow.Handle,corner);
            }
        }
        var ventDrainHostAxes=new Dictionary<string,ModelPoint>(StringComparer.OrdinalIgnoreCase);
        var localVentDrainPipes=VentDrainPipePolicy.Find(snapshot,ventDrainHostAxes);
        return new(nodes.ToArray(),edges.ToArray(),roots,
            cappedVentDrainPipes??localVentDrainPipes,connectedElbowCorners,ventDrainHostAxes);
    }
}
