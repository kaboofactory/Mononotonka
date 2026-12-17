#nullable enable
using System;
using System.Collections.Generic;

using Microsoft.Xna.Framework;

namespace Mononotonka;

/// <summary>順方向を向いたときの壁の左右。</summary>
[Flags]
public enum RoadEdge3D { Left = 1, Right = 2, Both = Left | Right }

/// <summary>路面上の幅比。左端0・右端1、右端以外は終端を含まない。</summary>
public readonly record struct RoadWidthRange3D(float From, float To)
{
    public static RoadWidthRange3D Left => new(0, 1f/3);
    public static RoadWidthRange3D Center => new(1f/3, 2f/3);
    public static RoadWidthRange3D Right => new(2f/3, 1);
    public static RoadWidthRange3D Full => new(0, 1);
    internal void Validate()
    {
        if (!(0 <= From && From < To && To <= 1)) throw new ArgumentOutOfRangeException(nameof(From));
    }
}

/// <summary>イベントの見た目。判定には影響しない。長さ0は配置区間に合わせる。</summary>
public sealed record CourseVisual3D(string AssetName, bool IsDecal, float RepeatMeters, float Length)
{
    /// <summary>路面に沿って画像を貼る。repeatMeters が0なら一枚貼り。</summary>
    public static CourseVisual3D RoadDecal(string assetName,float repeatMeters=0,float length=0)
        => new(assetName,true,repeatMeters,length);
    /// <summary>配置姿勢にモデルを重ねる。</summary>
    public static CourseVisual3D Model(string assetName) => new(assetName,false,0,0);
}

/// <summary>壁。区間は生成時に距離へ解決する。</summary>
public sealed record RoadWall3D(string Id, float From, float To, RoadEdge3D Edge, float Height, float Thickness,
    string StyleId, bool Collidable, bool ByPoints=false)
{
    /// <summary>距離（m）で両端を指定する。</summary>
    public static RoadWall3D ByDistance(float from,float to,RoadEdge3D edge,float height=1.2f,float thickness=.15f,
        string styleId="wall",bool collidable=true,string? id=null)
        => new(id ?? "",from,to,edge,height,thickness,styleId,collidable);
    /// <summary>通過点番号で両端を指定する。</summary>
    public static RoadWall3D BetweenPoints(int from,int to,RoadEdge3D edge,float height=1.2f,float thickness=.15f,
        string styleId="wall",bool collidable=true,string? id=null)
        => new(id ?? "",from,to,edge,height,thickness,styleId,collidable,true);
}

/// <summary>接地時にだけ作用する範囲。効果の種類はゲーム側で決める。</summary>
public sealed record CourseFloorEvent3D(string Id,float From,float To,RoadWidthRange3D Lateral,
    CourseVisual3D? Visual=null,bool ByPoints=false)
{
    /// <summary>距離（m）で区間を指定する。</summary>
    public static CourseFloorEvent3D ByDistance(string id,float from,float to,RoadWidthRange3D? lateral=null,CourseVisual3D? visual=null)
        => new(id,from,to,lateral??RoadWidthRange3D.Full,visual);
    /// <summary>通過点番号で区間を指定する。</summary>
    public static CourseFloorEvent3D BetweenPoints(string id,int from,int to,RoadWidthRange3D? lateral=null,CourseVisual3D? visual=null)
        => new(id,from,to,lateral??RoadWidthRange3D.Full,visual,true);
}

/// <summary>路面に対する通過面の形状。</summary>
public readonly record struct CrossingShape3D(float Radius,float Height)
{
    /// <summary>指定した帯の幅を使い、路面から高さを取る矩形。</summary>
    public static CrossingShape3D Rectangle(float height) => new(0,height);
    /// <summary>底が路面に触れる円。</summary>
    public static CrossingShape3D Circle(float radius) => new(radius,0);
}

/// <summary>空間・固体の形状。箱のサイズは幅・高さ・奥行きの全長。</summary>
public readonly record struct CourseObjectShape3D(Vector3 Size,float Radius)
{
    /// <summary>全寸法から箱を定義する。</summary>
    public static CourseObjectShape3D Box(Vector3 size) => new(size,0);
    /// <summary>半径から球を定義する。</summary>
    public static CourseObjectShape3D Sphere(float radius) => new(new Vector3(2*radius),radius);
}

