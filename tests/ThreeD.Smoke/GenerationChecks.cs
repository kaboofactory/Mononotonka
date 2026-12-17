using System;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using Mononotonka;

/// <summary>GPU を使わず、生成した描画データ、走行面、イベントの整合性を照合します。</summary>
internal static class GenerationChecks
{
    private static readonly Vector3[] Straight = [Vector3.Zero, 100 * Vector3.Forward];
    private static readonly Vector3[] Loop =
    [
        new(0, 0, 50), new(50, 6, 0), new(0, 0, -50), new(-50, -6, 0)
    ];

    /// <summary>仕様との不一致を診断するため、失敗した条件を返します。</summary>
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    /// <summary>入力エラーの拒否だけを成功とし、予期しない例外を隠しません。</summary>
    private static void Invalid(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is ArgumentException or InvalidDataException or FormatException) { return; }
        throw new InvalidOperationException("Invalid geometry accepted");
    }

    /// <summary>内外周、角度と距離の継ぎ目、実三角形への往復を検証します。</summary>
    internal static void PipeSurface()
    {
        foreach (var side in new[] { RoadSide3D.Outside, RoadSide3D.Inside })
        {
            var pipe = CourseBuilder3D.CreatePipe(Loop, radius: 4, loop: true, side: side);
            var world = pipe.Course.CreateCollisionWorld();
            foreach (float distance in new[] { 0f, .101f, 7.39f, pipe.Length * .51f, pipe.Length - .1f })
            foreach (float ratio in new[] { 0f, .031f, .25f, .501f, .977f, 1f })
            {
                Check(pipe.TrySamplePipeSurface(distance, ratio, 0, out var ground), $"No pipe sample: {side}, {distance}, {ratio}");
                Check(pipe.TryLocate(ground.FaceId, ground.Position, out var loc), "Sample not on its declared triangle");
                float lengthError = MathF.Abs(MathF.IEEERemainder(loc.Distance - distance, pipe.Length));
                float angleError = MathF.Abs(MathF.IEEERemainder(loc.WidthRatio - ratio, 1));
                Check(lengthError < .006f && angleError < .002f,
                    $"Pipe location mismatch {side} at {distance}/{ratio}: {loc.Distance}/{loc.WidthRatio}");
                Check(pipe.TrySamplePipeSurface(distance, ratio, .75f, out var point), "No elevated pipe placement");
                Check(Vector3.Distance(point.Position, ground.Position + .75f * ground.Up) < .001f &&
                    point.FaceId == ground.FaceId && Vector3.Dot(ground.Up, pipe.Course.Faces[ground.FaceId].Normal) > .999f &&
                    MathF.Abs(ground.Forward.LengthSquared() - 1) < .001f &&
                    MathF.Abs(ground.Right.LengthSquared() - 1) < .001f &&
                    MathF.Abs(Vector3.Dot(ground.Forward, ground.Up)) < .001f &&
                    Vector3.Dot(Vector3.Cross(ground.Forward, ground.Up), ground.Right) > .999f,
                    "Pipe offset, winding or tangent frame mismatch");
                var radial = ground.Position - pipe.Sample(distance).Position;
                Check(Vector3.Dot(radial, ground.Up) * (side == RoadSide3D.Inside ? -1 : 1) > 3f,
                    "Incorrect inside/outside surface normal");
                if (distance > 1 && ratio is .031f or .501f or .977f)
                    Check(world.TryRaycast(point.Position, -point.Up, 1.1f, CollisionMask3D.Road, out var hit) &&
                        Vector3.Distance(hit.Surface.Point, ground.Position) < .005f,
                        "Pipe placement does not raycast back to driving side");
            }
            Check(pipe.TrySamplePipeSurface(0, 0, 0, out var starts), "No pipe seam start");
            Check(pipe.TrySamplePipeSurface(pipe.Length, 1, 0, out var ends) && starts == ends, "Pipe seams do not canonicalize");
            Check(pipe.TrySamplePipeSurface(-.13f, .171f, 0, out var wrapped) &&
                  pipe.TrySamplePipeSurface(pipe.Length - .13f, .171f, 0, out var expected) &&
                  Vector3.Distance(wrapped.Position, expected.Position) < .002f, "Negative distance did not wrap");
            Check(!pipe.TrySamplePipeSurface(float.NaN, 0, 0, out _) &&
                  !pipe.TrySamplePipeSurface(0, float.PositiveInfinity, 0, out _) &&
                  !pipe.TrySamplePipeSurface(0, -.01f, 0, out _) &&
                  !pipe.TrySamplePipeSurface(0, 1.01f, 0, out _) &&
                  !pipe.TrySamplePipeSurface(0, .5f, float.NaN, out _), "Invalid pipe input accepted");
        }
        var open = CourseBuilder3D.CreatePipe(Straight, 4f);
        var axis = open.Sample(50);
        Check(open.TrySamplePipeSurface(50, 0, 0, out var top) &&
              open.TrySamplePipeSurface(50, .25f, 0, out var right) &&
              Vector3.Distance(top.Position, axis.Position + 4 * axis.Up) < .002f &&
              Vector3.Distance(right.Position, axis.Position + 4 * axis.Right) < .002f,
              "Pipe ratio zero is top; one quarter is right");
        Check(open.TrySamplePipeSurface(open.Length, .63f, 0, out _) &&
              !open.TrySamplePipeSurface(open.Length + .01f, .63f, 0, out _) &&
              !open.TrySamplePipeSurface(-.01f, .63f, 0, out _), "Open pipe bounds");
        var road = CourseBuilder3D.CreateRoad(Straight, 8);
        Check(!road.TrySamplePipeSurface(0, .5f, 0, out _), "Flat road accepted pipe placement");
    }
    /// <summary>路面・パイプの無効入力と、真上を向く経路の初期姿勢を検証します。</summary>
    internal static void Inputs()
    {
        Invalid(() => CourseBuilder3D.CreateRoad(new[] { Vector3.Zero }, 1f));
        Invalid(() => CourseBuilder3D.CreateRoad(Straight, 10f, loop: true));
        Invalid(() => CourseBuilder3D.CreateRoad(Straight, float.NaN));
        Invalid(() => CourseBuilder3D.CreatePipe(Straight, 0));
        Invalid(() => CourseBuilder3D.CreatePipe(new[] { Vector3.Zero, Vector3.Zero }, 2));
        Invalid(() => CourseBuilder3D.CreatePipe(Straight, 2, side: RoadSide3D.Flat));
        var vertical = CourseBuilder3D.CreateRoad(new[] { Vector3.Zero, Vector3.Up * 20 }, 12);
        var pose = vertical.Sample(10);
        Check(Vector3.Dot(pose.Forward, Vector3.Up) > 0.999f &&
            MathF.Abs(pose.Up.Length() - 1) < 0.001f && MathF.Abs(pose.Up.Y) < 0.001f, "Vertical frame");
    }

    /// <summary>頂点列から実際の板の厚さ、任意位置のバンク、着地点と逆引きを調べます。</summary>
    internal static void Bank()
    {
        RoadPoint3D[] nodes =
        [
            new(Vector3.Zero, 8, 0), new(50 * Vector3.Forward, 12, 90),
            new(100 * Vector3.Forward, 16, 180), new(150 * Vector3.Forward, 18, 180)
        ];
        var t = CourseBuilder3D.CreateRoad(nodes, options: new CourseBuildOptions3D { RoadThickness = 2 });
        Check(!t.IsLoop && MathF.Abs(t.Length - 150) < 0.01f, "Straight length");
        Check(t.Parts.Any(p => p.StyleId == "bottom") && t.Parts.Any(p => p.StyleId == "side"), "Missing road thickness");
        for (int i = 0; i < nodes.Length; ++i)
            Check(Vector3.Distance(t.Sample(t.GetControlPointDistance(i)).Position, nodes[i].Position) < 0.005f, $"Node {i}");
        Check(t.Sample(50).Right.Y > 0.99f && t.Sample(100).Up.Y < -0.99f, "Bank sign or inversion");
        Check(!t.TrySampleRoadSurface(-1, 0, 0, out _) &&
              !t.TrySampleRoadSurface(4, 1.2f, 0, out _) &&
              !t.TrySampleRoadSurface(2, 0.5f, float.NaN, out _), "Invalid pose query accepted");
        var world = t.Course.CreateCollisionWorld();
        foreach (float d in new[] { 9.75f, 49.8f, 70.6f, 125f })
        {
            Check(t.TrySampleRoadSurface(d, 0.79f, 0, out var p), $"Missing pose {d}");
            Check(world.TryRaycast(p.Position + p.Up, -p.Up, 2, CollisionMask3D.Road, out var hit) &&
                  Vector3.Distance(hit.Surface.Point, p.Position) < 0.005f &&
                  Vector3.Dot(hit.Surface.SurfaceNormal, p.Up) > 0.95f &&
                  t.TryLocate(hit.Surface, out _), $"Surface mismatch at {d}");
        }
    }

    /// <summary>閉路で走行面がつながり、UV が 0 と整数の両端に分かれていることを確認します。</summary>
    internal static void Seam()
    {
        var t = CourseBuilder3D.CreateRoad(Loop, 10f, loop: true,
            options: new CourseBuildOptions3D { RepeatMeters = 9, FitLoop = true });
        Check(t.IsLoop && t.Length > 280, "Closed path length");
        Check(Vector3.Distance(t.Sample(-1).Position, t.Sample(t.Length - 1).Position) < 0.005f &&
              Vector3.Dot(t.Sample(0).Up, t.Sample(t.Length - 0.01f).Up) > 0.999f, "Frame wrap");
        var verts = t.Parts.Where(p => p.StyleId == "road").SelectMany(p => p.Vertices).ToArray();
        float endV = MathF.Round(t.Length / 9);
        var seam = verts.Where(v => MathF.Abs(v.TextureCoordinate.Y) < 0.0001f).ToArray();
        Check(seam.Length >= 2 && seam.All(a => verts.Any(b =>
              Vector3.Distance(a.Position, b.Position) < 0.001f &&
              MathF.Abs(a.TextureCoordinate.X - b.TextureCoordinate.X) < 0.0001f &&
              MathF.Abs(b.TextureCoordinate.Y - endV) < 0.001f)), "Closed road UV seam");
        foreach (RoadSide3D side in new[] { RoadSide3D.Outside, RoadSide3D.Inside })
        {
            var pipe = CourseBuilder3D.CreatePipe(Loop, radius: 4, loop: true, side: side);
            Check(pipe.Course.Faces.Count > 0 &&
                pipe.Course.Faces.All(f => f.Side == side && f.AdjacentFaceIds.Count == 3),
                $"Open edge in closed pipe: {side}");
            var frame = pipe.Sample(5);
            bool outer = side == RoadSide3D.Outside;
            var direction = outer ? -frame.Up : frame.Up;
            var origin = frame.Position + frame.Up * (outer ? 6f : 0f);
            Check(pipe.Course.CreateCollisionWorld().TryRaycast(origin, direction, 7, CollisionMask3D.Road, out var hit) &&
                Vector3.Dot(hit.Surface.SurfaceNormal, direction) < -0.90f, $"Wrong pipe normal: {side}");
        }
    }

    /// <summary>片側壁の有効範囲、装飾だけの壁、区間物性、復帰位置を確認します。</summary>
    internal static void Walls()
    {
        var layout = new RoadLayout3D();
        layout.AddWall(RoadWall3D.ByDistance(10f, 60f, RoadEdge3D.Left, height: 2f, thickness: 0.15f));
        layout.AddWall(RoadWall3D.ByDistance(10f, 60f, RoadEdge3D.Right, height: 2f, thickness: 0.15f, collidable: false));
        layout.AddAnchor("start", at: 42, widthRatio: 0.75f, height: 1f);
        var t = CourseBuilder3D.CreateRoad(Straight, width: 12f, options: new CourseBuildOptions3D
        {
            RoadLayout = layout, LateralGrip = 7, AdhesionMax = 100,
            Surfaces = [CourseSurfaceRange3D.ByDistance(21, 23, lateralGrip: 2)]
        });
        Check(t.TryGetAnchor("start", out var p) && Vector3.Distance(p.Position, new Vector3(3, 1, -42)) < 0.005f &&
            !t.TryGetAnchor("unknown", out _), "Anchor basis");
        var w = t.Course.CreateCollisionWorld();
        Check(w.TrySweepSphere(new(0, 1, -30), new(-20, 1, -30), 0.5f, CollisionMask3D.Wall, out var wall) &&
            MathF.Abs(wall.Center.X + 5.5f) < 0.01f, "Left wall sweep");
        Check(!w.TrySweepSphere(new(0, 1, -30), new(20, 1, -30), 0.5f, CollisionMask3D.Wall, out _) &&
              !w.TrySweepSphere(new(0, 1, -75), new(-20, 1, -75), 0.5f, CollisionMask3D.Wall, out _),
            "Unexpected solid wall");
        foreach (float d in new[] { 20.9f, 22f, 23.1f })
        {
            Check(w.TryRaycast(new(0, 2, -d), Vector3.Down, 3f, CollisionMask3D.Road, out var hit), $"Missing material at {d}");
            RoadMaterial3D m = t.Course.Materials[hit.Surface.MaterialId];
            Check(m.AdhesionMax == 100 && m.LateralGrip == (d == 22 ? 2 : 7), $"Bad material at {d}");
        }
    }

    /// <summary>実際の路面からイベント追跡用の位置を逆引きします。</summary>
    private static CourseLocation3D Locate(GeneratedCourse3D course, float d, float u, out Vector3 position)
    {
        Check(course.TrySampleRoadSurface(d, u, 0, out var p), $"Sample failed {d},{u}");
        Check(course.TryLocate(p.FaceId, p.Position, out var loc), $"Ground lookup failed {d},{u}");
        position = p.Position + p.Up;
        return loc;
    }

    /// <summary>任意幅のプレートと画像の範囲を照合し、高速・空中・横移動での誤判定を検出します。</summary>
    internal static void Floor()
    {
        var layout = new RoadLayout3D();
        layout.AddFloor("band", 30, 32, new RoadWidthRange3D(0.1f, 0.4f), CourseVisual3D.RoadDecal("arrows"));
        var t = CourseBuilder3D.CreateRoad(Straight, 10, options: new CourseBuildOptions3D { RoadLayout = layout });
        var overlay = t.Parts.Where(p => p.IsDecal).SelectMany(p => p.Vertices).ToArray();
        Check(overlay.Length > 0 && MathF.Abs(overlay.Min(v => v.Position.X) + 4f) < 0.005f &&
              MathF.Abs(overlay.Max(v => v.Position.X) + 1f) < 0.005f &&
              MathF.Abs(overlay.Min(v => v.Position.Z) + 32f) < 0.005f &&
              MathF.Abs(overlay.Max(v => v.Position.Z) + 30f) < 0.005f, "Wrong floor/decal extent");
        var tracker = new CourseEventTracker3D(t, 0.3f);
        var g0 = Locate(t, 28, 0.2f, out var a);
        var g1 = Locate(t, 34, 0.2f, out var b);
        tracker.Reset(a, g0);
        var events = tracker.Update(b, g1, 0.06f);
        Check(events.Count >= 2 && events[0].Id == "band" && events[0].Phase == CourseEventPhase3D.Enter &&
            events[^1].Phase == CourseEventPhase3D.Exit &&
            MathF.Abs(events[0].Fraction - 1f / 3) < 0.005f && MathF.Abs(events[^1].Fraction - 2f / 3) < 0.005f,
            "Thin floor skipped or out of order");
        tracker.Reset(a);
        Check(tracker.Update(b, null, 0.05f).Count == 0, "Floor activated in flight");
        g0 = Locate(t, 31, 0.8f, out a);
        g1 = Locate(t, 31, 0.25f, out b);
        tracker.Reset(a, g0);
        Check(tracker.Update(b, g1, 0.05f).Any(e => e.Phase == CourseEventPhase3D.Enter), "Side entry missed");
        Check(tracker.Update(b, g1, 0.05f).Any(e => e.Phase == CourseEventPhase3D.Stay &&
            MathF.Abs(e.Seconds - 0.05f) < 0.0001f), "Stationary recovery time");
        Check(tracker.Update(b + Vector3.Up, null, 0.05f).Any(e => e.Phase == CourseEventPhase3D.Exit), "Takeoff exit");
    }

    /// <summary>周回継ぎ目にまたがった床の進入・退出が重複しないことを確認します。</summary>
    internal static void SeamFloor()
    {
        var layout = new RoadLayout3D();
        layout.AddFloor("seam", 270, 10);
        var t = CourseBuilder3D.CreateRoad(Loop, 10, loop: true, options: new CourseBuildOptions3D { RoadLayout = layout });
        var tracker = new CourseEventTracker3D(t, 0.2f);
        var g0 = Locate(t, t.Length - 1, 0.5f, out var a);
        var g1 = Locate(t, 1, 0.5f, out var b);
        tracker.Reset(a, g0);
        var e = tracker.Update(b, g1, 0.04f);
        Check(e.Count == 1 && e[0].Id == "seam" && e[0].Phase == CourseEventPhase3D.Stay, "False re-entry at seam");
        e = tracker.Update(a, g0, 0.04f);
        Check(e.Count == 1 && e[0].Phase == CourseEventPhase3D.Stay, "False re-entry on reverse seam");
    }

    /// <summary>進行方向・円外・転送リセット・通過順をゲーム側が識別できることを検証します。</summary>
    internal static void Gates()
    {
        var layout = new RoadLayout3D();
        layout.AddCrossing("second", 50, RoadWidthRange3D.Full, CrossingShape3D.Rectangle(6));
        layout.AddCrossing("first", 40, RoadWidthRange3D.Full, CrossingShape3D.Circle(3));
        var t = CourseBuilder3D.CreateRoad(Straight, 12, options: new CourseBuildOptions3D { RoadLayout = layout });
        var tracker = new CourseEventTracker3D(t, 0.3f);
        Vector3 a = new(0, 3, -36), b = new(0, 3, -54);
        tracker.Reset(a);
        var e = tracker.Update(b, null, 0.1f);
        Check(e.Count == 2 && e[0].Id == "first" && e[1].Id == "second" &&
            e.All(x => x.Phase == CourseEventPhase3D.Cross && x.IsForward) &&
            e[0].Fraction < e[1].Fraction, "Forward gate order");
        e = tracker.Update(a, null, 0.1f);
        Check(e.Count == 2 && e[0].Id == "second" && e.All(x => !x.IsForward), "Reverse gate direction");
        tracker.Reset(b);
        Check(tracker.Update(b, null, 0.1f).Count == 0, "Reset invented a gate crossing");
        tracker.Reset(a + Vector3.Right * 5);
        e = tracker.Update(b + Vector3.Right * 5, null, 0.1f);
        Check(e.Count == 1 && e[0].Id == "second", "Ring acts like a full-width plane");
    }

    /// <summary>通過できる球と通過できない箱を区別し、編集後も旧コースの値を維持します。</summary>
    internal static void Objects()
    {
        var layout = new RoadLayout3D();
        layout.AddVolume("item", 20, 0.5f, CourseObjectShape3D.Sphere(1f));
        layout.AddCollider("box", 40, 0.5f, CourseObjectShape3D.Box(new Vector3(2f)));
        Invalid(() => layout.AddFloor("item", 80, 90));
        var t = CourseBuilder3D.CreateRoad(Straight, 10, options: new CourseBuildOptions3D { RoadLayout = layout });
        layout.AddWall(RoadWall3D.ByDistance(20, 40, RoadEdge3D.Left));
        layout.AddAnchor("new", 25);
        Check(!t.TryGetAnchor("new", out _) && !t.Course.CreateCollisionWorld().TrySweepSphere(
            new(0, 1, -30), new(-20, 1, -30), 0.25f, CollisionMask3D.Wall, out _), "Layout mutated after build");
        var tracker = new CourseEventTracker3D(t, 0.5f);
        tracker.Reset(new(0, 1, -10));
        var e = tracker.Update(new(0, 1, -30), null, 0.1f);
        Check(e.Count >= 2 && e[0].Id == "item" && e[0].Phase == CourseEventPhase3D.Enter &&
              e[^1].Phase == CourseEventPhase3D.Exit, "Missed swept item");
        Check(t.Course.CreateCollisionWorld().TrySweepSphere(new(0, 1, -10), new(0, 1, -60), 0.5f,
            CollisionMask3D.Wall, out var hit) && MathF.Abs(hit.Center.Z + 38.5f) < 0.02f, "Wrong solid/volume sweep");
        e = tracker.Update(hit.Center, null, 0.1f, "box");
        Check(e.Any(x => x.Phase == CourseEventPhase3D.Hit && x.Id == "box"), "Solid event not reported");
        Check(!tracker.Update(hit.Center, null, 0.1f, "box").Any(x => x.Phase == CourseEventPhase3D.Hit),
            "Repeated hit while touching solid");
    }
}
