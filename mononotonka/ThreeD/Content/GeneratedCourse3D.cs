#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Mononotonka;

/// <summary>コース上の位置と正規直交基底。中心線照会時は代表面の番号。</summary>
public readonly record struct CoursePose3D(Vector3 Position,Vector3 Forward,Vector3 Right,Vector3 Up,int FaceId);
/// <summary>ヒットした路面上の距離(m)と横幅比。管の横幅比は周方向の割合。</summary>
public readonly record struct CourseLocation3D(float Distance,float WidthRatio,int FaceId,string SegmentId);

/// <summary>同じ外観で描ける三角形群。生成後は配列を変更せず使用する。</summary>
public sealed record CourseMeshPart3D(string StyleId,VertexPositionNormalTexture[] Vertices,int[] Indices,bool IsDecal)
{
    /// <summary>描画メッシュを作る。使用終了時は呼び出し側で破棄する。</summary>
    public Mesh3D CreateMesh(TonGraphics3D graphics,Color? color=null)=>graphics.CreateMesh(Vertices,Indices,color);
}

/// <summary>制御点から生成したコース。距離テーブル、判定と表示用の各部品を共有する。</summary>
public sealed partial class GeneratedCourse3D
{
    readonly CourseFrame3D[] frames;
    readonly float[] control;
    readonly int columns;
    readonly Dictionary<int,string> solids = new();
    /// <summary>GPU を必要としない衝突用の形状・属性。</summary>
    public Course3D Course { get; }
    /// <summary>表示用の部品。上描きは末尾。</summary>
    public IReadOnlyList<CourseMeshPart3D> Parts { get; }
    /// <summary>生成時に確定した配置。</summary>
    public RoadLayout3D Layout { get; }
    /// <summary>走行面の種類。</summary>
    public RoadSide3D Side { get; }
    /// <summary>周回する場合は true。</summary>
    public bool IsLoop { get; }
    /// <summary>中心線の全長(m)。</summary>
    public float Length { get; }
    /// <summary>通過点の個数。</summary>
    public int ControlPointCount => control.Length;
    /// <summary>生成に成功したが、カーブが急な箇所などを示す。</summary>
    public IReadOnlyList<string> Warnings => warnings.AsReadOnly();
    readonly List<string> warnings=[];
    /// <summary>通過点を中心線距離に変換する。</summary>
    public float GetControlPointDistance(int index)=> (uint)index<(uint)control.Length?control[index]:throw new ArgumentOutOfRangeException(nameof(index));
    /// <summary>壁・障害物の面から配置 ID を得る。</summary>
    public bool TryGetColliderId(int faceId,out string id)=>solids.TryGetValue(faceId,out id!);
    /// <summary>初期化時に全体を単色メッシュにする。終了時は呼び出し側で破棄する。</summary>
    public Mesh3D CreateMesh(TonGraphics3D graphics,Color color)
    {
        var v=new List<VertexPositionNormalTexture>();
        var ix=new List<int>();
        foreach(var part in Parts)
        {
            if(part.IsDecal)continue;
            foreach(int i in part.Indices)ix.Add(v.Count+i);
            v.AddRange(part.Vertices);
        }
        return graphics.CreateMesh(v.ToArray(),ix.ToArray(),color);
    }
    /// <summary>区間を二分探索する。端点を最後の区間に含める。</summary>
    static int Row(CourseFrame3D[] data,float distance)
    {
        int lo=0,hi=data.Length-1;
        while(hi-lo>1)
        {
            int mid=(lo+hi)/2;
            if(data[mid].S<=distance)lo=mid; else hi=mid;
        }
        return lo;
    }
    /// <summary>端点の扱いを統一した断面照会。</summary>
    CourseFrame3D Lookup(float distance,out int row)
    {
        if(!float.IsFinite(distance))throw new ArgumentOutOfRangeException(nameof(distance));
        float d=IsLoop?distance%Length:Math.Clamp(distance,0,Length);
        if(d<0)d+=Length;
        row=Row(frames,d);
        return frames[row].At(frames[row+1],d);
    }
    /// <summary>中心線上の向きと位置を照会する。パイプの場合は管軸を返す。</summary>
    public CoursePose3D Sample(float distance)
    {
        var f=Lookup(distance,out int i);
        return new(f.P,f.F,f.R,f.U,i*columns*2);
    }
    /// <summary>道路の全幅または管の直径を返す。</summary>
    public float WidthAt(float distance)=>Lookup(distance,out _).W;
    /// <summary>三角形の対角線を考慮した路面の位置。中央線断面を単に横に延ばすのではない。</summary>
    public bool TrySampleRoadSurface(float distance,float widthRatio,float height,out CoursePose3D pose)
    {
        pose=default;
        if(Side!=RoadSide3D.Flat||!float.IsFinite(distance)||!float.IsFinite(height)||!(widthRatio>=0&&widthRatio<=1)
            || !IsLoop&&(distance<0||distance>Length))return false;
        var f=Lookup(distance,out int i);
        var a=frames[i];var b=frames[i+1];
        float t=(f.S-a.S)/(b.S-a.S), u=widthRatio;
        var left=a.P-a.R*(a.W/2);var right=b.P+b.R*(b.W/2);
        var p=u>=t?left*(1-u)+(a.P+a.R*(a.W/2))*(u-t)+right*t:
            left*(1-t)+(b.P-b.R*(b.W/2))*(t-u)+right*u;
        pose=new(p+height*f.U,f.F,f.R,f.U,i*2+(u>=t?0:1));
        return true;
    }
    /// <summary>パイプの走行面に沿った位置と向きを、実際の衝突三角形から求めます。</summary>
    /// <param name="distance">中心線に沿った距離 (m)。ループでは一周の長さで折り返します。</param>
    /// <param name="circumferenceRatio">断面の周方向比 (0～1)。0 は断面の上方向、0.25 は右方向。1 は 0 と同じ位置です。</param>
    /// <param name="height">走行面の法線に沿った高さ (m)。正値は外側走行で管の外へ、内側走行で管の内へ離します。</param>
    /// <param name="pose">面番号と、走行面上の向きに基づく正規直交姿勢。高さ 0 の位置はそのまま <see cref="TryLocate(int,Vector3,out CourseLocation3D)"/> に渡せます。</param>
    /// <returns>パイプで入力が有効、かつ有限の姿勢が得られた場合は true。非ループではコース外の距離を拒否します。</returns>
    public bool TrySamplePipeSurface(float distance,float circumferenceRatio,float height,out CoursePose3D pose)
    {
        pose=default;
        if(Side==RoadSide3D.Flat||!float.IsFinite(distance)||!float.IsFinite(height)
            || !(circumferenceRatio>=0&&circumferenceRatio<=1)
            || !IsLoop&&(distance<0||distance>Length))return false;

        var f=Lookup(distance,out int row);
        float t=Math.Clamp((f.S-frames[row].S)/(frames[row+1].S-frames[row].S),0,1);
        // 1 未満の比率を単精度の丸めで継ぎ目の外へ出さない。
        double around=circumferenceRatio==1?0:(double)circumferenceRatio*columns;
        int col=(int)around;
        float u=(float)(around-col);
        bool first=u>=t;
        int faceId=(row*columns+col)*2+(first?0:1);
        var face=Course.Faces[faceId];
        var indices=face.Indices;
        var vertices=Course.Vertices;

        // TryLocate の面内座標の逆写像。内側面はメッシュ生成時に頂点順が反転する。
        float beta=first?u-t:u;
        float gamma=first?t:t-u;
        if(Side==RoadSide3D.Inside)(beta,gamma)=(gamma,beta);
        var a=vertices[indices[0]];
        var point=a+(vertices[indices[1]]-a)*beta+(vertices[indices[2]]-a)*gamma;
        var up=face.Normal;
        var position=point+height*up;
        var right=Vector3.Normalize(Vector3.Cross(f.F,up));
        var forward=Vector3.Cross(up,right);
        if(!Geometry3D.Finite(position)||!Geometry3D.Unit(right))return false;
        pose=new(position,forward,right,up,faceId);
        return true;
    }
    /// <summary>同じコースでの接地結果を距離と横幅比に変換する。</summary>
    public bool TryLocate(SurfaceContact3D contact,out CourseLocation3D location)
        => TryLocate(contact.FaceId,contact.Point,out location);
    /// <summary>面番号と面上の点で位置を求める。三角形の外では最近傍に再投影しない。</summary>
    public bool TryLocate(int faceId,Vector3 point,out CourseLocation3D location)
    {
        location=default;
        if((uint)faceId>=(uint)((frames.Length-1)*columns*2)||!Geometry3D.Finite(point))return false;
        var face=Course.Faces[faceId];var ix=face.Indices;var v=Course.Vertices;
        var a=v[ix[0]];var b=v[ix[1]];var c=v[ix[2]];
        var n=face.Normal;
        var area=Vector3.Dot(n,Vector3.Cross(b-a,c-a));
        float beta=Vector3.Dot(n,Vector3.Cross(point-a,c-a))/area;
        float gamma=Vector3.Dot(n,Vector3.Cross(b-a,point-a))/area;
        if(!float.IsFinite(beta+gamma)||beta<-.002f||gamma<-.002f||beta+gamma>1.002f||MathF.Abs(Vector3.Dot(point-a,n))>.005f)return false;
        if(Side==RoadSide3D.Inside)(beta,gamma)=(gamma,beta);
        int row=faceId/2/columns,col=faceId/2%columns;
        float t=(faceId&1)==0?gamma:beta+gamma;
        float u=(faceId&1)==0?beta+gamma:beta;
        float s=MathHelper.Lerp(frames[row].S,frames[row+1].S,Math.Clamp(t,0,1));
        location=new(IsLoop&&s>=Length?0:s,(col+Math.Clamp(u,0,1))/columns,faceId,face.SegmentId);
        return true;
    }
    /// <summary>断面を確定し、走行面、配置、判定形状の順に構築する。</summary>
    internal GeneratedCourse3D(RoadPoint3D[] points,bool loop,RoadSide3D side,CourseBuildOptions3D options)
    {
        Side=side;IsLoop=loop;
        columns=side==RoadSide3D.Flat?1:options.RadialSegments;
        if((side!=RoadSide3D.Flat && columns<3)||columns>4096||!(options.RoadThickness>=0&&options.RepeatMeters>0
            && options.WidthRepeatMeters>=0&&float.IsFinite(options.RoadThickness+options.RepeatMeters+options.WidthRepeatMeters)))
            throw new ArgumentException("円周分割数・厚さ・繰り返し長が不正です。");
        control=new float[points.Length];
        var original=CourseFrame3D.Build(points,loop,options,control);
        Length=original[^1].S;
        Layout=(options.RoadLayout??new RoadLayout3D()).Snapshot(options.FloorEvents,GetControlPointDistance,Length,IsLoop);
        var cuts=new SortedSet<float>(original.Select(x=>x.S));
        var ranges=new List<CourseSurfaceRange3D>();
        foreach(var r in options.Surfaces)
        {
            float a=r.ByPoints?GetControlPointDistance((int)r.From):r.From,b=r.ByPoints?GetControlPointDistance((int)r.To):r.To;
            if(!(a>=0&&a<Length&&b>=0&&b<=Length&&a!=b&&(a<b||loop)))throw new ArgumentException("物理区間の指定が不正です。");
            cuts.Add(a);cuts.Add(b);ranges.Add(r with {From=a,To=b,ByPoints=false});
        }
        foreach(var w in Layout.Walls){cuts.Add(w.From);cuts.Add(w.To);}
        if((long)cuts.Count*columns>1000000)throw new ArgumentException("断面の分割上限を超えています。");
        frames=cuts.Select(s=>{int k=Row(original,s);return original[k].At(original[k+1],s);}).ToArray();
        ResolveLayout(options);
        var mesh=new CourseGeometryBuilder3D(this,frames,columns,options,solids,warnings);
        (Course,Parts)=mesh.Build(ranges);
    }
}