/// <summary>コース上の判定種別。</summary>
public enum CourseEventKind3D { Floor, Crossing, Volume, Collider, Wall }
/// <summary>車や装飾物の名前付き配置点。角度は路面上方向まわりの度数。</summary>
public sealed record RoadAnchor3D(string Id,float At,float WidthRatio,float Height,float YawDegrees);
/// <summary>コースを生成する前の配置データ。</summary>
public sealed record CourseObject3D(string Id,CourseEventKind3D Kind,float At,float LateralCenter,float Height,
    Vector3 Size,float Radius,RoadWidthRange3D Lateral,CourseVisual3D? Visual);
/// <summary>コース上に解決した配置。Pose は形状の中心、Size は全寸法。</summary>
public sealed record CourseFixture3D(string Id,CourseEventKind3D Kind,CoursePose3D Pose,Vector3 Size,float Radius,
    CourseVisual3D? Visual,float At,RoadWidthRange3D Lateral);

/// <summary>生成前のコース設計。生成済みコースの配置には変更を反映しない。</summary>
public sealed class RoadLayout3D
{
    readonly List<RoadWall3D> walls = new();
    readonly List<CourseFloorEvent3D> floors = new();
    readonly List<RoadAnchor3D> anchors = new();
    readonly List<CourseObject3D> objects = new();
    readonly Dictionary<string,int> order = new(StringComparer.Ordinal);
    bool frozen;
    public IReadOnlyList<RoadWall3D> Walls { get; }
    public IReadOnlyList<CourseFloorEvent3D> Floors { get; }
    public IReadOnlyList<RoadAnchor3D> Anchors { get; }
    public IReadOnlyList<CourseObject3D> Objects { get; }

    /// <summary>空の設計を作成する。</summary>
    public RoadLayout3D()
    {
        Walls=walls.AsReadOnly(); Floors=floors.AsReadOnly();
        Objects=objects.AsReadOnly(); Anchors=anchors.AsReadOnly();
    }

    internal int Order(string id) => order.TryGetValue(id,out int n) ? n : int.MaxValue;
    void Register(string id)
    {
        if(frozen) throw new InvalidOperationException("Frozen course layout");
        if(string.IsNullOrWhiteSpace(id) || !order.TryAdd(id,order.Count))
            throw new ArgumentException("Invalid or duplicate placement ID: "+id);
    }

    /// <summary>路肩壁を登録する。無名なら登録順から ID を生成する。</summary>
    public void AddWall(RoadWall3D wall)
    {
        if(string.IsNullOrEmpty(wall.Id)) wall=wall with {Id="wall-"+walls.Count};
        Register(wall.Id); walls.Add(wall);
    }

    /// <summary>床イベントを登録する。</summary>
    public void AddFloor(CourseFloorEvent3D floor) { Register(floor.Id); floors.Add(floor); }

    /// <summary>距離と横幅比で床を登録する。</summary>
    public void AddFloor(string id,float from,float to,RoadWidthRange3D? lateral=null,CourseVisual3D? visual=null)
        => AddFloor(CourseFloorEvent3D.ByDistance(id,from,to,lateral,visual));

    /// <summary>円・矩形の通過面を登録する。</summary>
    public void AddCrossing(string id,float at,RoadWidthRange3D lateral,CrossingShape3D shape,CourseVisual3D? visual=null)
    {
        lateral.Validate();
        if(!float.IsFinite(2*shape.Radius+shape.Height) || !((shape.Radius>0 && shape.Height==0)||(shape.Radius==0 && shape.Height>0)))
            throw new ArgumentOutOfRangeException(nameof(shape));
        Register(id);
        float h=shape.Radius>0 ? 2*shape.Radius : shape.Height;
        objects.Add(new(id,CourseEventKind3D.Crossing,at,(lateral.From+lateral.To)/2,h/2,
            new Vector3(shape.Radius*2,h,0),shape.Radius,lateral,visual));
    }

    /// <summary>止まらず通過できる立体範囲を登録する。高さは中心位置。</summary>
    public void AddVolume(string id,float at,float lateralCenter,CourseObjectShape3D shape,float? height=null,CourseVisual3D? visual=null)
        => AddObject(id,at,lateralCenter,shape,height,visual,CourseEventKind3D.Volume);

