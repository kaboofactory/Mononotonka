# Mononotonka 3D API宣言案（XMLドキュメントコメント付き）

**状態：初版を実装済み。** 本番コードは mononotonka/ThreeD/、ホバーテンプレートは samples/ThreeD/ にある。以下のC#ブロックはシグネチャとコメントを読みやすくした宣言抜粋で、実装本体ではない。 基本動作・受け入れ条件は [Mononotonka 3Dシステム仕様書](mononotonka_3d_spec.md) を参照。この文書は公開するC#の型、シグネチャ、既定値、使用例を具体化する。宣言に含まれる `throw new NotImplementedException()` は型検査用で、動作する実装ではない。

## 初版の実装範囲

3D基盤と一緒に先行して提供するゲームテンプレートは、**ホバーカーのみ**。3Dアクション、3Dシューティング、実車は後続候補とし、初版には専用の操作・物理・サンプルシーンを追加しない。人型向けの三人称カメラ設定は共通カメラAPIに残すが、人型アクションのテンプレートではない。

- **共通基盤**：描画、カメラ、衝突照会、コース読込、固定刻み更新の契約。ホバーカー専用の状態を持たせない。
- **ホバーカーテンプレート**：機体・路面設定を差し替えられる走行制御と、その組み込み例。パイプ外周／内周での吸着、横滑り、高速離脱、空中・再接地、パイプ用カメラを含む。ライブラリ本体から分離して配置する。
- **動作確認**：SampleScene18「立体テストコース」からテンプレートを試せるようにする。ホバー制御をシーン側に重複実装しない。順位・対戦相手・車種の追加はテンプレートの成立条件にしない。

## 最初に見る場所

| やりたいこと | この文書の入口 | 実装時の配置候補 |
|---|---|---|
| 箱・FBXモデル・ビルボードを描く | `Ton.G3D` → `Begin(camera)` → `RenderPass3D.Draw*` | `mononotonka/Ton.cs` の入口と `mononotonka/ThreeD/Rendering/` |
| 人物・パイプ走行の三人称視点 | `FollowCamera3D.Create(CameraPreset.Character)` または `Pipe` | `mononotonka/ThreeD/Camera/` |
| 路面、壁、センサーを問い合わせる | `CollisionWorld3D.TryRaycast`・`TrySweepSphere` | `mononotonka/ThreeD/Physics/` |
| Blenderから出力したコースを読み込む | `Course3D.Load` → `CreateCollisionWorld` | `mononotonka/ThreeD/Content/` |
| 吸着と離脱の挙動を作る | `HoverMotor3D`（初版のホバーカーテンプレート） | `samples/ThreeD/`。ライブラリ本体とは分ける |

### 全体の約束

- アプリ側で `Ton.G3D` と `Ton.Gra` を選ぶ。3D描画サービスはホスト所有、姿勢・コース・カメラ・走行状態はシーン所有。CPUのみのコース読込と物理・カメラの計算に `Ton.Instance` やGPUは不要。
- 実装は既存の `Ton` クラスにプロパティを追加し、この宣言例のクラスを別途作らない。コードブロックは実装時の分割単位を示す。 `using` と名前空間宣言は各ファイルの先頭に置く。
- `Vector3` / `Matrix` / `Quaternion` はMonoGameの型。右手系で +Y が上、−Z が初期前方。長さm、時間s、速度m/s、角度rad。画面ピクセルだけ明示的に区別する。
- 入力を読む→固定刻みで走行→追従カメラ → 描画の順。 `Try` の `false` は非ヒット等の正常な不成立。未対応素材や壊れたデータは例外にし、結果と混ぜない。
- コメントはそのままC#のXMLドキュメントとして使う。引数の単位、呼べる時点、戻り値、破棄の要否をAPI定義に記載する。

2Dを初期化しないホスト向けの入口は TonGraphics3D.CreateStandalone(Game game)。GraphicsDevice の作成後に呼び、返されたサービスは呼び出し元が描画スレッド上で Dispose する。通常の Ton.G3D はホスト所有なので呼び出し元で破棄しない。

## 使い方：描画、判定、走行の順に試す

各例は独立したファイルとして扱う。例1は既存の `IScene` と2D表示を使用するが、例2と例3の計算には描画デバイスを必要としない。補助クラス `CourseView` と `PipeDemo` は呼び出し側の例で、ライブラリの公開型ではない。

### 例1：箱を置き、手前に2Dの文字を重ねる

既存の `IScene` に追加する例。フォント読み込み済みを前提とする。パスはフレーム内、箱はシーン内で使い切る。

```csharp
#nullable enable
using Microsoft.Xna.Framework;
using Mononotonka;

internal sealed class BoxScene : IScene
{
    private readonly Camera3D camera = new();
    private Mesh3D? box;

    public void Initialize()
    {
        camera.LookAt(new Vector3(0, 2, 5), Vector3.Zero, Vector3.Up);
        box = Ton.G3D.CreateBox(Vector3.One, Color.CornflowerBlue);
    }

    public void Update(GameTime gameTime) { }

    public void Draw()
    {
        if (box is null) return;
        using (var pass = Ton.G3D.Begin(camera))
        {
            pass.Draw(box, Matrix.Identity);
        }
        Ton.Gra.DrawText("1 m", 20, 20, color: Color.White);
    }

    public void Terminate()
    {
        box?.Dispose();
        box = null;
    }
}
```

`using var pass = …` を `Draw` の先頭に置くと、同じメソッド内のHUD描画までパスが開いたままになる。例のようにブロックを閉じてから2Dを描く。

### 例2：壁に当たる場所を調べ、車体や人物を追う

この例では `Stream` を開いた呼び出し側が、構築後にそのストリームを閉じる。設定画面などで停止している間は更新しない。以下の `CourseView` はゲームが用意する使用例であり、ライブラリの公開型ではない。

```csharp
#nullable enable
using System.IO;
using Microsoft.Xna.Framework;
using Mononotonka;

internal sealed class CourseView
{
    private readonly CollisionWorld3D world;
    private readonly FollowCamera3D follow;

    public CourseView(Stream json, CameraPreset preset = CameraPreset.Pipe)
    {
        var course = Course3D.Load(json);
        world = course.CreateCollisionWorld();
        follow = FollowCamera3D.Create(preset);
    }

    public bool TryWall(Vector3 from, Vector3 to, out SweepHit3D hit)
        => world.TrySweepSphere(from, to, 0.9f, CollisionMask3D.Wall, out hit);

    public Camera3D UpdateView(
        Vector3 position, Vector3 velocity, Vector3 forward, Vector3 up,
        Vector3? surfaceNormal, FollowInput3D input, float dt)
    {
        var target = new FollowTarget3D(position, velocity, forward, up, surfaceNormal);
        return follow.Update(target, input, dt, world);
    }
}
```

`TryWall` は半径0.9 mの球を移動させたときの最初の壁を**調べるだけ**。車体の位置や速度は変更しない。初期めり込みは別の重なり照会で解決する。物理更新後の状態で `UpdateView` を呼び、戻ったカメラを例1の `Begin` に渡す。停止中に `velocity` を手作業で正規化しない。視点は速度に応じて車体前方へ切り替わる。

### 例3：60 Hzの更新ごとに物理を2回進め、追従カメラを1回だけ更新する

