using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MandelbrotGpu;

/// <summary>
/// Exports rendered OpenGL color framebuffers to top-down PNG files with companion JSON view metadata.
/// </summary>
public static class ScreenshotExporter
{
    public static void SaveBgraFramebufferAsPng(
        ReadOnlySpan<byte> bottomUpBgra,
        int width,
        int height,
        string pngPath)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentException.ThrowIfNullOrWhiteSpace(pngPath);

        int stride = width * 4;
        int requiredBytes = stride * height;
        if (bottomUpBgra.Length < requiredBytes)
        {
            throw new ArgumentException(
                $"Expected at least {requiredBytes} bytes for a {width}x{height} BGRA image, got {bottomUpBgra.Length}.",
                nameof(bottomUpBgra));
        }

        byte[] topDown = new byte[requiredBytes];
        for (int y = 0; y < height; y++)
        {
            bottomUpBgra
                .Slice((height - 1 - y) * stride, stride)
                .CopyTo(topDown.AsSpan(y * stride, stride));
        }

        BitmapSource bitmap = BitmapSource.Create(
            width,
            height,
            96,
            96,
            PixelFormats.Bgr32,
            null,
            topDown,
            stride);
        bitmap.Freeze();

        string? directory = Path.GetDirectoryName(pngPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        string tempPath = $"{pngPath}.tmp";
        using (FileStream stream = File.Create(tempPath))
        {
            encoder.Save(stream);
        }
        File.Move(tempPath, pngPath, overwrite: true);
    }

    public static (string PngPath, string MetadataPath) SaveCaptureWithMetadata(
        ReadOnlySpan<byte> bottomUpBgra,
        int width,
        int height,
        ViewBookmark metadata,
        string outputDirectory,
        string? fileSuffix = null)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);

        Directory.CreateDirectory(outputDirectory);
        string safeFractal = SanitizeFileNameSegment(metadata.FractalKind.ToString().ToLowerInvariant());
        string suffixSegment = string.IsNullOrWhiteSpace(fileSuffix) ? string.Empty : $"-{SanitizeFileNameSegment(fileSuffix)}";
        string baseName = $"fractal-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{safeFractal}{suffixSegment}";

        string pngPath = Path.Combine(outputDirectory, $"{baseName}.png");
        string metadataPath = Path.Combine(outputDirectory, $"{baseName}.json");

        SaveBgraFramebufferAsPng(bottomUpBgra, width, height, pngPath);
        File.WriteAllText(metadataPath, BookmarkStore.Serialize(metadata));

        return (pngPath, metadataPath);
    }

    private static string SanitizeFileNameSegment(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (char.IsLetterOrDigit(c) || c == '-' || c == '_')
                sb.Append(c);
        }
        return sb.Length > 0 ? sb.ToString() : "fractal";
    }
}
