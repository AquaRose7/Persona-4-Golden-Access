namespace p4g64.accessibility.Components;

/// <summary>The key of the release's sounds.pak (SoundPack, database/tools/release/sound_pack.py reads it from here). PRIVATE: the public
/// copy (public_tree.py) holds zeros — a pack built with it is not the release's (Haru 2026-12-30: Saul's sounds "like p5").</summary>
internal static class SoundPackKey
{
    internal static readonly byte[] Bytes = System.Convert.FromHexString("0000000000000000000000000000000000000000000000000000000000000000");
}
