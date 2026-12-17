#nullable enable
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace Mononotonka.Samples.ThreeD;

/// <summary>ポリゴン円柱の上面中心、外接半径と厚さ。</summary>
internal readonly record struct TowerPlatform3D(Vector3 Top, float Radius, float Thickness);

/// <summary>シーン19用。入力の変換や描画を含まない固定刻みの足場アクション。</summary>
internal sealed class PlatformTower3D
{
    internal const float RoomSize = 14f;
    internal const float CharacterHeight = 1.65f;
    internal const int CylinderSegments = 20;
    internal const float StepSeconds = 1f / 120f;

    internal const float Gravity = 22f;
    private const float RunSpeed = 6.4f, JumpSpeed = 9.4f, CharacterRadius = .3f;
    private const float GroundAcceleration = 42f, AirAcceleration = 25f;
    private const float JumpBuffer = .1f, CoyoteTime = .08f;
    private const int MiddleCheckpoint = 4;
    private static readonly Vector2[] EdgeNormals = MakeEdgeNormals();
    private static readonly float ApothemRatio = MathF.Cos(MathF.PI / CylinderSegments);

    internal IReadOnlyList<TowerPlatform3D> Platforms { get; } = Array.AsReadOnly(new TowerPlatform3D[]
    {
        new(new(-3f,.55f,2.1f),1.20f,.55f),
        new(new(-.55f,2.15f,2.1f),1.13f,.54f),
        new(new(1.8f,3.75f,2.4f),1.07f,.53f),
        new(new(3.1f,5.35f,.35f),1.06f,.52f),
        new(new(1.65f,6.95f,-1.65f),1.20f,.52f),
        new(new(-.7f,8.55f,-1.9f),.99f,.49f),
        new(new(-2.6f,10.15f,-.55f),.97f,.48f),
        new(new(-.45f,11.75f,.1f),1.04f,.5f)
    });

    internal Vector3 Feet { get; private set; }
    internal Vector3 Velocity { get; private set; }
    internal int GroundIndex { get; private set; }
    internal int CheckpointIndex { get; private set; }
    internal bool Cleared { get; private set; }
    internal int RespawnCount { get; private set; }
    private float jumpBufferLeft, coyoteLeft;

    /// <summary>開始地点に立った状態で初期化する。</summary>
    internal PlatformTower3D() => Reset();

    /// <summary>クリア、チェックポイント、操作履歴を消して最初の足場に戻す。</summary>
    internal void Reset()
    {
        Cleared = false;
        CheckpointIndex = 0;
        Respawn();
    }

    /// <summary>ワールド X/Z 方向の入力とジャンプ押下を 1 ステップだけ処理する。</summary>
    internal void Step(Vector2 stick, bool jumpPressed)
    {
        if (Cleared) return;
        if (stick.LengthSquared() > 1f) stick.Normalize();
        if (jumpPressed) jumpBufferLeft = JumpBuffer;
        if (GroundIndex >= 0) coyoteLeft = CoyoteTime;

        var v = Velocity;
        if (jumpBufferLeft > 0 && coyoteLeft > 0)
        {
            v.Y = JumpSpeed;
            GroundIndex = -1;
            jumpBufferLeft = coyoteLeft = 0;
        }
        var h = new Vector2(v.X,v.Z);
        var delta = stick * RunSpeed - h;
        float change = (GroundIndex >= 0 ? GroundAcceleration : AirAcceleration) * StepSeconds;
        if (delta.LengthSquared() > change * change) delta = Vector2.Normalize(delta) * change;
        v.X += delta.X;
        v.Z += delta.Y;

        var next = Feet + v * StepSeconds;
        // 壁の内側まで動ける。壁に当たった軸だけ速度を止め、横に滑れるようにする。
        float wall = RoomSize * .5f - CharacterRadius;
        float x = Math.Clamp(next.X,-wall,wall), z = Math.Clamp(next.Z,-wall,wall);
        if (x != next.X) v.X = 0;
        if (z != next.Z) v.Z = 0;
        next.X = x;
        next.Z = z;

        if (GroundIndex >= 0 && !ContainsTop(Platforms[GroundIndex], x,z)) GroundIndex = -1;
        if (GroundIndex < 0)
        {
            next.Y = Feet.Y + (v.Y - Gravity * StepSeconds * .5f) * StepSeconds;
            v.Y -= Gravity * StepSeconds;
            if (next.Y > Feet.Y && next.Y + CharacterHeight >= RoomSize)
            {
                next.Y = RoomSize - CharacterHeight;
                Feet = next;
                Velocity = Vector3.Zero;
                Cleared = true;
                return;
            }

            if (FindLanding(Feet,next,out int index))
            {
                next.Y = Platforms[index].Top.Y;
                v.Y = 0;
                GroundIndex = index;
                if (index == MiddleCheckpoint) CheckpointIndex = index;
            }
        }
        if (next.Y <= 0)
        {
            Respawn();
            return;
        }

        Feet = next;
        Velocity = v;
        jumpBufferLeft = Math.Max(0,jumpBufferLeft-StepSeconds);
        coyoteLeft = Math.Max(0,coyoteLeft-StepSeconds);
    }

    /// <summary>現在の真下にある最も高い足場のポリゴン上に、着地点マーカーを置く。</summary>
    internal bool TryMarker(out Vector3 position)
    {
        for (int i = Platforms.Count-1; i >= 0; i--)
        {
            var p = Platforms[i];
            if (p.Top.Y <= Feet.Y && ContainsTop(p,Feet.X,Feet.Z))
            {
                position = new(Feet.X,p.Top.Y,Feet.Z);
                return true;
            }
        }
        position = default;
        return false;
    }

    /// <summary>下降中に上面を横切った時刻で横位置を求め、最初に触れた足場に着地する。</summary>
    private bool FindLanding(Vector3 from, Vector3 to, out int index)
    {
        index = -1;
        float fall = from.Y-to.Y;
        if (fall <= 0) return false;
        for (int i = Platforms.Count-1; i >= 0; i--)
        {
            var platform = Platforms[i];
            float t = (from.Y-platform.Top.Y)/fall;
            if (t < 0 || t > 1) continue;
            if (!ContainsTop(platform,MathHelper.Lerp(from.X,to.X,t),MathHelper.Lerp(from.Z,to.Z,t))) continue;
            index = i;
            return true;
        }
        return false;
    }

    /// <summary>円ではなく描画と同じ正多角形。境界上は着地できる。</summary>
    private static bool ContainsTop(TowerPlatform3D platform,float x,float z)
    {
        Vector2 offset = new(x-platform.Top.X,z-platform.Top.Z);
        float edge = platform.Radius * ApothemRatio;
        foreach (var normal in EdgeNormals)
            if (Vector2.Dot(normal,offset) > edge + 1e-6f) return false;
        return true;
    }

    /// <summary>円柱の最初の頂点は +X。各辺の中間角の単位ベクトルを前計算する。</summary>
    private static Vector2[] MakeEdgeNormals()
    {
        var directions = new Vector2[CylinderSegments];
        for (int i = 0; i < directions.Length; i++)
        {
            var (z,x) = MathF.SinCos((i+.5f) * MathF.Tau / directions.Length);
            directions[i] = new(x,z);
        }
        return directions;
    }

    /// <summary>落下前の速度やジャンプ入力を残さず、安全な足場の中心に戻す。</summary>
    private void Respawn()
    {
        Feet = Platforms[CheckpointIndex].Top;
        Velocity = Vector3.Zero;
        GroundIndex = CheckpointIndex;
        jumpBufferLeft = coyoteLeft = 0;
        RespawnCount++;
    }
}
