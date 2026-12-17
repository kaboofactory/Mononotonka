#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;

namespace Mononotonka;

internal sealed partial class CourseGeometryBuilder3D
{
    /// <summary>外装四角形を描画し、壁の場合だけ固体面にも追加する。</summary>
    void Panel(string style,Vector3 a,Vector3 b,Vector3 c,Vector3 d,Vector3 outward,
        float start,float end,float height,string? collider=null)
    {
        var g=Group(style);
        Vector3[] p=[a,b,c,d];
        Vector2[] uv=[new(start,0),new(end,0),new(end,height),new(start,height)];
        Triangle(0,1,2);Triangle(0,2,3);
        void Triangle(int i,int j,int k)
        {
            var n=Normal(p[i],p[j],p[k],faces.Count);
            if(Vector3.Dot(n,outward)<0){(j,k)=(k,j);n=-n;}
            g.Add(new(p[i],n,uv[i]));g.Add(new(p[j],n,uv[j]));g.Add(new(p[k],n,uv[k]));
            if(collider!=null)Solid(p[i],p[j],p[k],collider);
        }
    }

    /// <summary>上面とは独立した板厚・側壁。接続点では同一断面の端面を重ねない。</summary>
    void Walls()
    {
        for(int i=0;i<rows.Length-1;i++)
        {
            var a=rows[i];var b=rows[i+1];
            float u=V(a.S),v=V(b.S),t=opt.RoadThickness;
            if(t>0)
                Panel(opt.BottomStyleId,a.P-a.W/2*a.R-t*a.U,b.P-b.W/2*b.R-t*b.U,
                    b.P+b.W/2*b.R-t*b.U,a.P+a.W/2*a.R-t*a.U,-a.U,u,v,1);
            foreach(int sign in new[]{-1,1})
            {
                var edge=sign>0?RoadEdge3D.Right:RoadEdge3D.Left;
                var x=a.P+sign*a.W/2*a.R;var y=b.P+sign*b.W/2*b.R;
                if(t>0)Panel(opt.SideStyleId,x,y,y-t*b.U,x-t*a.U,sign*a.R,u,v,t);
                RoadWall3D? Find(int row)
                {
                    if(row<0)row=track.IsLoop?rows.Length-2:-1;
                    if(row>=rows.Length-1)row=track.IsLoop?0:-1;
                    if(row<0)return null;
                    foreach(var wall in track.Layout.Walls)
                        if((wall.Edge&edge)!=0&&Contains(wall.From,wall.To,rows[row].S))return wall;
                    return null;
                }
                var w=Find(i);
                if(w==null)continue;
                string? id=w.Collidable?w.Id:null;
                string style=w.StyleId;
                var X=x+sign*w.Thickness*a.R;var Y=y+sign*w.Thickness*b.R;
                var h=w.Height*a.U;var k=w.Height*b.U;
                Panel(style,x,y,y+k,x+h,-sign*a.R,u,v,w.Height,id);
                Panel(style,X,Y,Y+k,X+h,sign*a.R,u,v,w.Height,id);
                Panel(style,x+h,y+k,Y+k,X+h,a.U,u,v,w.Thickness,id);
                Panel(style,x,y,Y,X,-a.U,u,v,w.Thickness,id);
                bool End(RoadWall3D? other)=>other==null||other.Height!=w.Height||
                    other.Thickness!=w.Thickness||other.Collidable!=w.Collidable;
                if(End(Find(i-1)))Panel(style,x,X,X+h,x+h,-a.F,0,w.Thickness,w.Height,id);
                if(End(Find(i+1)))Panel(style,y,Y,Y+k,y+k,b.F,0,w.Thickness,w.Height,id);
            }
        }
    }

    /// <summary>各面の距離・横位置の座標で矩形を切り出し、同じ三角形に戻す。</summary>
    void Decals()
    {
        foreach(var f in track.Layout.Floors)
            if(f.Visual is { IsDecal:true } visual)
                Strip(f.From,f.To>f.From?f.To-f.From:track.Length-f.From+f.To,f.Lateral,visual,track.Layout.Order(f.Id));
        foreach(var q in track.Fixtures)
            if(q.Visual is { IsDecal:true } visual)
            {
                float length=visual.Length>0?visual.Length:1;
                Strip(q.At-length/2,length,q.Lateral,visual,track.Layout.Order(q.Id));
            }
    }

    /// <summary>曲がる路面の上描きを作る。UV の基準は帯の始端。判定には追加しない。</summary>
    void Strip(float start,float length,RoadWidthRange3D width,CourseVisual3D visual,int order)
    {
        if(length>track.Length)throw new ArgumentException("上描きの長さがコースを超えました。");
        if(track.IsLoop&&start<0)start+=track.Length;
        var part=Group(visual.AssetName,true,order);
        float period=visual.RepeatMeters>0?visual.RepeatMeters:length;
        for(int i=0;i<rows.Length-1;i++)
        for(int turn=0;turn<=(track.IsLoop&&start+length>track.Length?1:0);turn++)
        {
            float s0=rows[i].S+turn*track.Length,s1=rows[i+1].S+turn*track.Length;
            if(s1<=start||s0>=start+length)continue;
            for(int j=0;j<columns;j++)
            for(int tri=0;tri<2;tri++)
            {
                var face=faces[2*(i*columns+j)+tri];
                float l=(float)j/columns,r=(float)(j+1)/columns;
                if(r<=width.From||l>=width.To)continue;
                var ix=face.Indices;
                var p=vertices[ix[0]];var q=vertices[ix[1]];var z=vertices[ix[2]];
                if(track.Side==RoadSide3D.Inside)(q,z)=(z,q);
                List<Vector2> poly=tri==0?[new(l,s0),new(r,s0),new(r,s1)]:[new(l,s0),new(r,s1),new(l,s1)];
                poly=Clip(poly,0,width.From,1);poly=Clip(poly,0,width.To,-1);
                poly=Clip(poly,1,start,1);poly=Clip(poly,1,start+length,-1);
                Vector3 Pos(Vector2 uv)
                {
                    float u=(uv.X-l)/(r-l),v=(uv.Y-s0)/(s1-s0);
                    return tri==0?p*(1-u)+q*(u-v)+z*v:p*(1-v)+q*u+z*(v-u);
                }
                for(int k=2;k<poly.Count;k++)
                {
                    var a=poly[0];var b=poly[k-1];var c=poly[k];
                    if(track.Side==RoadSide3D.Inside)(b,c)=(c,b);
                    if(Vector3.Cross(Pos(b)-Pos(a),Pos(c)-Pos(a)).LengthSquared()<1e-16f)continue;
                    foreach(var uv in new[]{a,b,c})
                        part.Add(new(Pos(uv),face.Normal,new((uv.X-width.From)/(width.To-width.From),(uv.Y-start)/period)));
                }
            }
        }
    }

    /// <summary>クリップ平面の内側だけ残す。</summary>
    static List<Vector2> Clip(List<Vector2> input,int axis,float boundary,int sign)
    {
        if(input.Count==0)return input;
        List<Vector2> output=[];
        float Offset(Vector2 p)=>((axis==0?p.X:p.Y)-boundary)*sign;
        var a=input[^1];
        foreach(var b in input)
        {
            float x=Offset(a),y=Offset(b);
            if((x>=0)!=(y>=0))output.Add(Vector2.Lerp(a,b,x/(x-y)));
            if(y>=0)output.Add(b);
            a=b;
        }
        return output;
    }
}
