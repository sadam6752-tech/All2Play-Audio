using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using All2PlayAudio.Raop;

namespace All2PlayAudio.Discovery;

/// <summary>
/// Finds AirPlay receivers with mDNS. Queries go out on every IPv4 interface from an ephemeral port (responders then
/// answer by unicast, so the Windows mDNS service on port 5353 is not in the way); announcements on 5353 are read too
/// where the port can be shared.
/// </summary>
public sealed class MdnsBrowser : IDisposable
{
    private const string Service = "_raop._tcp.local";
    private static readonly IPEndPoint Group = new(IPAddress.Parse("224.0.0.251"), 5353);
    private const double ExpireSeconds = 75;

    private readonly ConcurrentDictionary<string, AirPlayDevice> devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, List<IPAddress>> hosts = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>One socket per local IPv4 address (queries go out there, unicast answers come back there).</summary>
    private readonly Dictionary<IPAddress, UdpClient> perInterface = [];
    private readonly object socketSync = new();
    private UdpClient? shared;
    private readonly CancellationTokenSource cts = new();
    private System.Threading.Timer? timer;
    private int tick;

    public event Action? Changed;

    public IReadOnlyList<AirPlayDevice> Devices =>
        devices.Values.Where(d => d.IsResolved).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public void Start()
    {
        try
        {
            var s = new UdpClient(AddressFamily.InterNetwork);
            s.Client.ExclusiveAddressUse = false;
            s.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            s.Client.Bind(new IPEndPoint(IPAddress.Any, 5353));
            shared = s;
            _ = ReceiveLoop(s);
        }
        catch (Exception e)
        {
            Log.Info($"mDNS: порт 5353 занят, только запросы ({e.Message})");
        }
        SyncInterfaces();
        // quick at first, then every 15 s
        timer = new System.Threading.Timer(_ => OnTimer(), null, 0, 1000);
    }

