#nullable enable
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace Mononotonka;

/// <summary>指定位置から全方向を照らす、影なしの点光源。</summary>
/// <param name="Position">ワールド座標。各成分は有限値。</param>
/// <param name="Color">光の色。アルファは無視する。</param>
/// <param name="Intensity">明るさの倍率。0 は無効、1 が基準。0 以上の有限値。</param>
/// <param name="Range">光が届く半径（m）。正の有限値。距離とともに減衰し、半径で 0 になる。</param>
public readonly record struct PointLight3D(Vector3 Position, Color Color, float Intensity, float Range)
{
    /// <summary>一覧を複製し、描画開始前に件数と全項目を検証する。</summary>
    internal static PointLight3D[] Snapshot(IReadOnlyList<PointLight3D> lights)
    {
        ArgumentNullException.ThrowIfNull(lights);
        int count = lights.Count;
        if (count > RenderSettings3D.MaxPointLights)
            throw new ArgumentException($"点光源は {RenderSettings3D.MaxPointLights} 個までです。", nameof(lights));
        if (count == 0) return Array.Empty<PointLight3D>();
        var result = new PointLight3D[count];
        int active = 0;
        for (int i = 0; i < count; i++)
        {
            var light = lights[i];
            if (!Geometry3D.Finite(light.Position) || !float.IsFinite(light.Intensity) || light.Intensity < 0 ||
                !float.IsFinite(light.Range) || light.Range <= 0)
                throw new ArgumentException($"点光源 [{i}] の座標、明るさ、または半径が不正です。", nameof(lights));
            if (light.Intensity > 0 && (light.Color.R != 0 || light.Color.G != 0 || light.Color.B != 0))
                result[active++] = light;
        }
        Array.Resize(ref result, active);
        return result;
    }
}
