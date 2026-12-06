// Signature-only substitutes: native libraries/hardware are not exercised by the SDK-free checks.
// GLFW signatures/layout follow OpenTK 4.9.4; SDL's generic loader follows Veldrid.SDL2 4.9.0.
namespace OpenTK.Windowing.GraphicsLibraryFramework
{
    public unsafe struct GamepadState { public fixed byte Buttons[15]; public fixed float Axes[6]; }
    public static class GLFW
    {
        public static bool JoystickIsGamepad(int id) => false;
        public static bool GetGamepadState(int id, out GamepadState state) { state = default; return false; }
        public static string GetGamepadName(int id) => "";
    }
}
namespace Veldrid.Sdl2
{
    public static class Sdl2Native { public static T LoadFunction<T>(string name) => default!; }
}
