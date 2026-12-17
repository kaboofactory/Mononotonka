#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Vertex = Microsoft.Xna.Framework.Graphics.VertexPositionNormalTexture;

namespace Mononotonka;

/// <summary>路面を最初に格納して面番号を固定し、その後に壁や障害物を追加する。</summary>
internal sealed partial class CourseGeometryBuilder3D(GeneratedCourse3D track,CourseFrame3D[] rows,int columns,
    CourseBuildOptions3D opt,Dictionary<int,string> solids,List<string> warnings)
{
    readonly List<Vector3> vertices=[];
    readonly List<CourseFace3D> faces=[];
    readonly List<List<int>> links=[];
    readonly Dictionary<(int,int),int> edges=new();
    readonly Dictionary<string,RoadMaterial3D> materials=new();
    readonly Dictionary<(string Style,bool Decal,int Order),List<Vertex>> groups=new();
    readonly float cycles=track.IsLoop&&opt.FitLoop?Math.Max(1,MathF.Round(track.Length/opt.RepeatMeters)):track.Length/opt.RepeatMeters;

    /// <summary>縦方向の UV を計算する。終端で剰余を取らない。</summary>
    float V(float s)=>s/track.Length*cycles;
    /// <summary>マテリアルごとに描画頂点を蓄積する。</summary>
    List<Vertex> Group(string style,bool decal=false,int order=0)
    {
        if(string.IsNullOrWhiteSpace(style))throw new ArgumentException("外観 ID が空です。");
        if(!groups.TryGetValue((style,decal,order),out var g))groups[(style,decal,order)]=g=[];
        return g;
    }
    /// <summary>共通辺の隣接リストは座標ではなく頂点番号から構築する。</summary>
    void Face(int a,int b,int c,Vector3 normal,string material,string? collider=null)
    {
        int id=faces.Count;
        links.Add([]);
        bool road=collider==null;
        faces.Add(new([a,b,c],"main",material,road?CollisionMask3D.Road:CollisionMask3D.Wall,
            road?track.Side:null,normal,links[id]));
        if(!road){solids.Add(id,collider!);return;}
        Join(a,b);Join(b,c);Join(c,a);
        void Join(int u,int v)
        {
            var e=u<v?(u,v):(v,u);
            if(edges.TryGetValue(e,out int other))
            {
                links[id].Add(other);links[other].Add(id);
            }
            else edges[e]=id;
        }
    }
    /// <summary>法線を正規化し、無効な三角形を拒否する。</summary>
    static Vector3 Normal(Vector3 a,Vector3 b,Vector3 c,int index)
    {
        var n=Vector3.Normalize(Vector3.Cross(b-a,c-a));
        if(!Geometry3D.Unit(n))throw new ArgumentException($"区間 {index}: 面が縮退しています。");
        return n;
    }
    /// <summary>固体のみを追加する。表示モデルと当たり判定は独立。</summary>
    void Solid(Vector3 a,Vector3 b,Vector3 c,string id)
    {
        int v=vertices.Count;
        vertices.AddRange([a,b,c]);
        Face(v,v+1,v+2,Normal(a,b,c,faces.Count),"default",id);
    }
    /// <summary>区間の終点は含まない。継ぎ目をまたぐ区間も扱う。</summary>
    static bool Contains(float from,float to,float s)=>from<to?s>=from&&s<to:s>=from||s<to;
    /// <summary>走行面で使用する材質を登録。</summary>
    void Material(string id,CourseSurfaceRange3D? range)
    {
        float grip=range?.LateralGrip??opt.LateralGrip;
        float adhesion=range?.AdhesionMax??opt.AdhesionMax??(columns==1?60:800);
        if(!(grip>=0&&adhesion>=0&&float.IsFinite(grip+adhesion)))throw new ArgumentException("路面係数が不正です。");
        materials.Add(id,new(id,grip,adhesion));
    }
    /// <summary>走行面・側面・壁と配置済み固体を組み立てる。</summary>
    internal (Course3D,IReadOnlyList<CourseMeshPart3D>) Build(List<CourseSurfaceRange3D> ranges)
    {
        var path=rows.Select(x=>x.P).ToArray();
        var ups=rows.Select(x=>x.U).ToArray();
        Course3D.CheckFrame(path,ups);
        Dictionary<string,CourseSegment3D> segments=new()
        {
            ["main"]=new("main",path,ups,track.IsLoop?["main"]:[],track.IsLoop?["main"]:[])
        };
        Material("default",null);
        for(int i=0;i<ranges.Count;i++)Material($"surface-{i}",ranges[i]);
        int stride=columns==1?2:columns;
        for(int i=0;i<rows.Length-(track.IsLoop?1:0);i++)
        {
            var x=rows[i];
            for(int j=0;j<stride;j++)
            {
                float angle=MathF.Tau*j/columns;
                var dir=columns==1?(j==0?-x.R:x.R):x.U*MathF.Cos(angle)+x.R*MathF.Sin(angle);
                vertices.Add(x.P+dir*(x.W/2));
            }
        }
        int Index(int i,int j)=>(track.IsLoop&&i==rows.Length-1?0:i)*stride+j%stride;
        for(int i=0;i<rows.Length-1;i++)
        {
            var x=rows[i];var y=rows[i+1];
            string mat="default", style=opt.RoadStyleId;
            for(int k=0;k<ranges.Count;k++)
            {
                var r=ranges[k];
                if(!Contains(r.From,r.To,x.S))continue;
                if(mat!="default")throw new ArgumentException($"区間 {i}: 物理区間が重複しています。");
                mat=$"surface-{k}";style=r.StyleId??style;
            }
            if(warnings.Count<16 && Vector3.Distance(x.F,y.F)*Math.Max(x.W,y.W)*.5f>.85f*(y.S-x.S))
                warnings.Add($"区間 {i}: 断面が曲率半径に近い可能性があります。");
            var part=Group(style);
            for(int j=0;j<columns;j++)
            {
                int a=Index(i,j),b=Index(i,j+1),c=Index(i+1,j+1),d=Index(i+1,j);
                Emit(a,b,c,new(0,0),new(1,0),new(1,1));
                Emit(a,c,d,new(0,0),new(1,1),new(0,1));
                void Emit(int u,int v,int w,Vector2 t0,Vector2 t1,Vector2 t2)
                {
                    if(track.Side==RoadSide3D.Inside){(v,w)=(w,v);(t1,t2)=(t2,t1);}
                    var n=Normal(vertices[u],vertices[v],vertices[w],i);
                    var expected=x.U+y.U;
                    if(columns!=1)
                    {
                        expected=(vertices[u]+vertices[v]+vertices[w])-
                            ((t0.Y==0?x.P:y.P)+(t1.Y==0?x.P:y.P)+(t2.Y==0?x.P:y.P));
                        if(track.Side==RoadSide3D.Inside)expected=-expected;
                    }
                    if(Vector3.Dot(n,expected)<=0)throw new ArgumentException($"区間 {i}: 走行面が反転しました。");
                    Face(u,v,w,n,mat);
                    Add(u,t0);Add(v,t1);Add(w,t2);
                    void Add(int id,Vector2 t)
                    {
                        var frame=t.Y==0?x:y;
                        float width=opt.WidthRepeatMeters==0?1:frame.W*(columns==1?1:MathF.PI)/opt.WidthRepeatMeters;
                        part.Add(new(vertices[id],n,new((j+t.X)/columns*width,V(frame.S))));
                    }
                }
            }
        }
        if(columns==1)Walls();
        foreach(var obj in track.Fixtures)
            if(obj.Kind==CourseEventKind3D.Collider)
                CourseColliderGeometry3D.Build(obj,(a,b,c)=>Solid(a,b,c,obj.Id));
        Decals();
        var parts=groups.Where(p=>p.Value.Count>0).OrderBy(p=>p.Key.Decal).ThenBy(p=>p.Key.Order).Select(p=>new CourseMeshPart3D(p.Key.Style,p.Value.ToArray(),
            Enumerable.Range(0,p.Value.Count).ToArray(),p.Key.Decal)).ToArray();
        return (new Course3D("generated",materials,segments,vertices.ToArray(),faces.ToArray()),Array.AsReadOnly(parts));
    }
}
