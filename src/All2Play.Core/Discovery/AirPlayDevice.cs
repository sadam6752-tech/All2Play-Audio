using System.Net;

namespace All2PlayAudio.Discovery;

/// <summary>An AirPlay audio receiver (<c>_raop._tcp</c>) seen on the network.</summary>
public sealed class AirPlayDevice
{
    public required string Instance { get; init; }
    public string? Host { get; set; }
    public int Port { get; set; }
    public IPAddress? Address { get; set; }
    public Dictionary<string, string> Txt { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public double LastSeen { get; set; }

    /// <summary>The name after the <c>MAC@</c> prefix.</summary>
    public string Name
    {
        get
        {
            int at = Instance.IndexOf('@');
            return at >= 0 ? Instance[(at + 1)..] : Instance;
        }
    }

    public bool IsResolved => Port > 0 && Address != null;

    private string[] List(string key) => Txt.TryGetValue(key, out var v) ? v.Split(',', StringSplitOptions.TrimEntries) : [];

    /// <summary>The device accepts the RSA wrapped AES key (et contains 1).</summary>
    public bool SupportsRsa => List("et").Contains("1");

    /// <summary>The device accepts unencrypted audio (et contains 0, or nothing advertised).</summary>
    public bool SupportsClear => !Txt.ContainsKey("et") || List("et").Contains("0");

    public bool NeedsPassword => Txt.TryGetValue("pw", out var pw) && pw.Equals("true", StringComparison.OrdinalIgnoreCase);

    public string Model => Txt.TryGetValue("am", out var am) ? am : "";

    public override string ToString() => $"{Name} ({Address}:{Port}, et={(Txt.TryGetValue("et", out var et) ? et : "-")}, am={Model})";
}