初版のホバーカーテンプレートをゲーム側から使うときの結線。コース上の有効な位置・向き・面番号から開始する。描画回数に合わせて `Advance` の呼び出し回数を増やさない。

```csharp
#nullable enable
using Microsoft.Xna.Framework;
using Mononotonka;
using Mononotonka.Samples.ThreeD;

internal sealed class PipeDemo
{
    private const float SceneSeconds = 1f / 60f;
    private readonly CollisionWorld3D world;
    private readonly HoverMotor3D motor;
    private readonly FollowCamera3D follow = FollowCamera3D.Create(CameraPreset.Pipe);

    public PipeDemo(CollisionWorld3D world, Vector3 start, Quaternion pose, int faceId)
    {
        this.world = world;
        motor = new HoverMotor3D(world, new HoverSettings3D { StepSeconds = SceneSeconds / 2 });
        motor.Reset(start, pose, faceId: faceId);
        follow.Reset(Target(), world);
    }

    public Camera3D Advance(Vector3 drive, float turnRate, bool jumpPressed, FollowInput3D look)
    {
        for (int i = 0; i < 2; i++)
        {
            motor.Step(new HoverInput3D
            {
                DriveAcceleration = drive,
                TurnRate = turnRate,
                JumpSpeed = i == 0 && jumpPressed ? 8f : 0f
            });
        }
        return follow.Update(Target(), look, SceneSeconds, world);
    }

    private FollowTarget3D Target()
    {
        var s = motor.State;
        return new FollowTarget3D(
            s.Position, s.Velocity,
            Vector3.Transform(Vector3.Forward, s.Orientation),
            Vector3.Transform(Vector3.Up, s.Orientation),
            s.Contact?.Normal);
    }
}
```

`drive` はワールド座標の加速度、`turnRate` は rad/s。ジャンプの8 m/sは例示値。ボタンの押下イベントは最初の物理tickのみに渡し、見回し入力はカメラ更新時に一度だけ消費する。人物の自由視点なら例2のコンストラクターに `CameraPreset.Character` を渡す。人物にホバー制御を付ける必要はない。

## API宣言とXMLドキュメントコメント

### 共通入口：Ton.G3D

```csharp
#nullable enable
using System;

namespace Mononotonka;

/// <summary>ライブラリの共通入口。この抜粋は3D用の追加部分だけを示します。</summary>
public class Ton
{
    /// <summary>3D描画・モデル読み込みの入口を取得します。</summary>
    /// <value>現在のホストが所有する3D描画サービス。利用者は破棄しません。</value>
    /// <remarks>通常は既存の Ton.Instance.Initialize の後で取得します。2D専用アプリには3Dリソースを先行確保しません。コース読み込みや衝突照会だけならこの入口は不要です。</remarks>
    /// <exception cref="InvalidOperationException">3D描画ホストが初期化されていません。</exception>
    public static TonGraphics3D G3D => throw new NotImplementedException();
}
```

### 描画・モデル・ビルボード

