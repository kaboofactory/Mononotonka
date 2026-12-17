#nullable enable
using System;
using Microsoft.Xna.Framework;

namespace Mononotonka.Samples.ThreeD;

/// <summary>箱の外へ出ない、シーン19専用の浮遊カメラ。</summary>
internal static class PlatformTowerCamera3D
{
    internal const float InsideFieldOfViewDegrees = 62f;
    internal const float CameraRadius = .45f;
    private const float PreferredDistance = 6.2f, MinimumDistance = 3.25f, Height = 2.4f;
    private const int DirectionCount = 12;
    private const float FollowGain = 8f;

    /// <summary>球の中心を部屋の内側へ滑らせつつ、キャラの上半身と進む高さを追う。</summary>
    internal static void UpdateInside(Camera3D camera, Vector3 feet, Vector3 back, float elapsed, bool snap, float pitch)
    {
        float ceiling = PlatformTower3D.RoomSize;
        float wall = ceiling * .5f - CameraRadius;
        var low = new Vector3(-wall, CameraRadius, -wall);
        var high = new Vector3(wall, ceiling - CameraRadius, wall);
        var anchor = Vector3.Clamp(feet,low,high);
        back = Vector3.Normalize(new Vector3(back.X,0,back.Z));

        float distance = HorizontalRoom(anchor,back,wall);
        if (distance < MinimumDistance)
        {
            // 壁の手前で引きが足りなければ、なるべく元の向きに近い隣の方向を使う。
            var original = back;
            var right = Vector3.Cross(Vector3.Up,back);
            float bestScore = float.NegativeInfinity;
            for (int i=0;i<DirectionCount;i++)
            {
                var (sin,cos) = MathF.SinCos(i * MathF.Tau / DirectionCount);
                var direction = original * cos + right * sin;
                float room = HorizontalRoom(anchor,direction,wall);
                if (room < MinimumDistance) continue;
                float score = cos * 2f + Math.Min(room,PreferredDistance) * .12f;
                if (score <= bestScore) continue;
                bestScore = score;
                back = direction;
                distance = room;
            }
        }

        var desired = anchor + back * distance;
        // 見上げるときは視点を下げ、見下ろすときは上げます。床と天井の手前で止めます。
        desired.Y = feet.Y + Height - distance * MathF.Tan(pitch);
        desired = Vector3.Clamp(desired,low,high);

        // 収まる範囲を補間するので、中間位置が壁・床・天井を突き抜けない。
        float weight = snap ? 1f : 1f - MathF.Exp(-FollowGain * Math.Max(elapsed,0f));
        var position = Vector3.Lerp(Vector3.Clamp(camera.Position,low,high),desired,weight);
        var horizontal = new Vector2(position.X-feet.X,position.Z-feet.Z);
        if (horizontal.LengthSquared() < MinimumDistance * MinimumDistance * .56f)
            position = desired; // カメラが胴体に近付きすぎるときだけ安全な位置へ戻す。

        float aimHeight = Math.Min(ceiling-.1f,feet.Y+PlatformTower3D.CharacterHeight*.92f);
        camera.LookAt(position,new Vector3(feet.X,aimHeight,feet.Z),Vector3.Up);
    }

    /// <summary>球を横向きに移動できる距離。XかZの壁に先に当たるところで止まる。</summary>
    private static float HorizontalRoom(Vector3 start,Vector3 direction,float wall)
    {
        const float epsilon = 1e-6f;
        float x = direction.X > epsilon ? (wall-start.X)/direction.X
            : direction.X < -epsilon ? (-wall-start.X)/direction.X : PreferredDistance;
        float z = direction.Z > epsilon ? (wall-start.Z)/direction.Z
            : direction.Z < -epsilon ? (-wall-start.Z)/direction.Z : PreferredDistance;
        return Math.Clamp(Math.Min(x,z),0,PreferredDistance);
    }
}
