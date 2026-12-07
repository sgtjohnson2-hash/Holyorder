using System;

namespace HolyOrder.Core;

/// <summary>Random helpers used by personality generation and the learning system.</summary>
public sealed class Rng
{
    private readonly Random rand;
    public Rng(int seed) { rand = new Random(seed); }
    public Rng() { rand = new Random(); }

    public double NextDouble() => rand.NextDouble();
    public int Next(int maxExclusive) => rand.Next(maxExclusive);
    public int Next(int min, int maxExclusive) => rand.Next(min, maxExclusive);
    public T Pick<T>(T[] items) => items[rand.Next(items.Length)];

    /// <summary>Normal sample via Box-Muller.</summary>
    public double Gaussian(double mean = 0, double std = 1)
    {
        double u1 = 1.0 - rand.NextDouble();
        double u2 = rand.NextDouble();
        return mean + std * Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Sin(2.0 * Math.PI * u2);
    }

    /// <summary>Gamma(shape, 1) sample (Marsaglia and Tsang), used to draw Beta samples.</summary>
    public double Gamma(double shape)
    {
        if (shape < 1)
        {
            double u = rand.NextDouble();
            return Gamma(1.0 + shape) * Math.Pow(u, 1.0 / shape);
        }
        double d = shape - 1.0 / 3.0, c = 1.0 / Math.Sqrt(9.0 * d);
        while (true)
        {
            double x, v;
            do { x = Gaussian(); v = 1.0 + c * x; } while (v <= 0);
            v = v * v * v;
            double u = rand.NextDouble();
            if (u < 1 - 0.0331 * x * x * x * x) return d * v;
            if (Math.Log(u) < 0.5 * x * x + d * (1 - v + Math.Log(v))) return d * v;
        }
    }

    public double Beta(double a, double b)
    {
        double x = Gamma(a), y = Gamma(b);
        return x / (x + y);
    }
}