```csharp
#nullable enable
using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;

namespace Mononotonka;

/// <summary>Ton.G3D から使う3D描画サービス。GPU資源は初回使用時に確保する。</summary>
/// <remarks>描画スレッドで使用する。生成と終了処理はホストの責務で、利用側は直接生成しない。
/// 資源の作成・読込はパス外でのみ行う。2Dを併用しないホストでは現在の描画先をそのまま親とする。</remarks>
public sealed class TonGraphics3D
{
    internal TonGraphics3D() => throw new NotImplementedException();

    /// <summary>新しい深度付き描画パスを開き、指定時点のカメラと現在の描画先の実寸を採用する。</summary>
    /// <param name="camera">有効な視点。呼び出し後の変更は次のパスから反映する。</param>
    /// <param name="settings">照明、背景色、フォグ。省略時は既定の描画設定を使う。</param>
    /// <returns>同じフレームで using ブロックを閉じると、親の描画先へ合成されるパス。</returns>
    /// <exception cref="ArgumentNullException">カメラが未指定。</exception>
    /// <exception cref="ArgumentException">クリップ範囲や描画設定が不正。</exception>
    /// <exception cref="InvalidOperationException">別のパスが開いている、または初期化前。</exception>
    /// <exception cref="NotSupportedException">深度24ビットと16ビットのどちらも使用できない。</exception>
    /// <remarks>初期化に失敗した場合も元の描画状態へ戻す。2DのHUDはパスを閉じてから描く。</remarks>
    public RenderPass3D Begin(Camera3D camera, RenderSettings3D? settings = null)
        => throw new NotImplementedException();

    /// <summary>ローカル原点を中心とする箱を作る。衝突形状は作らない。</summary>
    /// <param name="size">X・Y・Z各軸の全長（m）。各成分は有限かつ正。</param>
    /// <param name="color">基本色。既定の描画は不透明。</param>
    /// <returns>呼び出し元が解放する箱のメッシュ。</returns>
    /// <exception cref="ArgumentOutOfRangeException">寸法が不正。</exception>
    public Mesh3D CreateBox(Vector3 size, Color color) => throw new NotImplementedException();

    /// <summary>原点中心で上面が +Y を向く平面を作る。</summary>
    /// <param name="size">X方向の幅とZ方向の奥行き（m）。両方とも有限かつ正。</param>
    /// <param name="color">基本色。</param>
    /// <returns>呼び出し元が解放する平面のメッシュ。</returns>
    /// <exception cref="ArgumentOutOfRangeException">寸法が不正。</exception>
    public Mesh3D CreatePlane(Vector2 size, Color color) => throw new NotImplementedException();

    /// <summary>ローカル原点を中心とする球を作る。</summary>
    /// <param name="radius">半径（m）。有限かつ正。</param>
    /// <param name="color">基本色。</param>
    /// <param name="segments">赤道の分割数。4以上の偶数。緯度方向の分割数はその半分。</param>
    /// <returns>呼び出し元が解放する球のメッシュ。</returns>
    /// <exception cref="ArgumentOutOfRangeException">半径または分割数が不正。</exception>
    public Mesh3D CreateSphere(float radius, Color color, int segments = 16)
        => throw new NotImplementedException();

    /// <summary>任意の三角形リストを静的メッシュに変換する。Reach用の分割は内部で行う。</summary>
    /// <param name="vertices">ローカル位置（m）、単位法線、UV。呼び出し中に内容をコピーする。</param>
    /// <param name="indices">0始まりの頂点番号。3個で1面。外積 (b−a)×(c−a) の向きを表とする。</param>
    /// <param name="color">乗算する基本色。省略時は白。</param>
    /// <returns>呼び出し元が解放するメッシュ。単一三角形にも使用できる。</returns>
    /// <exception cref="ArgumentException">頂点・面が空、値が非有限、法線・添字・頂点順の組が不正、または縮退面を含む。</exception>
    public Mesh3D CreateMesh(ReadOnlySpan<VertexPositionNormalTexture> vertices,
        ReadOnlySpan<int> indices, Color? color = null) => throw new NotImplementedException();

    /// <summary>コンテンツパイプラインで変換した静的モデルを借りる。</summary>
    /// <param name="assetName">Content基準の拡張子なし論理名。例：3d/courses/ridge/visual。</param>
    /// <returns>この呼び出し専用の借用ハンドル。利用終了時に解放する。</returns>
    /// <exception cref="ArgumentException">空文字列・絶対パス・親階層参照などの不正な論理名。</exception>
    /// <exception cref="ContentLoadException">指定資産が存在しない、またはモデルとして読めない。</exception>
    public Model3D LoadModel(string assetName) => throw new NotImplementedException();

    /// <summary>メッシュやビルボードに貼る2次元画像を借りる。</summary>
    /// <param name="assetName">Content基準の拡張子なし論理名。</param>
    /// <returns>利用終了時に解放する借用ハンドル。MonoGameのボリュームテクスチャとは別の型。</returns>
    /// <exception cref="ArgumentException">空文字列・絶対パス・親階層参照などの不正な論理名。</exception>
    /// <exception cref="ContentLoadException">指定資産が存在しない、または画像として読めない。</exception>
    public Texture3D LoadTexture(string assetName) => throw new NotImplementedException();
}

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
}

/// <summary>1視点・1描画先の描画指示を蓄え、終了時に描画して状態を復元する。</summary>
/// <remarks>描画対象はパスを閉じるまで破棄しない。描画中は親の描画先を変更せず、別のパスや2D描画を開始しない。</remarks>
public sealed class RenderPass3D : IDisposable
{
    internal RenderPass3D() => throw new NotImplementedException();

    /// <summary>生成済みのメッシュを描画対象に追加する。</summary>
    /// <param name="mesh">同じホストで作成したメッシュ。</param>
    /// <param name="world">ローカルからワールドへの変換行列。</param>
    /// <param name="material">省略時は元の基本色に既定の材質を適用する。</param>
    /// <exception cref="ArgumentException">行列・資源・材質の指定が不正。</exception>
    /// <exception cref="ObjectDisposedException">パスまたは資源が解放済み。</exception>
    public void Draw(Mesh3D mesh, Matrix world, Material3D? material = null)
        => throw new NotImplementedException();

    /// <summary>静的モデルの各部品の絶対変換にワールド変換を合成して描く。</summary>
    /// <param name="model">読み込み済みのモデル。</param>
    /// <param name="world">モデル全体を配置するワールド変換行列。</param>
    /// <param name="material">省略時はモデル内の材質を使用する。</param>
    /// <exception cref="ArgumentException">行列・資源・材質の指定が不正。</exception>
    /// <exception cref="ObjectDisposedException">パスまたは資源が解放済み。</exception>
    public void DrawModel(Model3D model, Matrix world, Material3D? material = null)
        => throw new NotImplementedException();

    /// <summary>中央基準の看板や粒子を描く。軸と視線が平行なときはカメラの右・上の順に補う。</summary>
    /// <param name="texture">板に貼る2次元画像。</param>
    /// <param name="center">ワールド空間の中心（m）。</param>
    /// <param name="size">幅・高さ（m）。画面のピクセル数ではない。</param>
    /// <param name="axis">省略時は画面に正対。指定時はこの単位ベクトルを上として軸回りに回転する。</param>
    /// <param name="blend">深度・透過の方式。既定は半透明。</param>
    /// <param name="tint">乗算色。省略時は白。</param>
    /// <param name="alphaCutoff">切り抜き時だけ使うアルファ境界値（0～255）。</param>
    /// <exception cref="ArgumentException">中心・寸法・軸が不正、または寸法が正でない。</exception>
    /// <exception cref="ObjectDisposedException">パスまたは画像が解放済み。</exception>
    public void DrawBillboard(Texture3D texture, Vector3 center, Vector2 size,
        Vector3? axis = null, BlendMode3D blend = BlendMode3D.Alpha, Color? tint = null,
        byte alphaCutoff = 128) => throw new NotImplementedException();

    /// <summary>軸や接地法線の確認用に、深度を参照する線分を描く。</summary>
    /// <param name="from">始点のワールド座標（m）。</param>
    /// <param name="to">終点のワールド座標（m）。</param>
    /// <param name="color">線の色。</param>
    /// <exception cref="ArgumentException">端点に非有限値を含む。</exception>
    /// <exception cref="ObjectDisposedException">パスが終了済み。</exception>
    public void DrawLine(Vector3 from, Vector3 to, Color color) => throw new NotImplementedException();

    /// <summary>このパスのカメラで世界座標を描画先に射影する。遮蔽物の有無は検査しない。</summary>
    /// <param name="worldPosition">調べる点のワールド座標（m）。</param>
    /// <param name="screenPixels">成功時は描画先の左上を原点とするピクセル座標（下が正）。失敗時はゼロ。</param>
    /// <param name="depth">成功時は近面0から遠面1の深度。失敗時はゼロ。</param>
    /// <returns>視錐台内なら真。背面・範囲外なら偽。</returns>
    /// <exception cref="ArgumentException">座標に非有限値を含む。</exception>
    /// <exception cref="ObjectDisposedException">パスが終了済み。</exception>
    public bool TryProject(Vector3 worldPosition, out Vector2 screenPixels, out float depth)
        => throw new NotImplementedException();

    /// <summary>不透明・切り抜き、次いで透過物を描き、成功・失敗を問わず親の描画状態を復元する。再度の解放は何もしない。</summary>
    /// <exception cref="InvalidOperationException">開始時と違うスレッドから終了しようとした。</exception>
    public void Dispose() => throw new NotImplementedException();
}

/// <summary>作成者が所有する静的な頂点・インデックスバッファの組。</summary>
public sealed class Mesh3D : IDisposable
{
    internal Mesh3D() => throw new NotImplementedException();

    /// <summary>専有するバッファを解放する。同じハンドルの再解放は何もしない。</summary>
    /// <exception cref="InvalidOperationException">開いているパスがまだこの資源を参照している。</exception>
    public void Dispose() => throw new NotImplementedException();
}

/// <summary>静的モデルの借用ハンドル。共有中のGPU資源はホストが管理する。</summary>
public sealed class Model3D : IDisposable
{
    internal Model3D() => throw new NotImplementedException();

    /// <summary>自分の借用を終了する。他の借用には影響しない。同じハンドルの再解放は何もしない。</summary>
    /// <exception cref="InvalidOperationException">開いているパスがまだこの資源を参照している。</exception>
    public void Dispose() => throw new NotImplementedException();
}

/// <summary>板や形状に貼る画像の借用ハンドル。Microsoft.Xna.Framework.Graphics.Texture3D とは異なる。</summary>
public sealed class Texture3D : IDisposable
{
    internal Texture3D() => throw new NotImplementedException();

    /// <summary>自分の借用を終了する。他の借用には影響しない。同じハンドルの再解放は何もしない。</summary>
    /// <exception cref="InvalidOperationException">開いているパスがまだこの資源を参照している。</exception>
    public void Dispose() => throw new NotImplementedException();
}
```

### 固定カメラ・三人称追従

