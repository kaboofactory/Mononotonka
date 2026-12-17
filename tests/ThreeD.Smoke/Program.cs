using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Mononotonka;
using Mononotonka.Samples.ThreeD;

internal static class Program
{
    /// <summary>3Dの描画非依存試験を実行し、失敗があれば終了コード1を返します。</summary>
    private static int Main()
    {
        (string Name, Action Run)[] tests =
        [
            ("JSON strictness and segment adjacency", CourseValidation),
            ("ray miss, ordering, layer masks", Rays),
            ("continuous thin-wall sphere at 60/120 Hz", ThinWall),
            ("sphere overlaps and one-sided contact", Overlaps),
            ("sphere slide movement, time and filtered queries", SphereSlide),
            ("filtered collision results on crowded roads", FilteredCollision),
            ("sensor crossing and reverse direction", Sensors),
            ("pipe camera travel/body hysteresis", CameraHysteresis),
            ("vertical look and independent character orbit", CameraVertical),
            ("screen-relative ground movement at a world position", GroundMoveChecks.Run),
            ("camera wall obstruction", CameraOcclusion),
            ("outer magnetic release at high speed", HoverOutside),
            ("inner wall supports fast motion", HoverInside),
            ("lateral material damping", HoverGrip),
            ("attached sphere does not tunnel through a steep rise", HoverRamp),
            ("hover restoring pull doubles on flat road", DoubleRestoringPull),
            ("world and course gravity add, decay and respect surface orientation", CourseGravityField),
            ("Sample18 equal attraction across routes", DriveChecks.CommonAttraction),
            ("fixed-tick reproduction with different draw grouping", FixedTick),
            ("cone and cylinder CPU geometry", PrimitiveChecks.Run),
            ("course builder input validation and vertical tangents", GenerationChecks.Inputs),
            ("variable road width, bank and inverted raycasts", GenerationChecks.Bank),
            ("closed road UV and bidirectional pipe topology", GenerationChecks.Seam),
            ("pipe surface position and orientation roundtrip", GenerationChecks.PipeSurface),
            ("one-sided guardrail, material range and anchor", GenerationChecks.Walls),
            ("floor decal, narrow sweep, lateral entry and takeoff", GenerationChecks.Floor),
            ("loop seam floor stays active in both directions", GenerationChecks.SeamFloor),
            ("ordered crossings, reverse, circular gate and reset", GenerationChecks.Gates),
            ("immutable layout, solid contact and swept pickup", GenerationChecks.Objects),
            ("Sample18 input-driven generated circuit lap", DriveChecks.GeneratedLap),
            ("Sample18 brisk banked-road steering", DriveChecks.BankedRoadSteering),
            ("Sample18 variable-lead steering lap", DriveChecks.VariableLeadLap),
            ("Sample18 three raised ramp meshes", DriveChecks.CircuitJumpGeometry),
            ("Sample18 point lights follow road placement and route selection", DriveChecks.CircuitPointLights),
            ("point light settings validate and snapshot per pass", PointLightSettings),
            ("Sample18 three jump pads and lane/air exclusion", DriveChecks.CircuitJumpPads),
            ("Sample18 air pitch", DriveChecks.AirPitch),
            ("Sample18 dash decay", DriveChecks.DashDecay),
            ("Sample18 Orbit Ring", DriveChecks.OrbitRing),
            ("Sample18 checkpoint recovery and reverse", DriveChecks.GeneratedRecovery),
            ("Sample18 winding pipe lap", DriveChecks.WindingPipe),
            ("actual Sample18 routes load and drive", SampleRoutes),
            ("Sample18 overview framing on all routes", DriveChecks.Overview),
            ("Sample18 keyboard and analog input", DriveChecks.Input),
            ("Sample18 steering on both tube sides", DriveChecks.Steering),
            ("Sample18 jump and off-course recovery", DriveChecks.Recovery),
            ("Sample18 full-throttle laps and hill support", DriveChecks.Traverse),
            ("Sample18 flat curve follows steering at speed", DriveChecks.FlatCurve),
            ("Sample18 flat hill flight lands before the curve", DriveChecks.FlatHillLanding),
            ("TonInput directional keyboard exclusion", DriveChecks.InputKeyboardExclusion),
            ("TonInput independent directional sources", DriveChecks.InputSources),
            ("TonInput independent raw right stick", DriveChecks.RightStick),
            ("Sample19 floating platforms, checkpoints and ceiling goal", PlatformTowerChecks.Run),
            ("Sample19 ball collisions with platform caps, side and rim", PlatformTowerChecks.BallCollisions),
            ("Sample19 inside camera wall/floor/ceiling and chase framing", TowerCameraChecks.Run),
            ("Sample19 switches camera only on a fresh press", PlatformTowerChecks.CameraSwitch),
            ("all 19 selector inputs and return mapping", SelectorChecks.Run)
        ];
        int failures = 0;
        foreach (var test in tests)
        {
            try { test.Run(); Console.WriteLine($"PASS {test.Name}"); }
            catch (Exception e) { failures++; Console.WriteLine($"FAIL {test.Name}: {e.GetBaseException()}"); }
        }
        Console.WriteLine($"{tests.Length - failures}/{tests.Length} passed (CPU only).");
        return failures == 0 ? 0 : 1;
    }

