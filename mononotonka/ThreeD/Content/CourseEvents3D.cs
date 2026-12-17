#nullable enable
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace Mononotonka;

/// <summary>進入・滞在・退出・面通過・固体接触の順に対応する。</summary>
public enum CourseEventPhase3D { Enter, Stay, Exit, Cross, Hit }

/// <summary>1回の移動に対する通知。Fraction は更新内の割合、Seconds は Stay の区間滞在時間。</summary>
public readonly record struct CourseEvent3D(string Id, CourseEventKind3D Kind, CourseEventPhase3D Phase,
    float Fraction, float Seconds, bool IsForward);

/// <summary>車体1台分のイベント履歴。ゲーム上の効果や周回ルールには関与しない。</summary>
public sealed class CourseEventTracker3D
{
    readonly GeneratedCourse3D track;
    readonly float radius;
    readonly bool reportedOnly;
    readonly List<CourseEvent3D> events = new();
    readonly int[] sides;
    readonly HashSet<string> contacts = new(StringComparer.Ordinal);
    readonly Comparison<CourseEvent3D> compare;
    Vector3 previous;
    CourseLocation3D? lastGround;
    bool ready;
    string? lastHit;
    const float PlaneTolerance=.001f;

    /// <summary>車体の球半径（m）を登録する。床と通過面は基準点で判定する。</summary>
    /// <remarks>useReportedHitsOnly を有効にすると、固体は物理側が渡した hitId だけを接触とする。</remarks>
    public CourseEventTracker3D(GeneratedCourse3D track,float vehicleRadius=0,bool useReportedHitsOnly=false)
    {
        this.track=track??throw new ArgumentNullException(nameof(track));
        if(!(vehicleRadius>=0 && float.IsFinite(vehicleRadius))) throw new ArgumentOutOfRangeException(nameof(vehicleRadius));
        reportedOnly=useReportedHitsOnly; radius=vehicleRadius; sides=new int[track.Fixtures.Count];
        compare=Compare;
    }

    /// <summary>移動前の履歴を捨てる。復帰時は位置と接地情報を渡し直す。</summary>
    public void Reset(Vector3 position,CourseLocation3D? ground=null)
    {
        ready=true; previous=position; lastGround=ground; lastHit=null;
        events.Clear(); contacts.Clear();
        for(int i=0;i<sides.Length;i++)
        {
            var f=track.Fixtures[i];
            sides[i]=Side(Vector3.Dot(position-f.Pose.Position,f.Pose.Forward));
            if(!reportedOnly && f.Kind==CourseEventKind3D.Collider && Inside(Local(position,f.Pose),f)) contacts.Add(f.Id);
        }
    }

