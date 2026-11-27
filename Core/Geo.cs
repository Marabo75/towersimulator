using System.Numerics;

namespace TowerSim;

public static class Geo
{
    public const double EarthR = 6371000.0;
    public const float Nm = 1852f;          // metres per nautical mile
    public const float Kt = 0.514444f;      // m/s per knot
    public const float Ft = 0.3048f;        // metres per foot
    const double D2R = Math.PI / 180.0;

    public static double DistM(double lat1, double lon1, double lat2, double lon2)
    {
        double dLat = (lat2 - lat1) * D2R, dLon = (lon2 - lon1) * D2R;
        double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                   Math.Cos(lat1 * D2R) * Math.Cos(lat2 * D2R) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * EarthR * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    /// <summary>Unit vector of a true heading in local ENU (x = east, y = north).</summary>
    public static Vector2 HeadingVec(float hdgDeg)
    {
        float r = hdgDeg * MathF.PI / 180f;
        return new Vector2(MathF.Sin(r), MathF.Cos(r));
    }

    public static float HeadingOf(Vector2 v) => Norm360(MathF.Atan2(v.X, v.Y) * 180f / MathF.PI);

    public static float Norm360(float h)
    {
        h %= 360f;
        if (h < 0) h += 360f;
        return h;
    }

    /// <summary>Signed smallest difference b - a in degrees (-180..180).</summary>
    public static float AngleDiff(float a, float b)
    {
        float d = Norm360(b - a);
        if (d > 180f) d -= 360f;
        return d;
    }

    public static float DistPointSeg(Vector2 p, Vector2 a, Vector2 b, out float t)
    {
        Vector2 ab = b - a;
        float l2 = ab.LengthSquared();
        t = l2 < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0f, 1f);
        return Vector2.Distance(p, a + ab * t);
    }

    public static bool SegIntersect(Vector2 p1, Vector2 p2, Vector2 q1, Vector2 q2, out Vector2 hit, out float tp, out float tq)
    {
        hit = default; tp = tq = 0;
        Vector2 r = p2 - p1, s = q2 - q1;
        float den = Cross(r, s);
        if (MathF.Abs(den) < 1e-9f) return false;
        Vector2 qp = q1 - p1;
        tp = Cross(qp, s) / den;
        tq = Cross(qp, r) / den;
        if (tp < 0 || tp > 1 || tq < 0 || tq > 1) return false;
        hit = p1 + r * tp;
        return true;
    }

    public static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    public static bool PointInPolygon(Vector2 p, IReadOnlyList<Vector2> poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            if (((poly[i].Y > p.Y) != (poly[j].Y > p.Y)) &&
                (p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X))
                inside = !inside;
        }
        return inside;
    }
}

/// <summary>Flat local projection around an airport reference point, metres.</summary>
public sealed class LocalProj
{
    const double MPerDeg = 111319.49;
    readonly double _lat0, _lon0, _cos;

    public LocalProj(double lat0, double lon0)
    {
        _lat0 = lat0; _lon0 = lon0;
        _cos = Math.Cos(lat0 * Math.PI / 180.0);
    }

    public Vector2 ToLocal(double lat, double lon) =>
        new((float)((lon - _lon0) * _cos * MPerDeg), (float)((lat - _lat0) * MPerDeg));

    public (double lat, double lon) ToGeo(Vector2 p) =>
        (_lat0 + p.Y / MPerDeg, _lon0 + p.X / (_cos * MPerDeg));
}