    /// <summary>光源の上限、無効値、入力の複製と一括解除を描画なしで確認します。</summary>
    private static void PointLightSettings()
    {
        var method = typeof(PointLight3D).GetMethod("Snapshot",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        PointLight3D[] Snapshot(PointLight3D[] lights)
        {
            try { return (PointLight3D[])method.Invoke(null, [lights])!; }
            catch (System.Reflection.TargetInvocationException e) when (e.InnerException is ArgumentException error)
            { throw error; }
        }

        var valid = new PointLight3D(Vector3.Up, Color.Gold, 1, 20);
        PointLight3D[] input = [valid, valid with { Intensity = 0 }, valid with { Color = Color.Black }];
        var active = Snapshot(input);
        input[0] = default;
        Check(active.Length == 1 && active[0] == valid, "Snapshot must retain only active lights independently.");
        Check(Snapshot([]).Length == 0, "An empty pass must clear all point lights.");
        Check(Snapshot([valid, valid, valid, valid]).Length == 4, "Exactly four lights should be accepted.");
        Reject<ArgumentException>(() => Snapshot([valid, valid, valid, valid, valid]));
        Reject<ArgumentException>(() => Snapshot([valid with { Intensity = -1 }]));
        Reject<ArgumentException>(() => Snapshot([valid with { Range = 0 }]));
        Reject<ArgumentException>(() => Snapshot([valid with { Position = new(float.NaN, 0, 0) }]));
    }

    /// <summary>離陸直後・距離による減衰・範囲外・天井側での世界重力との加算を確認します。</summary>
    private static void CourseGravityField()
    {
        const float pull = 23f, range = 4f, gravity = 8f, launch = 24f;
        foreach (float side in new[] { 1f, -1f })
        {
            var world = Read(new
            {
                version = 1, id = "gravity-test",
                materials = new[] { new { id = "normal", lateralGrip = 8f, adhesionMax = 800f } },
                segments = new[] {
                    new { id = "floor", next = Array.Empty<string>(),
                        center = new[] { new[] { 0f, 0f, 18f }, new[] { 0f, 0f, -18f } },
                        up = new[] { new[] { 0f, side, 0f }, new[] { 0f, side, 0f } } },
                    new { id = "bridge", next = Array.Empty<string>(),
                        center = new[] { new[] { 4f, side, 18f }, new[] { 4f, side, -18f } },
                        up = new[] { new[] { 0f, side, 0f }, new[] { 0f, side, 0f } } }
                },
                vertices = new[] { new[] { -12f, 0f, 18f }, new[] { 12f, 0f, 18f },
                    new[] { 12f, 0f, -18f }, new[] { -12f, 0f, -18f },
                    new[] { 2.5f, side, 18f }, new[] { 6f, side, 18f },
                    new[] { 6f, side, -18f }, new[] { 2.5f, side, -18f } },
                faces = Array.ConvertAll(side > 0
                    ? new[] { new[] { 0, 1, 2 }, new[] { 0, 2, 3 }, new[] { 4, 5, 6 }, new[] { 4, 6, 7 } }
                    : new[] { new[] { 0, 2, 1 }, new[] { 0, 3, 2 }, new[] { 4, 6, 5 }, new[] { 4, 7, 6 } },
                    indices => new { indices, segmentId = indices[0] < 4 ? "floor" : "bridge",
                        materialId = "normal", layer = "road", side = "flat" })
            }).CreateCollisionWorld();
            foreach (float worldGravity in new[] { gravity, 0f })
            {
                var cfg = new HoverSettings3D { Gravity = Vector3.Down * worldGravity,
                    AttachedGravityScale = 1f, CourseGravity = pull, CourseGravityRange = range };
                var motor = new HoverMotor3D(world, cfg);
                var up = Vector3.Up * side;
                var spawn = new Vector3(1f, side, 0);
                var orientation = Quaternion.CreateFromRotationMatrix(Matrix.CreateWorld(Vector3.Zero, Vector3.Forward, up));
                Check(world.TryRaycast(spawn, -up, 2f, CollisionMask3D.Road, out var ray), "No gravity test surface.");
                motor.Reset(spawn, orientation, faceId: ray.Surface.FaceId);
                motor.Step(default);
                Check(motor.State.Contact.HasValue && motor.State.Velocity.Length() < .001f, "Hover moved off its target height.");
                var first = motor.Step(new() { JumpSpeed = launch });
                Check(first.Release == HoverRelease3D.Jump && !motor.State.Contact.HasValue, "Immediate jump reattach.");
                Check(MathF.Abs(motor.State.Velocity.Y - (side * launch - (worldGravity + side * pull) * cfg.StepSeconds)) < .001f,
                    "The first airborne tick did not add both accelerations.");
                bool faded = false, outside = false;
                for (int tick = 0; tick < 60 && !outside; tick++)
                {
                    float height = motor.State.Position.Y * side;
                    float oldY = motor.State.Velocity.Y;
                    float t = Math.Clamp((height - cfg.RideHeight) / range, 0f, 1f);
                    motor.Step(default);
                    float measured = -((motor.State.Velocity.Y - oldY) / cfg.StepSeconds + worldGravity) * side;
                    Check(MathF.Abs(measured - pull * (1 - t * t * (3 - 2 * t))) < .02f,
                        $"Invalid field at height {height:F2}: {measured:F2}");
                    faded |= measured > .5f && measured < pull - .5f;
                    outside = t == 1;
                }
                Check(faded && outside, "Expected visible fade and world-only gravity outside the field.");
                motor.Reset(spawn, orientation, Vector3.Right * 15f, ray.Surface.FaceId);
                motor.Step(new() { JumpSpeed = launch });
                int bridgeChecks = 0;
                for (int tick = 0; tick < 35; tick++)
                {
                    var before = motor.State;
                    motor.Step(default);
                    if (before.Position.X is < 2.7f or > 5.8f) continue;
                    Check(world.TryRaycast(before.Position, -up, 10f, CollisionMask3D.Road, out var closest) &&
                        closest.Surface.SegmentId == "bridge", "Test car is not above the independent road.");
                    float t = Math.Clamp((before.Position.Y * side - cfg.RideHeight) / range, 0f, 1f);
                    float actual = ((motor.State.Velocity.Y - before.Velocity.Y) / cfg.StepSeconds + worldGravity) * -side;
                    Check(MathF.Abs(actual - pull * (1 - t * t * (3 - 2 * t))) < .02f, "Field switched to the closer disconnected road.");
                    bridgeChecks++;
                }
                Check(bridgeChecks >= 10, "Not enough crossing samples.");
                motor.Reset(spawn, orientation);
                motor.Step(default);
                Check(MathF.Abs(motor.State.Velocity.Y + worldGravity * cfg.StepSeconds) < .001f, "Reset retained previous road field.");
            }
        }
    }

    /// <summary>条件が満たされない場合に試験理由を報告します。</summary>
    private static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }

