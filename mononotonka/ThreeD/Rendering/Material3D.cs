#nullable enable
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;

namespace Mononotonka;

/// <summary>1回の3D描画で共有する設定。値はパス開始時に検証する。</summary>
public sealed class RenderSettings3D
{
    /// <summary>専用描画先のクリア色。既定は透明で、元の背景が残る。</summary>
    public Color ClearColor { get; init; } = Color.Transparent;
    /// <summary>環境光の色。既定は灰色。</summary>
    public Color AmbientColor { get; init; } = Color.Gray;
    /// <summary>平行光が進むワールド空間の単位方向。既定は真下。</summary>
    public Vector3 LightDirection { get; init; } = Vector3.Down;
    /// <summary>平行光の色。黒で平行光のみ無効化する。</summary>
    public Color LightColor { get; init; } = Color.White;
    /// <summary>フォグの開始・終了距離（m）。未指定で無効。0以上の開始値より終了値を大きくする。</summary>
    public Vector2? FogRange { get; init; }
    /// <summary>終端以遠のフォグ色。既定は白。</summary>
    public Color FogColor { get; init; } = Color.White;
    /// <summary>1 パスで使える点光源の最大数。</summary>
    public const int MaxPointLights = 4;
    /// <summary>この描画パスだけに適用する点光源。既定は空。Begin の時点で複製される。</summary>
    /// <remarks>範囲外に届かず、影を落とさない。Unlit、切り抜き、ビルボード、線には適用しない。</remarks>
    public IReadOnlyList<PointLight3D> PointLights { get; init; } = Array.Empty<PointLight3D>();
}

/// <summary>奥行き判定と色の合成方式。</summary>
public enum BlendMode3D
{
    /// <summary>深度を読み書きし、手前の色で覆う。</summary>
    Opaque,
    /// <summary>アルファ値が指定の境界未満の画素を捨て、残りだけ深度を書き込む。</summary>
    Cutout,
    /// <summary>不透明物の深度を参照し、半透明物を奥から順に重ねる。</summary>
    Alpha,
    /// <summary>不透明物の深度を参照し、発光色を加算する。</summary>
    Additive
}

/// <summary>形状・モデルの描画ごとの任意指定。画像の所有権は移動しない。</summary>
public sealed class Material3D
{
    /// <summary>指定時は元の画像を置き換える。未指定なら形状・モデルの既定画像を使う。</summary>
    public Texture3D? Texture { get; init; }
    /// <summary>元の色へ乗算する色。白は変更なし。</summary>
    public Color Tint { get; init; } = Color.White;
    /// <summary>透過方式。既定は不透明。</summary>
    public BlendMode3D Blend { get; init; } = BlendMode3D.Opaque;
    /// <summary>切り抜きの境界値（0～255）。切り抜き以外では無視する。</summary>
    public byte AlphaCutoff { get; init; } = 128;
    /// <summary>真なら照明による明暗を付けない。既定は照明あり。</summary>
    public bool Unlit { get; init; }
    /// <summary>指定画像の UV を縦横に反復する。既定は画像の端で固定する。</summary>
    public bool WrapTexture { get; init; }
    /// <summary>路面の上描き用に深度をわずかに手前へずらす。下地の後に描画する。</summary>
    public bool Decal { get; init; }
}
