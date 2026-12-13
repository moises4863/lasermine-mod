using System.Numerics;

namespace OtakkuLaserMine;

internal static class LaserGeometry
{
    internal static bool TryMountNormal(Vector3 surface, out Vector3 normal)
    {
        normal = Vector3.Zero;
        if (surface.LengthSquared() < 0.5f)
            return false;
        surface = Vector3.Normalize(surface);
        if (surface.Z >= 0.99f)
            normal = Vector3.UnitZ;
        else if (MathF.Abs(surface.Z) <= 0.1f)
            normal = Vector3.Normalize(new Vector3(surface.X, surface.Y, 0));
        return normal != Vector3.Zero;
    }

    internal static bool IsFloor(Vector3 normal) => normal.Z > 0.5f;

    internal static Vector3 MountAngles(Vector3 normal, float viewYaw)
    {
        if (IsFloor(normal))
            return new Vector3(0, viewYaw, 0);
        var side = Vector3.Cross(Vector3.UnitZ, normal);
        return new Vector3(0, MathF.Atan2(side.Y, side.X) * 180 / MathF.PI, 90);
    }

    internal static (Vector3 Start, Vector3 Direction) MountedBeam(Vector3 origin, Vector3 surfaceNormal,
        float pitchDegrees, float yawDegrees, float rollDegrees, Vector3 attachment, float clearance)
    {
        const float toRadians = MathF.PI / 180;
        var (sp, cp) = MathF.SinCos(pitchDegrees * toRadians);
        var (sy, cy) = MathF.SinCos(yawDegrees * toRadians);
        var (sr, cr) = MathF.SinCos(rollDegrees * toRadians);
        var forward = new Vector3(cp * cy, cp * sy, -sp);
        var left = new Vector3(sr * sp * cy - cr * sy, sr * sp * sy + cr * cy, sr * cp);
        var up = new Vector3(cr * sp * cy + sr * sy, cr * sp * sy - sr * cy, cr * cp);

        var start = origin + forward * attachment.X + left * attachment.Y + up * attachment.Z;
        return (start + surfaceNormal * clearance, surfaceNormal);
    }

    internal static Vector3 ProjectBeamEnd(Vector3 start, Vector3 probeEnd, Vector3 hit)
    {
        var axis = probeEnd - start;
        float along = Vector3.Dot(hit - start, axis) / axis.LengthSquared();
        return start + axis * Math.Clamp(along, 0, 1);
    }

    internal static float DistanceSquaredToHull(Vector3 point, Vector3 min, Vector3 max) =>
        Vector3.DistanceSquared(point, Vector3.Clamp(point, min, max));

    internal static bool Intersects(Vector3 start, Vector3 end, Vector3 min, Vector3 max)
    {
        var delta = end - start;
        float enter = 0;
        float exit = 1;
        return Clip(start.X, delta.X, min.X, max.X, ref enter, ref exit)
            && Clip(start.Y, delta.Y, min.Y, max.Y, ref enter, ref exit)
            && Clip(start.Z, delta.Z, min.Z, max.Z, ref enter, ref exit);
    }

    private static bool Clip(float start, float delta, float min, float max, ref float enter, ref float exit)
    {
        if (MathF.Abs(delta) < 0.00001f)
            return start >= min && start <= max;

        float a = (min - start) / delta;
        float b = (max - start) / delta;
        enter = MathF.Max(enter, MathF.Min(a, b));
        exit = MathF.Min(exit, MathF.Max(a, b));
        return enter <= exit;
    }
}
