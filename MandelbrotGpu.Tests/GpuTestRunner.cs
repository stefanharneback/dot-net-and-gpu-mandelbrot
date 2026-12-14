using System.Runtime.ExceptionServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Silk.NET.Maths;
using Silk.NET.OpenGL;
using Silk.NET.Windowing;

namespace MandelbrotGpu.Tests;

internal static class GpuTestRunner
{
    public sealed record GpuContextInfo(string Vendor, string Renderer, string Version);

    public static void Run(Action<GL, IWindow, GpuContextInfo> action, int samples = 0, int width = 64, int height = 64)
    {
        if (string.Equals(Environment.GetEnvironmentVariable("MANDELBROTGPU_SKIP_GPU_TESTS"), "1", StringComparison.Ordinal))
            Assert.Inconclusive("Skipped GPU test because MANDELBROTGPU_SKIP_GPU_TESTS=1.");

        Exception? capturedException = null;

        var thread = new Thread(() =>
        {
            IWindow? window = null;
            GL? gl = null;

            try
            {
                var options = WindowOptions.Default;
                options.Size = new Vector2D<int>(width, height);
                options.Title = "MandelbrotGpu Hardware Test Host";
                options.IsVisible = false;
                options.ShouldSwapAutomatically = false;
                options.VSync = false;
                options.PreferredDepthBufferBits = 24;
                if (samples > 0)
                    options.Samples = samples;
                options.API = new GraphicsAPI(
                    ContextAPI.OpenGL,
                    ContextProfile.Core,
                    ContextFlags.ForwardCompatible,
                    new APIVersion(4, 3));

                window = Window.Create(options);
                window.Load += () =>
                {
                    try
                    {
                        gl = window.CreateOpenGL();
                        string vendor = gl.GetStringS(StringName.Vendor) ?? "Unavailable";
                        string renderer = gl.GetStringS(StringName.Renderer) ?? "Unavailable";
                        string version = gl.GetStringS(StringName.Version) ?? "Unavailable";

                        gl.GetInteger(GetPName.MajorVersion, out int major);
                        gl.GetInteger(GetPName.MinorVersion, out int minor);
                        if (major < 4 || (major == 4 && minor < 3))
                            Assert.Inconclusive($"Skipped GPU test: OpenGL 4.3+ required, detected {version} ({vendor} / {renderer}).");

                        action(gl, window, new GpuContextInfo(vendor, renderer, version));
                    }
                    catch (Exception ex)
                    {
                        capturedException = ex;
                    }
                    finally
                    {
                        window.Close();
                    }
                };

                window.Run();
            }
            catch (Exception ex)
            {
                capturedException ??= ex;
            }
            finally
            {
                gl?.Dispose();
                window?.Dispose();
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (capturedException == null)
            return;

        if (capturedException is AssertInconclusiveException)
            ExceptionDispatchInfo.Capture(capturedException).Throw();

        if (IsMissingOpenGlRuntime(capturedException))
            Assert.Inconclusive($"Skipped GPU test: OpenGL 4.3 hardware context unavailable ({capturedException.Message}).");

        ExceptionDispatchInfo.Capture(capturedException).Throw();
    }

    public static unsafe float[] ReadHeightTexture(GL gl, uint textureHandle, int width, int height)
    {
        float[] pixels = new float[width * height];
        gl.BindTexture(TextureTarget.Texture2D, textureHandle);
        fixed (float* ptr = pixels)
        {
            gl.GetTexImage(TextureTarget.Texture2D, 0, PixelFormat.Red, PixelType.Float, ptr);
        }
        gl.BindTexture(TextureTarget.Texture2D, 0);
        return pixels;
    }

    public static unsafe (uint MinBits, uint MaxBits) ReadMinMax(GL gl, uint ssboHandle)
    {
        uint[] bounds = new uint[2];
        gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, ssboHandle);
        fixed (uint* ptr = bounds)
        {
            gl.GetBufferSubData(BufferTargetARB.ShaderStorageBuffer, 0, 2 * sizeof(uint), ptr);
        }
        gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, 0);
        return (bounds[0], bounds[1]);
    }

    private static bool IsMissingOpenGlRuntime(Exception ex)
    {
        string text = ex.ToString();
        return text.Contains("GLFW", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("WGL", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("OpenGL", StringComparison.OrdinalIgnoreCase) &&
               (text.Contains("context", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("create", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("unavailable", StringComparison.OrdinalIgnoreCase));
    }
}