```csharp
#nullable enable
using System;
using Microsoft.Xna.Framework;

namespace Mononotonka
{
    /// <summary>3D描画に渡す視点と透視投影の設定。追従対象、2D画面、描画デバイスを必要としません。</summary>
    public sealed class Camera3D
    {
        /// <summary>原点から−Zを向く視点を作ります。上は+Y、垂直画角はπ/3 rad、近面は0.1 m、遠面は1,000 mです。</summary>
        public Camera3D() => throw new NotImplementedException();

        /// <summary>視点のワールド座標（m）。</summary>
        public Vector3 Position => throw new NotImplementedException();

        /// <summary>視線方向の単位ベクトル。機体の前方とは限りません。</summary>
        public Vector3 Forward => throw new NotImplementedException();

        /// <summary>視線と直交する画面上方向の単位ベクトル。</summary>
        public Vector3 Up => throw new NotImplementedException();

        /// <summary>ワールド座標を視点座標へ変換する行列。</summary>
        public Matrix View => throw new NotImplementedException();

        /// <summary>指定点を見るように視点を配置し、視線に垂直になるよう上方向を補正します。</summary>
        /// <param name="position">視点のワールド座標（m）。</param>
        /// <param name="target">視点と異なる注視点のワールド座標（m）。</param>
        /// <param name="up">視線と平行でない上方向の単位ベクトル。通常は <see cref="Vector3.Up"/>。</param>
        /// <exception cref="ArgumentException">非有限値、同一点、無効な上方向などのため姿勢を決定できません。</exception>
        public void LookAt(Vector3 position, Vector3 target, Vector3 up) => throw new NotImplementedException();

        /// <summary>画角と表示距離を変更します。縦横比は描画先の実寸からパス開始時に決まります。</summary>
        /// <param name="verticalFov">垂直画角（rad）。0より大きくπ未満。</param>
        /// <param name="near">近クリップ面までの距離（m）。正の値。</param>
        /// <param name="far">遠クリップ面までの距離（m）。近面より大きい値。</param>
        /// <exception cref="ArgumentOutOfRangeException">値が非有限または範囲外です。</exception>
        public void SetPerspective(float verticalFov, float near, float far) => throw new NotImplementedException();

        /// <summary>指定した縦横比で透視投影行列を計算します。カメラの設定は変更しません。</summary>
        /// <param name="aspectRatio">描画先の幅を高さで割った正の有限値。</param>
        /// <returns>現在の画角・近面・遠面を反映した投影行列。</returns>
        /// <exception cref="ArgumentOutOfRangeException">縦横比が無効です。</exception>
        public Matrix GetProjection(float aspectRatio) => throw new NotImplementedException();
    }

    /// <summary>生成時の追従設定。生成後に変更した個別の設定は、更新時に上書きしません。</summary>
    public enum CameraPreset
    {
        /// <summary>人型向け。自由旋回・対象注視・世界上を使い、手を離しても見回した方位を保ちます。</summary>
        Character,
        /// <summary>立体走行向け。進行方向の背後・進行先注視・路面上を使い、無操作時は見回しを解除します。</summary>
        Pipe
    }

    /// <summary>追従する視点位置の決め方。視線・画面上とは独立に指定できます。</summary>
    public enum PositionMode
    {
        /// <summary>対象の移動のみを追い、旋回角は手動で決定します。</summary>
        Orbit,
        /// <summary>世界の水平面に射影した対象の背後。人物の上下の傾きを継承しません。</summary>
        BehindYaw,
        /// <summary>上下を含めた対象の前方を基準に、背後へ配置します。</summary>
        BehindBody,
        /// <summary>実際の移動方向の背後。停止付近だけ機体の前方を基準にします。</summary>
        BehindTravel
    }

    /// <summary>視点からどこを見るかを選びます。</summary>
    public enum AimMode
    {
        /// <summary>胸や頭など、対象の注視基準点を見ます。</summary>
        LookAtTarget,
        /// <summary>移動速度に応じて進行先を見ます。位置と共通の低速判定を使います。</summary>
        LookAhead,
        /// <summary>対象の向きに追従せず、入力で決めた視線を保ちます。</summary>
        Manual
    }

    /// <summary>画面の上方向を決める基準。</summary>
    public enum UpMode
    {
        /// <summary>ワールドの+Yを上とします。</summary>
        World,
        /// <summary>接地時は内周・外周とも路面から機体へ向く方向。離陸直後だけこれを維持し、徐々に世界上へ戻します。</summary>
        Surface,
        /// <summary>対象自身の上方向に追従します。</summary>
        Body
    }

    /// <summary>ある時点の追従対象。2Dキャラクターや車両固有のクラスは不要です。</summary>
    /// <param name="Position">胸や機体中心など、注視基準点のワールド座標（m）。</param>
    /// <param name="Velocity">ワールド速度（m/s）。停止時はゼロ。</param>
    /// <param name="Forward">対象の単位前方。水平を向く人型はY成分を0にできます。</param>
    /// <param name="Up">対象の単位上方向。前方と直交させます。</param>
    /// <param name="SurfaceNormal">接地時の追従用単位法線。路面から機体へ向け、空中ならnull。</param>
    public readonly record struct FollowTarget3D(
        Vector3 Position, Vector3 Velocity, Vector3 Forward, Vector3 Up, Vector3? SurfaceNormal = null);

    /// <summary>今回の更新で一度だけ使う見回し入力。入力なしの場合はdefaultを渡します。</summary>
    /// <param name="YawDelta">右を正とする水平角の変化量（rad）。スティック角速度には秒を掛け、マウス移動量には感度だけを掛けます。</param>
    /// <param name="PitchDelta">上を正とする仰角の変化量（rad）。</param>
    /// <param name="Recenter">背後へ滑らかに戻す押下イベント。人型では水平背後、走行では現在の進行基準へ戻します。</param>
    public readonly record struct FollowInput3D(float YawDelta, float PitchDelta, bool Recenter = false);

    /// <summary>カメラごとの調整値。変更は次の更新またはリセットで検証・適用します。</summary>
    public sealed class FollowCameraOptions3D
    {
        internal FollowCameraOptions3D() => throw new NotImplementedException();

        /// <summary>位置の追従方法。</summary>
        public PositionMode PositionMode { get; set; }
        /// <summary>視線の追従方法。</summary>
        public AimMode AimMode { get; set; }
        /// <summary>画面上の基準。</summary>
        public UpMode UpMode { get; set; }
        /// <summary>対象からの後方距離（m）。正の値。</summary>
        public float Distance { get; set; }
        /// <summary>位置に加える上方向のオフセット（m）。負なら下方。</summary>
        public float Height { get; set; }
        /// <summary>進行先を注視する時間（秒）。0以上。</summary>
        public float LookAheadSeconds { get; set; }
        /// <summary>速度に基づく先読み距離の上限（m）。0以上。</summary>
        public float MaxLookAheadDistance { get; set; }
        /// <summary>この速度以下で機首基準へ戻る下限（m/s）。初期案1。0以上、上限未満。</summary>
        public float BodySpeed { get; set; }
        /// <summary>この速度以上で進行基準へ移る上限（m/s）。初期案3。中間では前の基準を保ちます。</summary>
        public float TravelSpeed { get; set; }
        /// <summary>位置の追従誤差が半分になる時間（秒）。0で即時、負不可。</summary>
        public float PositionHalfLife { get; set; }
        /// <summary>視線の追従誤差が半分になる時間（秒）。0で即時、負不可。</summary>
        public float AimHalfLife { get; set; }
        /// <summary>ロールの追従誤差が半分になる時間（秒）。0で即時、負不可。角速度制限を優先します。</summary>
        public float RollHalfLife { get; set; }
        /// <summary>ロール変化の上限角速度（rad/s）。正の値。</summary>
        public float MaxRollRate { get; set; }
        /// <summary>離陸時の上方向を維持する時間（秒）。初期案0.15。0以上。着地で打ち切ります。</summary>
        public float AirUpHoldSeconds { get; set; }
        /// <summary>見回し無操作から自動復帰を開始するまでの秒数。0以上。nullで手動復帰のみ。</summary>
        public float? RecenterDelaySeconds { get; set; }
        /// <summary>壁とカメラの接触を調べる球の半径（m）。正の値。</summary>
        public float ObstacleRadius { get; set; }
    }

    /// <summary>対象ごとに追従履歴を管理します。シーン初期化時に一度だけ生成し、複数視点で共有しません。</summary>
    public sealed class FollowCamera3D
    {
        private FollowCamera3D() => throw new NotImplementedException();

        /// <summary>用途に合わせて追従位置、視線、画面上の初期設定を選びます。</summary>
        /// <param name="preset">人型はCharacter、パイプ内外の走行はPipe。</param>
        /// <returns>独立した履歴と設定を持つ追従カメラ。</returns>
        /// <exception cref="ArgumentOutOfRangeException">未定義のプリセットです。</exception>
        public static FollowCamera3D Create(CameraPreset preset) => throw new NotImplementedException();

        /// <summary>このカメラ専用の設定。プリセットを起点に、必要な項目だけを変更できます。</summary>
        public FollowCameraOptions3D Options => throw new NotImplementedException();

        /// <summary>直近の更新で進行基準を選んだときのみtrue。低速の機首基準と区別する診断用です。</summary>
        public bool UsesTravelDirection => throw new NotImplementedException();

        /// <summary>ワープや再出走時に見回し、低速判定、遮蔽と補間の履歴を消し、新しい対象へ即時に配置します。</summary>
        /// <param name="target">移動後の対象。しきい値の中間から開始する場合は機首基準。</param>
        /// <param name="collisionWorld">遮蔽の照会先。nullなら遮蔽補正のみ省略。</param>
        /// <returns>初期配置した描画用カメラ。このコントローラーが所有します。</returns>
        /// <exception cref="ArgumentException">対象の姿勢または座標が無効です。</exception>
        /// <exception cref="InvalidOperationException">設定の範囲や上下限の関係が不正です。</exception>
        public Camera3D Reset(FollowTarget3D target, CollisionWorld3D? collisionWorld = null) => throw new NotImplementedException();

        /// <summary>物理更新後に位置・視線・画面上を更新します。描画のたびには呼びません。</summary>
        /// <param name="target">物理更新が完了した時点の対象。</param>
        /// <param name="input">今回分の角度差と復帰イベント。サブステップへ同じ角度差を重複適用しません。</param>
        /// <param name="dt">前回からの正の有限秒数。休止中は呼ばず、休止時間を含めません。</param>
        /// <param name="collisionWorld">注視基準点から視点まで球を掃引する照会先。nullなら遮蔽補正のみ省略。</param>
        /// <returns>このコントローラーが所有し、次回も更新する描画用カメラ。履歴の保存には姿勢の値をコピーします。</returns>
        /// <remarks>
        /// 初回は対象へ即時に配置します。Pipeでは接地中の接線速度、空中では実速度を使い、
        /// 横滑りや逆走でも移動先を映します。停止付近では機首へ切り替え、中間域では基準を保持します。
        /// 真上・真下では直前の右方向を利用し、停止や反転でもゼロベクトルを正規化しません。
        /// 遮蔽時は自身・センサーを除外して即座に距離を縮め、解消後にだけ緩やかに戻します。
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">経過秒が範囲外です。</exception>
        /// <exception cref="ArgumentException">対象が無効、または入力に非有限値があります。</exception>
        /// <exception cref="InvalidOperationException">設定の範囲や上下限の関係が不正です。</exception>
        public Camera3D Update(FollowTarget3D target, FollowInput3D input, float dt, CollisionWorld3D? collisionWorld = null) => throw new NotImplementedException();
    }
}
```

