#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;

namespace Mononotonka;

/// <summary>路面の上面中央と全幅(m)、右上がりを正とする傾斜角(度)。</summary>
public readonly record struct RoadPoint3D(Vector3 Position, float Width, float BankDegrees = 0);

/// <summary>路面の物理係数および外観の区間指定。終点を含まない。</summary>
public sealed record CourseSurfaceRange3D(float From, float To, float? LateralGrip, float? AdhesionMax, string? StyleId, bool ByPoints)
{
    /// <summary>距離(m)で上書き範囲を指定する。</summary>
    public static CourseSurfaceRange3D ByDistance(float from, float to, float? lateralGrip=null, float? adhesionMax=null, string? styleId=null)
        => new(from,to,lateralGrip,adhesionMax,styleId,false);
    /// <summary>通過点番号で上書き範囲を指定する。</summary>
    public static CourseSurfaceRange3D BetweenPoints(int fromIndex,int toIndex,float? lateralGrip=null,float? adhesionMax=null,string? styleId=null)
        => new(fromIndex,toIndex,lateralGrip,adhesionMax,styleId,true);
}

/// <summary>生成時のみ参照する設定。距離は m、角度は度。</summary>
public sealed class CourseBuildOptions3D
{
    /// <summary>吸着加速度上限。省略時は道路60、パイプ800。</summary>
    public float? AdhesionMax { get; init; }
    /// <summary>横速度減衰率。</summary>
    public float LateralGrip { get; init; } = 7;
    /// <summary>区間ごとの係数と外観。</summary>
    public IReadOnlyList<CourseSurfaceRange3D> Surfaces { get; init; } = [];
    /// <summary>路面上のイベント。</summary>
    public IReadOnlyList<CourseFloorEvent3D> FloorEvents { get; init; } = [];
    /// <summary>通常コースの配置。</summary>
    public RoadLayout3D? RoadLayout { get; init; }
    /// <summary>始点のバンク適用前の上方向。</summary>
    public Vector3 InitialUp { get; init; } = Vector3.Up;
    /// <summary>道路下面までの装飾用の厚み。</summary>
    public float RoadThickness { get; init; }
    /// <summary>パイプ円周の分割数。</summary>
    public int RadialSegments { get; init; } = 16;
    /// <summary>進行方向の希望反復長。</summary>
    public float RepeatMeters { get; init; } = 10;
    /// <summary>閉路の柄を整数回に合わせる。</summary>
    public bool FitLoop { get; init; } = true;
    /// <summary>横の反復長。0なら全幅に一枚。</summary>
    public float WidthRepeatMeters { get; init; }
    /// <summary>断面間の最大距離。</summary>
    public float MaxStep { get; init; } = 3;
    /// <summary>弦からの許容偏差。</summary>
    public float MaxError { get; init; } = 0.03f;
    /// <summary>接線とバンクの一ステップの最大変化角。</summary>
    public float MaxAngleDegrees { get; init; } = 6;
    /// <summary>路面の既定外観。</summary>
    public string RoadStyleId { get; init; } = "road";
    /// <summary>側面の外観。</summary>
    public string SideStyleId { get; init; } = "side";
    /// <summary>裏面の外観。</summary>
    public string BottomStyleId { get; init; } = "bottom";
}

/// <summary>通過点から描画・判定に共通の静的コースを生成する。</summary>
public static class CourseBuilder3D
{
    /// <summary>半径(m)を指定して管を作る。閉路では始点を重複させない。</summary>
    public static GeneratedCourse3D CreatePipe(IReadOnlyList<Vector3> points,float radius,bool loop=false,
        RoadSide3D side=RoadSide3D.Outside,CourseBuildOptions3D? options=null)
    {
        if (side is not (RoadSide3D.Outside or RoadSide3D.Inside) || options?.RoadLayout != null)
            throw new ArgumentException("パイプには内外の指定が必要で、通常道路の配置は使用できません。");
        return new(points.Select(p => new RoadPoint3D(p,2*radius)).ToArray(),loop,side,options??new());
    }
    /// <summary>全幅と傾きを固定して道路を作る。</summary>
    public static GeneratedCourse3D CreateRoad(IReadOnlyList<Vector3> points,float width,float bankDegrees=0,
        bool loop=false,CourseBuildOptions3D? options=null)
        => CreateRoad(points.Select(p => new RoadPoint3D(p,width,bankDegrees)).ToArray(), loop, options);
    /// <summary>通過点ごとの全幅と傾きを補間して道路を作る。</summary>
    public static GeneratedCourse3D CreateRoad(IReadOnlyList<RoadPoint3D> points,bool loop=false,CourseBuildOptions3D? options=null)
        => new(points.ToArray(),loop,RoadSide3D.Flat,options??new());
}

