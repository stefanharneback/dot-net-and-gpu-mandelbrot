using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    string? ZoomExact = null)
{
    /// <summary>
    /// Version 2 stores camera and light in the corrected world, where the real axis points right on screen.
    /// </summary>
    public const int CurrentVersion = 2;
}

public static class BookmarkStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// Returns the bookmarks that can be read. Unreadable entries are skipped here and kept by <see cref="Save"/>.
    /// </summary>
    public static List<ViewBookmark> LoadAll(string filePath)
    {
        try
        {
            return ReadBookmarks(ReadEntries(filePath));
        }
        catch
        {
            return [];
        }
    }

    /// <summary>
    /// Adds a bookmark without changing the entries that are already in the file.
    /// Throws when the file is not a JSON array, so that its contents are never overwritten.
    /// </summary>
    public static int Save(string filePath, ViewBookmark bookmark)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(bookmark);

        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        JsonArray entries;
        try
        {
            entries = ReadEntries(filePath);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(filePath)} is not valid and was left unchanged. Correct or move the file and save again.", ex);
        }

        entries.Add(JsonSerializer.SerializeToNode(bookmark, SerializerOptions));
        string tempPath = $"{filePath}.tmp";
        File.WriteAllText(tempPath, entries.ToJsonString(SerializerOptions));
        File.Move(tempPath, filePath, overwrite: true);
        return ReadBookmarks(entries).Count;
    }

    private static JsonArray ReadEntries(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return [];

        string json = File.ReadAllText(filePath);
        if (string.IsNullOrWhiteSpace(json))
            return [];

        return JsonNode.Parse(json) switch
        {
            null => [],
            JsonArray entries => entries,
            _ => throw new JsonException("Expected an array of bookmarks.")
        };
    }

    private static List<ViewBookmark> ReadBookmarks(JsonArray entries)
    {
        var bookmarks = new List<ViewBookmark>(entries.Count);
        foreach (JsonNode? entry in entries)
        {
            if (entry != null && TryDeserialize(entry.ToJsonString(), out ViewBookmark? bookmark))
                bookmarks.Add(bookmark!);
        }
        return bookmarks;
    }

    // Earlier versions were saved while the terrain was drawn mirrored, with the real axis pointing left.
    // Mirroring their camera and light shows the same scene, the right way round.
    private static ViewBookmark UpgradeMirroredView(ViewBookmark bookmark)
    {
        if (bookmark.Version >= ViewBookmark.CurrentVersion)
            return bookmark;

        VisualSettings visual = bookmark.VisualSettings ?? VisualSettings.Default;
        return bookmark with
        {
            Version = ViewBookmark.CurrentVersion,
            CameraAzimuth = MirrorAzimuth(bookmark.CameraAzimuth),
            CameraTargetX = -bookmark.CameraTargetX,
            OrbitTargetX = -bookmark.OrbitTargetX,
            VisualSettings = visual with { LightAzimuthDegrees = MirrorAzimuth(visual.LightAzimuthDegrees) }
        };
    }

    private static float MirrorAzimuth(float degrees)
    {
        if (!float.IsFinite(degrees))
            return degrees;

        float mirrored = (180f - degrees) % 360f;
        if (mirrored > 180f)
            mirrored -= 360f;
        else if (mirrored <= -180f)
            mirrored += 360f;
        return mirrored;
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
            if (bookmark != null)
                bookmark = UpgradeMirroredView(bookmark);
            return bookmark != null;
        }
        catch
        {
            return false;
        }
    }
}