    /// <summary>固体を登録する。高さを省略した場合は底を路面に載せる。</summary>
    public void AddCollider(string id,float at,float lateralCenter,CourseObjectShape3D shape,float? height=null,CourseVisual3D? visual=null)
        => AddObject(id,at,lateralCenter,shape,height,visual,CourseEventKind3D.Collider);

    void AddObject(string id,float at,float lateralCenter,CourseObjectShape3D shape,float? height,CourseVisual3D? visual,CourseEventKind3D kind)
    {
        if(!(shape.Size.X>0 && shape.Size.Y>0 && shape.Size.Z>0 && shape.Radius>=0 &&
            float.IsFinite(shape.Size.LengthSquared()) && float.IsFinite(shape.Radius)) ||
            (shape.Radius>0 && shape.Size!=new Vector3(2*shape.Radius))) throw new ArgumentOutOfRangeException(nameof(shape));
        Register(id);
        objects.Add(new(id,kind,at,lateralCenter,height??shape.Size.Y/2,shape.Size,shape.Radius,RoadWidthRange3D.Full,visual));
    }

    /// <summary>名前付き地点を登録する。</summary>
    public void AddAnchor(string id,float at,float widthRatio=.5f,float height=0,float yawDegrees=0)
    {
        Register(id); anchors.Add(new(id,at,widthRatio,height,yawDegrees));
    }

    /// <summary>指定距離で固定した配置の複製を生成する。</summary>
    internal RoadLayout3D Snapshot(IEnumerable<CourseFloorEvent3D>? extras,Func<int,float> point,float length,bool loop)
    {
        var copy=new RoadLayout3D();
        foreach(var pair in order) copy.order.Add(pair.Key,pair.Value);
        float Distance(float d,bool byPoints=false)
        {
            if(byPoints)
            {
                if(!float.IsInteger(d)) throw new ArgumentOutOfRangeException(nameof(d));
                d=point(checked((int)d));
            }
            if(!(d>=0 && d<=length)) throw new ArgumentOutOfRangeException(nameof(d));
            return d;
        }
        void Check(float a,float b,string id)
        {
            if(a==b || (a>b && (!loop || (a==length && b==0)))) throw new ArgumentException("Empty or reversed range: "+id);
        }
        static void ValidateVisual(CourseVisual3D? v)
        {
            if(v!=null && (string.IsNullOrWhiteSpace(v.AssetName)||!(v.RepeatMeters>=0 && v.Length>=0 && float.IsFinite(v.Length+v.RepeatMeters))))
                throw new ArgumentException("Invalid visual");
        }
        foreach(var w in walls)
        {
            float a=Distance(w.From,w.ByPoints), b=Distance(w.To,w.ByPoints);
            Check(a,b,w.Id);
            if(!(w.Height>0 && w.Thickness>0 && float.IsFinite(w.Height+w.Thickness)) ||
               w.Edge==0 || (w.Edge & ~RoadEdge3D.Both)!=0 || string.IsNullOrWhiteSpace(w.StyleId)) throw new ArgumentException(w.Id);
            if(loop && a==length) a=0;
            float end=b<a?length+b:b;
            foreach(var p in copy.walls)
            {
                if((p.Edge&w.Edge)==0) continue;
                float hi=p.To<p.From?p.To+length:p.To;
                if((p.From<end && a<hi) || p.From+length<end || a+length<hi)
                    throw new ArgumentException("Overlapping walls: "+w.Id);
            }
            copy.walls.Add(w with {From=a,To=b,ByPoints=false});
        }
        void AddResolved(CourseFloorEvent3D f)
        {
            float a=Distance(f.From,f.ByPoints), b=Distance(f.To,f.ByPoints);
            Check(a,b,f.Id); f.Lateral.Validate(); ValidateVisual(f.Visual);
            copy.floors.Add(f with {From=loop && a==length ? 0:a,To=b,ByPoints=false});
        }
        foreach(var f in floors) AddResolved(f);
        if(extras!=null) foreach(var f in extras) { copy.Register(f.Id); AddResolved(f); }
        foreach(var o in objects)
        {
            Distance(o.At); ValidateVisual(o.Visual);
            copy.objects.Add(o with {At=loop && o.At==length ? 0:o.At});
        }
        foreach(var a in anchors)
        {
            Distance(a.At);
            if(!float.IsFinite(a.YawDegrees)) throw new ArgumentException(a.Id);
            copy.anchors.Add(a with { At=loop && a.At==length ? 0:a.At });
        }
        copy.frozen=true;
        return copy;
    }
}

