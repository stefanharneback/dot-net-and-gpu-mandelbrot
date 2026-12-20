using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;

namespace MandelbrotGpu;

// std430 dvec2 alignment makes each reference sample 32 bytes.
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct ReferenceSample(double X, double Y, double EscapeMargin, int Exponent, int MarginExponent);

internal sealed class PerturbationOrbit
{
    internal const int MaxIterations = 262_144;
    internal const int SampleBytes = 32;

    // Squared pixel offsets stay within the normal range of a double up to this binary zoom exponent.
    internal const int MaxOrdinaryZoomExponent = 500;

    // A reused orbit keeps rounding errors this many bits below the new view's pixel size.
    internal const int MinReuseGuardBits = 64;

    // Views farther from the reference, in half view heights, get a new orbit. Rebasing would cover them,
    // but every pixel would then lose a few more bits of its offset.
    internal const double MaxReuseDistance = 16.0;

    // Room to extend an orbit in place, so a growing iteration limit rarely needs a new buffer.
    private const int MinExtraCapacity = 4096;

    private const double MinCpuSliceMs = 2.0;
    private readonly int _bits;
    private readonly BigInteger _cx;
    private readonly BigInteger _cy;
    private readonly BigInteger _escapeSquared;
    private readonly bool _julia;
    private readonly bool _extendedRange;
    private readonly FractalKind _kind;
    private readonly double _juliaX;
    private readonly double _juliaY;
    private readonly BigInteger _centerX;
    private readonly BigInteger _centerY;

    // The primary orbit starts at the view center. Julia adds a second one that starts at zero for rebasing.
    private readonly Sequence[] _sequences;

    private sealed class Sequence(int offset, BigInteger x, BigInteger y)
    {
        public int Offset { get; } = offset;
        public BigInteger X { get; set; } = x;
        public BigInteger Y { get; set; } = y;
        public int Count { get; set; }
        public bool Escaped { get; set; }
    }

    internal ReferenceSample[] Samples { get; }
    internal int PrimaryCount => _sequences[0].Count;
    internal int SecondaryCount => _julia ? _sequences[1].Count : 0;
    internal int Stride { get; }
    internal int Capacity => Stride - 1;

    internal static long CalculateBufferBytes(int iterations, FractalKind kind) =>
        (long)(iterations + 1) * SampleBytes * (kind == FractalKind.Julia ? 2 : 1);

    internal static bool Supports(FractalKind kind) => kind is FractalKind.Mandelbrot or FractalKind.Julia;

    internal static int ChooseCapacity(int iterations) =>
        (int)Math.Max(iterations, Math.Min(MaxIterations, Math.Max(iterations * 2L, iterations + (long)MinExtraCapacity)));

    internal PerturbationOrbit(DeepView view, FractalKind kind, double juliaX, double juliaY, int capacity, bool extendedRange)
    {
        Stride = capacity + 1;
        _kind = kind;
        _julia = kind == FractalKind.Julia;
        _juliaX = juliaX;
        _juliaY = juliaY;
        _extendedRange = extendedRange;
        _bits = Math.Max(DeepView.GuardBits, view.ZoomExponent + DeepView.GuardBits);
        _escapeSquared = new BigInteger(4) << (2 * _bits);
        _centerX = view.X << (_bits - view.FractionBits);
        _centerY = view.Y << (_bits - view.FractionBits);
        if (_julia)
        {
            _cx = DeepView.FromDouble(juliaX, _bits);
            _cy = DeepView.FromDouble(juliaY, _bits);
            _sequences = [new Sequence(0, _centerX, _centerY), new Sequence(Stride, BigInteger.Zero, BigInteger.Zero)];
        }
        else
        {
            _cx = _centerX;
            _cy = _centerY;
            _sequences = [new Sequence(0, BigInteger.Zero, BigInteger.Zero)];
        }

        Samples = new ReferenceSample[Stride * _sequences.Length];
    }

    internal bool IsReadyFor(int iterations)
    {
        foreach (Sequence sequence in _sequences)
        {
            if (!sequence.Escaped && sequence.Count < Math.Min(iterations + 1, Stride))
                return false;
        }
        return true;
    }

