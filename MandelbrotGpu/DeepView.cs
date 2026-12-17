using System.Globalization;
using System.Numerics;

namespace MandelbrotGpu;

// Coordinates use a fixed-point integer with a scale chosen from the zoom.
// The zoom itself uses a binary exponent so navigation never needs Infinity.
internal readonly record struct DeepView(BigInteger X, BigInteger Y, int FractionBits, double ZoomMantissa, int ZoomExponent)
{
    internal const int MaxZoomExponent = 65_536;
    internal const int GuardBits = 128;
    internal const double NavigationThreshold = 1e10;

    public double ApproximateX => ToDouble(X, FractionBits);
    public double ApproximateY => ToDouble(Y, FractionBits);
    public double ApproximateZoom => Math.Clamp(Math.ScaleB(ZoomMantissa, ZoomExponent), double.Epsilon, double.MaxValue);
    public double Log10Zoom => Math.Log10(ZoomMantissa) + ZoomExponent * Math.Log10(2);
    public string ZoomLabel
    {
        get
        {
            double log = Log10Zoom;
            int exponent = (int)Math.Floor(log);
            double mantissa = Math.Round(Math.Pow(10, log - exponent), 3);
            if (mantissa == 10.0)
            {
                mantissa = 1.0;
                exponent++;
            }
            return FormattableString.Invariant($"{mantissa:0.###}e{exponent:+0;-0;+0}x");
        }
    }

    public string ExactX => Encode(X, FractionBits);
    public string ExactY => Encode(Y, FractionBits);
    public string ExactZoom => Encode(FromDouble(ZoomMantissa, 52), 52 - ZoomExponent);

    public static DeepView FromDouble(double x, double y, double zoom)
    {
        int exponent = Math.ILogB(zoom);
        int bits = GetFractionBits(exponent);
        return new DeepView(FromDouble(x, bits), FromDouble(y, bits), bits, Math.ScaleB(zoom, -exponent), exponent);
    }

    public DeepView Pan(double x, double y) => this with
    {
        X = X + FromDouble(x / ZoomMantissa, FractionBits - ZoomExponent),
        Y = Y + FromDouble(y / ZoomMantissa, FractionBits - ZoomExponent)
    };

    // Keeps this zoom. The other view can use a different fixed-point scale.
    public DeepView CenteredOn(DeepView other)
    {
        int bits = Math.Max(FractionBits, other.FractionBits);
        return this with
        {
            X = other.X << (bits - other.FractionBits),
            Y = other.Y << (bits - other.FractionBits),
            FractionBits = bits
        };
    }

    public DeepView ZoomBy(double factor)
    {
        int factorExponent = Math.ILogB(factor);
        double mantissa = ZoomMantissa * Math.ScaleB(factor, -factorExponent);
        int carry = mantissa >= 2.0 ? 1 : 0;
        int exponent = ZoomExponent + factorExponent + carry;
        if (exponent > MaxZoomExponent || exponent < -1022)
            return this;

        int bits = Math.Max(FractionBits, GetFractionBits(exponent));
        return new DeepView(X << (bits - FractionBits), Y << (bits - FractionBits), bits, Math.ScaleB(mantissa, -carry), exponent);
    }

    public static bool TryParse(string? x, string? y, string? zoom, out DeepView view)
    {
        view = default;
        const int zoomParseBits = 1100;
        if (!TryDecode(zoom, zoomParseBits, out BigInteger z, out int zBits) || z.Sign <= 0)
            return false;

        (double mantissa, int exponent) = ToScaled(z, zBits);
        if (exponent < -1021 || exponent > MaxZoomExponent + 1)
            return false;

        int zoomBits = GetFractionBits(exponent - 1);
        if (!TryDecode(x, zoomBits, out BigInteger cx, out int xBits) ||
            !TryDecode(y, zoomBits, out BigInteger cy, out int yBits))
            return false;

        int bits = Math.Max(zoomBits, Math.Max(xBits, yBits));
        if (!double.IsFinite(ToDouble(cx, xBits)) || !double.IsFinite(ToDouble(cy, yBits)))
            return false;

        view = new DeepView(cx << (bits - xBits), cy << (bits - yBits), bits, mantissa * 2.0, exponent - 1);
        return true;
    }

    private static int GetFractionBits(int exponent) => Math.Max(GuardBits, exponent + GuardBits);

    internal static BigInteger FromDouble(double value, int bits)
    {
        if (value == 0)
            return BigInteger.Zero;

        int exponent = Math.ILogB(value);
        BigInteger significand = new BigInteger(Math.ScaleB(value, 52 - exponent));
        return significand << (bits + exponent - 52);
    }

    internal static double ToDouble(BigInteger value, int bits)
    {
        (double mantissa, int exponent) = ToScaled(value, bits);
        return Math.ScaleB(mantissa, exponent);
    }

    internal static (double Mantissa, int Exponent) ToScaled(BigInteger value, int bits)
    {
        if (value.IsZero)
            return (0.0, 0);

        BigInteger absolute = BigInteger.Abs(value);
        int length = (int)absolute.GetBitLength();
        int shift = Math.Max(0, length - 53);
        BigInteger leading = absolute >> shift;
        if (shift > 0)
        {
            BigInteger remainder = absolute - (leading << shift);
            BigInteger half = BigInteger.One << (shift - 1);
            if (remainder > half || (remainder == half && !leading.IsEven))
                leading++;
        }
        double mantissa = Math.ScaleB((double)leading, shift - length);
        return mantissa == 1.0 ? (value.Sign * 0.5, length - bits + 1) : (value.Sign * mantissa, length - bits);
    }

    private static string Encode(BigInteger value, int bits) =>
        string.Create(CultureInfo.InvariantCulture, $"{value:X}@{bits}");

    private static bool TryDecode(string? text, int decimalBits, out BigInteger value, out int bits)
    {
        value = default;
        bits = 0;
        if (string.IsNullOrEmpty(text) || text.Length > (MaxZoomExponent + GuardBits + 2048) / 4)
            return false;

        int delimiter = text.IndexOf('@');
        if (delimiter >= 0)
        {
            return delimiter > 0 &&
                   int.TryParse(text.AsSpan(delimiter + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out bits) &&
                   bits is >= -MaxZoomExponent and <= MaxZoomExponent + GuardBits &&
                   BigInteger.TryParse(text.AsSpan(0, delimiter), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        }

        int exponentMarker = text.AsSpan().IndexOfAny('e', 'E');
        int decimalExponent = 0;
        if (exponentMarker >= 0 &&
            !int.TryParse(text.AsSpan(exponentMarker + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out decimalExponent))
            return false;

        string significand = exponentMarker < 0 ? text : text[..exponentMarker];
        int point = significand.IndexOf('.');
        if (point >= 0)
        {
            if (decimalExponent < -MaxZoomExponent)
                return false;
            decimalExponent -= significand.Length - point - 1;
            significand = significand.Remove(point, 1);
        }

        if (decimalExponent is < -MaxZoomExponent or > MaxZoomExponent ||
            !BigInteger.TryParse(significand, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
            return false;

        bits = decimalBits;
        if (decimalExponent >= 0)
            value = (value * BigInteger.Pow(10, decimalExponent)) << bits;
        else
            value = (value << bits) / BigInteger.Pow(10, -decimalExponent);
        return true;
    }
}
