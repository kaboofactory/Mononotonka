#nullable enable
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace Mononotonka;

internal sealed partial class SampleScene18
{
    private GeneratedCourse3D? _track;
    private CourseEventTracker3D? _tracker;
    private int _laps, _checkpoint;
    private float _energy, _boost, _best, _raceTime;
    private bool _debug;
    private float _rampJumpSpeed;
    private const float RampFrom = 101, RampTo = 104, RampHeight = .95f;
    // ジャンプ台で機体の上方向に加える速度です（m/s）。
    private const float RampJumpSpeed = 45.3f;
    private const float OrbitDashSpeed = 500f / 3.6f, OrbitJumpSpeed = 35f;
    private const float RampTriggerFrom = RampTo - .5f, RampTriggerTo = RampTo + .5f;
    private string _lastRaceEvent = "";

    /// <summary>生成前にすべての仕掛けを登録する。順方向に進むと右へ回り込む。</summary>
    private static GeneratedCourse3D Circuit()
    {
        // 先に直線を確保してから断面だけを回転させる。幅は全幅、バンクは度。
        var points = new List<RoadPoint3D>
        {
            new(new(0,0,0),32), new(new(0,0,-38),32), new(new(0,2,-61),32),
            new(new(0,0,-86),32), new(new(0,0,-132),32), new(new(0,0,-225),32)
        };
        // ジャンプ後も水平に着地できる直線を確保し、280 m で半回転、100 m 逆さま、280 m で正立に戻す。
        // 端で変化を緩め、切り替わりで急に車体が傾かないようにする。
        for (int i=1; i<=20; i++)
            points.Add(new(new(0,0,-225-14*i),32,90*(1-MathF.Cos(MathF.PI*i/20))));
        points.Add(new(new(0,0,-605),32,180));
        for (int i=1; i<=20; i++)
            points.Add(new(new(0,0,-605-14*i),32,90*(1+MathF.Cos(MathF.PI*i/20))));
        points.AddRange(new RoadPoint3D[] {
            new(new(0,0,-900),32), new(new(35,3,-985),36,-12),
            new(new(120,9,-1020),38,-18), new(new(205,6,-985),36,-12),
            new(new(240,0,-900),32)
        });
        // 復路は左右に二周期傾く。手前と奥で振幅を抑え、通常路へ滑らかにつなぐ。
        int back = points.Count-1;
        for (int i=0; i<=48; i++)
        {
            float u=i/48f;
            float envelope=MathF.Min(1,MathF.Min(u,1-u)*8);
            float bank=52*envelope*MathF.Sin(4*MathF.PI*u);
            points.Add(new(new(240,0,-840+13*i),32,bank));
        }
        int lastBend = points.Count;
        points.AddRange(new RoadPoint3D[] {
            new(new(240,0,-90),32), new(new(240,0,70),32),
            new(new(205,0,155),36,-10), new(new(120,0,190),38,-15),
            new(new(35,0,155),36,-10), new(new(0,0,70),32)
        });
        var layout = new RoadLayout3D();
        layout.AddAnchor("start", 4, height: CircuitRideHeight);
        layout.AddAnchor("respawn1", 145, height: CircuitRideHeight);
        layout.AddAnchor("respawn2", 1300, height: CircuitRideHeight);
        layout.AddFloor("boost", 23, 34, new(.29f,.71f), CourseVisual3D.RoadDecal("boost"));
        AddRamp("jump-left", new(.07f,.29f));
        AddRamp("jump-center", new(.39f,.61f));
        AddRamp("jump-right", new(.71f,.93f));
        void AddRamp(string id, RoadWidthRange3D lane)
        {
            layout.AddFloor(id + "-visual", RampFrom, RampTo, lane, CourseVisual3D.RoadDecal("jump"));
            layout.AddFloor(id, RampTriggerFrom, RampTriggerTo, lane);
        }
        layout.AddFloor("heal", 1970, 2034, RoadWidthRange3D.Right, CourseVisual3D.RoadDecal("heal", 6));
        layout.AddCrossing("finish", 0, RoadWidthRange3D.Full, CrossingShape3D.Rectangle(12), CourseVisual3D.RoadDecal("finish",length: 3));
        layout.AddCrossing("cp1", 132, RoadWidthRange3D.Full, CrossingShape3D.Rectangle(12));
        layout.AddCrossing("cp2", 1286, RoadWidthRange3D.Full, CrossingShape3D.Rectangle(12));
        layout.AddCrossing("ring", 500, RoadWidthRange3D.Center, CrossingShape3D.Circle(3.5f));
        layout.AddVolume("charge", 109, .5f, CourseObjectShape3D.Sphere(1.1f), height: 1.5f);
        layout.AddCollider("block", 2020, .21f, CourseObjectShape3D.Box(new(4,3,3)));
        layout.AddWall(RoadWall3D.BetweenPoints(5,back,RoadEdge3D.Both,1.6f,.4f,id:"bank"));
        layout.AddWall(RoadWall3D.BetweenPoints(back+1,lastBend,RoadEdge3D.Both,1.6f,.4f,id:"wave"));
        layout.AddWall(RoadWall3D.BetweenPoints(lastBend,points.Count-1,RoadEdge3D.Left,1.6f,.4f,id:"outer"));
        return CourseBuilder3D.CreateRoad(points, loop:true, options:new()
        {
            RoadLayout = layout, RoadThickness = .9f, AdhesionMax = SharedCourseAdhesion, LateralGrip = 16,
            Surfaces = [CourseSurfaceRange3D.ByDistance(2060,2080,lateralGrip:5,styleId:"ice")]
        });
    }

