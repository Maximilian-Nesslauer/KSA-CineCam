namespace CineCam.Director;

/// <summary>
/// A rotation quaternion (x, y, z, w) beside <see cref="V3"/>, so that the director core rotates without any
/// game assembly. It turns a vector as q v q^-1, so <c>a * b</c> turns by b first and then by a, the same
/// order as the game quaternions.
/// </summary>
public readonly record struct Q4(double X, double Y, double Z, double W)
{
    public static readonly Q4 Identity = new(0.0, 0.0, 0.0, 1.0);

    public double Length => Math.Sqrt(Dot(this, this));

    /// <summary>The rotation angle in radians, from 0 to pi.</summary>
    public double Angle => 2.0 * Math.Acos(Math.Clamp(Math.Abs(Normalized().W), 0.0, 1.0));

    public Q4 Conjugate => new(-X, -Y, -Z, W);

    public static double Dot(Q4 a, Q4 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;

    public static Q4 operator *(Q4 a, Q4 b) => new(
        a.W * b.X + b.W * a.X + a.Y * b.Z - a.Z * b.Y,
        a.W * b.Y + b.W * a.Y + a.Z * b.X - a.X * b.Z,
        a.W * b.Z + b.W * a.Z + a.X * b.Y - a.Y * b.X,
        a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);

    public Q4 Normalized()
    {
        double length = Length;
        return length > 1e-12 ? new Q4(X / length, Y / length, Z / length, W / length) : Identity;
    }

    public Q4 Inverse()
    {
        double norm = Dot(this, this);
        return norm > 1e-24 ? new Q4(-X / norm, -Y / norm, -Z / norm, W / norm) : Identity;
    }

    /// <summary>Turns a vector by this rotation, which is taken as a unit quaternion.</summary>
    public V3 Rotate(V3 v)
    {
        var axis = new V3(X, Y, Z);
        V3 t = V3.Cross(axis, v) * 2.0;
        return v + t * W + V3.Cross(axis, t);
    }

    public static Q4 FromAxisAngle(V3 axis, double angle)
    {
        V3 unit = axis.NormalizedOr(V3.UnitX);
        double half = angle * 0.5;
        double sin = Math.Sin(half);
        return new Q4(unit.X * sin, unit.Y * sin, unit.Z * sin, Math.Cos(half));
    }

    /// <summary>
    /// The rotation that the game reads from the Euler angles of a part transform: it turns about X first,
    /// then about Y, then about Z, all about the fixed axes (the formula of QuaternionEx.CreateFromXyzRadians).
    /// </summary>
    public static Q4 FromXyzRadians(double x, double y, double z)
    {
        double cx = Math.Cos(x / 2.0), cy = Math.Cos(y / 2.0), cz = Math.Cos(z / 2.0);
        double sx = Math.Sin(x / 2.0), sy = Math.Sin(y / 2.0), sz = Math.Sin(z / 2.0);
        return new Q4(
            sx * cy * cz - cx * sy * sz,
            cx * sy * cz + sx * cy * sz,
            cx * cy * sz - sx * sy * cz,
            cx * cy * cz + sx * sy * sz);
    }

    public static Q4 FromXyzRadians(V3 angles) => FromXyzRadians(angles.X, angles.Y, angles.Z);

    /// <summary>
    /// The shortest turn of one direction onto another. For opposite directions it turns half a circle about
    /// an axis perpendicular to the first direction, so that the result stays defined.
    /// </summary>
    public static Q4 FromTo(V3 from, V3 to)
    {
        V3 a = from.NormalizedOr(V3.UnitX);
        V3 b = to.NormalizedOr(a);
        double dot = V3.Dot(a, b);
        if (dot > 1.0 - 1e-12)
            return Identity;
        if (dot < -1.0 + 1e-12)
        {
            V3 axis = V3.Cross(a, V3.UnitY).NormalizedOr(V3.Cross(a, V3.UnitZ).NormalizedOr(V3.UnitZ));
            return FromAxisAngle(axis, Math.PI);
        }

        V3 cross = V3.Cross(a, b);
        return new Q4(cross.X, cross.Y, cross.Z, 1.0 + dot).Normalized();
    }

    /// <summary>Spherical interpolation along the shorter arc, with a normalised linear blend for nearly equal rotations.</summary>
    public static Q4 Slerp(Q4 a, Q4 b, double t)
    {
        Q4 from = a.Normalized();
        Q4 to = b.Normalized();
        double dot = Dot(from, to);
        if (dot < 0.0)
        {
            to = new Q4(-to.X, -to.Y, -to.Z, -to.W);
            dot = -dot;
        }

        double wa, wb;
        if (dot > 0.9995)
        {
            wa = 1.0 - t;
            wb = t;
        }
        else
        {
            double angle = Math.Acos(Math.Clamp(dot, -1.0, 1.0));
            double sin = Math.Sin(angle);
            wa = Math.Sin((1.0 - t) * angle) / sin;
            wb = Math.Sin(t * angle) / sin;
        }

        return new Q4(
            from.X * wa + to.X * wb,
            from.Y * wa + to.Y * wb,
            from.Z * wa + to.Z * wb,
            from.W * wa + to.W * wb).Normalized();
    }

    public override string ToString() => $"({X:G6}, {Y:G6}, {Z:G6}, {W:G6})";
}