    /// <summary>移動後の中心、接地位置（空中は null）、秒数と衝突面の配置IDから通知する。結果は次の更新まで有効。</summary>
    public IReadOnlyList<CourseEvent3D> Update(Vector3 position,CourseLocation3D? ground,float dt,string? hitId=null)
    {
        if(!(dt>=0 && float.IsFinite(dt))) throw new ArgumentOutOfRangeException(nameof(dt));
        if(!ready) { Reset(position,ground); return events; }
        events.Clear();
        foreach(var f in track.Layout.Floors) Floor(f,ground,dt);
        bool matched=false;
        for(int i=0;i<sides.Length;i++)
        {
            var f=track.Fixtures[i];
            var a=Local(previous,f.Pose); var b=Local(position,f.Pose);
            if(f.Kind==CourseEventKind3D.Crossing)
            {
                int side=Side(b.Z), old=sides[i];
                if(side==0) continue;
                sides[i]=side;
                if(old==0 || side==old) continue;
                float t=Math.Clamp(-a.Z/(b.Z-a.Z),0,1);
                Vector3 p=Vector3.Lerp(a,b,t);
                if(f.Radius>0 ? p.X*p.X+p.Y*p.Y<f.Radius*f.Radius :
                   MathF.Abs(p.X)<=f.Size.X/2 && MathF.Abs(p.Y)<=f.Size.Y/2)
                    events.Add(new(f.Id,f.Kind,CourseEventPhase3D.Cross,t,0,side>0));
                continue;
            }
            bool start=Inside(a,f), end=Inside(b,f);
            bool swept=Sweep(a,b,f,out float lo,out float hi);
            if(f.Kind==CourseEventKind3D.Collider)
            {
                bool hit=hitId==f.Id; matched|=hit;
                if((hit||(!reportedOnly && swept)) && !contacts.Contains(f.Id))
                    events.Add(new(f.Id,f.Kind,CourseEventPhase3D.Hit,swept?lo:1,0,false));
                if(hit||end && (!reportedOnly||contacts.Contains(f.Id))) contacts.Add(f.Id); else contacts.Remove(f.Id);
            }
            else if(swept) Interval(f.Id,f.Kind,start,end,lo,hi,dt);
        }
        if(!matched && hitId!=null && hitId!=lastHit)
        {
            foreach(var wall in track.Layout.Walls)
                if(wall.Collidable && wall.Id==hitId)
                    events.Add(new(hitId,CourseEventKind3D.Wall,CourseEventPhase3D.Hit,1,0,false));
        }
        lastHit=hitId; lastGround=ground; previous=position;
        events.Sort(compare);
        return events;
    }

    int Compare(CourseEvent3D a,CourseEvent3D b)
    {
        int n=a.Fraction.CompareTo(b.Fraction);
        if(n!=0) return n;
        n=track.Layout.Order(a.Id).CompareTo(track.Layout.Order(b.Id));
        return n!=0?n:a.Phase.CompareTo(b.Phase);
    }

    static int Side(float z) => z>PlaneTolerance?1:z< -PlaneTolerance?-1:0;
    static Vector3 Local(Vector3 p,CoursePose3D pose)
    {
        var q=p-pose.Position;
        return new(Vector3.Dot(q,pose.Right),Vector3.Dot(q,pose.Up),Vector3.Dot(q,pose.Forward));
    }

    void Interval(string id,CourseEventKind3D kind,bool start,bool end,float lo,float hi,float dt)
    {
        if(hi<=lo && !start && !end) return;
        if(!start) events.Add(new(id,kind,CourseEventPhase3D.Enter,lo,0,false));
        if(hi>lo) events.Add(new(id,kind,CourseEventPhase3D.Stay,hi,(hi-lo)*dt,false));
        if(!end) events.Add(new(id,kind,CourseEventPhase3D.Exit,hi,0,false));
    }

    static bool Contains(float x,float lo,float hi,bool inclusive=false)
        => x>=lo && (x<hi || (inclusive && x==hi));

    static bool Clip(float a,float b,float min,float max,ref float lo,ref float hi,bool inclusive=false)
    {
        if(a==b) return Contains(a,min,max,inclusive);
        float u=(min-a)/(b-a),v=(max-a)/(b-a);
        lo=MathF.Max(lo,MathF.Min(u,v)); hi=MathF.Min(hi,MathF.Max(u,v));
        return lo<=hi;
    }

    bool OnFloor(CourseFloorEvent3D f,CourseLocation3D g)
    {
        float s=g.Distance;
        if(track.IsLoop && s==track.Length) s=0;
        return Contains(g.WidthRatio,f.Lateral.From,f.Lateral.To,f.Lateral.To==1)
            && (f.From<f.To ? Contains(s,f.From,f.To):s>=f.From || s<f.To);
    }