### レイ・球の掃引・センサー

```csharp
#nullable enable
using System;
using Microsoft.Xna.Framework;

namespace Mononotonka;

/// <summary>固体との交差を調べる対象。センサーの通過は別の照会で取得する。</summary>
[Flags]
public enum CollisionMask3D
{
    /// <summary>何とも交差しない。</summary>
    None = 0,
    /// <summary>外周・内周・一般路面。</summary>
    Road = 1,
    /// <summary>壁などの障害物。</summary>
    Wall = 2,
    /// <summary>路面と壁の両方。カメラ遮蔽や車体の移動に使う。</summary>
    Solid = Road | Wall
}

/// <summary>交差した三角形と接触位置。照会に成功した場合だけ読む。</summary>
/// <remarks>座標・法線はワールド空間。面の向きは頂点順で決まり、視線や重力に合わせて反転しない。</remarks>
public readonly struct SurfaceContact3D
{
    /// <summary>コース内の面配列の添字。0始まり。再出力後の同一性は保証しない。</summary>
    public int FaceId => throw new NotImplementedException();
    /// <summary>区間ID。立体交差で以前の区間や隣接先との連続性を調べる。</summary>
    public string SegmentId => throw new NotImplementedException();
    /// <summary>材質ID。横グリップや吸着上限の取得に使う。</summary>
    public string MaterialId => throw new NotImplementedException();
    /// <summary>判定対象の種別。路面または壁のいずれか一方。</summary>
    public CollisionMask3D Layer => throw new NotImplementedException();
    /// <summary>三角形上の接触点（m）。球の中心ではない。</summary>
    public Vector3 Point => throw new NotImplementedException();
    /// <summary>面の表向きの単位法線。路面では走行可能側を指す。</summary>
    public Vector3 GeometricNormal => throw new NotImplementedException();
    /// <summary>追従用の単位法線。同じ側の連続した路面だけで補間する。壁では幾何法線に等しい。</summary>
    public Vector3 SurfaceNormal => throw new NotImplementedException();
}

/// <summary>レイと固体の交点。方向に沿って測った距離を持つ。</summary>
public readonly struct RayHit3D
{
    /// <summary>交差した面と接触点。</summary>
    public SurfaceContact3D Surface => throw new NotImplementedException();
    /// <summary>始点から接触点までの距離（m）。</summary>
    public float Distance => throw new NotImplementedException();
}

/// <summary>移動する球が最初に固体に触れた時点の情報。衝突応答は行わない。</summary>
public readonly struct SweepHit3D
{
    /// <summary>接触した面と接触点。</summary>
    public SurfaceContact3D Surface => throw new NotImplementedException();
    /// <summary>移動区間での接触割合。始点は0、終点は1。等速なら経過秒はこの値と刻み秒の積。</summary>
    public float Fraction => throw new NotImplementedException();
    /// <summary>始点から接触時の球中心までの移動距離（m）。</summary>
    public float Distance => throw new NotImplementedException();
    /// <summary>接触時の球中心（m）。</summary>
    public Vector3 Center => throw new NotImplementedException();
    /// <summary>接触点から中心へ向く単位法線。辺・頂点では面法線とは限らない。速度応答にはこちらを使う。</summary>
    public Vector3 Normal => throw new NotImplementedException();
}

/// <summary>球が三角形へ入り込んだ深さと、単一面からの押し戻し方向。</summary>
public readonly struct OverlapHit3D
{
    /// <summary>重なった面。接触点は球中心に最も近い三角形上の点。</summary>
    public SurfaceContact3D Surface => throw new NotImplementedException();
    /// <summary>押し戻す単位方向。中心と接触点が一致した場合は面の表向き。</summary>
    public Vector3 Normal => throw new NotImplementedException();
    /// <summary>この面単独に対する正の侵入深度（m）。多面接触では補正後に再照会する。</summary>
    public float Depth => throw new NotImplementedException();
}

/// <summary>車体の基準点がセンサー面を通り抜けた記録。物理的に押し戻さない。</summary>
public readonly struct SensorCrossing3D
{
    /// <summary>センサー面の添字。ゲートとしてまとめる場合はゲーム側で対応付ける。</summary>
    public int FaceId => throw new NotImplementedException();
    /// <summary>通過した区間ID。</summary>
    public string SegmentId => throw new NotImplementedException();
    /// <summary>交点のワールド座標（m）。</summary>
    public Vector3 Point => throw new NotImplementedException();
    /// <summary>始点を除外し、終点を含む通過割合。区間を連結しても境界を二重計上しない。</summary>
    public float Fraction => throw new NotImplementedException();
    /// <summary>面の法線に沿う通過なら真。頂点順を制作者が定義し、周回順はゲーム側で判断する。</summary>
    public bool IsForward => throw new NotImplementedException();
}

/// <summary>静的なコースへの衝突照会。コース読込後に一度作成し、描画や2Dキャラクターなしでも利用できる。</summary>
/// <remarks>
/// シーンが保持する読み取り専用の検索用データ。照会で機体を移動したり、効果を発動したりしない。
/// 座標と距離はワールド空間のm。固体は両面を検出し、着地する側の判定には幾何法線を使う。
/// 等距離なら小さい面IDを優先する。非ヒット時の out 値は既定値なので参照しない。
/// </remarks>
public sealed class CollisionWorld3D
{
    /// <summary>コースから静的な検索用データを構成する。</summary>
    /// <param name="course">検証済みのコース。</param>
    internal CollisionWorld3D(Course3D course) => throw new NotImplementedException();

    /// <summary>指定した距離までの最も近い交点を求める。上下に複数の道がある場合は全候補の照会を使う。</summary>
    /// <param name="origin">始点（m）。</param>
    /// <param name="direction">レイの向き。長さ1のベクトル。</param>
    /// <param name="maxDistance">最大距離（m）。0以上。終点を含む。</param>
    /// <param name="mask">対象となる固体。Noneなら常に非ヒット。</param>
    /// <param name="hit">成功時の交点。失敗時は既定値。</param>
    /// <returns>対象に交差すれば真。</returns>
    /// <exception cref="ArgumentException">座標が非有限、方向が単位長でない、またはマスクに未知のビットがある。</exception>
    /// <exception cref="ArgumentOutOfRangeException">最大距離が負または非有限。</exception>
    public bool TryRaycast(Vector3 origin, Vector3 direction, float maxDistance, CollisionMask3D mask, out RayHit3D hit)
        => throw new NotImplementedException();

    /// <summary>レイに交差する全候補を距離、面IDの順で取得する。接続区間の選別は呼び出し側で行う。</summary>
    /// <param name="origin">始点（m）。</param>
    /// <param name="direction">単位方向。</param>
    /// <param name="maxDistance">終点を含む非負の最大距離（m）。</param>
    /// <param name="mask">対象となる固体。</param>
    /// <param name="results">先頭から格納する呼び出し側の領域。空の場合は件数だけを求める。</param>
    /// <returns>格納前の総件数。領域長を超えたら領域を広げて再照会する。実際の格納数は総件数と領域長の小さい方。</returns>
    /// <exception cref="ArgumentException">座標・方向・マスクが不正。</exception>
    /// <exception cref="ArgumentOutOfRangeException">最大距離が負または非有限。</exception>
    public int RaycastAll(Vector3 origin, Vector3 direction, float maxDistance, CollisionMask3D mask, Span<RayHit3D> results)
        => throw new NotImplementedException();

    /// <summary>球を直線移動させ、面・辺・頂点のうち最も早い接触を求める。</summary>
    /// <remarks>初期のめり込みは先に OverlapSphere で解消する。移動ゼロは非ヒット。開始時の接触は進入方向だけ検出する。</remarks>
    /// <param name="from">始点の球中心（m）。</param>
    /// <param name="to">移動先の球中心（m）。終点を含む。</param>
    /// <param name="radius">正の球半径（m）。</param>
    /// <param name="mask">対象となる固体。センサーは含まない。</param>
    /// <param name="hit">成功時の最初の接触。失敗時は既定値。</param>
    /// <returns>移動中に対象と接触すれば真。</returns>
    /// <exception cref="ArgumentException">座標が非有限、またはマスクが不正。</exception>
    /// <exception cref="ArgumentOutOfRangeException">半径が正の有限値でない。</exception>
    public bool TrySweepSphere(Vector3 from, Vector3 to, float radius, CollisionMask3D mask, out SweepHit3D hit)
        => throw new NotImplementedException();

    /// <summary>静止した球にめり込む面を侵入深度の降順、同値なら面IDの昇順で取得する。接するだけなら含めない。</summary>
    /// <param name="center">球の中心（m）。</param>
    /// <param name="radius">正の球半径（m）。</param>
    /// <param name="mask">対象となる固体。</param>
    /// <param name="results">先頭から格納する領域。空の場合は件数だけを求める。</param>
    /// <returns>全件数。領域長を超えたら領域を広げて再照会する。実際の格納数は総件数と領域長の小さい方。</returns>
    /// <exception cref="ArgumentException">座標が非有限、またはマスクが不正。</exception>
    /// <exception cref="ArgumentOutOfRangeException">半径が正の有限値でない。</exception>
    public int OverlapSphere(Vector3 center, float radius, CollisionMask3D mask, Span<OverlapHit3D> results)
        => throw new NotImplementedException();

    /// <summary>実際に進んだ線分を横切るセンサー面を通過順、同時なら面ID順で列挙する。面上に沿う移動は含めない。</summary>
    /// <param name="from">線分の始点（m）。始点は含めない。</param>
    /// <param name="to">線分の終点（m）。終点は含める。</param>
    /// <param name="results">先頭から格納する領域。空の場合は件数だけを求める。</param>
    /// <returns>全通過面数。実際の格納数は総件数と領域長の小さい方。不足時は領域を広げて再照会する。</returns>
    /// <exception cref="ArgumentException">いずれかの座標が非有限。</exception>
    public int QuerySensors(Vector3 from, Vector3 to, Span<SensorCrossing3D> results)
        => throw new NotImplementedException();
}
```

