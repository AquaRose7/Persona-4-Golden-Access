using System.Runtime.InteropServices;

namespace p4g64.accessibility.Input;

/// <summary>
/// THE MOD READS ITS KEYS BY PLACE (Haru 2026-12-29, "same as p5"; P5R's rule since 2026-12-10). Every mod key is written as a US
/// keyboard's virtual key; <see cref="Down"/> reads the key at THAT PLACE on the player's own keyboard (<see cref="KeyLayout.Vk"/>: on a
/// French keyboard the mod's comma is the key printed ";"), so the key the mod names (KeyLayout.Name) and the key it reads always match.
/// A named key (F2, Shift, the arrows …) is itself on every layout. The layout is refreshed here at most four times a second.
/// </summary>
internal static class Keys
{
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);

    /// <summary>Is the key at the place of US virtual key <paramref name="usVk"/> held now?</summary>
    internal static bool Down(int usVk)
    {
        KeyLayout.RefreshSometimes();
        return (GetAsyncKeyState(KeyLayout.Vk(usVk)) & 0x8000) != 0;
    }
}