    // An escaped orbit is complete for every limit. One that did not escape covers only its capacity.
    internal bool CanServe(int iterations)
    {
        foreach (Sequence sequence in _sequences)
        {
            if (!sequence.Escaped && iterations + 1 > Stride)
                return false;
        }
        return true;
    }

    // Continues the orbit toward the iteration limit for at most the given time and returns true when it is ready.
    internal bool Advance(double budgetMs, int iterations)
    {
        long start = Stopwatch.GetTimestamp();
        double sliceMs = Math.Max(budgetMs, MinCpuSliceMs);
        int target = Math.Min(iterations + 1, Stride);
        foreach (Sequence sequence in _sequences)
        {
            while (!sequence.Escaped && sequence.Count < target)
            {
                BigInteger x = sequence.X;
                BigInteger y = sequence.Y;
                BigInteger xx = x * x;
                BigInteger yy = y * y;
                BigInteger squared = xx + yy;
                Samples[sequence.Offset + sequence.Count++] = Pack(x, y, squared - _escapeSquared);

                if (sequence.Count >= 2 && squared > (_escapeSquared << 2))
                {
                    sequence.Escaped = true;
                    break;
                }

                sequence.Y = ((x * y) >> (_bits - 1)) + _cy;
                sequence.X = ((xx - yy) >> _bits) + _cx;

                if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= sliceMs)
                    return IsReadyFor(iterations);
            }
        }
        return IsReadyFor(iterations);
    }

    /// <summary>
    /// Measures a view against this orbit's center, in the units the shader uses for pixel offsets. Returns
    /// false when the orbit cannot serve the view: another fractal, kernel or Julia constant, too little precision,
    /// too far away or too few iterations.
    /// </summary>
    internal bool TryMeasureOffset(
        DeepView view,
        FractalKind kind,
        double juliaX,
        double juliaY,
        bool extendedRange,
        int iterations,
        out double offsetX,
        out double offsetY)
    {
        offsetX = 0;
        offsetY = 0;
        if (kind != _kind || extendedRange != _extendedRange || (_julia && (juliaX != _juliaX || juliaY != _juliaY)) ||
            view.ZoomExponent + MinReuseGuardBits > _bits || !CanServe(iterations))
            return false;

        int bits = Math.Max(_bits, view.FractionBits);
        BigInteger dx = (view.X << (bits - view.FractionBits)) - (_centerX << (bits - _bits));
        BigInteger dy = (view.Y << (bits - view.FractionBits)) - (_centerY << (bits - _bits));

        // In units of 2^-ZoomExponent the half view height is 2 / ZoomMantissa.
        (double mx, int ex) = DeepView.ToScaled(dx, bits);
        (double my, int ey) = DeepView.ToScaled(dy, bits);
        double unitsX = Math.ScaleB(mx, ex + view.ZoomExponent);
        double unitsY = Math.ScaleB(my, ey + view.ZoomExponent);
        double limit = MaxReuseDistance * 2.0 / view.ZoomMantissa;
        if (!(Math.Abs(unitsX) <= limit && Math.Abs(unitsY) <= limit))
            return false;

        // The ordinary kernel reads plain values. The scaled kernel reads them relative to 2^-ZoomExponent.
        offsetX = extendedRange ? unitsX : Math.ScaleB(mx, ex);
        offsetY = extendedRange ? unitsY : Math.ScaleB(my, ey);
        return true;
    }

    private ReferenceSample Pack(BigInteger x, BigInteger y, BigInteger margin)
    {
        (double mx, int ex) = DeepView.ToScaled(x, _bits);
        (double my, int ey) = DeepView.ToScaled(y, _bits);
        (double mm, int em) = DeepView.ToScaled(margin, _bits * 2);
        if (!_extendedRange)
            return new ReferenceSample(Math.ScaleB(mx, ex), Math.ScaleB(my, ey), Math.ScaleB(mm, em), 0, 0);

        int exponent = mx == 0 ? ey : my == 0 ? ex : Math.Max(ex, ey);
        return new ReferenceSample(Math.ScaleB(mx, ex - exponent), Math.ScaleB(my, ey - exponent), mm, exponent, em);
    }
}
