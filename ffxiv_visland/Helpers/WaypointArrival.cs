using System;
using System.Numerics;

namespace visland.Helpers;

/// <summary>角色到點判定（不是互動對象的判定）。純邏輯、不碰遊戲、不配置。</summary>
/// <remarks>契約：新判準是舊 3D 判準的超集合——舊判準成立就一定到點；另外放行「水平在半徑內、高差在 <see cref="VerticalTolerance"/> 內」，
/// 給航點座標取自導航網格、比角色實際站得到的高度高出一點的站位。</remarks>
public static class WaypointArrival
{
    /// <summary>網格高度與實際站立高度的誤差上限。疊層地形（橋上／橋下）的樓層差遠大於 1 米，水平又已限在半徑內，不會誤判到另一層。</summary>
    public const float VerticalTolerance = 1f;

    public enum Result
    {
        NotYet,
        Reached,
        /// <summary>舊 3D 判準不成立、靠水平＋高差容差放行。</summary>
        ReachedByTolerance,
    }

    public static Result Check(Vector3 player, Vector3 waypoint, float radius)
    {
        var d = waypoint - player;
        var r2 = radius * radius;
        if (!(d.LengthSquared() > r2))
            return Result.Reached;
        return d.X * d.X + d.Z * d.Z <= r2 && MathF.Abs(d.Y) <= VerticalTolerance ? Result.ReachedByTolerance : Result.NotYet;
    }
}
