#nullable enable
using System;
using Microsoft.Xna.Framework;

namespace Mononotonka;

/// <summary>球の移動を1回処理した結果。</summary>
/// <param name="Position">処理後の球中心。</param>
/// <param name="Velocity">処理後の速度。</param>
/// <param name="RemainingTime">未処理の秒数。</param>
/// <param name="ConsumedTime">今回消費した秒数。</param>
public readonly record struct SphereSlideStep3D(Vector3 Position, Vector3 Velocity, float RemainingTime, float ConsumedTime);

/// <summary>球の移動中に検出した接触。</summary>
/// <param name="Surface">接触面。</param>
/// <param name="Normal">球側への解決方向。</param>
/// <param name="ElapsedTime">移動開始からの秒数。</param>
/// <param name="IsOverlap">移動前の重なり解消であれば真。</param>
public readonly record struct SphereSlideContact3D(SurfaceContact3D Surface, Vector3 Normal, float ElapsedTime, bool IsOverlap);

/// <summary>球の移動結果。上限に達した場合は安全に処理できた位置までを返します。</summary>
/// <param name="Position">処理後の球中心。</param>
/// <param name="Velocity">処理後の速度。</param>
/// <param name="RemainingTime">未処理の秒数。</param>
/// <param name="ContactCount">接触の総数。格納先が短い場合も総数を返します。</param>
/// <param name="IterationLimitReached">未処理時間を残して反復上限に達した場合は真。</param>
public readonly record struct SphereSlideResult3D(Vector3 Position, Vector3 Velocity, float RemainingTime, int ContactCount, bool IterationLimitReached);

/// <summary>球の押し戻しと壁沿いの移動を処理します。重力・反発・接地状態は制御しません。</summary>
public static class SphereSlide3D
{
    /// <summary>呼び出し側で調べた接触を1件処理します。重なり解消では時間を消費しません。</summary>
    /// <param name="position">現在の球中心。</param>
    /// <param name="velocity">現在の速度。</param>
    /// <param name="remainingTime">残り秒数。</param>
    /// <param name="skin">衝突面との間に保つ正の隙間。</param>
    /// <param name="overlap">現在位置の重なり。スイープとの同時指定は不可。</param>
    /// <param name="hit">現在位置から速度×残り秒数までのスイープ結果。どちらも未指定なら残り時間分だけ進みます。</param>
    /// <returns>処理後の球中心、速度、消費・残り時間。</returns>
    public static SphereSlideStep3D Step(Vector3 position, Vector3 velocity, float remainingTime,
        float skin, OverlapHit3D? overlap, SweepHit3D? hit)
    {
        Validate(position, velocity, remainingTime, skin);
        if (overlap.HasValue && hit.HasValue) throw new ArgumentException("Specify at most one contact.");
        if (overlap is { } deep)
            return new(position + deep.Normal * (deep.Depth + skin), Clip(velocity, deep.Normal), remainingTime, 0);
        if (hit is { } sweep)
        {
            float left = remainingTime * (1 - sweep.Fraction);
            return new(sweep.Center + skin * sweep.Normal, Clip(velocity, sweep.Normal), left, remainingTime - left);
        }
        return new(position + velocity * remainingTime, velocity, 0, remainingTime);
    }

    /// <summary>静的な面との初期重なりを解消し、衝突面に沿って球を移動させます。</summary>
    /// <param name="world">照会先の衝突ワールド。</param>
    /// <param name="position">開始時の球中心。</param>
    /// <param name="velocity">初期速度。</param>
    /// <param name="radius">正の球半径。</param>
    /// <param name="seconds">移動に使う秒数。0 の場合は照会しません。</param>
    /// <param name="mask">判定するレイヤー。</param>
    /// <param name="contacts">処理順の格納先。短い場合は入る分だけ記録します。</param>
    /// <param name="maxIterations">重なり解消を含む反復上限。</param>
    /// <param name="skin">衝突面との間に保つ正の隙間。</param>
    /// <returns>処理後の状態と接触総数。</returns>
    public static SphereSlideResult3D Move(CollisionWorld3D world, Vector3 position, Vector3 velocity, float radius,
        float seconds, CollisionMask3D mask, Span<SphereSlideContact3D> contacts = default,
        int maxIterations = 8, float skin = .0005f)
    {
        ArgumentNullException.ThrowIfNull(world);
        Validate(position, velocity, seconds, skin);
        if (!float.IsFinite(radius) || radius <= 0) throw new ArgumentOutOfRangeException(nameof(radius));
        if ((mask & ~CollisionMask3D.Solid) != 0) throw new ArgumentException("Invalid solid mask.", nameof(mask));
        if (maxIterations < 1) throw new ArgumentOutOfRangeException(nameof(maxIterations));
        float left = seconds;
        int count = 0;
        for (int i = 0; i < maxIterations && left > 0; i++)
        {
            SphereSlideStep3D step;
            SphereSlideContact3D contact;
            if (world.TryGetSphereOverlap(position, radius, mask, out var overlap))
            {
                step = Step(position, velocity, left, skin, overlap, null);
                contact = new(overlap.Surface, overlap.Normal, seconds - left, true);
            }
            else if (world.TrySweepSphere(position, position + velocity * left, radius, mask, out var hit))
            {
                step = Step(position, velocity, left, skin, null, hit);
                contact = new(hit.Surface, hit.Normal, seconds - step.RemainingTime, false);
            }
            else
            {
                step = Step(position, velocity, left, skin, null, null);
                return new(step.Position, step.Velocity, 0, count, false);
            }
            if (count < contacts.Length) contacts[count] = contact;
            count++;
            (position, velocity, left) = (step.Position, step.Velocity, step.RemainingTime);
        }
        return new(position, velocity, left, count, left > 0);
    }

    private static Vector3 Clip(Vector3 velocity, Vector3 normal) =>
        velocity - normal * Math.Min(0, Vector3.Dot(velocity, normal));

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static void Validate(Vector3 position, Vector3 velocity, float remainingTime, float skin)
    {
        if (!Finite(position)) throw new ArgumentException("Position must be finite.", nameof(position));
        if (!Finite(velocity)) throw new ArgumentException("Velocity must be finite.", nameof(velocity));
        if (!float.IsFinite(remainingTime) || remainingTime < 0) throw new ArgumentOutOfRangeException(nameof(remainingTime));
        if (!float.IsFinite(skin) || skin <= 0) throw new ArgumentOutOfRangeException(nameof(skin));
    }
}
