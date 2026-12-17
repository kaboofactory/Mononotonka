#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Mononotonka;

internal sealed partial class SampleScene18
{
    private readonly List<(Mesh3D Mesh, Material3D Material)> _parts = new();
    private readonly List<Texture3D> _images = new();
    private readonly List<(string Id, Vector2 At)> _labels = new();
    private Mesh3D? _ball, _post, _cone, _box;
    private static readonly RenderSettings3D RaceLighting = MakeTrackLighting(new Color(16, 26, 43));
    private static readonly RenderSettings3D OverviewLighting = MakeTrackLighting(new Color(9, 17, 30));
    private RenderSettings3D _raceLighting = RaceLighting;
    private RenderSettings3D _overviewLighting = OverviewLighting;

    /// <summary>通常画面と俯瞰図で、コースに対して同じ方向から光を当てる。</summary>
    private static RenderSettings3D MakeTrackLighting(Color clearColor, IReadOnlyList<PointLight3D>? lights = null) => new()
    {
        ClearColor = clearColor,
        // 冷色の環境光を残し、裏返った区間の路面も見失わないようにする。
        AmbientColor = new Color(145, 153, 171),
        LightDirection = Vector3.Normalize(new Vector3(-.55f, -.72f, .42f)),
        LightColor = new Color(106, 96, 80),
        PointLights = lights ?? Array.Empty<PointLight3D>()
    };

    /// <summary>コース4の序盤で、光の色と照らされる範囲が順に見えるように点光源を置く。</summary>
    private static PointLight3D[] MakeCircuitPointLights(GeneratedCourse3D track)
    {
        const float height = 4.5f, range = 22f, intensity = 1.9f;
        if (!track.TrySampleRoadSurface(46f, .23f, height, out var warm)
            || !track.TrySampleRoadSurface(76f, .77f, height, out var cool))
            throw new InvalidOperationException("Missing road surface for sample point lights.");
        return
        [
            new(warm.Position, new Color(255, 149, 86), intensity, range),
            new(cool.Position, new Color(94, 178, 255), intensity, range)
        ];
    }

    /// <summary>コースごとのメッシュ、共有素材、表示オブジェクトを初期化時だけ作る。</summary>
    private void MakeRaceMeshes()
    {
        var styles = new Dictionary<string,Texture3D>();
        foreach (var part in _track!.Parts)
        {
            if (!styles.TryGetValue(part.StyleId,out var image))
            {
                var pixels = new Color[64*64];
                for (int y=0;y<64;y++)
                    for (int x=0;x<64;x++)
                        pixels[y*64+x] = Pixel(part.StyleId,x,y);
                image = Ton.G3D.CreateTexture(64,64,pixels);
                styles.Add(part.StyleId,image);
                _images.Add(image);
            }
            if (part.IsDecal && part.StyleId == "jump")
            {
                var pad = _track.Layout.Floors.First(f => f.Visual?.AssetName == "jump");
                var (top, skirt) = MakeJumpWedge(part, v => _track.Sample(MathHelper.Lerp(pad.From,pad.To,v)).Up);
                _parts.Add((top.CreateMesh(Ton.G3D,Color.White),
                    new() { Texture=image, Unlit=true }));
                _parts.Add((skirt.CreateMesh(Ton.G3D,Color.White),
                    new() { Tint=new Color(153,56,15), Unlit=true }));
                continue;
            }
            _parts.Add((part.CreateMesh(Ton.G3D,Color.White),
                new() { Texture=image, WrapTexture=!part.IsDecal || part.StyleId=="heal",
                    // 路面と壁には陰影を付け、加速・回復などの床マークは読みやすさを優先する。
                    Unlit=part.IsDecal, Decal=part.IsDecal }));
        }
        _ball = Ton.G3D.CreateSphere(1,Color.Gold);
        _post = Ton.G3D.CreateCylinder(.22f,1,Color.White);
        _cone = Ton.G3D.CreateCone(.55f,1.2f,Color.Orange);
        _box = Ton.G3D.CreateBox(Vector3.One,Color.White);
    }

    /// <summary>外部素材不要のテクスチャ。UV の反復と路面への上描きを見分ける。</summary>
    // Rendering only: the track contact and launch event are compiled independently of this wedge.
    internal static (CourseMeshPart3D Top, CourseMeshPart3D Skirt) MakeJumpWedge(
        CourseMeshPart3D footprint, Func<float,Vector3> upAtV)
    {
        var top = new VertexPositionNormalTexture[footprint.Vertices.Length];
        var skirt = new List<VertexPositionNormalTexture>();
        var skirtIndices = new List<int>();
        for (int i=0;i<top.Length;i++)
        {
            var v = footprint.Vertices[i];
            float t = MathHelper.Clamp(v.TextureCoordinate.Y,0,1);
            v.Position += upAtV(t)*MathHelper.Lerp(.02f,RampHeight,t);
            top[i] = v;
        }
        bool On(float value,float edge) => MathF.Abs(value-edge)<.0001f;
        for (int i=0;i<footprint.Indices.Length;i+=3)
        {
            for (int j=0;j<3;j++)
            {
                int ai=footprint.Indices[i+j], bi=footprint.Indices[i+(j+1)%3];
                var a=footprint.Vertices[ai]; var b=footprint.Vertices[bi];
                var u=a.TextureCoordinate; var v=b.TextureCoordinate;
                if (!(On(u.X,0)&&On(v.X,0) || On(u.X,1)&&On(v.X,1) || On(u.Y,1)&&On(v.Y,1))
                    || Vector3.DistanceSquared(a.Position,b.Position)<1e-10f) continue;
                int k=skirt.Count;
                skirt.AddRange([top[bi],top[ai],a,b]);
                skirtIndices.AddRange([k,k+1,k+2,k,k+2,k+3]);
            }
        }
        return (new("jump",top,footprint.Indices,false),new("jump-side",skirt.ToArray(),skirtIndices.ToArray(),false));
    }