### コースの読込・路面材質

```csharp
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;

namespace Mononotonka;

/// <summary>描画モデルから独立した、検証済みの読み取り専用コースデータです。</summary>
/// <remarks>座標は右手系、上は +Y、初期前方は −Z、距離は m。ID は種別内で一意で、大文字と小文字を区別します。</remarks>
public sealed class Course3D
{
    private Course3D() { }

    /// <summary>読み込んだ形式のバージョンです。初版は 1 です。</summary>
    public int Version => throw new NotImplementedException();

    /// <summary>コースを識別する空でない文字列です。</summary>
    public string Id => throw new NotImplementedException();

    /// <summary>材質 ID から横滑りと吸着の設定を参照します。</summary>
    public IReadOnlyDictionary<string, RoadMaterial3D> Materials => throw new NotImplementedException();

    /// <summary>区間 ID から中心線と進行上の接続先を参照します。</summary>
    public IReadOnlyDictionary<string, CourseSegment3D> Segments => throw new NotImplementedException();

    /// <summary>判定用のワールド座標配列です。配列内の添字を頂点番号とします。</summary>
    public IReadOnlyList<Vector3> Vertices => throw new NotImplementedException();

    /// <summary>判定面の一覧です。面 ID は元の faces 配列の 0 始まりの添字で、再出力後の同一性は保証しません。</summary>
    public IReadOnlyList<CourseFace3D> Faces => throw new NotImplementedException();

    /// <summary>course.json を読み、全参照・面の向き・数値範囲を検証し、逆接続と面の隣接情報を構築します。</summary>
    /// <param name="json">現在位置から末尾まで UTF-8 JSON を含む読み取り可能なストリーム。成功・失敗を問わず呼び出し側が閉じます。</param>
    /// <returns>検証に成功した新しいコース。元のストリームや描画デバイスへの参照を保持しません。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> が null です。</exception>
    /// <exception cref="ArgumentException">ストリームを読み取れません。</exception>
    /// <exception cref="IOException">読み取り中に入出力エラーが起きました。</exception>
    /// <exception cref="InvalidDataException">JSON が不正、版が未対応、または重複 ID、参照切れ、非有限値、縮退面などがあります。診断に判明したコース ID と該当箇所を含めます。</exception>
    public static Course3D Load(Stream json) => throw new NotImplementedException();

    /// <summary>シーンの開始時にこのコースの静的な判定面から空間検索用の索引を構築します。</summary>
    /// <returns>シーンが保持して繰り返し照会する判定ワールド。画面外でも判定可能です。</returns>
    public CollisionWorld3D CreateCollisionWorld() => throw new NotImplementedException();
}

/// <summary>路面の滑りやすさと、機体を引き付けられる強さを別々に表します。</summary>
public sealed class RoadMaterial3D
{
    internal RoadMaterial3D() { }

    /// <summary>materials で定義した材質 ID です。</summary>
    public string Id => throw new NotImplementedException();

    /// <summary>横速度の減衰係数（1/s、有限かつ 0 以上）。時間 dt 秒で横速度を exp(−LateralGrip × dt) 倍します。小さいほど滑ります。</summary>
    public float LateralGrip => throw new NotImplementedException();

    /// <summary>面に引き付ける加速度の上限（m/s²、有限かつ 0 以上）。面から押し返す力には適用しません。</summary>
    public float AdhesionMax => throw new NotImplementedException();
}

/// <summary>コース内の進行順と断面の基準を記録する区間です。立体交差では空間的な近さを接続とみなしません。</summary>
public sealed class CourseSegment3D
{
    internal CourseSegment3D() { }

    /// <summary>segments で定義した区間 ID です。</summary>
    public string Id => throw new NotImplementedException();

    /// <summary>進行順に並ぶ 2 点以上の中心線（ワールド座標、m）。パイプでは管の軸であり、走行位置ではありません。</summary>
    public IReadOnlyList<Vector3> Center => throw new NotImplementedException();

    /// <summary>中心線の各点に対応する断面の上方向。接線と平行でない単位ベクトルで、機体の接地法線とは異なります。</summary>
    public IReadOnlyList<Vector3> Up => throw new NotImplementedException();

    /// <summary>順方向に接続する区間 ID の一覧。終端は空、分岐では複数になります。</summary>
    public IReadOnlyList<string> NextIds => throw new NotImplementedException();

    /// <summary>全区間の next から読み込み時に逆引きした、逆走時の接続先一覧です。</summary>
    public IReadOnlyList<string> PreviousIds => throw new NotImplementedException();
}

/// <summary>接続と材質を持つ判定用三角形です。面 ID には <see cref="Course3D.Faces"/> の添字を使います。</summary>
public sealed class CourseFace3D
{
    internal CourseFace3D() { }

    /// <summary>表面の頂点順で並べた 3 個の異なる頂点番号。<see cref="Course3D.Vertices"/> を参照します。</summary>
    public IReadOnlyList<int> Indices => throw new NotImplementedException();

    /// <summary>面が所属する区間の ID です。</summary>
    public string SegmentId => throw new NotImplementedException();

    /// <summary>面が参照する材質の ID です。</summary>
    public string MaterialId => throw new NotImplementedException();

    /// <summary>路面・壁・センサーのうち 1 種類だけを示す判定層です。センサーから反力は受けません。</summary>
    public CollisionMask3D Layer => throw new NotImplementedException();

    /// <summary>路面の種別です。壁とセンサーでは null です。</summary>
    public RoadSide3D? Side => throw new NotImplementedException();

    /// <summary>頂点列 a, b, c から normalize(cross(b−a, c−a)) で求めた幾何法線。路面では走行可能な側を向きます。</summary>
    public Vector3 Normal => throw new NotImplementedException();

    /// <summary>頂点番号の組で同じ辺を共有する面 ID の一覧。走行可能な区間接続とは区別します。</summary>
    public IReadOnlyList<int> AdjacentFaceIds => throw new NotImplementedException();
}

/// <summary>判定面の side に対応する走行面の区別です。重力の向きでは判定しません。</summary>
public enum RoadSide3D
{
    /// <summary>一般路面（flat）。傾斜、起伏、管の内外の接続部を含みます。</summary>
    Flat,
    /// <summary>パイプの外周（outside）。法線は管軸から外へ向きます。</summary>
    Outside,
    /// <summary>パイプの内周（inside）。法線は管軸の側へ向きます。</summary>
    Inside
}
```

