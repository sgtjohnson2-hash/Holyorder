using System;

namespace HolyOrder.Core;

/// <summary>Small immutable 3D vector, kept engine-free so the brain can be tested outside the game.</summary>
public readonly record struct V3(double X, double Y, double Z)
{
    public static readonly V3 Zero = new(0, 0, 0);

    public static V3 operator +(V3 a, V3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static V3 operator -(V3 a, V3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static V3 operator *(V3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public double HorizontalLength => Math.Sqrt(X * X + Z * Z);
    public double DistanceTo(V3 o) => (this - o).Length;
    public double HorizontalDistanceTo(V3 o) => (this - o).HorizontalLength;

    public V3 HorizontalNormalized()
    {
        double l = HorizontalLength;
        return l < 1e-9 ? new V3(0, 0, 1) : new V3(X / l, 0, Z / l);
    }

    /// <summary>Rotate 90 degrees to the right around the Y axis (horizontal plane).</summary>
    public V3 RightPerpendicular() => new(-Z, 0, X);

    public BlockPos3 ToBlock() => new((int)Math.Floor(X), (int)Math.Floor(Y), (int)Math.Floor(Z));
    public override string ToString() => $"({X:0.#}, {Y:0.#}, {Z:0.#})";
}

public readonly record struct BlockPos3(int X, int Y, int Z)
{
    public V3 Center => new(X + 0.5, Y, Z + 0.5);
    public BlockPos3 Offset(int dx, int dy, int dz) => new(X + dx, Y + dy, Z + dz);
    public override string ToString() => $"[{X},{Y},{Z}]";
}
