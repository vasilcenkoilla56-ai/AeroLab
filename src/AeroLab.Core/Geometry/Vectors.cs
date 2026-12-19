namespace AeroLab.Core.Geometry;

/// <summary>2D-вектор (подвійна точність).</summary>
public readonly record struct Vec2(double X, double Y)
{
    public static readonly Vec2 Zero = new(0, 0);

    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator -(Vec2 a) => new(-a.X, -a.Y);
    public static Vec2 operator *(Vec2 a, double s) => new(a.X * s, a.Y * s);
    public static Vec2 operator *(double s, Vec2 a) => new(a.X * s, a.Y * s);
    public static Vec2 operator /(Vec2 a, double s) => new(a.X / s, a.Y / s);

    public double Length => Math.Sqrt(X * X + Y * Y);
    public double LengthSquared => X * X + Y * Y;

    public Vec2 Normalized()
    {
        double l = Length;
        return l > 0 ? this / l : Zero;
    }

    public static double Dot(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;
    public static double Cross(Vec2 a, Vec2 b) => a.X * b.Y - a.Y * b.X;
    public static Vec2 Lerp(Vec2 a, Vec2 b, double t) => a + (b - a) * t;

    /// <summary>Поворот проти годинникової стрілки на кут (рад).</summary>
    public Vec2 Rotate(double angleRad)
    {
        double c = Math.Cos(angleRad), s = Math.Sin(angleRad);
        return new(c * X - s * Y, s * X + c * Y);
    }

    public Vec2 RotateAround(Vec2 pivot, double angleRad) => (this - pivot).Rotate(angleRad) + pivot;

    public override string ToString() => FormattableString.Invariant($"({X:G6}; {Y:G6})");
}

/// <summary>3D-вектор. Конвенція застосунку: X — напрям потоку, Y — вгору, Z — розмах (ширина).</summary>
public readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator *(Vec3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static Vec3 operator /(Vec3 a, double s) => new(a.X / s, a.Y / s, a.Z / s);

    public static Vec3 operator -(Vec3 a) => new(-a.X, -a.Y, -a.Z);
    public static Vec3 operator *(double s, Vec3 a) => new(a.X * s, a.Y * s, a.Z * s);

    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);

    public Vec3 Normalized()
    {
        double l = Length;
        return l > 0 ? this / l : this;
    }

    public static Vec3 Lerp(Vec3 a, Vec3 b, double t) => a + (b - a) * t;
    public static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Vec3 Cross(Vec3 a, Vec3 b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    public static Vec3 Min(Vec3 a, Vec3 b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
    public static Vec3 Max(Vec3 a, Vec3 b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));

    /// <summary>Поворот на кути Ейлера (рад) у порядку X → Y → Z.</summary>
    public Vec3 RotateXYZ(double rx, double ry, double rz)
    {
        double x = X, y = Y, z = Z;
        if (rx != 0)
        {
            double c = Math.Cos(rx), s = Math.Sin(rx);
            (y, z) = (c * y - s * z, s * y + c * z);
        }
        if (ry != 0)
        {
            double c = Math.Cos(ry), s = Math.Sin(ry);
            (x, z) = (c * x + s * z, -s * x + c * z);
        }
        if (rz != 0)
        {
            double c = Math.Cos(rz), s = Math.Sin(rz);
            (x, y) = (c * x - s * y, s * x + c * y);
        }
        return new(x, y, z);
    }
}
