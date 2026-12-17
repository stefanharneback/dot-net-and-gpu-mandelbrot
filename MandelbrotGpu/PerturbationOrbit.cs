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

    private const double MinCpuSliceMs = 2.0;
    private readonly int _bits;
    private readonly BigInteger _cx;
    private readonly BigInteger _cy;
    private readonly BigInteger _escapeSquared;
    private readonly bool _julia;
    private readonly bool _extendedRange;
    private int _offset;
    private int _count;
    private BigInteger _x;
    private BigInteger _y;

    internal ReferenceSample[] Samples { get; private set; }
    internal int PrimaryCount { get; private set; }
    internal int SecondaryCount { get; private set; }
    internal int Stride { get; }
    internal bool IsReady { get; private set; }

    internal static long CalculateBufferBytes(int iterations, FractalKind kind) =>
        (long)(iterations + 1) * SampleBytes * (kind == FractalKind.Julia ? 2 : 1);

    internal static bool Supports(FractalKind kind) => kind is FractalKind.Mandelbrot or FractalKind.Julia;

    internal PerturbationOrbit(DeepView view, FractalKind kind, double juliaX, double juliaY, int iterations, bool extendedRange)
    {
        Stride = iterations + 1;
        _julia = kind == FractalKind.Julia;
        _extendedRange = extendedRange;
        _bits = Math.Max(DeepView.GuardBits, view.ZoomExponent + DeepView.GuardBits);
        _escapeSquared = new BigInteger(4) << (2 * _bits);
        BigInteger cx = view.X << (_bits - view.FractionBits);
        BigInteger cy = view.Y << (_bits - view.FractionBits);
        if (_julia)
        {
            _x = cx;
            _y = cy;
            _cx = DeepView.FromDouble(juliaX, _bits);
            _cy = DeepView.FromDouble(juliaY, _bits);
        }
        else
        {
            _cx = cx;
            _cy = cy;
        }

        Samples = new ReferenceSample[Stride * (_julia ? 2 : 1)];
    }

    // Continues the orbit for at most the given time and returns true when it is complete.
    internal bool Advance(double budgetMs)
    {
        long start = Stopwatch.GetTimestamp();
        double sliceMs = Math.Max(budgetMs, MinCpuSliceMs);
        while (!IsReady)
        {
            BigInteger xx = _x * _x;
            BigInteger yy = _y * _y;
            BigInteger squared = xx + yy;
            Samples[_offset + _count++] = Pack(_x, _y, squared - _escapeSquared);

            if (_count == Stride || (_count >= 2 && squared > (_escapeSquared << 2)))
            {
                if (_offset == 0)
                    PrimaryCount = _count;
                else
                    SecondaryCount = _count;

                if (!_julia || _offset != 0)
                {
                    IsReady = true;
                    break;
                }

                // Julia needs a second reference starting at zero for rebasing.
                _offset = Stride;
                _count = 0;
                _x = BigInteger.Zero;
                _y = BigInteger.Zero;
            }
            else
            {
                BigInteger nextY = ((_x * _y) >> (_bits - 1)) + _cy;
                _x = ((xx - yy) >> _bits) + _cx;
                _y = nextY;
            }

            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= sliceMs)
                break;
        }
        return IsReady;
    }

    internal void ReleaseSamples() => Samples = [];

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
