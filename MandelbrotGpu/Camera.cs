using System.Numerics;

namespace MandelbrotGpu;

/// <summary>
/// Orbital camera that allows rotation around a target, zooming, and panning.
/// Uses spherical coordinates for intuitive mouse-drag orbiting.
/// </summary>
public class Camera
{
    // Spherical coordinates
    private float _azimuth = -90f;    // Horizontal angle (degrees)
    private float _elevation = 45f;   // Vertical angle (degrees)
    private float _distance = 3.5f;   // Distance from target

    // Saved 3D orbital angles/distance plus independent 3D/2D camera targets
    private float _savedAzimuth = -90f;
    private float _savedElevation = 45f;
    private float _savedDistance = 3.5f;
    private Vector3 _orbitTarget = Vector3.Zero;
    private Vector3 _topDownTarget = Vector3.Zero;

    // Active target point the camera looks at (tracks 2D pan and 3D orbit independently)
    public Vector3 Target
    {
        get => IsTopDownMode ? _topDownTarget : _orbitTarget;
        set
        {
            if (IsTopDownMode)
                _topDownTarget = value;
            else
                _orbitTarget = value;
        }
    }

    public Vector3 OrbitTarget => _orbitTarget;

    public Vector3 TopDownTarget => _topDownTarget;

    public float Azimuth => _azimuth;

    public float Elevation => _elevation;

    public float Distance => _distance;

    public bool IsTopDownMode { get; private set; }

    // Camera constraints
    private const float MinElevation = 5f;
    private const float MaxElevation = 89f;
    private const float MinDistance = 0.3f;
    private const float MaxDistance = 20f;

    // Sensitivity
    public float RotationSensitivity { get; set; } = 0.3f;
    public float ZoomSensitivity { get; set; } = 0.15f;
    public float PanSensitivity { get; set; } = 0.005f;

    public Vector3 Position
    {
        get
        {
            if (IsTopDownMode)
                return new Vector3(_topDownTarget.X, 5f, _topDownTarget.Z);

            float azRad = MathF.PI / 180f * _azimuth;
            float elRad = MathF.PI / 180f * _elevation;

            float x = _distance * MathF.Cos(elRad) * MathF.Cos(azRad);
            float z = _distance * MathF.Cos(elRad) * MathF.Sin(azRad);
            float y = _distance * MathF.Sin(elRad);

            return _orbitTarget + new Vector3(x, y, z);
        }
    }

    public Vector3 Up => IsTopDownMode ? Vector3.UnitZ : Vector3.UnitY;

    public void ToggleTopDownMode() => SetTopDownMode(!IsTopDownMode);

    public void SetTopDownMode(bool enabled)
    {
        if (enabled == IsTopDownMode)
            return;

        if (enabled)
        {
            _savedAzimuth = _azimuth;
            _savedElevation = _elevation;
            _savedDistance = _distance;
            IsTopDownMode = true;
        }
        else
        {
            IsTopDownMode = false;
            _azimuth = _savedAzimuth;
            _elevation = _savedElevation;
            _distance = _savedDistance;
        }
    }

    public void RestoreState(
        float azimuth,
        float elevation,
        float distance,
        Vector3 target,
        bool topDownMode,
        Vector3? orbitTarget = null)
    {
        _azimuth = azimuth;
        _elevation = Math.Clamp(elevation, MinElevation, MaxElevation);
        _distance = Math.Clamp(distance, MinDistance, MaxDistance);
        _savedAzimuth = _azimuth;
        _savedElevation = _elevation;
        _savedDistance = _distance;
        IsTopDownMode = topDownMode;

        if (topDownMode)
        {
            _topDownTarget = target;
            _orbitTarget = orbitTarget ?? Vector3.Zero;
        }
        else
        {
            _orbitTarget = orbitTarget ?? target;
            _topDownTarget = Vector3.Zero;
        }
    }

    /// <summary>
    /// Rotate the camera around the target (ignored while 2D Top-Down mode is active).
    /// </summary>
    public void Orbit(float deltaX, float deltaY)
    {
        if (IsTopDownMode)
            return;

        _azimuth += deltaX * RotationSensitivity;
        _elevation += deltaY * RotationSensitivity;
        _elevation = Math.Clamp(_elevation, MinElevation, MaxElevation);
    }

    /// <summary>
    /// Zoom in/out.
    /// </summary>
    public void Zoom(float delta)
    {
        if (IsTopDownMode)
            return;

        _distance *= 1f - delta * ZoomSensitivity;
        _distance = Math.Clamp(_distance, MinDistance, MaxDistance);
    }

    /// <summary>
    /// Pan the camera target.
    /// </summary>
    public void Pan(float deltaX, float deltaY)
    {
        // Calculate right and up vectors relative to view
        Vector3 forward = Vector3.Normalize(Target - Position);
        Vector3 right = Vector3.Normalize(Vector3.Cross(forward, Up));
        Vector3 up = Vector3.Cross(right, forward);

        Target += right * (-deltaX * PanSensitivity * _distance) + up * (deltaY * PanSensitivity * _distance);
    }

    /// <summary>
    /// Build a view matrix (look-at).
    /// </summary>
    public Matrix4x4 GetViewMatrix()
    {
        return Matrix4x4.CreateLookAt(Position, Target, Up);
    }

    /// <summary>
    /// Build a perspective or orthographic projection matrix matching the current camera mode.
    /// </summary>
    public Matrix4x4 GetActiveProjectionMatrix(float aspectRatio)
    {
        if (IsTopDownMode)
        {
            float safeAspect = aspectRatio > 0.01f ? aspectRatio : 1f;
            const float orthoSpan = 2.1f;
            float orthoWidth = safeAspect >= 1f ? orthoSpan * safeAspect : orthoSpan;
            float orthoHeight = safeAspect >= 1f ? orthoSpan : orthoSpan / safeAspect;
            return Matrix4x4.CreateOrthographic(orthoWidth, orthoHeight, 0.1f, 20f);
        }

        return GetProjectionMatrix(aspectRatio);
    }

    /// <summary>
    /// Build a perspective projection matrix.
    /// </summary>
    public static Matrix4x4 GetProjectionMatrix(float aspectRatio, float fovDegrees = 60f, float near = 0.01f, float far = 100f)
    {
        float fovRad = MathF.PI / 180f * fovDegrees;
        return Matrix4x4.CreatePerspectiveFieldOfView(fovRad, aspectRatio, near, far);
    }
}
