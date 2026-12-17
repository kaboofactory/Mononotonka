using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Mononotonka;

internal static class GroundMoveChecks
{
    /// <summary>投影行列で画面上の向きを測り、地面入力変換と比較する。</summary>
    internal static void Run()
    {
        var camera = new Camera3D();
        var view = new Viewport(0,0,1280,720);
        var projection = camera.GetProjection(view.AspectRatio);
        Vector2[] inputs = [new(.4f,0), new(-.4f,0), new(0,.3f), new(0,-.6f), new(.32f,-.47f), new(1,1)];
        void CheckAt(Vector3 point)
        {
            foreach (var input in inputs)
            {
                Check(camera.TryGetGroundMove(input,point,out var move), "Valid ground projection was rejected.");
                Check(move.Y == 0 && MathF.Abs(move.Length() - MathF.Min(input.Length(),1)) < 1e-5f,
                    "Output must remain horizontal and retain analog magnitude.");
                const float h = .004f;
                var before = view.Project(point - move * h,projection,camera.View,Matrix.Identity);
                var after = view.Project(point + move * h,projection,camera.View,Matrix.Identity);
                var shown = Vector2.Normalize(new Vector2(after.X-before.X,after.Y-before.Y));
                Check(Vector2.Dot(shown,Vector2.Normalize(input)) > .99999f,
                    $"Projected move diverged from input {input} at {point}, got {shown}.");
            }
            Check(camera.TryGetGroundMove(Vector2.Zero,point,out var zero) && zero == Vector3.Zero,
                "Valid zero input must return zero.");
        }

        camera.LookAt(new Vector3(4,5,8),new Vector3(0,1,0),Vector3.Up);
        CheckAt(new Vector3(0,1,0));
        CheckAt(new Vector3(4,0,-2));
        CheckAt(new Vector3(-2,2,4));

        // ロールが入ると画面の上下とワールド Y は平行でない。
        camera.LookAt(new Vector3(4,5,8),new Vector3(0,1,0),Vector3.Right);
        CheckAt(new Vector3(2,0,-2));
        CheckAt(new Vector3(-3,2,1));

        camera.LookAt(new Vector3(0,8,0),Vector3.Zero,Vector3.Backward);
        CheckAt(Vector3.Zero);
        CheckAt(new Vector3(2,1,3));

        camera.LookAt(Vector3.Zero,Vector3.Forward,Vector3.Up);
        void Reject(Vector2 input, Vector3 at) =>
            Check(!camera.TryGetGroundMove(input,at,out var result) && result == Vector3.Zero,
                "Invalid or singular input must return false and zero.");
        CheckAt(new Vector3(1,-2,-6)); // カメラが水平でも、視点と異なる高さの地面は変換可能。
        Reject(Vector2.One,new Vector3(0,-2,1));
        Reject(Vector2.One,new Vector3(0,-2,-.05f));
        Reject(Vector2.One,new Vector3(0,0,-6));
        Reject(Vector2.Zero,new Vector3(0,0,-6));
        Reject(Vector2.One,new Vector3(0,1e-8f,-6));
        Reject(new Vector2(float.NaN,0),new Vector3(1,-2,-6));
        Reject(Vector2.One,new Vector3(float.PositiveInfinity,0,-6));
    }

    /// <summary>期待値から外れたときに条件をテストログへ伝える。</summary>
    private static void Check(bool condition,string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
