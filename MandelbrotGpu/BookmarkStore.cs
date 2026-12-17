using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MandelbrotGpu;

public sealed record ViewBookmark(
    int Version,
    string Name,
    DateTime SavedUtc,
    FractalKind FractalKind,
    double CenterX,
    double CenterY,
    double Zoom,
    int MaxIterations,
    bool AutoIterationsEnabled,
    float HeightScale,
    double JuliaConstantX,
    double JuliaConstantY,
    int PaletteIndex,
    PrecisionMode PrecisionMode,
    float CameraAzimuth,
    float CameraElevation,
    float CameraDistance,
    float CameraTargetX,
    float CameraTargetY,
    float CameraTargetZ,
    bool IsTopDownMode,
    float? OrbitTargetX = null,
    float? OrbitTargetY = null,
    float? OrbitTargetZ = null,
    VisualSettings? VisualSettings = null,
    string? CenterXExact = null,
    string? CenterYExact = null,
    string? ZoomExact = null);

public static class BookmarkStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static List<ViewBookmark> LoadAll(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return [];

        try
        {
            string json = File.ReadAllText(filePath);
            if (string.IsNullOrWhiteSpace(json))
                return [];

            return JsonSerializer.Deserialize<List<ViewBookmark>>(json, SerializerOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public static int Save(string filePath, ViewBookmark bookmark)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(bookmark);

        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        List<ViewBookmark> existing = LoadAll(filePath);
        existing.Add(bookmark);

        string json = JsonSerializer.Serialize(existing, SerializerOptions);
        string tempPath = $"{filePath}.tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, filePath, overwrite: true);
        return existing.Count;
    }

    public static string Serialize(ViewBookmark bookmark)
    {
        ArgumentNullException.ThrowIfNull(bookmark);
        return JsonSerializer.Serialize(bookmark, SerializerOptions);
    }

    public static bool TryDeserialize(string json, out ViewBookmark? bookmark)
    {
        bookmark = null;
        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            bookmark = JsonSerializer.Deserialize<ViewBookmark>(json, SerializerOptions);
            return bookmark != null;
        }
        catch
        {
            return false;
        }
    }
}
