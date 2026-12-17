using Microsoft.Xna.Framework;

namespace Mononotonka;

internal sealed partial class SampleScene18
{
    /// <summary>
    /// 高架から谷底へ下り、同じ交差点の下をくぐって上り返す立体八の字。
    /// 二つの山と谷を挟んで左右の旋回が入れ替わる。閉路の終点は生成側で補間する。
    /// </summary>
    private static GeneratedCourse3D SkyPipe()
    {
        const int count = 48;
        var points = new Vector3[count];
        for (int i = 0; i < count; i++)
        {
            float a = MathHelper.TwoPi * i / count;
            // 交差点（0 と π）では中心高を 152 m 離し、半径 14 m の走行面同士を分離。
            points[i] = new(
                260f * System.MathF.Sin(a),
                54f * System.MathF.Cos(a) + 22f * System.MathF.Cos(3f * a) - 76f,
                -135f * System.MathF.Sin(2f * a));
        }

        return CourseBuilder3D.CreatePipe(points, 14f, loop: true, options: new()
        {
            RoadStyleId = "pipe",
            RadialSegments = 32,
            AdhesionMax = SharedCourseAdhesion,
            FloorEvents = [CourseFloorEvent3D.BetweenPoints("boost", 1, 2)],
            Surfaces = [CourseSurfaceRange3D.BetweenPoints(1, 2, styleId: "boost")]
        });
    }
}
