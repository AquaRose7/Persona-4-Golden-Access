using p4g64.accessibility.Native;
using static p4g64.accessibility.Utils;

namespace p4g64.accessibility.Components.Describe;

/// <summary>One look file (Native/LookTexts) from the mod folder, reloaded when it changes (checked at most every 2 s).</summary>
internal sealed class LookFile
{
    private readonly string _name;
    private readonly object _gate = new();
    private LookTexts? _texts;
    private DateTime _fileTime;
    private long _nextCheck;

    internal LookFile(string name) { _name = name; }

    internal LookTexts Texts
    {
        get
        {
            lock (_gate)
            {
                long now = Environment.TickCount64;
                if (_texts != null && now < _nextCheck) return _texts;
                _nextCheck = now + 2000;
                string path = DataPath(_name);
                try
                {
                    var t = System.IO.File.Exists(path) ? System.IO.File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
                    if (_texts == null || t != _fileTime)
                    {
                        _fileTime = t;
                        _texts = LookTexts.Parse(t == DateTime.MinValue ? "" : System.IO.File.ReadAllText(path));
                        Log($"[Looks] {_name} {(t == DateTime.MinValue ? "not found at " + path : "loaded")}");
                    }
                }
                catch (Exception e) { Log($"[Looks] {_name} load failed: {e.GetType().Name}: {e.Message}"); _texts ??= LookTexts.Parse(""); }
                return _texts!;
            }
        }
    }
}