    /// <summary>サンプル用テクスチャの1画素を求める。</summary>
    private static Color Pixel(string id,int x,int y)
    {
        int edge = Math.Min(x,63-x);
        return id switch
        {
            "boost" => (y+22-edge/2)%22 < 8 ? Color.White : new Color(0,188,242),
            "jump" => edge<3 || y>59 ? Color.Gold
                : Math.Abs(y%22-(6+edge/3))<3 ? Color.White
                : ((x/8+y/8)&1)==0 ? new Color(226,84,20) : new Color(204,62,16),
            "heal" => Math.Abs(x-32)<5 || Math.Abs(y-32)<5 ? Color.White : new Color(0,157,110),
            "finish" => (x/4+y/32)%2==0 ? Color.White : Color.Black,
            "wall" => (x+y/2)%16 < 7 ? Color.Gold : new Color(23,34,50),
            "pipe" => x%8==0 ? Color.Turquoise : new Color(26,76,111),
            "ice" => y%12<4 ? Color.LightSkyBlue : Color.SteelBlue,
            "road" => edge==0 ? Color.LightCyan : edge<3 ? (y<32?Color.OrangeRed:Color.White)
                : x==32 && y<24 ? Color.LightSlateGray
                : y==0 ? new Color(39,49,65) : y==1 ? new Color(61,75,94)
                : new Color(52,66,85),
            _ => new Color(89,101,124)
        };
    }

    /// <summary>通常画面と俯瞰画面で同一の路面を使用する。</summary>
    private void DrawTrack(RenderPass3D pass)
    {
        if (_track != null)
        {
            foreach (var part in _parts) pass.Draw(part.Mesh,Matrix.Identity,part.Material);
            return;
        }
        pass.Draw(_roadLight!,Matrix.Identity);
        pass.Draw(_roadDark!,Matrix.Identity);
    }

    /// <summary>判定に使用した姿勢を取り出し、設置物やデバッグ用の輪郭を重ねる。</summary>
    private void DrawRaceProps(RenderPass3D pass)
    {
        _labels.Clear();
        // 光の位置を示す小さな表示専用マーカー。車体との当たり判定は持たない。
        foreach (var light in _raceLighting.PointLights)
        {
            var lamp = Matrix.CreateScale(.45f) * Matrix.CreateTranslation(light.Position);
            pass.Draw(_box!, lamp, new() { Tint = light.Color, Unlit = true });
        }
        foreach (var f in _track!.Fixtures)
        {
            var p = f.Pose;
            var world = Matrix.CreateWorld(p.Position,p.Forward,p.Up);
            Vector3 half = f.Size*.5f;
            Color color = f.Id=="finish" ? Color.Gold : Color.Cyan;
            if (f.Id=="charge") pass.Draw(_ball!, Matrix.CreateScale(f.Radius)*world);
            if (f.Id=="block") pass.Draw(_box!, Matrix.CreateScale(f.Size)*world, new(){ Tint=Color.OrangeRed, Unlit=true });
            if (f.Kind==CourseEventKind3D.Crossing && f.Radius==0)
            {
                for (int sign=-1;sign<=1;sign+=2)
                {
                    pass.Draw(_post!,Matrix.CreateScale(1,f.Size.Y,1)*Matrix.CreateTranslation(half.X*sign,0,0)*world);
                    pass.Draw(_cone!,Matrix.CreateTranslation(half.X*sign,half.Y+.6f,0)*world);
                }
                pass.Draw(_box!,Matrix.CreateScale(f.Size.X,.4f,.4f)*Matrix.CreateTranslation(0,half.Y,0)*world,
                    new(){Tint=color,Unlit=true});
            }
            if (f.Radius>0 && (_debug || f.Id=="ring"))
            {
                for (int i=0;i<32;i++)
                {
                    float a = i*MathHelper.TwoPi/32;
                    float b = (i+1)*MathHelper.TwoPi/32;
                    Vector3 Ring(float angle) => p.Position+f.Radius*(MathF.Cos(angle)*p.Right+MathF.Sin(angle)*p.Up);
                    pass.DrawLine(Ring(a),Ring(b),_debug?Color.Lime:Color.Gold);
                    if (_debug && f.Kind==CourseEventKind3D.Volume)
                        pass.DrawLine(p.Position+f.Radius*(MathF.Cos(a)*p.Right+MathF.Sin(a)*p.Forward),
                            p.Position+f.Radius*(MathF.Cos(b)*p.Right+MathF.Sin(b)*p.Forward),Color.Lime);
                }
            }
            if (!_debug) continue;
            if (f.Radius==0)
            {
                Vector3 Corner(int mask) => Vector3.Transform(new Vector3((mask&1)==0?-half.X:half.X,
                    (mask&2)==0?-half.Y:half.Y,(mask&4)==0?-half.Z:half.Z),world);
                for (int i=0;i<8;i++)
                    for (int bit=1;bit<=4;bit*=2)
                        if ((i&bit)==0) pass.DrawLine(Corner(i),Corner(i|bit),Color.Lime);
            }
            Label(pass,f.Id,p.Position);
        }
        if (!_debug) return;
        foreach (var part in _track.Parts)
        {
            if (!part.IsDecal && part.StyleId!="wall") continue;
            for (int i=0;i<part.Indices.Length;i+=3)
            {
                var a = part.Vertices[part.Indices[i]];
                if (Vector3.DistanceSquared(a.Position,_motor.State.Position)>100*100) continue;
                for (int j=0;j<3;j++)
                {
                    var v = part.Vertices[part.Indices[i+j]];
                    var w = part.Vertices[part.Indices[i+(j+1)%3]];
                    pass.DrawLine(v.Position+v.Normal*.05f,w.Position+w.Normal*.05f,Color.Lime);
                }
            }
            if(part.IsDecal) Label(pass,part.StyleId,part.Vertices[0].Position);
        }
        foreach (string id in new[]{"start","respawn1","respawn2"})
            if (_track.TryGetAnchor(id,out var p))
            {
                pass.DrawLine(p.Position,p.Position+p.Up*3,Color.Yellow);
                pass.DrawLine(p.Position,p.Position+p.Forward*5,Color.Red);
                Label(pass,id,p.Position);
            }
    }