### ホバーカーテンプレート（初版）

```csharp
#nullable enable
using System;
using Microsoft.Xna.Framework;
using Mononotonka;

namespace Mononotonka.Samples.ThreeD;

/// <summary>ホバーカーテンプレートの機体設定。数値は試作用で、路面のグリップと吸着上限はコースから取得する。</summary>
public sealed class HoverSettings3D
{
    /// <summary>物理1 tick の秒数。正の有限値。初期値は1/120秒。</summary>
    public float StepSeconds { get; init; } = 1f / 120f;

    /// <summary>世界座標の重力加速度（m/s²）。空中で全量を使用。試験ではゼロも指定できる。</summary>
    public Vector3 Gravity { get; init; } = new Vector3(0, -9.81f, 0);

    /// <summary>吸着中の世界重力倍率。0～1。世界重力を常に同じ強さで使う場合は1。</summary>
    public float AttachedGravityScale { get; init; } = 0.2f;

    /// <summary>ホバー目標高での路面引力（m/s²）。0なら無効。支持面を離れた後にも作用する。</summary>
    public float CourseGravity { get; init; }

    /// <summary>ホバー目標高から外側へ引力が届く距離（m）。端まで滑らかに0へ減衰する。</summary>
    public float CourseGravityRange { get; init; } = 7f;

    /// <summary>機体中心から路面までの目標高（m）。機体半径以上、離脱高未満。</summary>
    public float RideHeight { get; init; } = 1f;

    /// <summary>機体中心がこの高さ（m）を超えると吸着を解除する。</summary>
    public float ReleaseHeight { get; init; } = 1.5f;

    /// <summary>壁・着地の掃引に使う球の半径（m）。正の有限値。</summary>
    public float Radius { get; init; } = 0.9f;

    /// <summary>再吸着時だけ材質の吸着上限に掛ける係数。0より大きく1未満。</summary>
    public float ReattachRatio { get; init; } = 0.95f;
}

/// <summary>1 tick の操作。ボタン割当や推力曲線はゲーム側で決める。既定値はすべてゼロ。</summary>
public readonly struct HoverInput3D
{
    /// <summary>推進・制動・空中操作による世界座標の加速度（m/s²）。重力と接触応答を含めない。</summary>
    public Vector3 DriveAcceleration { get; init; }

    /// <summary>操舵角速度（rad/s）。接地時は追従用法線、空中は機体上方向を軸に右手系の正回転。</summary>
    public float TurnRate { get; init; }

    /// <summary>ジャンプ開始時に法線方向へ加える速さ（m/s）。0なら要求なし。空中では無視。</summary>
    public float JumpSpeed { get; init; }
}

/// <summary>現在の支持面。壁との衝突とは区別する。法線は外周では管の外、内周では管の軸側を向く。</summary>
public readonly struct HoverContact3D
{
    /// <summary>読み込んだコース内の面番号。再出力をまたぐ保存用IDではない。</summary>
    public int FaceId { get; }

    /// <summary>立体交差や分岐での連続性を判断する区間ID。</summary>
    public string SegmentId { get; }

    /// <summary>横滑りと吸着上限を取得する材質ID。</summary>
    public string MaterialId { get; }

    /// <summary>支持点の世界座標（m）。</summary>
    public Vector3 Point { get; }

    /// <summary>姿勢・カメラ用の単位法線。機体側を向き、世界の上方向には合わせない。</summary>
    public Vector3 Normal { get; }

    /// <summary>機体中心と支持点の差を法線へ射影した距離（m）。</summary>
    public float Height { get; }
}

/// <summary>物理更新後の読み取り専用状態。描画や追従カメラはこの値を読むだけでよい。</summary>
public readonly struct HoverState3D
{
    /// <summary>リセット後に完了した物理更新回数。休止中は増えない。</summary>
    public long Tick { get; }

    /// <summary>機体中心の世界座標（m）。</summary>
    public Vector3 Position { get; }

    /// <summary>実際の世界速度（m/s）。横滑り中は機首方向と一致しない。</summary>
    public Vector3 Velocity { get; }

    /// <summary>ローカルの前方−Z・上方向＋Yを世界へ移す単位回転。</summary>
    public Quaternion Orientation { get; }

    /// <summary>吸着中の支持面。空中では null。壁に接触しただけでは値を持たない。</summary>
    public HoverContact3D? Contact { get; }
}

/// <summary>今回の tick で起きた離脱の理由。</summary>
public enum HoverRelease3D
{
    /// <summary>新たな離脱なし。既に空中の場合も含む。</summary>
    None,
    /// <summary>ジャンプが指示された。</summary>
    Jump,
    /// <summary>支持面が途切れた。</summary>
    NoSurface,
    /// <summary>許容高を超えた。</summary>
    TooHigh,
    /// <summary>外周等で必要な吸着加速度が上限を超えた。面から押される場合は含まない。</summary>
    AdhesionLimit
}

/// <summary>1 tick の診断。接触と再吸着を同一視しない。継続する状態はモーターの State から読む。</summary>
public readonly struct HoverStep3D
{
    /// <summary>離脱イベント。複数の理由が重なるときはジャンプ、支持面なし、高さ、吸着不足の順。</summary>
    public HoverRelease3D Release { get; }

    /// <summary>空中から走行面への再吸着がこの tick で成立したか。</summary>
    public bool Landed { get; }

    /// <summary>維持または再吸着の判定に必要だった引力（m/s²）。判定なしは null。</summary>
    public float? RequiredAdhesion { get; }

    /// <summary>同じ判定に用いた上限（m/s²）。再吸着では係数適用後。判定なしは null。</summary>
    public float? AvailableAdhesion { get; }

    /// <summary>最初の実衝突の時刻。tick 開始からの秒数で、未衝突は null。センサーは除く。</summary>
    public float? FirstImpactSeconds { get; }

    /// <summary>多重衝突の反復上限に達し、安全な位置で移動を打ち切ったか。</summary>
    public bool IterationLimitReached { get; }
}

/// <summary>シーンが機体ごとに保持する走行例。汎用衝突判定にゲーム固有の磁力や順位処理を混ぜない。</summary>
public sealed class HoverMotor3D
{
    /// <summary>指定したコースの静的判定を借りる。初回更新前に Reset で開始姿勢を指定する。</summary>
    /// <param name="world">コースから構築済みの判定ワールド。複数機体で共有でき、モーターは破棄しない。</param>
    /// <param name="settings">生成時に固定する設定。省略時は試作用の既定値。</param>
    /// <exception cref="ArgumentNullException">world が null。</exception>
    /// <exception cref="ArgumentException">設定が非有限、範囲外、または半径と高さの関係が不正。</exception>
    public HoverMotor3D(CollisionWorld3D world, HoverSettings3D? settings = null)
        => throw new NotImplementedException();

    /// <summary>最後の初期化または更新で確定した状態。</summary>
    /// <exception cref="InvalidOperationException">一度も Reset していない。</exception>
    public HoverState3D State => throw new NotImplementedException();

    /// <summary>初期配置・再出走用。区間追跡と診断履歴を消し、tick を0にする。</summary>
    /// <param name="position">機体中心の世界座標（m）。吸着開始時は目標高に配置する。</param>
    /// <param name="orientation">初期の単位回転。逆さの開始位置では上を路面から機体側へ向ける。</param>
    /// <param name="velocity">世界速度（m/s）。省略時は静止。</param>
    /// <param name="faceId">支持面の番号。省略時は空中から開始。近いだけの別階層には移さない。</param>
    /// <exception cref="ArgumentException">姿勢・速度・座標が不正、または指定した面が開始位置を支持しない。</exception>
    public void Reset(Vector3 position, Quaternion orientation, Vector3 velocity = default, int? faceId = null)
        => throw new NotImplementedException();

    /// <summary>設定した固定刻みで1回進め、衝突と離脱を判定する。描画中・休止中には呼ばない。</summary>
    /// <param name="input">今回の入力。60 Hz更新で120 Hzの物理を2回進める場合、ジャンプ要求は初回だけ渡す。</param>
    /// <returns>今回だけの診断。確定した位置と速度は State を参照する。</returns>
    /// <remarks>
    /// 支持面と実進行方向から必要引力を求め、上限以下なら吸着を維持する。横速度だけを材質の lateralGrip で減衰する。
    /// 離脱時は接線速度を保持する。世界重力と、最後の支持面および前後の接続面からの距離で減衰する路面引力を加える。
    /// 表側から着地境界を横切り、衝突解決後に再吸着条件を満たした場合のみ支持面を確定する。
    /// 休止の経過時間は持ち越さない。
    /// </remarks>
    /// <exception cref="InvalidOperationException">一度も Reset していない。</exception>
    /// <exception cref="ArgumentException">入力に非有限値がある、またはジャンプ速度が負。</exception>
    public HoverStep3D Step(HoverInput3D input) => throw new NotImplementedException();
}
```

## この文書で確認したこと

上記の宣言を1つの検証用C#プロジェクトでMonoGame DesktopGL 3.8.4.1に対してコンパイルし、XMLドキュメント生成を有効にして警告・エラー0件、生成された 214 項目に summary があることを確認。使用例3本も、既存のシーン契約と2D描画の型を検証用に写した環境で警告・エラー0件。これは宣言案の検証記録。実装の確認状況は仕様書の受け入れ試験と、入門マニュアルの3D節を参照。