    /// <summary>
    /// Opens sockets for new local addresses and closes those of addresses that are gone, so a laptop that changes
    /// its network (another Wi-Fi, a cable plugged in) keeps finding devices. True when something changed.
    /// </summary>
    private bool SyncInterfaces()
    {
        var now = LocalAddresses().Distinct().ToHashSet();
        bool changed = false;
        lock (socketSync)
        {
            foreach (var gone in perInterface.Keys.Where(a => !now.Contains(a)).ToList())
            {
                perInterface[gone].Dispose();
                perInterface.Remove(gone);
                try
                {
                    shared?.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.DropMembership,
                        new MulticastOption(Group.Address, gone));
                }
                catch
                {
                    // the interface is gone already
                }
                Log.Info($"mDNS: интерфейс {gone} больше не активен");
                changed = true;
            }
            foreach (var local in now.Where(a => !perInterface.ContainsKey(a)))
            {
                try
                {
                    var s = new UdpClient(new IPEndPoint(local, 0));
                    s.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
                    s.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                    perInterface[local] = s;
                    _ = ReceiveLoop(s);
                    Log.Info($"mDNS: интерфейс {local}");
                    changed = true;
                }
                catch (Exception e)
                {
                    Log.Warn($"mDNS: {local}: {e.Message}");
                }
                try
                {
                    shared?.JoinMulticastGroup(Group.Address, local);
                }
                catch
                {
                    // interface without multicast, or joined already
                }
            }
        }
        return changed;
    }

    /// <summary>Asks again now (when the menu opens).</summary>
    public void Refresh() => SendQuery(DnsMessage.Query((Service, DnsType.Ptr)));

    private void OnTimer()
    {
        int t = tick++;
        if (t > 0 && t % 10 == 0 && SyncInterfaces())
        {
            // another network: ask quickly again, as after the start
            subnetsTime = -1000;
            tick = 1;
            t = 0;
        }
        if (t is 0 or 1 or 3 or 7 || t % 15 == 0)
        {
            Refresh();
        }
        ResolveMissing();
        Expire();
    }

    /// <summary>The address is in a subnet of this computer (devices elsewhere can be seen but not reached).</summary>
    public static bool InLocalSubnet(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return b.Length == 4 && LocalSubnets().Any(s =>
            Enumerable.Range(0, 4).All(i => (b[i] & s.Mask[i]) == (s.Address[i] & s.Mask[i])));
    }

    private static IEnumerable<IPAddress> LocalAddresses()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback
                || !ni.SupportsMulticast)
            {
                continue;
            }
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address)
                    && !ua.Address.ToString().StartsWith("169.254."))
                {
                    yield return ua.Address;
                }
            }
        }
    }

    private void SendQuery(byte[] query)
    {
        UdpClient[] targets;
        lock (socketSync)
        {
            targets = [.. perInterface.Values];
        }
        foreach (var s in targets)
        {
            try
            {
                s.Send(query, query.Length, Group);
            }
            catch (Exception e)
            {
                Log.Debug($"mDNS send: {e.Message}");
            }
        }
    }

    private async Task ReceiveLoop(UdpClient s)
    {
        while (!cts.IsCancellationRequested)
        {
            try
            {
                var r = await s.ReceiveAsync(cts.Token).ConfigureAwait(false);
                Handle(DnsMessage.Parse(r.Buffer));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                // ICMP port unreachable and the like
            }
            catch (Exception e)
            {
                Log.Debug($"mDNS: {e.Message}");
            }
        }
    }

    private readonly object handleSync = new();

    /// <summary>One answer at a time: answers arrive on several interfaces at once and would otherwise race.</summary>
    private void Handle(List<DnsRecord> records)
    {
        lock (handleSync)
        {
            HandleLocked(records);
        }
    }

    private void HandleLocked(List<DnsRecord> records)
    {
        bool changed = false;
        double now = NtpClock.Seconds;
        foreach (var r in records.Where(r => r.Type == DnsType.A && r.Address != null))
        {
            var list = hosts.GetOrAdd(r.Name, _ => []);
            lock (list)
            {
                if (!list.Contains(r.Address!))
                {
                    list.Add(r.Address!);
                }
            }
        }
        foreach (var r in records)
        {
            if (r.Type == DnsType.Ptr && r.Name.Equals(Service, StringComparison.OrdinalIgnoreCase) && r.Target != null)
            {
                if (r.Ttl == 0)
                {
                    changed |= devices.TryRemove(r.Target, out _);
                    continue;
                }
                var d = devices.GetOrAdd(r.Target, k => new AirPlayDevice { Instance = InstanceName(k) });
                d.LastSeen = now;
            }
        }
        foreach (var r in records)
        {
            if (!devices.TryGetValue(r.Name, out var d))
            {
                continue;
            }
            bool wasResolved = d.IsResolved;
            d.LastSeen = now;
            if (r.Type == DnsType.Srv)
            {
                d.Port = r.Port;
                d.Host = r.Target;
            }
            else if (r.Type == DnsType.Txt)
            {
                var txt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var t in r.Texts)
                {
                    int i = t.IndexOf('=');
                    if (i > 0)
                    {
                        txt[t[..i]] = t[(i + 1)..];
                    }
                }
                d.Txt = txt;
            }
            changed |= wasResolved != d.IsResolved;
        }
        foreach (var d in devices.Values)
        {
            if (d.Host != null && hosts.TryGetValue(d.Host, out var list) && BestAddress(list) is { } ip && !ip.Equals(d.Address))
            {
                bool first = d.Address == null;
                d.Address = ip;
                changed = true;
                if (first && d.IsResolved)
                {
                    Log.Info($"Найдено устройство: {d}");
                }
            }
        }
        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>Of several addresses of a host the one in a subnet of this computer (not a docker bridge or VPN).</summary>
    private static IPAddress? BestAddress(List<IPAddress> list)
    {
        IPAddress[] all;
        lock (list)
        {
            all = [.. list];
        }
        if (all.Length <= 1)
        {
            return all.FirstOrDefault();
        }
        foreach (var (local, mask) in LocalSubnets())
        {
            foreach (var a in all)
            {
                var b = a.GetAddressBytes();
                if (Enumerable.Range(0, 4).All(i => (b[i] & mask[i]) == (local[i] & mask[i])) && !IPAddress.IsLoopback(a))
                {
                    return a;
                }
            }
        }
        return all.FirstOrDefault();
    }

    private static (byte[] Address, byte[] Mask)[] subnets = [];
    private static double subnetsTime = -1000;

    /// <summary>IPv4 subnets of this computer, read at most every 30 s (reading the adapters is slow).</summary>
    private static (byte[] Address, byte[] Mask)[] LocalSubnets()
    {
        double now = NtpClock.Seconds;
        if (now - subnetsTime > 30)
        {
            subnets = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(u => (u.Address.GetAddressBytes(), u.IPv4Mask.GetAddressBytes()))
                .ToArray();
            subnetsTime = now;
        }
        return subnets;
    }

    private static string InstanceName(string fullName)
    {
        int i = fullName.IndexOf("." + Service, StringComparison.OrdinalIgnoreCase);
        return i > 0 ? fullName[..i] : fullName;
    }

    private void ResolveMissing()
    {
        var questions = new List<(string, DnsType)>();
        foreach (var (full, d) in devices)
        {
            if (d.Port == 0 || d.Txt.Count == 0)
            {
                questions.Add((full, DnsType.Srv));
                questions.Add((full, DnsType.Txt));
            }
            else if (d.Address == null && d.Host != null)
            {
                questions.Add((d.Host, DnsType.A));
            }
        }
        if (questions.Count > 0)
        {
            SendQuery(DnsMessage.Query([.. questions]));
        }
    }

    private void Expire()
    {
        double now = NtpClock.Seconds;
        bool changed = false;
        foreach (var (k, d) in devices)
        {
            if (now - d.LastSeen > ExpireSeconds && devices.TryRemove(k, out _))
            {
                Log.Info($"Устройство пропало: {d.Name}");
                changed = true;
            }
        }
        if (changed)
        {
            Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        cts.Cancel();
        timer?.Dispose();
        lock (socketSync)
        {
            foreach (var s in perInterface.Values)
            {
                s.Dispose();
            }
            perInterface.Clear();
        }
        shared?.Dispose();
    }
}

