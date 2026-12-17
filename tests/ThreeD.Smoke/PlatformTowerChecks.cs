using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Mononotonka;

internal static class PlatformTowerChecks
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly Type Sim = typeof(GameMain).Assembly.GetType("Mononotonka.Samples.ThreeD.PlatformTower3D", true)!;
    private static readonly MethodInfo Tick = Sim.GetMethod("Step",Members)!;

    /// <summary>両端が足場の外にある高速移動でも、接触位置と反射方向が正しいことを確認します。</summary>
    internal static void BallCollisions()
    {
        var cylinder = new Cylinder3D(Vector3.Zero, 1f, .5f);
        const float radius = .25f;
        foreach (var (point, normal) in new[] {
            (Vector3.Zero, Vector3.Up),
            (Vector3.Down * .5f, Vector3.Down),
            (new Vector3(1, -.25f, 0), Vector3.Right),
            (Vector3.Right, Vector3.Normalize(Vector3.Right + Vector3.Up)),
            (new Vector3(1, -.5f, 0), Vector3.Normalize(Vector3.Right + Vector3.Down)) })
        {
            Check(cylinder.TrySweepSphere(point + normal * 10, point - normal * 10, radius,
                out float fraction, out var axis, out float depth), "Missed platform");
            Check(MathF.Abs(fraction - .4875f) < .00001f && depth == 0 &&
                Vector3.Distance(axis, normal) < .0001f, "Incorrect contact");
        }
        var inside = new Vector3(0, -.1f, 0);
        Check(cylinder.TrySweepSphere(inside, inside, radius, out var t, out var n, out var d)
            && t == 0 && n == Vector3.Up && MathF.Abs(d - .35f) < .0001f, "Initial overlap");
        Check(!cylinder.TrySweepSphere(new(1.2f, .2f, -2), new(1.2f, .2f, 2), radius,
            out _, out _, out _), "False hit outside rounded rim");
        Check(cylinder.TrySweepSphere(new(1.15f, 2, 0), new(1.15f, -2, 0), radius,
            out t, out n, out _) && MathF.Abs(t - .45f) < .0001f &&
            Vector3.Distance(Vector3.Reflect(Vector3.Down, n), new(.96f, .28f, 0)) < .001f, "Oblique rim bounce");
    }

    /// <summary>実サンプルの固定ステップを呼び、全足場・天井・落下復帰をGPUなしで検証する。</summary>
    internal static void Run()
    {
        object tower = Activator.CreateInstance(Sim,nonPublic:true)!;
        T Get<T>(string name) => (T)Sim.GetProperty(name,Members)!.GetValue(tower)!;
        void Step(Vector2 move,bool jump = false) => Tick.Invoke(tower,[move,jump]);
        var platforms = Get<IEnumerable>("Platforms").Cast<object>().Select(p =>
            (Vector3)p.GetType().GetProperty("Top",Members)!.GetValue(p)!).ToArray();
        Check(platforms.Length == 8 && Get<int>("GroundIndex") == 0,"Expected eight platforms and a grounded start.");

        void MoveTo(Vector3 goal,bool jump)
        {
            var difference = goal - Get<Vector3>("Feet");
            Step(new Vector2(difference.X,difference.Z)*1.4f,jump);
        }
        void JumpTo(int target)
        {
            for (int i=0;i<135;i++)
            {
                MoveTo(platforms[target],i==0);
                if (Get<int>("GroundIndex")==target)
                {
                    Check(Math.Abs(Get<Vector3>("Feet").Y-platforms[target].Y)<1e-5f,"Landed at wrong height.");
                    return;
                }
            }
            throw new InvalidOperationException($"Could not traverse to platform {target}.");
        }

        int respawns = Get<int>("RespawnCount");
        for (int i=0;i<300 && Get<int>("RespawnCount")==respawns;i++) Step(-Vector2.UnitX);
        Check(Get<int>("RespawnCount")==respawns+1 && Get<int>("GroundIndex")==0,"Initial fall must return to start.");
        for (int target=1;target<=4;target++) JumpTo(target);
        Check(Get<int>("CheckpointIndex")==4,"Middle platform must save a checkpoint.");

        respawns = Get<int>("RespawnCount");
        for (int i=0;i<350 && Get<int>("RespawnCount")==respawns;i++)
        {
            Step(Vector2.UnitX);
            Check(Get<Vector3>("Feet").X <= 6.701f,"Player escaped room wall.");
        }
        Check(Get<int>("RespawnCount")==respawns+1 && Get<int>("GroundIndex")==4
            && Get<Vector3>("Velocity")==Vector3.Zero,"Checkpoint fall must reset position and velocity.");

        for (int target=5;target<platforms.Length;target++) JumpTo(target);
        Check(!Get<bool>("Cleared"),"Landing on final platform alone must not clear.");
        for (int i=0;i<120 && !Get<bool>("Cleared");i++) MoveTo(platforms[^1],i==0);
        Check(Get<bool>("Cleared"),"The final jump must reach the ceiling.");
        var clearedFeet = Get<Vector3>("Feet");
        Step(Vector2.UnitX,true);
        Check(clearedFeet==Get<Vector3>("Feet"),"A cleared run must stay frozen.");
    }

    /// <summary>実シーンの切替処理を呼び、長押しで連続切替しないことを確かめる。</summary>
    internal static void CameraSwitch()
    {
        Type sceneType = typeof(GameMain).Assembly.GetType("Mononotonka.SampleScene19", true)!;
        object scene = Activator.CreateInstance(sceneType, nonPublic:true)!;
        var change = sceneType.GetMethod("ChangeCameraViewIfPressed", Members)!;
        var inside = sceneType.GetField("_insideView", Members)!;
        void Input(bool down) => change.Invoke(scene, [down]);
        bool Inside() => (bool)inside.GetValue(scene)!;

        Check(!Inside(), "Scene should start in the original outside camera mode.");
        Input(true);
        Check(Inside(), "First camera button press should select the inside mode.");
        var camera = (Camera3D)sceneType.GetField("_camera", Members)!.GetValue(scene)!;
        var rotate = sceneType.GetMethod("RotateCamera", Members)!;
        var update = sceneType.GetMethod("UpdateCamera", Members)!;
        var initial = camera.Position;
        rotate.Invoke(scene, [Vector2.UnitX, .5f]);
        update.Invoke(scene, [0f, true]);
        var turned = camera.Position;
        Check(Vector3.Distance(turned, initial) > 1f, "Right stick did not orbit");
        rotate.Invoke(scene, [new Vector2(.02f, 0), 1f]);
        update.Invoke(scene, [0f, true]);
        Check(Vector3.Distance(turned, camera.Position) < .001f, "Camera drifted at rest");
        rotate.Invoke(scene, [Vector2.UnitY, .5f]);
        update.Invoke(scene, [0f, true]);
        Check(camera.Position.Y < turned.Y && camera.Position.Y >= .45f, "Look up or floor limit");
        rotate.Invoke(scene, [-Vector2.UnitY, 1f]);
        update.Invoke(scene, [0f, true]);
        Check(camera.Position.Y > turned.Y, "Look down");
        Input(true);
        Input(true);
        Check(Inside(), "Holding the camera button must not switch repeatedly.");
        Input(false);
        Check(Inside(), "Releasing the camera button must not switch.");
        Input(true);
        Check(!Inside(), "Pressing the camera button again must restore the original mode.");
    }

    /// <summary>失敗した条件をスモークテストの出力に残す。</summary>
    private static void Check(bool condition,string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