public sealed partial class GeneratedCourse3D
{
    readonly Dictionary<string,CoursePose3D> anchorPoses=new(StringComparer.Ordinal);
    /// <summary>配置された通過面・空間・衝突物の解決済み姿勢。</summary>
    public IReadOnlyList<CourseFixture3D> Fixtures {get; private set;} = Array.Empty<CourseFixture3D>();
    /// <summary>名前付きの配置姿勢を取得する。</summary>
    public bool TryGetAnchor(string id,out CoursePose3D pose) => anchorPoses.TryGetValue(id,out pose);

    internal void ResolveLayout(CourseBuildOptions3D options)
    {
        var result=new List<CourseFixture3D>();
        foreach(var a in Layout.Anchors)
        {
            if(!TrySampleRoadSurface(a.At,a.WidthRatio,a.Height,out var p)) throw new ArgumentException(a.Id);
            var q=Quaternion.CreateFromAxisAngle(p.Up,MathHelper.ToRadians(a.YawDegrees));
            anchorPoses.Add(a.Id,new CoursePose3D(p.Position,Vector3.Transform(p.Forward,q),Vector3.Transform(p.Right,q),p.Up,p.FaceId));
        }
        foreach(var o in Layout.Objects)
        {
            if(!TrySampleRoadSurface(o.At,o.LateralCenter,o.Height,out var p)) throw new ArgumentException(o.Id);
            Vector3 size=o.Size;
            if(o.Kind==CourseEventKind3D.Crossing && o.Radius==0)
                size.X=WidthAt(o.At)*(o.Lateral.To-o.Lateral.From);
            result.Add(new(o.Id,o.Kind,p,size,o.Radius,o.Visual,o.At,o.Lateral));
        }
        Fixtures=result.AsReadOnly();
    }
}

/// <summary>固体を三角形化して衝突ワールド用の面を生成する。</summary>
internal static class CourseColliderGeometry3D
{
    internal static void Build(CourseFixture3D f,Action<Vector3,Vector3,Vector3> emit)
    {
        var p=f.Pose;
        Vector3 Point(float x,float y,float z) => p.Position+x*p.Right+y*p.Up+z*p.Forward;
        void Face(Vector3 a,Vector3 b,Vector3 c)
        {
            if(Vector3.Dot(Vector3.Cross(b-a,c-a),a-p.Position)>0) emit(a,b,c);
            else emit(a,c,b);
        }
        if(f.Radius>0)
        {
            const int slices=16, stacks=8;
            Vector3 Ring(int i,int j)
            {
                float u=(i%slices)*MathHelper.TwoPi/slices, v=(j-stacks/2)*MathF.PI/stacks;
                float r=j==0 || j==stacks ? 0 : f.Radius*MathF.Cos(v);
                return Point(r*MathF.Cos(u),f.Radius*MathF.Sin(v),r*MathF.Sin(u));
            }
            for(int i=0;i<slices;i++) for(int j=0;j<stacks;j++)
            {
                var a=Ring(i,j); var b=Ring(i+1,j); var c=Ring(i+1,j+1); var d=Ring(i,j+1);
                if(j!=0) Face(a,b,c);
                if(j!=stacks-1) Face(a,c,d);
            }
            return;
        }
        Vector3 h=f.Size/2;
        Vector3 Corner(int i) => Point((i&1)==0?-h.X:h.X,(i&2)==0?-h.Y:h.Y,(i&4)==0?-h.Z:h.Z);
        for(int axis=0;axis<3;axis++) for(int s=0;s<2;s++)
        {
            int i=s<<axis,u=1<<((axis+1)%3),v=1<<((axis+2)%3);
            Face(Corner(i),Corner(i|u),Corner(i|u|v));
            Face(Corner(i),Corner(i|u|v),Corner(i|v));
        }
    }
}