/// <summary>中心線上の断面。補間後も向きを直交化する。</summary>
internal readonly record struct CourseFrame3D(float S,Vector3 P,Vector3 F,Vector3 U,float W,float Bank)
{
    internal Vector3 R => Vector3.Cross(F,U);
    /// <summary>指定距離での補間断面。</summary>
    internal CourseFrame3D At(CourseFrame3D other,float s)
    {
        if(s==S)return this;
        if(s==other.S)return other;
        float t=(s-S)/(other.S-S);
        var f=Vector3.Normalize(Vector3.Lerp(F,other.F,t));
        var u=Vector3.Lerp(U,other.U,t);
        return new(s,Vector3.Lerp(P,other.P,t),f,Vector3.Normalize(u-f*Vector3.Dot(u,f)),MathHelper.Lerp(W,other.W,t),0);
    }
    /// <summary>求心性 Catmull–Rom。接線角・弦誤差・バンク角に応じて分割する。</summary>
    internal static CourseFrame3D[] Build(RoadPoint3D[] p,bool loop,CourseBuildOptions3D o,float[] control)
    {
        int n=p.Length;
        if(n<(loop?3:2) || !Geometry3D.Finite(o.InitialUp) || !(o.InitialUp.LengthSquared()>0)
            || !float.IsFinite(o.MaxStep+o.MaxError+o.MaxAngleDegrees) || o.MaxStep<=0 || o.MaxError<=0
            || o.MaxAngleDegrees<=0 || o.MaxAngleDegrees>90)throw new ArgumentException("点数または分割設定が不正です。");
        for(int i=0;i<n;i++)
        {
            var q=p[i];
            if(!Geometry3D.Finite(q.Position)||!float.IsFinite(q.Width)||q.Width<=0||!float.IsFinite(q.BankDegrees)
                || (loop||i>0)&&Vector3.DistanceSquared(q.Position,p[(i+n-1)%n].Position)<1e-10f)
                throw new ArgumentException($"通過点 {i}: 座標・幅・傾きまたは隣接点重複を確認してください。");
        }
        Vector3 Point(int i)=> loop?p[(i+n)%n].Position:i<0?2*p[0].Position-p[1].Position:i>=n?2*p[^1].Position-p[^2].Position:p[i].Position;
        var list=new List<CourseFrame3D>();
        float angle=MathHelper.ToRadians(o.MaxAngleDegrees);
        for(int i=0;i<(loop?n:n-1);i++)
        {
            int j=(i+1)%n;
            Vector3 a=Point(i-1), b=Point(i), c=Point(i+1), d=Point(i+2);
            float h=MathF.Sqrt(Vector3.Distance(a,b)), k=MathF.Sqrt(Vector3.Distance(b,c)), l=MathF.Sqrt(Vector3.Distance(c,d));
            Vector3 m=k*((b-a)/h-(c-a)/(h+k)+(c-b)/k), v=k*((c-b)/k-(d-b)/(k+l)+(d-c)/l);
            float delta=MathF.IEEERemainder(p[j].BankDegrees-p[i].BankDegrees,360);
            if(!float.IsFinite(delta)||MathF.Abs(delta)==180)throw new ArgumentException($"区間 {i}: バンクの中間点が必要です。");
            CourseFrame3D Eval(float t)
            {
                float r=1-t;
                var f=Vector3.Normalize(6*t*r*(c-b)+r*(1-3*t)*m+t*(3*t-2)*v);
                if(!Geometry3D.Finite(f))throw new ArgumentException($"区間 {i}: 接線が消失しました。");
                var pos=b+(c-b)*(t*t*(3-2*t))+t*r*(r*m-t*v);
                return new(0,t==1?c:pos,f,default,MathHelper.Lerp(p[i].Width,p[j].Width,t),MathHelper.ToRadians(p[i].BankDegrees+delta*t));
            }
            void Split(float lo,float hi,CourseFrame3D x,CourseFrame3D y,int depth)
            {
                if(depth>18||list.Count>100000)throw new ArgumentException($"区間 {i}: 分割上限を超えました。");
                float mid=(lo+hi)*.5f;
                var z=Eval(mid);
                float len=Vector3.Distance(x.P,y.P);
                if(len>o.MaxStep || MathF.Abs(y.Bank-x.Bank)>angle || Vector3.Dot(x.F,y.F)<MathF.Cos(angle)
                    || Vector3.Dot(x.F,z.F)<MathF.Cos(angle) || Vector3.Dot(y.F,z.F)<MathF.Cos(angle)
                    || Vector3.Distance(z.P,(x.P+y.P)*.5f)>o.MaxError)
                {
                    Split(lo,mid,x,z,depth+1);
                    Split(mid,hi,z,y,depth+1);
                    return;
                }
                float s=list[^1].S+len;
                if(!float.IsFinite(s)||s<=list[^1].S)throw new ArgumentException($"区間 {i}: 距離が不正です。");
                list.Add(y with { S=s });
            }
            if(i==0)list.Add(Eval(0));
            control[i]=list[^1].S;
            Split(0,1,Eval(0),Eval(1),0);
        }
        if(!loop)control[^1]=list[^1].S;
        var f0=list[0].F;
        var up=Vector3.Normalize(o.InitialUp);
        if(MathF.Abs(Vector3.Dot(f0,up))>.99999f)up=MathF.Abs(f0.X)<.8f?Vector3.Right:Vector3.Up;
        // 直前の接線から最小回転で運び、真上でも反転させない。
        for(int i=0;i<list.Count;i++)
        {
            var x=list[i];
            if(i>0)
            {
                var prev=list[i-1].F;
                var cross=Vector3.Cross(prev,x.F);
                up=Vector3.Transform(up,Quaternion.Normalize(new Quaternion(cross,1+Vector3.Dot(prev,x.F))));
            }
            up=Vector3.Normalize(up-x.F*Vector3.Dot(up,x.F));
            list[i]=x with {U=up};
        }
        float correction=loop?MathF.Atan2(Vector3.Dot(f0,Vector3.Cross(up,list[0].U)),Vector3.Dot(up,list[0].U)):0;
        for(int i=0;i<list.Count;i++)
        {
            var x=list[i];
            list[i]=x with { U=Vector3.Transform(x.U,Quaternion.CreateFromAxisAngle(x.F,correction*(x.S/list[^1].S)-x.Bank)) };
        }
        if(loop)list[^1]=list[0] with {S=list[^1].S};
        return list.ToArray();
    }
}
