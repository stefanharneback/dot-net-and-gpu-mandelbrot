using System.Runtime.InteropServices;
using Silk.NET.Input;

namespace MandelbrotGpu;

/// <summary>
/// Finds the zoom keys by what the active keyboard layout prints on them. GLFW names keys by their position on a US
/// keyboard, so on a Swedish keyboard '+' arrives as <see cref="Key.Minus"/> and '-' as <see cref="Key.Slash"/>.
/// </summary>
internal static class KeyboardLayout
{
    private const int VkAdd = 0x6B;
    private const int VkSubtract = 0x6D;
    private const int VkOemPlus = 0xBB;
    private const int VkOemMinus = 0xBD;
    private const uint MapScanCodeToVirtualKey = 3;

    /// <summary>
    /// Returns 1 for a key that zooms in, -1 for one that zooms out and 0 for any other key.
    /// Tests pass <paramref name="virtualKeyFromScanCode"/> to emulate a layout.
    /// </summary>
    internal static int ZoomDirection(Key key, int scanCode, Func<int, int>? virtualKeyFromScanCode = null)
    {
        if (key == Key.KeypadAdd)
            return 1;
        if (key == Key.KeypadSubtract)
            return -1;

        // GLFW sets 0x100 on extended keys. The '+' and '-' keys are never extended.
        int virtualKey = scanCode is > 0 and < 0x100 ? (virtualKeyFromScanCode ?? VirtualKeyFromScanCode)(scanCode) : 0;
        if (virtualKey != 0)
        {
            return virtualKey switch
            {
                VkOemPlus or VkAdd => 1,
                VkOemMinus or VkSubtract => -1,
                _ => 0
            };
        }

        return key switch
        {
            Key.Equal => 1,
            Key.Minus => -1,
            _ => 0
        };
    }

    private static int VirtualKeyFromScanCode(int scanCode) =>
        OperatingSystem.IsWindows() ? (int)MapVirtualKeyW((uint)scanCode, MapScanCodeToVirtualKey) : 0;

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint code, uint mapType);
}