    /// <summary>外側を向いた円形の壁を、機体の左が地球の下方向になる向きに走ります。</summary>
    private static GeneratedCourse3D OrbitRing()
    {
        const int count = 96;
        const float radius = 500f, width = 60f, lip = 740f;
        var points = new RoadPoint3D[count];
        for (int i = 0; i < count; i++)
        {
            float angle = MathHelper.TwoPi * i / count;
            points[i] = new(new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * radius, width, 90f);
        }
        var layout = new RoadLayout3D();
        layout.AddAnchor("start", 4, height: CircuitRideHeight);
        // 右側には加速せずに走れる帯を残します。
        for (int at = 24; at < MathHelper.TwoPi * radius - 20; at += 48)
        {
            if (MathF.Abs(at - lip) < 24) continue;
            layout.AddFloor($"boost-{at}", at, at + 16, new(.05f, .75f), CourseVisual3D.RoadDecal("boost"));
        }
        var lane = new RoadWidthRange3D(.2f, .65f);
        layout.AddFloor("jump-center-visual", lip - 6, lip, lane, CourseVisual3D.RoadDecal("jump"));
        layout.AddFloor("jump-center", lip - 1, lip + 1, lane);
        return CourseBuilder3D.CreateRoad(points, loop: true, options: new()
        {
            RoadLayout = layout, RoadThickness = .9f, AdhesionMax = SharedCourseAdhesion, LateralGrip = 16
        });
    }

    /// <summary>描画用と接地用に同じ生成結果を使用し、非描画テストではGPU資源を作らない。</summary>
    private (Course3D, Vector3, Vector3, Vector3, int) GenerateRace(int mode,bool createMeshes)
    {
        _track = mode switch { 4 => Circuit(), 6 => OrbitRing(), _ => SkyPipe() };
        _tracker = new(_track, _settings.Radius, useReportedHitsOnly:true);
        if (mode == 4)
        {
            var lights = MakeCircuitPointLights(_track);
            _raceLighting = MakeTrackLighting(RaceLighting.ClearColor, lights);
            _overviewLighting = MakeTrackLighting(OverviewLighting.ClearColor, lights);
        }
        if (createMeshes) MakeRaceMeshes();
        if (_track.TryGetAnchor("start",out var p))
            return (_track.Course,p.Position,p.Up,p.Forward,p.FaceId);
        // Place the vehicle away from the seam, on the first facet.
        const float startDistance = 3f, startCircumference = 0.02f;
        if (_track.TrySamplePipeSurface(startDistance,startCircumference,_settings.RideHeight,out var start))
            return (_track.Course,start.Position,start.Up,start.Forward,start.FaceId);
        throw new InvalidOperationException("Missing start anchor or pipe spawn surface.");
    }

    /// <summary>空中では床の効果を受けない。橋の上下を誤認しないよう接地面IDを使う。</summary>
    private CourseLocation3D? LocateCar() => _motor.State.Contact is {} c &&
        _track!.TryLocate(c.FaceId,c.Point,out var loc) ? loc : null;

    /// <summary>ライブラリは検出だけを行い、加速・回復・周回の規則はこのシーンが決める。</summary>
    private void RaceTick()
    {
        float dt = _settings.StepSeconds;
        _raceTime += dt;
        _boost = MathF.Max(0,_boost-dt);
        var current = LocateCar();
        string? hit = _step.FirstWallFaceId is int face && _track!.TryGetColliderId(face,out string id) ? id : null;
        foreach (var e in _tracker!.Update(_motor.State.Position,current,dt,hit))
        {
            if (e.Id is "jump-left-visual" or "jump-center-visual" or "jump-right-visual") continue;
            if (e.Id=="heal") _energy += e.Seconds * 24;
            if (e.Phase is CourseEventPhase3D.Stay or CourseEventPhase3D.Exit) continue;
            _lastRaceEvent = e.Id + " " + e.Phase;
            if (e.Phase == CourseEventPhase3D.Cross && !e.IsForward)
            {
                _lastRaceEvent = "REVERSE / " + e.Id;
                continue;
            }
            switch (e.Id)
            {
                case "jump-left" or "jump-center" or "jump-right"
                    when e.Phase == CourseEventPhase3D.Enter && current.HasValue && !_step.Landed:
                    _rampJumpSpeed = _mode == 6 ? OrbitJumpSpeed : RampJumpSpeed;
                    break;
                case string plate when plate == "boost" || plate.StartsWith("boost-", StringComparison.Ordinal):
                    _boost = _energy > 0 ? 1.25f : 0;
                    break;
                case "charge": _energy += 12; break;
                case "ring": _energy += 8; break;
                case "block": _energy -= 22; break;
                case "cp1" when _checkpoint == 0: _checkpoint = 1; break;
                case "cp2" when _checkpoint == 1: _checkpoint = 2; break;
                case "finish" when _checkpoint == 2:
                    _laps++;
                    _checkpoint = 0;
                    _best = _best == 0 ? _raceTime : MathF.Min(_best,_raceTime);
                    _raceTime = 0;
                    break;
            }
        }
        _energy = Math.Clamp(_energy,0,100);
    }
}