    void Floor(CourseFloorEvent3D f,CourseLocation3D? ground,float dt)
    {
        const CourseEventKind3D k=CourseEventKind3D.Floor;
        if(lastGround is not {} a || ground is not {} b)
        {
            if(lastGround is {} old && OnFloor(f,old)) events.Add(new(f.Id,k,CourseEventPhase3D.Exit,0,0,false));
            if(ground is {} next && OnFloor(f,next)) events.Add(new(f.Id,k,CourseEventPhase3D.Enter,1,0,false));
            return;
        }
        float lo=0,hi=1;
        var band=f.Lateral;
        if(!Clip(a.WidthRatio,b.WidthRatio,band.From,band.To,ref lo,ref hi,band.To==1)) return;
        float length=track.Length;
        float x=a.Distance,y=b.Distance;
        if(track.IsLoop)
        {
            if(x==length)x=0;
            if(y==length)y=0;
            if(y-x>length/2)y-=length;
            else if(x-y>length/2)y+=length;
            if(f.From==0 && f.To==length)
            {
                Interval(f.Id,k,OnFloor(f,a),OnFloor(f,b),lo,hi,dt); return;
            }
        }
        int count=track.IsLoop?1:0;
        for(int i=-count;i<=count;i++)
        {
            float l=lo,h=hi,min=f.From+i*length,max=f.To+i*length+(f.From>f.To?length:0);
            if(Clip(x,y,min,max,ref l,ref h))
                Interval(f.Id,k,Contains(x,min,max)&&OnFloor(f,a),Contains(y,min,max)&&OnFloor(f,b),l,h,dt);
        }
    }

    bool Inside(Vector3 p,CourseFixture3D f)
    {
        if(f.Radius>0) return p.LengthSquared()<=(f.Radius+radius)*(f.Radius+radius);
        var h=f.Size/2;
        return Vector3.DistanceSquared(p,Vector3.Clamp(p,-h,h))<=radius*radius;
    }

    // 箱までの距離は軸ごとの面を横切るたびに二次式が変わる。各区間で球の接触時間を解く。
    bool Sweep(Vector3 a,Vector3 b,CourseFixture3D f,out float lo,out float hi)
    {
        var d=b-a;
        lo=1; hi=0;
        var h=f.Radius>0?Vector3.Zero:f.Size/2;
        float r=f.Radius+radius;
        Span<float> cuts=stackalloc float[8];
        cuts[0]=0; cuts[1]=1; int n=2;
        if(f.Radius==0)
        {
            Cuts(a.X,d.X,h.X,cuts,ref n); Cuts(a.Y,d.Y,h.Y,cuts,ref n); Cuts(a.Z,d.Z,h.Z,cuts,ref n);
            cuts[..n].Sort();
        }
        for(int i=1;i<n;i++)
        {
            float start=cuts[i-1],end=cuts[i];
            if(end<=start)continue;
            var p=a+d*((start+end)/2);
            var q=a-Vector3.Clamp(p,-h,h); var v=d;
            if(f.Radius==0)
            {
                if(MathF.Abs(p.X)<=h.X) q.X=v.X=0;
                if(MathF.Abs(p.Y)<=h.Y) q.Y=v.Y=0;
                if(MathF.Abs(p.Z)<=h.Z) q.Z=v.Z=0;
            }
            double aa=Dot(v,v),bb=Dot(v,q),cc=Dot(q,q)-(double)r*r;
            if(aa==0) { if(cc>0) continue; }
            else
            {
                double delta=bb*bb-aa*cc;
                if(delta<0) continue;
                double root=Math.Sqrt(delta);
                start=MathF.Max(start,(float)((-bb-root)/aa));
                end=MathF.Min(end,(float)((-bb+root)/aa));
            }
            if(start>end) continue;
            lo=MathF.Min(lo,start); hi=MathF.Max(hi,end);
        }
        return lo<=hi;
    }

    static double Dot(Vector3 v,Vector3 q) => (double)v.X*q.X+(double)v.Y*q.Y+(double)v.Z*q.Z;

    static void Cuts(float x,float velocity,float half,Span<float> cuts,ref int n)
    {
        if(velocity==0)return;
        float a=(-half-x)/velocity,b=(half-x)/velocity;
        if(a>0 && a<1)cuts[n++]=a;
        if(b>0 && b<1)cuts[n++]=b;
    }
}
