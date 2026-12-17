using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Mononotonka;

internal static class TowerCameraChecks
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>内側追従の部屋境界、補間、切替、実ステージでの視野を検証する。</summary>
    internal static void Run()
    {
        var assembly = typeof(GameMain).Assembly;
        var towerType = assembly.GetType("Mononotonka.Samples.ThreeD.PlatformTower3D",true)!;
        var helper = assembly.GetType("Mononotonka.Samples.ThreeD.PlatformTowerCamera3D",true)!;
        var update = helper.GetMethod("UpdateInside",Static)!;
        float size = (float)towerType.GetField("RoomSize",Static)!.GetRawConstantValue()!;
        float height = (float)towerType.GetField("CharacterHeight",Static)!.GetRawConstantValue()!;
        float radius = (float)helper.GetField("CameraRadius",Static)!.GetRawConstantValue()!;
        float fov = (float)helper.GetField("InsideFieldOfViewDegrees",Static)!.GetRawConstantValue()!;
        var back = Vector3.Normalize(new Vector3(1,0,1.6f));
        var camera = new Camera3D();
        camera.SetPerspective(MathHelper.ToRadians(fov),.1f,80f);
        float wall = size*.5f-radius;
        var view = new Viewport(0,0,1280,720);
        var project = camera.GetProjection(view.AspectRatio);

        void Move(Vector3 feet,float elapsed,bool snap)
        {
            update.Invoke(null,[camera,feet,back,elapsed,snap,0f]);
            var p = camera.Position;
            Check(MathF.Abs(p.X)<=wall+1e-5f && MathF.Abs(p.Z)<=wall+1e-5f
                && p.Y>=radius-1e-5f && p.Y<=size-radius+1e-5f,"Camera sphere crossed the room boundary.");
            Check(float.IsFinite(camera.Forward.LengthSquared()) && MathF.Abs(Vector3.Dot(camera.Forward,camera.Up))<1e-4f,
                "Camera basis became invalid.");
        }

        // 上下の角、面、中心を調べるほか、角から角への追従補間も検査する。
        float edge = size*.5f-.3f;
        float[] horizontal = [-edge,0,edge];
        float[] floors = [0,size*.5f,size-height];
        foreach (float y in floors)
        foreach (float x in horizontal)
        foreach (float z in horizontal)
        {
            var feet = new Vector3(x,y,z);
            Move(feet,0,true);
            var screen = view.Project(feet+Vector3.Up*(height*.5f),project,camera.View,Matrix.Identity);
            Check(screen.X > 0 && screen.X < view.Width && screen.Y > 0 && screen.Y < view.Height &&
                screen.Z >= 0 && screen.Z <= 1, "Character not in frame in a corner.");
            Move(new Vector3(-x,y,-z),1f/120f,false);
        }

        var tower = Activator.CreateInstance(towerType,nonPublic:true)!;
        var platforms = ((IEnumerable)towerType.GetProperty("Platforms",Instance)!.GetValue(tower)!).Cast<object>()
            .Select(p => (Vector3)p.GetType().GetProperty("Top",Instance)!.GetValue(p)!).ToArray();
        for (int i=0;i<platforms.Length;i++)
        {
            Move(platforms[i],0,true);
            var next = i+1 < platforms.Length ? platforms[i+1] : new Vector3(platforms[i].X,size,platforms[i].Z);
            var screen = view.Project(next,project,camera.View,Matrix.Identity);
            Check(screen.X > 0 && screen.X < view.Width && screen.Y > 0 && screen.Y < view.Height &&
                screen.Z >= 0 && screen.Z <= 1,$"Next target not visible from platform {i + 1}.");
        }

        Move(Vector3.Zero,0,true);
        var start = camera.Position;
        Move(new Vector3(.5f,1,0),1f/120f,false);
        var smoothed = camera.Position;
        Move(new Vector3(.5f,1,0),0,true);
        Check(Vector3.Distance(start,smoothed)>0 && Vector3.Distance(start,smoothed)<Vector3.Distance(start,camera.Position),
            "Camera did not interpolate before settling.");
    }

    private static void Check(bool condition,string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
