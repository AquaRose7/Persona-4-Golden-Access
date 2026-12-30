namespace p4g64.accessibility.Native;

/// <summary>A unit registry node's flags (u32 at <see cref="Offset"/>): bit 0x2 = SHOWN. The area's start-up script sets it on
/// the objects shown today (FieldObjects); an event clears it on a person it takes away — the missing dog after "The dog ran
/// away..." (2026-12-23, 0x10000002 → 0x10000000; every other person kept 0x10000002). PURE.</summary>
internal static class UnitFlags
{
    internal const int Offset = 0x28;
    internal const uint ShownBit = 0x2;

    internal static bool Shown(uint flags) => (flags & ShownBit) != 0;
}