    /// <summary>想定の例外が発生しなければ試験失敗にします。</summary>
    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    /// <summary>指定型のテスト用データをJSON経由で実際のローダーへ渡します。</summary>
    private static Course3D Read(object data)
    {
        using var stream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(data));
        Course3D c = Course3D.Load(stream);
        Check(stream.CanRead, "The caller must still own the input stream.");
        return c;
    }

    /// <summary>ベクトルをコースJSONの座標配列へ変換します。</summary>
    private static float[] V(Vector3 point) => [point.X, point.Y, point.Z];

    /// <summary>水平面、2面の薄壁、センサーを持つテストコースを作ります。</summary>
    private static Course3D Flat(float grip = 8, bool elevated = false, int decks = 0, float deckSpacing = .03f)
    {
        var vertices = new List<float[]>();
        var faces = new List<object>();
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, string layer)
        {
            int i = vertices.Count;
            vertices.AddRange([V(a), V(b), V(c), V(d)]);
            foreach (int[] indices in new[] { new[] { i, i + 1, i + 2 }, new[] { i, i + 2, i + 3 } })
            {
                if (layer == "road") faces.Add(new { indices, segmentId = "s0", materialId = "normal", layer, side = "flat" });
                else faces.Add(new { indices, segmentId = "s0", materialId = "normal", layer });
            }
        }
        Quad(new(-40, 0, 40), new(40, 0, 40), new(40, 0, -40), new(-40, 0, -40), "road");
        for (int deck = 1; deck <= decks; deck++)
        {
            float y = deck * deckSpacing;
            Quad(new(-40,y,40),new(40,y,40),new(40,y,-40),new(-40,y,-40),"road");
        }
        if (elevated) Quad(new(-40, 6, 40), new(40, 6, 40), new(40, 6, -40), new(-40, 6, -40), "road");
        Quad(new(-0.05f,-3,-5),new(-0.05f,-3,5),new(-0.05f,5,5),new(-0.05f,5,-5),"wall");
        Quad(new(0.05f,-3,5),new(0.05f,-3,-5),new(0.05f,5,-5),new(0.05f,5,5),"wall");
        Quad(new(-12,-2,-5),new(-12,-2,5),new(-12,4,5),new(-12,4,-5),"sensor");
        return Read(new
        {
            version = 1, id = "flat",
            materials = new[] { new { id = "normal", lateralGrip = grip, adhesionMax = 80f } },
            segments = new[] { new { id = "s0", next = new[] { "s1" }, center = new[] { new[] { 0,0,40 }, new[] { 0,0,0 } }, up = new[] { new[] { 0,1,0 }, new[] { 0,1,0 } } },
                               new { id = "s1", next = Array.Empty<string>(), center = new[] { new[] { 0,0,0 }, new[] { 0,0,-40 } }, up = new[] { new[] { 0,1,0 }, new[] { 0,1,0 } } } },
            vertices, faces
        });
    }

    /// <summary>法線が走行側へ向く円筒を、内周用または外周用として作成します。</summary>
    private static Course3D Cylinder(bool inside)
    {
        const int rings = 96;
        float r = inside ? 21 : 19;
        var vertices = new List<float[]>();
        var faces = new List<object>();
        for (int i = 0; i < rings; i++)
        {
            float a = MathHelper.TwoPi * i / rings;
            vertices.Add([r * MathF.Cos(a), r * MathF.Sin(a), -20f]);
            vertices.Add([r * MathF.Cos(a), r * MathF.Sin(a), 20f]);
        }
        for (int i = 0; i < rings; i++)
        {
            int a = i*2, b = (i+1)%rings*2;
            foreach (int[] indices in new[] { new[] { a,b,b+1 }, new[] { a,b+1,a+1 } })
            {
                if (inside) (indices[1],indices[2]) = (indices[2],indices[1]);
                faces.Add(new { indices, segmentId = "pipe", materialId = "normal", layer = "road", side = inside ? "inside" : "outside" });
            }
        }
        return Read(new
        {
            version = 1, id = inside ? "inner" : "outer",
            materials = new[] { new { id = "normal", lateralGrip = 8f, adhesionMax = 80f } },
            segments = new[] { new { id = "pipe", next = Array.Empty<string>(), center = new[] { new[] { 0,0,-20 }, new[] { 0,0,20 } }, up = new[] { new[] { 0,1,0 }, new[] { 0,1,0 } } } },
            vertices, faces
        });
    }

    /// <summary>逆向きリンク、隣接面、初版スキーマの版を検証します。</summary>
    private static void CourseValidation()
    {
        var c = Flat();
        Check(c.Version == 1 && c.Segments["s1"].PreviousIds.Count == 1 && c.Segments["s1"].PreviousIds[0] == "s0", "Missing reverse link.");
        Check(c.Faces[0].AdjacentFaceIds.Count == 1 && c.Faces[0].AdjacentFaceIds[0] == 1, "Road seam adjacency is incorrect.");
        Reject<InvalidDataException>(() => Read(new { version = 2, id = "bad" }));
    }

    /// <summary>上下に重なった路面への交差結果の並びと無効レイヤーを確認します。</summary>
    private static void Rays()
    {
        var w = Flat(elevated: true).CreateCollisionWorld();
        var hits = new RayHit3D[12];
        int n = w.RaycastAll(new(10, 8, 11), Vector3.Down, 12, CollisionMask3D.Road, hits);
        Check(n == 2 && MathF.Abs(hits[0].Distance - 2) < 1e-4f && MathF.Abs(hits[1].Distance - 8) < 1e-4f, "Stacked roads are not sorted.");
        Check(!w.TryRaycast(new(10, 8, 11), Vector3.Down, 1, CollisionMask3D.Solid, out _), "Short ray hit.");
        Check(!w.TryRaycast(new(10, 8, 11), Vector3.Down, 10, CollisionMask3D.Wall, out _), "Wrong mask hit.");
    }

    /// <summary>速度300m/sでも壁を抜けず、予想接触点で止まることを確認します。</summary>
    private static void ThinWall()
    {
        var w = Flat().CreateCollisionWorld();
        foreach (var hz in new[] { 60f, 120f })
        {
            var from = new Vector3(-1.2f, 1.5f, 0.7f);
            var to = from + Vector3.Right * (300 / hz);
            Check(w.TrySweepSphere(from, to, 0.9f, CollisionMask3D.Wall, out var hit), "Tunneled through a thin wall.");
            Check(MathF.Abs(hit.Center.X + 0.95f) <= 0.001f, $"Contact at {hit.Center.X}, expected -0.95.");
        }
    }

    /// <summary>初期めり込みの深さを確認します。</summary>
    private static void Overlaps()
    {
        var w = Flat().CreateCollisionWorld();
        var hits = new OverlapHit3D[12];
        int n = w.OverlapSphere(new(-0.7f,1.5f,0.7f),0.9f,CollisionMask3D.Wall,hits);
        Check(n > 0 && hits[0].Depth > 0.249f && hits[0].Normal.X < -0.99f, "No outward overlap correction.");
    }

    /// <summary>球の移動・初期押し戻し・時間経過を、既知の平面と壁で比較します。</summary>
    private static void SphereSlide()
    {
        var world = Flat(elevated: true).CreateCollisionWorld();
        var start = new Vector3(-2, 1.5f, 1.5f);
        var velocity = new Vector3(12, 0, -3);
        var contacts = new SphereSlideContact3D[4];
        var move = SphereSlide3D.Move(world, start, velocity, .5f, .25f, CollisionMask3D.Wall, contacts);
        Check(move.ContactCount == 1 && !move.IterationLimitReached && move.RemainingTime == 0 &&
              MathF.Abs(move.Position.X + .5505f) < .002f && MathF.Abs(move.Position.Z - .75f) < .002f &&
              Vector3.Distance(move.Velocity, new Vector3(0,0,-3)) < .002f,
              $"Unexpected wall slide {move.Position}, {move.Velocity}, hits {move.ContactCount}");
        Check(!contacts[0].IsOverlap && contacts[0].Surface.Layer == CollisionMask3D.Wall &&
              MathF.Abs(contacts[0].ElapsedTime - 1.45f / 12) < .002f, "Wall contact time or kind");
        var limited = SphereSlide3D.Move(world, start, velocity, .5f, .25f, CollisionMask3D.Wall, maxIterations: 1);
        Check(limited.IterationLimitReached && limited.RemainingTime > .12f && limited.ContactCount == 1 &&
              limited.Position.X < 0, "Iteration limit advanced through obstruction");
        var overlapStart = new Vector3(-.3f, 1.5f, 1.5f);
        Check(world.AnyOverlapSphere(overlapStart, .5f, CollisionMask3D.Wall) &&
              !world.AnyOverlapSphere(start, .5f, CollisionMask3D.Wall), "Any overlap mismatch");
        var pushed = SphereSlide3D.Move(world, overlapStart, velocity, .5f, .25f, CollisionMask3D.Wall, contacts);
        Check(pushed.ContactCount == 1 && contacts[0].IsOverlap && contacts[0].ElapsedTime == 0 &&
              MathF.Abs(pushed.Position.X + .5505f) < .002f && MathF.Abs(pushed.Position.Z - .75f) < .002f,
              $"Overlap consumed motion time or passed wall: {pushed.Position}");
        var clear = SphereSlide3D.Step(start, velocity, .25f, .0005f, null, null);
        Check(clear.Position == start + velocity * .25f && clear.Velocity == velocity &&
              clear.ConsumedTime == .25f && clear.RemainingTime == 0, "Free motion step differs");
        var zero = SphereSlide3D.Move(world, start, velocity, .5f, 0f, CollisionMask3D.Wall, contacts);
        Check(zero.Position == start && zero.Velocity == velocity && zero.ContactCount == 0 &&
              !zero.IterationLimitReached, "Zero-time move changed state");
        foreach (int hz in new[] { 60, 120 })
        {
            Vector3 p = start, v = velocity;
            for (int i = 0; i < hz / 4; i++)
            {
                var tick = SphereSlide3D.Move(world, p, v, .5f, 1f / hz, CollisionMask3D.Wall);
                (p, v) = (tick.Position, tick.Velocity);
            }
            Check(Vector3.Distance(p, move.Position) < .002f && Vector3.Distance(v, move.Velocity) < .002f,
                $"Wall slide changed at {hz} Hz");
        }
        var shortContacts = new SphereSlideContact3D[1];
        var corner = SphereSlide3D.Move(world, start, new(12,-4,-3), .5f, .4f, CollisionMask3D.Solid, shortContacts);
        Check(corner.ContactCount == 2 && shortContacts[0].Surface.Layer == CollisionMask3D.Wall &&
              !corner.IterationLimitReached && MathF.Abs(corner.Position.Y - .5005f) < .002f &&
              Vector3.Distance(corner.Velocity, new(0,0,-3)) < .002f,
              "Wall and floor collision count, contact truncation or remaining slide");
        Vector3 from = new(6, 10, 8), to = new(6, -3, 8);
        Check(world.TrySweepSphere(from, to, .3f, CollisionMask3D.Road, out var nearest) &&
              nearest.Surface.Point.Y > 5.9f &&
              world.TrySweepSphere(from, to, .3f, CollisionMask3D.Road, static f => f.FaceId < 2, out var accepted) &&
              MathF.Abs(accepted.Center.Y - .3f) < .002f && accepted.Fraction > nearest.Fraction &&
              !world.TrySweepSphere(from, to, .3f, CollisionMask3D.Road, static _ => false, out _),
              "Filtered sweep did not continue to nearest accepted face");
    }
    /// <summary>多数の別階層に隠れても、採用した面だけが結果枠・件数に入ることを確認します。</summary>
    private static void FilteredCollision()
    {
        var world = Flat(decks: 48).CreateCollisionWorld();
        Vector3 ray = new(6, 3, 8);
        Vector3 center = new(6, 1.5f, 8);
        const float radius = 1.6f;
        var mask = CollisionMask3D.Road;
        var shortRays = new RayHit3D[2];
        var shortOverlaps = new OverlapHit3D[2];
        Predicate<SurfaceContact3D> ground = static s => s.FaceId < 8;
        Predicate<SurfaceContact3D> none = static _ => false;
        Check(world.RaycastAll(ray, Vector3.Down, 4, mask, shortRays) == 49 &&
              shortRays[0].Surface.FaceId >= 90, "Expected 48 nearer decks");
        Check(world.RaycastAll(ray, Vector3.Down, 4, mask, ground, shortRays) == 4 &&
              shortRays[0].Surface.FaceId / 2 == 3 && shortRays[1].Surface.FaceId / 2 == 2 &&
              shortRays[0].Distance < shortRays[1].Distance, "Ray filter, sort, or count");
        Check(world.TryRaycast(ray, Vector3.Down, 4, mask, ground, out var nearest) &&
              nearest.Surface.FaceId == shortRays[0].Surface.FaceId && nearest.Distance == shortRays[0].Distance &&
              !world.TryRaycast(ray, Vector3.Down, 4, mask, none, out _), "Filtered nearest ray mismatch");
        Check(world.RaycastAll(ray, Vector3.Down, 4, mask, ground, Span<RayHit3D>.Empty) == 4 &&
              world.RaycastAll(ray, Vector3.Down, 4, mask, none, shortRays) == 0, "Ray count-only or no-hit");
        Check(world.OverlapSphere(center, radius, mask, shortOverlaps) == 49 &&
              shortOverlaps[0].Surface.FaceId >= 90, "Expected 48 deeper decks");
        Check(world.TryGetSphereOverlap(center, radius, mask, out var deepest) &&
              deepest.Surface.FaceId == shortOverlaps[0].Surface.FaceId &&
              deepest.Depth == shortOverlaps[0].Depth, "Unfiltered deepest differs from ordered result");
        Check(world.OverlapSphere(center, radius, mask, ground, shortOverlaps) == 4 &&
              shortOverlaps[0].Surface.FaceId / 2 == 3 && shortOverlaps[1].Surface.FaceId / 2 == 2 &&
              shortOverlaps[0].Depth > shortOverlaps[1].Depth, "Overlap filter, sort, or count");
        Check(world.TryGetSphereOverlap(center, radius, mask, ground, out deepest) &&
              deepest.Surface.FaceId == shortOverlaps[0].Surface.FaceId &&
              deepest.Depth == shortOverlaps[0].Depth &&
              deepest.Surface.Point == shortOverlaps[0].Surface.Point &&
              deepest.Normal == shortOverlaps[0].Normal, "Filtered deepest differs from ordered result");
        Check(world.OverlapSphere(center, radius, mask, ground, Span<OverlapHit3D>.Empty) == 4 &&
              world.OverlapSphere(center, radius, mask, none, shortOverlaps) == 0 &&
              !world.TryGetSphereOverlap(center, radius, mask, none, out _) &&
              !world.TryGetSphereOverlap(center, radius, CollisionMask3D.None, out _), "Overlap count-only or no-hit");

        // 対角線上は同じ深さの面が2枚。単一結果でも配列版と同じ面を返す。
        Vector3 diagonal = new(8, center.Y, -8);
        Check(world.RaycastAll(diagonal + 2 * Vector3.Up, Vector3.Down, 4, mask, ground, shortRays) >= 4,
              "Ray lost the shared triangle edge");
        Check(world.RaycastAll(new(40.01f, 3, 8), Vector3.Down, 4, mask, ground, shortRays) == 0,
              "Ray hit outside road bounds");
        Check(world.OverlapSphere(diagonal, radius, mask, ground, shortOverlaps) == 8 &&
              shortOverlaps[0].Depth == shortOverlaps[1].Depth, "Expected equal overlap depths");
        Check(world.TryGetSphereOverlap(diagonal, radius, mask, ground, out deepest) &&
              deepest.Surface.FaceId == shortOverlaps[0].Surface.FaceId, "Deepest tie order changed");

        // ホバー側も指定支持面を先に選別し、近い別の面で作業枠を埋めない。
        var stacked = Flat(decks: 48, deckSpacing: .02f).CreateCollisionWorld();
        var motor = new HoverMotor3D(stacked, new HoverSettings3D { Gravity = Vector3.Zero });
        motor.Reset(new(6, 1, 8), Quaternion.Identity, faceId: 0);
        Check(motor.State.Contact?.FaceId == 0, "Explicit support hidden by 48 nearer faces");
    }
    /// <summary>順方向と逆方向のセンサー通過を区別し、壁にはしないことを確認します。</summary>
    private static void Sensors()
    {
        var w = Flat().CreateCollisionWorld();
        var from = new Vector3(-14,1,0.7f); var to = new Vector3(-10,1,0.7f);
        var a = new SensorCrossing3D[10]; var b = new SensorCrossing3D[10];
        Check(w.QuerySensors(from,to,a) >= 1 && w.QuerySensors(to,from,b) >= 1 &&
            MathF.Abs(a[0].Fraction - 0.5f) < 1e-4f && a[0].IsForward != b[0].IsForward, "Sensor crossing direction or time is incorrect.");
        Check(!w.TrySweepSphere(from,to,0.3f,CollisionMask3D.Solid,out _), "Sensor behaved as a wall.");
    }

    /// <summary>3m/sと1m/sの間で直前の向きの種類を保持することを確認します。</summary>
    private static void CameraHysteresis()
    {
        var follow = FollowCamera3D.Create(CameraPreset.Pipe);
        var expected = new[] { true, true, false, false, true };
        var speeds = new[] { 4f, 2f, 0.5f, 2f, 4f };
        for (int i = 0; i < speeds.Length; i++)
        {
            var t = new FollowTarget3D(Vector3.Zero,Vector3.Right*speeds[i],Vector3.Forward,Vector3.Up,Vector3.Up);
            follow.Update(t,default,1f/60f);
            Check(follow.UsesTravelDirection == expected[i], $"Wrong mode at {speeds[i]} m/s.");
        }
    }

    /// <summary>真上と真下でも有限の視点を生成し、人型の反転では周回方位を保ちます。</summary>
    private static void CameraVertical()
    {
        var follow = FollowCamera3D.Create(CameraPreset.Pipe);
        foreach (var v in new[] { Vector3.Up,Vector3.Down,Vector3.Forward,Vector3.Backward })
        {
            var bodyUp = MathF.Abs(Vector3.Dot(v,Vector3.Up)) > 0.9f ? Vector3.Forward : Vector3.Up;
            var c = follow.Update(new(Vector3.Zero,v*20,v,bodyUp),default,1f/60f);
            Check(float.IsFinite(c.View.M11) && float.IsFinite(c.View.M34) && c.Forward.LengthSquared() > 0.99f, "Bad vertical camera basis.");
        }
        var walk = FollowCamera3D.Create(CameraPreset.Character);
        Vector3 before = walk.Reset(new(Vector3.Zero,Vector3.Zero,Vector3.Forward,Vector3.Up)).Position;
        Vector3 after = walk.Update(new(Vector3.Zero,Vector3.Zero,Vector3.Backward,Vector3.Up),default,1f/60f).Position;
        Check(Vector3.DistanceSquared(before,after) < 0.001f,"Free orbit snapped to the character heading.");
    }

    /// <summary>壁が注視点と希望位置の間にあるときカメラが壁を越えないことを確認します。</summary>
    private static void CameraOcclusion()
    {
        var w=Flat().CreateCollisionWorld();
        var follow=FollowCamera3D.Create(CameraPreset.Pipe);
        var t=new FollowTarget3D(new(1,2,0),Vector3.Right*20,Vector3.Right,Vector3.Up,Vector3.Up);
        var free=follow.Reset(t).Position;
        var blocked=follow.Reset(t,w).Position;
        Check(free.X < -0.05f && blocked.X > 0.05f,"Camera crossed the wall.");
    }

    /// <summary>円筒面の接線に沿った初期姿勢で車体をリセットします。</summary>
    private static HoverMotor3D StartTube(bool inside,float speed)
    {
        var w=Cylinder(inside).CreateCollisionWorld();
        float a=MathHelper.TwoPi/192;
        var radial=new Vector3(MathF.Cos(a),MathF.Sin(a),0);
        var heading=new Vector3(-MathF.Sin(a),MathF.Cos(a),0);
        Vector3 up=inside?-radial:radial;
        var pos=radial*20+new Vector3(0,0,0.7f);
        Check(w.TryRaycast(pos,-up,2,CollisionMask3D.Road,out var hit),"No starting route surface.");
        var q=Quaternion.CreateFromRotationMatrix(Matrix.CreateWorld(Vector3.Zero,heading,up));
        var m=new HoverMotor3D(w,new HoverSettings3D { Gravity=Vector3.Zero });
        m.Reset(pos,q,heading*speed,hit.Surface.FaceId);
        return m;
    }

    /// <summary>同じ曲率でも速度が高い場合のみ外周で離脱することを確認します。</summary>
    private static void HoverOutside()
    {
        var slow=StartTube(false,30); var fast=StartTube(false,50);
        for(int i=0;i<20;i++) { slow.Step(default); fast.Step(default); }
        Check(slow.State.Contact.HasValue && !fast.State.Contact.HasValue,"Expected attached low speed and released high speed.");
        bool sawOpposite = false;
        for(int i=0;i<520;i++)
        {
            slow.Step(default);
            Check(slow.State.Contact.HasValue, $"Low-speed exterior lost contact at tick {slow.State.Tick}.");
            sawOpposite |= slow.State.Position.X < -19;
        }
        Check(sawOpposite && slow.State.Position.X > 15,"Did not complete the exterior loop.");
    }

    /// <summary>内周の押し支えを吸着力不足として扱わないことを確認します。</summary>
    private static void HoverInside()
    {
        var m=StartTube(true,50);
        for(int i=0;i<20;i++)m.Step(default);
        Check(m.State.Contact.HasValue,"Inner wall did not support the vehicle.");
    }

    /// <summary>路面を支持中の球が次の上り面を横切らないことを確認します。</summary>
    private static void HoverRamp()
    {
        float[][] vertices =
        [
            [-10,0,10], [10,0,10], [10,0,0], [-10,0,0],
            [10,12,-6], [-10,12,-6]
        ];
        var faces = new[] { new[] {0,1,2}, new[] {0,2,3}, new[] {3,2,4}, new[] {3,4,5} };
        var course = Read(new {
            version = 1, id = "steep-ramp",
            materials = new[] { new { id = "normal", lateralGrip = 8f, adhesionMax = 800f } },
            segments = new[] { new { id = "s0", next = Array.Empty<string>(),
                center = new[] { new[] {0,0,10}, new[] {0,12,-6} },
                up = new[] { new[] {0,1,0}, new[] {0,1,0} } } },
            vertices,
            faces = Array.ConvertAll(faces, indices => new { indices, segmentId = "s0", materialId = "normal", layer = "road", side = "flat" })
        });
        var world = course.CreateCollisionWorld();
        var motor = new HoverMotor3D(world, new HoverSettings3D { Gravity = Vector3.Zero });
        foreach (float approachZ in new[] { .9f, .4f })
        {
            Vector3 start = new(0, 1, approachZ);
            Check(world.TryRaycast(start, Vector3.Down, 2, CollisionMask3D.Road, out var hit), "Missing ramp approach");
            motor.Reset(start, Quaternion.Identity, Vector3.Forward * 240, hit.Surface.FaceId);
            for (int i = 0; i < 8; i++)
            {
                motor.Step(default);
                var p = motor.State.Position;
                Vector3 normal = Vector3.Normalize(new Vector3(0, 1, 2));
                Check(p.Z >= 0 || Vector3.Dot(p, normal) >= -1e-3f,
                    $"Attached body crossed to ramp underside at tick {i+1}: {p} (approach z={approachZ})");
            }
        }
    }

    /// <summary>同じ入力でも低グリップ面では横速度がより長く残ることを確認します。</summary>
    private static void HoverGrip()
    {
        static HoverMotor3D Start(float grip)
        {
            var w=Flat(grip).CreateCollisionWorld();
            var m=new HoverMotor3D(w,new HoverSettings3D { Gravity=Vector3.Zero });
            var p=new Vector3(20,1,0);
            if(!w.TryRaycast(p,Vector3.Down,2,CollisionMask3D.Road,out var hit))throw new InvalidOperationException("No flat ground.");
            m.Reset(p,Quaternion.Identity,new Vector3(5,0,-10),hit.Surface.FaceId);
            return m;
        }
        var normal=Start(8); var loose=Start(0.5f);
        for(int i=0;i<30;i++){normal.Step(default);loose.Step(default);}
        Check(MathF.Abs(loose.State.Velocity.X)>MathF.Abs(normal.State.Velocity.X)+1,"Grip did not affect lateral damping.");
    }

    /// <summary>球や空中重力に触れず、路面上での静止状態から吸着加速度だけを比較します。</summary>
    private static void DoubleRestoringPull()
    {
        float Run(float scale)
        {
            var world = Flat().CreateCollisionWorld();
            var motor = new HoverMotor3D(world, new HoverSettings3D { Gravity = Vector3.Zero, AdhesionPullScale = scale });
            Vector3 p = new(20, 1.2f, 0);
            Check(world.TryRaycast(p, Vector3.Down, 2, CollisionMask3D.Road, out var anchor), "Flat test surface missing");
            motor.Reset(p, Quaternion.Identity, faceId: anchor.Surface.FaceId);
            var step = motor.Step(default);
            Check(motor.State.Contact.HasValue && step.FirstImpactSeconds == null, "Unexpected contact loss or collision");
            return -motor.State.Velocity.Y;
        }
        Check(new HoverSettings3D().AdhesionPullScale == 1f, "Library default changed");
        float reference = Run(1f);
        float doubled = Run(2f);
        Check(reference > .1f && MathF.Abs(doubled - reference * 2f) < .0001f,
            $"Expected doubled pull, measured {reference:F3} -> {doubled:F3} m/s per step");
    }
    /// <summary>描画相当のグループにまとめる回数が変わっても同じ固定tickの結果を得ます。</summary>
    private static void FixedTick()
    {
        var a=StartTube(false,30); var b=StartTube(false,30);
        for(int i=0;i<60;i++) a.Step(default);
        for(int i=0;i<15;i++) for(int j=0;j<4;j++) b.Step(default);
        Check(a.State.Tick==b.State.Tick && a.State.Position==b.State.Position && a.State.Contact?.FaceId==b.State.Contact?.FaceId,
            "Fixed ticks did not reproduce.");
    }
    /// <summary>実サンプルの生成路面3種を読み、操作相当の加速を300tick行います。</summary>
    private static void SampleRoutes()
    {
        var type=typeof(GameMain).Assembly.GetType("Mononotonka.Samples.ThreeD.HoverDiagnosticCourse",true)!;
        var create=type.GetMethod("Create",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
        for(int mode=1;mode<=3;mode++)
        {
            var data=((Course3D Course,Vector3 Start,Vector3 Up,Vector3 Forward,int FaceId))create.Invoke(null,[mode])!;
            foreach (var material in data.Course.Materials.Values)
                Check(material.AdhesionMax == 2400f, $"Route {mode} factory material has unexpected attraction.");
            var world=data.Course.CreateCollisionWorld();
            Check(world.TryRaycast(data.Start,-data.Up,2,CollisionMask3D.Road,out _),$"Route {mode} has no starting surface.");
            var motor=new HoverMotor3D(world);
            var orient=Quaternion.CreateFromRotationMatrix(Matrix.CreateWorld(Vector3.Zero,data.Forward,data.Up));
            motor.Reset(data.Start,orient,faceId:data.FaceId);
            bool attached=false, detached=false;
            for(int tick=0;tick<300;tick++)
            {
                var forward=Vector3.Transform(Vector3.Forward,motor.State.Orientation);
                motor.Step(new HoverInput3D { DriveAcceleration=forward*23f });
                attached |= motor.State.Contact.HasValue;
                detached |= !motor.State.Contact.HasValue;
            }
            Check(attached && !detached,$"Route {mode} did not demonstrate its expected adhesion behavior.");
        }
    }
}