    /// <summary>3Dパスの終了後に描くラベルの投影位置を記録する。</summary>
    private void Label(RenderPass3D pass,string id,Vector3 position)
    {
        if (pass.TryProject(position,out var pt,out _)) _labels.Add((id,pt));
    }

    /// <summary>ラップ、通過したゲート、残量、デバッグ情報を表示する。</summary>
    private void DrawRaceHud()
    {
        if (_debug)
            foreach (var l in _labels) Ton.Gra.DrawText(l.Id,(int)l.At.X,(int)l.At.Y,Color.Yellow,.46f);
        Ton.Gra.FillRect(16,138,720,90,new Color(12,20,34,224));
        string status = _mode==4 ? $"周回 {_laps}   CP {_checkpoint}/2   TIME {_raceTime:F2}   BEST {_best:F2}" :
            _mode == 6 ? "左が重力方向　右側でジャンプ台を回避" : "パイプ外周";
        Ton.Gra.DrawText(status,28,142,Color.White,.56f);
        if (_mode==4 && _motor.State.Contact is { } contact)
        {
            float worldUpDot = Vector3.Dot(contact.Normal,Vector3.Up);
            float tilt = MathHelper.ToDegrees(MathF.Acos(MathHelper.Clamp(worldUpDot,-1,1)));
            if (tilt >= 15)
            {
                bool inverted = worldUpDot < 0;
                Ton.Gra.DrawText($"{(inverted ? "INVERTED" : "TILT")} {tilt:F0} deg",556,142,
                    inverted ? Color.Orange : Color.LightCyan,.46f);
            }
        }
        Ton.Gra.DrawText($"エネルギー {_energy:F0}   {(_boost>0?"BOOST!":"")}   {_lastRaceEvent}",28,170,Color.Gold,.5f);
        string detail = _debug ? $"D: 判定表示中   {LocateCar()?.Distance:F1} m" :
            _mode == 6 ? "水色：500 km/hまで加速　金色：高速ジャンプでコースアウト" :
            _mode==4 ? "水色：加速　緑：回復　赤：障害物　D：判定表示" : "水色の帯：加速　D：距離表示";
        Ton.Gra.DrawText(detail,28,197,Color.LightGray,.5f);
        if (_mode==4)
        {
            var location = LocateCar();
            string hint = location is null ? "AIR"
                : location.Value.Distance >= 81 && location.Value.Distance <= 126 ? "JUMP L / C / R" : "";
            if (hint.Length != 0) Ton.Gra.DrawText(hint,556,197,Color.Orange,.46f);
        }
    }

    /// <summary>ルートを替えるときに前の生成用リソースを解放する。</summary>
    private void ReleaseRace()
    {
        foreach (var p in _parts) p.Mesh.Dispose();
        foreach (var image in _images) image.Dispose();
        _parts.Clear();
        _images.Clear();
        _ball?.Dispose(); _post?.Dispose(); _cone?.Dispose(); _box?.Dispose();
        _ball = _post = _cone = _box = null;
        _track=null;
        _tracker=null;
        _raceLighting = RaceLighting;
        _overviewLighting = OverviewLighting;
    }
}
