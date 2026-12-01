using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using All2PlayAudio.Discovery;

namespace All2PlayAudio.Raop;

public sealed class PasswordRequiredException(string device) : Exception(L.PasswordRequired(device));

/// <summary>The device turned AirPlay 1 down (ANNOUNCE 403): try AirPlay 2.</summary>
public sealed class AirPlay1RejectedException(string message) : IOException(message);

/// <summary>
/// One stream to one receiver. AirPlay 1 (RAOP): RTSP with ANNOUNCE, AES/RSA. AirPlay 2 (realtime audio, NTP timing):
/// transient pairing (SRP), encrypted RTSP, SETUP with binary plists, ChaCha20-Poly1305 audio. Both send ALAC frames
/// over RTP/UDP, sync packets on the control port, answer timing requests and resend lost packets.
/// </summary>
public sealed class RaopSession : IDisposable
{
    /// <summary>iTunes convention: the receiver adds 77175 frames itself, which makes 2 s in all.</summary>
    private const uint LatencyFrames = 11025;
    private const int HistorySize = 1024;

    /// <summary>Devices that only take AirPlay 2: no AirPlay 1 attempt (kept in the settings across runs).</summary>
    private static readonly ConcurrentDictionary<string, bool> NeedsAirPlay2 = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A device turned out to need AirPlay 2 (instance name), to be saved.</summary>
    public static event Action<string>? AirPlay2Learned;

    /// <summary>Devices known from earlier runs to need AirPlay 2.</summary>
    public static void RememberAirPlay2(IEnumerable<string> instances)
    {
        foreach (var i in instances)
        {
            NeedsAirPlay2[i] = true;
        }
    }

    private volatile int currentVolume;
    private uint startRtpTime;
    private volatile uint lastRtp;
    private System.Threading.Timer? nowPlaying;

    private readonly AirPlayDevice device;
    private readonly byte[] aesKey = RandomNumberGenerator.GetBytes(16);
    private readonly byte[] aesIv = RandomNumberGenerator.GetBytes(16);
    private readonly byte[]?[] history = new byte[HistorySize][];
    private readonly CancellationTokenSource cts = new();
    private readonly object sendLock = new();
    private RtspClient? rtsp;
    private UdpClient? control;
    private UdpClient? timing;
    private TcpClient? events;
    private PayloadCipher? cipher;
    private ChaCha20Poly1305? audioCipher;
    private ulong audioNonce;
    private IPEndPoint? audioEndpoint;
    private IPEndPoint? controlEndpoint;
    private ushort seq;
    private readonly uint ssrc = (uint)Random.Shared.Next();
    private bool firstPacket = true;
    private bool firstSync = true;
    private System.Threading.Timer? keepAlive;
    private volatile bool failed;
    private int timingRequests;
    private int resendRequests;

    public AirPlayDevice Device => device;
    public bool IsStreaming { get; private set; }
    public bool IsAirPlay2 { get; private set; }
    public event Action<RaopSession, string>? Failed;

    /// <summary>The device sent a remote command (sendMediaRemoteCommand), e.g. it paused itself.</summary>
    public event Action<RaopSession, string>? RemoteCommand;

    public RaopSession(AirPlayDevice device) => this.device = device;

    /// <summary>Connects and starts the stream (blocking, call it off the UI thread).</summary>
    /// <param name="startRtp">RTP time of the first packet that will follow</param>
    /// <param name="volume">0 … 100</param>
    /// <param name="password">Password of the device, if it has one</param>
    public void Connect(uint startRtp, int volume, string? password)
    {
        Log.Info($"Подключение: {device}");
        control = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        timing = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        _ = TimingLoop(timing);
        _ = ControlLoop(control);

        if (!NeedsAirPlay2.ContainsKey(device.Instance))
        {
            try
            {
                ConnectAirPlay1(startRtp, password);
            }
            catch (AirPlay1RejectedException e)
            {
                Log.Info($"{device.Name}: AirPlay 1 отклонён ({e.Message}), пробую AirPlay 2");
                rtsp?.Dispose();
                rtsp = null;
                ConnectAirPlay2(startRtp);
                NeedsAirPlay2[device.Instance] = true;
                AirPlay2Learned?.Invoke(device.Instance);
            }
        }
        else
        {
            Log.Info($"{device.Name}: AirPlay 2 (запомнено)");
            ConnectAirPlay2(startRtp);
        }
        startRtpTime = lastRtp = startRtp;
        SetVolume(volume);
        // a speaker that just woke up may ignore the first volume: say it again after a moment
        _ = Task.Run(async () =>
        {
            foreach (int ms in new[] { 1500, 3500 })
            {
                await Task.Delay(ms).ConfigureAwait(false);
                if (!IsStreaming || failed)
                {
                    return;
                }
                SetVolume(currentVolume);
            }
        });
        IsStreaming = true;
        int period = IsAirPlay2 ? 2000 : 15000;
        keepAlive = new System.Threading.Timer(_ => KeepAlive(), null, period, period);
        if (IsAirPlay2)
        {
            // some AirPlay 2 speakers stop after 10 min of a stream without "now playing" information
            nowPlaying = new System.Threading.Timer(_ => SendNowPlaying(), null, 500, 60_000);
        }
    }

    /// <summary>Title and progress, as a music player sends them (DMAP metadata + "progress").</summary>
    public void SendNowPlaying()
    {
        if (rtsp == null || !IsStreaming || failed)
        {
            return;
        }
        try
        {
            uint now = lastRtp;
            var rtpInfo = new Dictionary<string, string> { ["RTP-Info"] = $"rtptime={now}" };
            var meta = Dmap("mlit", [.. Dmap("minm", "Windows"u8.ToArray()), .. Dmap("asar", "All2Play Audio"u8.ToArray()),
                .. Dmap("asal", Encoding.UTF8.GetBytes(Environment.MachineName))]);
            var r1 = rtsp.Request("SET_PARAMETER", null, rtpInfo, meta, "application/x-dmap-tagged");
            // the "track" runs from the start of the stream to one day later
            uint end = unchecked(startRtpTime + 44100u * 86400u);
            var progress = Encoding.ASCII.GetBytes($"progress: {startRtpTime}/{now}/{end}\r\n");
            var r2 = rtsp.Request("SET_PARAMETER", null, rtpInfo, progress, "text/parameters");
            Log.Debug($"{device.Name}: «сейчас играет» → {r1.Status}/{r2.Status}");
        }
        catch (Exception e)
        {
            Log.Debug($"{device.Name}: «сейчас играет»: {e.Message}");
        }
    }

    private static byte[] Dmap(string tag, byte[] data)
    {
        var b = new byte[8 + data.Length];
        Encoding.ASCII.GetBytes(tag, b);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(4), data.Length);
        data.CopyTo(b, 8);
        return b;
    }

    private void OpenRtsp(string userAgent, string? password)
    {
        rtsp = new RtspClient(new IPEndPoint(device.Address!, device.Port)) { Password = password };
        string clientId = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
        rtsp.CommonHeaders["User-Agent"] = userAgent;
        rtsp.CommonHeaders["Client-Instance"] = clientId;
        rtsp.CommonHeaders["DACP-ID"] = clientId;
        rtsp.CommonHeaders["Active-Remote"] = ((uint)Random.Shared.Next()).ToString();
    }

    // ---------------------------------------------------------------- AirPlay 1

    private void ConnectAirPlay1(uint startRtp, string? password)
    {
        OpenRtsp("iTunes/7.6.2 (Windows; N;)", password);
        bool encrypt = device.SupportsRsa || !device.SupportsClear;
        var optHeaders = new Dictionary<string, string>();
        if (encrypt)
        {
            optHeaders["Apple-Challenge"] = RaopCrypto.Base64NoPad(RandomNumberGenerator.GetBytes(16));
        }
        var opt = rtsp!.Request("OPTIONS", "*", optHeaders);
        CheckAuth(opt);

        var announce = Announce(encrypt);
        if (announce.Status is 403 or 470)
        {
            // some devices want an (unchecked) auth-setup first
            var body = new byte[33];
            body[0] = 1;
            RandomNumberGenerator.Fill(body.AsSpan(1));
            var auth = rtsp.Request("POST", "/auth-setup", null, body, "application/octet-stream");
            Log.Debug($"{device.Name}: auth-setup {auth.Status}");
            if (auth.Status == 200)
            {
                announce = Announce(encrypt);
            }
            if (announce.Status is 403 or 470)
            {
                throw new AirPlay1RejectedException($"ANNOUNCE {announce.Status}");
            }
        }
        CheckAuth(announce);
        Expect(announce, "ANNOUNCE");

        var setup = rtsp.Request("SETUP", null, new Dictionary<string, string>
        {
            ["Transport"] = "RTP/AVP/UDP;unicast;interleaved=0-1;mode=record;" +
                            $"control_port={Port(control!)};timing_port={Port(timing!)}",
        });
        Expect(setup, "SETUP");
        rtsp.Session = setup.Header("Session")?.Split(';')[0].Trim() ?? "1";
        var transport = ParseTransport(setup.Header("Transport") ?? "");
        int serverPort = transport.TryGetValue("server_port", out var sp) ? int.Parse(sp) : 6000;
        int controlPort = transport.TryGetValue("control_port", out var cp) ? int.Parse(cp) : serverPort + 1;
        audioEndpoint = new IPEndPoint(device.Address!, serverPort);
        controlEndpoint = new IPEndPoint(device.Address!, controlPort);
        Record(startRtp);
        Log.Info($"{device.Name}: AirPlay 1, поток запущен (audio {serverPort}, control {controlPort}, " +
                 $"{(encrypt ? "RSA/AES" : "без шифрования")})");
    }

    private RtspResponse Announce(bool encrypt)
    {
        var local = rtsp!.LocalAddress;
        var lines = new List<string>
        {
            "v=0",
            $"o=iTunes {(uint)Random.Shared.Next()} 0 IN IP4 {local}",
            "s=iTunes",
            $"c=IN IP4 {device.Address}",
            "t=0 0",
            "m=audio 0 RTP/AVP 96",
            "a=rtpmap:96 AppleLossless",
            $"a=fmtp:96 {Alac.Fmtp}",
        };
        if (encrypt)
        {
            lines.Add($"a=rsaaeskey:{RaopCrypto.WrapAesKey(aesKey)}");
            lines.Add($"a=aesiv:{RaopCrypto.Base64NoPad(aesIv)}");
            cipher ??= new PayloadCipher(aesKey, aesIv);
        }
        else
        {
            cipher = null;
        }
        var sdp = Encoding.ASCII.GetBytes(string.Join("\r\n", lines) + "\r\n");
        return rtsp.Request("ANNOUNCE", null, null, sdp, "application/sdp");
    }

    // ---------------------------------------------------------------- AirPlay 2

    private void ConnectAirPlay2(uint startRtp)
    {
        IsAirPlay2 = true;
        cipher = null;
        OpenRtsp("AirPlay/409.16", null);
        PairTransient();

        // session: timing over NTP (our timing port), event channel
        string deviceId = string.Join(':', RandomNumberGenerator.GetBytes(6).Select(b => b.ToString("X2")));
        var sessionSetup = new Dictionary<string, object?>
        {
            ["deviceID"] = deviceId,
            ["macAddress"] = deviceId,
            ["sessionUUID"] = Guid.NewGuid().ToString().ToUpperInvariant(),
            ["timingPort"] = (long)Port(timing!),
            ["timingProtocol"] = "NTP",
            ["isMultiSelectAirPlay"] = true,
            ["groupContainsGroupLeader"] = false,
            ["name"] = Environment.MachineName,
            ["model"] = "Windows",
            ["osName"] = "Windows",
            ["sourceVersion"] = "409.16",
        };
        var r1 = rtsp!.Request("SETUP", null, null, BinaryPlist.Write(sessionSetup), "application/x-apple-binary-plist");
        Expect(r1, "SETUP (сессия)");
        if (r1.Header("Session") is { } session)
        {
            rtsp.Session = session.Split(';')[0].Trim();
        }
        var p1 = BinaryPlist.Read(r1.Body) as Dictionary<string, object?>;
        Log.Debug($"{device.Name}: SETUP 1 → {BinaryPlist.Describe(p1)}");
        if (p1?.GetValueOrDefault("eventPort") is long eventPort && eventPort > 0)
        {
            ConnectEvents((int)eventPort);
        }

        // stream: realtime ALAC 44.1 kHz / 16 bit / stereo, ChaCha20-Poly1305 with a key of our own
        var shk = RandomNumberGenerator.GetBytes(32);
        var stream = new Dictionary<string, object?>
        {
            ["audioFormat"] = 0x40000L, // ALAC/44100/16/2
            ["audioMode"] = "default",
            ["controlPort"] = (long)Port(control!),
            ["ct"] = 2L,                // compression: ALAC
            ["isMedia"] = true,
            ["latencyMax"] = 88200L,
            ["latencyMin"] = 11025L,
            ["shk"] = shk,
            ["spf"] = (long)Alac.FrameLength,
            ["sr"] = (long)Alac.SampleRate,
            ["type"] = 96L,             // realtime
            ["supportsDynamicStreamID"] = false,
            ["streamConnectionID"] = (long)(RandomNumberGenerator.GetInt32(int.MaxValue)),
        };
        var r2 = rtsp.Request("SETUP", null, null,
            BinaryPlist.Write(new Dictionary<string, object?> { ["streams"] = new List<object?> { stream } }),
            "application/x-apple-binary-plist");
        Expect(r2, "SETUP (поток)");
        var p2 = BinaryPlist.Read(r2.Body) as Dictionary<string, object?>;
        Log.Debug($"{device.Name}: SETUP 2 → {BinaryPlist.Describe(p2)}");
        var s0 = (p2?.GetValueOrDefault("streams") as List<object?>)?.FirstOrDefault() as Dictionary<string, object?>;
        int dataPort = s0?.GetValueOrDefault("dataPort") is long dp ? (int)dp : 0;
        int controlPort = s0?.GetValueOrDefault("controlPort") is long cp ? (int)cp : 0;
        if (dataPort == 0)
        {
            throw new IOException("SETUP: устройство не назвало порт для аудио");
        }
        audioEndpoint = new IPEndPoint(device.Address!, dataPort);
        controlEndpoint = new IPEndPoint(device.Address!, controlPort > 0 ? controlPort : dataPort + 1);
        audioCipher = new ChaCha20Poly1305(shk);
        Record(startRtp);
        Log.Info($"{device.Name}: AirPlay 2, поток запущен (audio {dataPort}, control {controlPort}, ChaCha20-Poly1305)");
    }

    /// <summary>Transient pair-setup (no PIN), then encrypted RTSP.</summary>
    private void PairTransient()
    {
        var headers = new Dictionary<string, string> { ["X-Apple-HKP"] = "4" };
        var r1 = rtsp!.Request("POST", "/pair-setup", headers,
            Tlv8.Encode((Tlv8.Method, [0]), (Tlv8.State, [1]), (Tlv8.Flags, [0x10])), "application/octet-stream");
        if (r1.Status != 200)
        {
            throw new IOException($"pair-setup: {r1.Status} {r1.Reason}");
        }
        var t1 = Tlv8.Decode(r1.Body);
        PairingError(t1, "M2");
        if (!t1.TryGetValue(Tlv8.Salt, out var salt) || !t1.TryGetValue(Tlv8.PublicKey, out var serverKey))
        {
            throw new IOException("pair-setup: нет соли/ключа в ответе");
        }
        var srp = new SrpClient("Pair-Setup", "3939");
        var proof = srp.ComputeProof(salt, serverKey);
        var r2 = rtsp.Request("POST", "/pair-setup", headers,
            Tlv8.Encode((Tlv8.State, [3]), (Tlv8.PublicKey, srp.PublicKey), (Tlv8.Proof, proof)), "application/octet-stream");
        if (r2.Status != 200)
        {
            throw new IOException($"pair-setup M3: {r2.Status} {r2.Reason}");
        }
        var t2 = Tlv8.Decode(r2.Body);
        PairingError(t2, "M4");
        if (!t2.TryGetValue(Tlv8.Proof, out var serverProof) || !srp.VerifyServerProof(serverProof))
        {
            throw new IOException($"pair-setup: {L.PairingNotConfirmed}");
        }
        var k = srp.SessionKey!;
        sessionKey = k;
        var writeKey = HKDF.DeriveKey(HashAlgorithmName.SHA512, k, 32, "Control-Salt"u8.ToArray(), "Control-Write-Encryption-Key"u8.ToArray());
        var readKey = HKDF.DeriveKey(HashAlgorithmName.SHA512, k, 32, "Control-Salt"u8.ToArray(), "Control-Read-Encryption-Key"u8.ToArray());
        rtsp.EnableEncryption(writeKey, readKey);
        Log.Info($"{device.Name}: сопряжение (transient) выполнено");
    }

    private void PairingError(Dictionary<byte, byte[]> tlv, string step)
    {
        if (tlv.TryGetValue(Tlv8.Error, out var e) && e.Length > 0)
        {
            string reason = e[0] switch
            {
                2 => L.NeedsPin,
                3 => L.TooManyAttempts,
                6 => L.DeviceBusy,
                _ => $"код {e[0]}",
            };
            throw new IOException($"pair-setup {step}: {reason}");
        }
    }

    /// <summary>
    /// The event channel the device asked for: it sends RTSP requests here (encrypted like the control channel, with
    /// the Events-Salt keys) and expects an answer; every request gets "200 OK" and a line in the log.
    /// </summary>
    private void ConnectEvents(int port)
    {
        try
        {
            events = new TcpClient(AddressFamily.InterNetwork);
            if (!events.ConnectAsync(device.Address!, port).Wait(3000))
            {
                Log.Warn($"{device.Name}: канал событий {port} не открылся");
                return;
            }
            var net = events.GetStream();
            _ = Task.Run(() => EventLoop(net));
        }
        catch (Exception e)
        {
            Log.Warn($"{device.Name}: канал событий: {e.Message}");
        }
    }

    private void EventLoop(NetworkStream net)
    {
        byte[] Key(string info) => HKDF.DeriveKey(HashAlgorithmName.SHA512, sessionKey!, 32,
            "Events-Salt"u8.ToArray(), Encoding.ASCII.GetBytes(info));
        // which of the two keys the device writes with is found on the first block
        var keys = new[] { Key("Events-Write-Encryption-Key"), Key("Events-Read-Encryption-Key") };
        ChaCha20Poly1305? reader = null;
        ChaCha20Poly1305? writer = null;
        ulong readCounter = 0;
        ulong writeCounter = 0;
        var pending = new List<byte>();
        try
        {
            while (!cts.IsCancellationRequested)
            {
                var head = new byte[2];
                net.ReadExactly(head);
                int n = BinaryPrimitives.ReadUInt16LittleEndian(head);
                var body = new byte[n + 16];
                net.ReadExactly(body);
                var plain = new byte[n];
                var nonce = new byte[12];
                BinaryPrimitives.WriteUInt64LittleEndian(nonce.AsSpan(4), readCounter++);
                if (reader == null)
                {
                    for (int i = 0; i < keys.Length && reader == null; i++)
                    {
                        var c = new ChaCha20Poly1305(keys[i]);
                        try
                        {
                            c.Decrypt(nonce, body.AsSpan(0, n), body.AsSpan(n, 16), plain, head);
                            reader = c;
                            writer = new ChaCha20Poly1305(keys[1 - i]);
                        }
                        catch (CryptographicException)
                        {
                            c.Dispose();
                        }
                    }
                    if (reader == null)
                    {
                        Log.Warn($"{device.Name}: канал событий — не удалось расшифровать ({n} байт)");
                        return;
                    }
                }
                else
                {
                    reader.Decrypt(nonce, body.AsSpan(0, n), body.AsSpan(n, 16), plain, head);
                }
                pending.AddRange(plain);

                while (TakeRequest(pending, out var requestLine, out var headers, out var requestBody))
                {
                    object? plist = requestBody.Length == 0 ? null : BinaryPlist.Read(requestBody);
                    string detail = requestBody.Length == 0 ? ""
                        : plist != null ? " " + BinaryPlist.Describe(plist)
                        : $" ({requestBody.Length} байт)";
                    Log.Info($"{device.Name}: событие «{requestLine}»{detail}");
                    string? command = null;
                    if (plist is IDictionary<string, object?> dict && dict.TryGetValue("type", out var type)
                        && type is string t && t == "sendMediaRemoteCommand" && dict.TryGetValue("value", out var value))
                    {
                        command = value?.ToString();
                    }
                    var cseq = headers.TryGetValue("CSeq", out var cs) ? cs : "0";
                    var answer = Encoding.ASCII.GetBytes(
                        $"RTSP/1.0 200 OK\r\nCSeq: {cseq}\r\nServer: AirTunes/366.0\r\nContent-Length: 0\r\n\r\n");
                    for (int off = 0; off < answer.Length; off += 1024)
                    {
                        int len = Math.Min(1024, answer.Length - off);
                        var frame = new byte[2 + len + 16];
                        BinaryPrimitives.WriteUInt16LittleEndian(frame, (ushort)len);
                        var wn = new byte[12];
                        BinaryPrimitives.WriteUInt64LittleEndian(wn.AsSpan(4), writeCounter++);
                        writer!.Encrypt(wn, answer.AsSpan(off, len), frame.AsSpan(2, len), frame.AsSpan(2 + len, 16), frame.AsSpan(0, 2));
                        net.Write(frame);
                    }
                    if (command != null)
                    {
                        RemoteCommand?.Invoke(this, command);
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or EndOfStreamException)
        {
            if (!cts.IsCancellationRequested)
            {
                Log.Info($"{device.Name}: канал событий закрыт ({e.Message})");
            }
        }
        catch (Exception e)
        {
            Log.Warn($"{device.Name}: канал событий: {e.Message}");
        }
        finally
        {
            reader?.Dispose();
            writer?.Dispose();
        }
    }

    /// <summary>One complete RTSP request out of the received bytes, if there is one.</summary>
    private static bool TakeRequest(List<byte> buffer, out string requestLine, out Dictionary<string, string> headers, out byte[] body)
    {
        requestLine = "";
        headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        body = [];
        int end = -1;
        for (int i = 0; i + 3 < buffer.Count; i++)
        {
            if (buffer[i] == '\r' && buffer[i + 1] == '\n' && buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
            {
                end = i;
                break;
            }
        }
        if (end < 0)
        {
            return false;
        }
        var lines = Encoding.UTF8.GetString(buffer.GetRange(0, end).ToArray()).Split("\r\n");
        foreach (var line in lines.Skip(1))
        {
            int c = line.IndexOf(':');
            if (c > 0)
            {
                headers[line[..c].Trim()] = line[(c + 1)..].Trim();
            }
        }
        int length = headers.TryGetValue("Content-Length", out var l) && int.TryParse(l, out var v) ? v : 0;
        if (buffer.Count < end + 4 + length)
        {
            return false;
        }
        requestLine = lines[0];
        body = buffer.GetRange(end + 4, length).ToArray();
        buffer.RemoveRange(0, end + 4 + length);
        return true;
    }

    // ---------------------------------------------------------------- common

    private void Record(uint startRtp)
    {
        // a test can start just below the 16 bit wrap (ALL2PLAYAUDIO_TEST_SEQ), to check how a device takes it
        seq = ushort.TryParse(Environment.GetEnvironmentVariable("ALL2PLAYAUDIO_TEST_SEQ"), out var testSeq)
            ? testSeq
            : (ushort)Random.Shared.Next();
        var record = rtsp!.Request("RECORD", null, new Dictionary<string, string>
        {
            ["Range"] = "npt=0-",
            ["RTP-Info"] = $"seq={seq};rtptime={startRtp}",
        });
        Expect(record, "RECORD");
        if (record.Header("Audio-Latency") is { } latency)
        {
            Log.Debug($"{device.Name}: Audio-Latency {latency}");
        }
    }

    private void CheckAuth(RtspResponse r)
    {
        if (r.Status == 401)
        {
            throw new PasswordRequiredException(device.Name);
        }
    }

    private static void Expect(RtspResponse r, string step)
    {
        if (r.Status != 200)
        {
            throw new IOException($"{step}: {r.Status} {r.Reason}");
        }
    }

    private static int Port(UdpClient c) => ((IPEndPoint)c.Client.LocalEndPoint!).Port;

    private static Dictionary<string, string> ParseTransport(string t) =>
        t.Split(';').Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
            .GroupBy(p => p[0].Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First()[1].Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>0 … 100 → -30 … 0 dB, 0 is mute (-144).</summary>
    public void SetVolume(int percent)
    {
        currentVolume = percent;
        if (rtsp == null)
        {
            return;
        }
        double db = percent <= 0 ? -144.0 : -30.0 + 30.0 * Math.Clamp(percent, 0, 100) / 100.0;
        try
        {
            var body = Encoding.ASCII.GetBytes($"volume: {db.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture)}\r\n");
            rtsp.Request("SET_PARAMETER", null, null, body, "text/parameters");
        }
        catch (Exception e)
        {
            Fail($"Громкость: {e.Message}");
        }
    }

    private void KeepAlive()
    {
        try
        {
            var r = IsAirPlay2 ? rtsp?.Request("POST", "/feedback") : rtsp?.Request("OPTIONS", "*");
            if (r != null)
            {
                lastKeepAlive = $"{r.Status} {DateTime.Now:HH:mm:ss}";
                if (r.Status != 200)
                {
                    Log.Warn($"{device.Name}: keep-alive {r.Status} {r.Reason}");
                }
            }
        }
        catch (Exception e)
        {
            Fail(L.ConnectionLost(e.Message));
        }
    }

    private string lastKeepAlive = "-";
    private byte[]? sessionKey;

    /// <summary>For the status line of the log.</summary>
    public string Status() =>
        $"{device.Name}: AirPlay {(IsAirPlay2 ? 2 : 1)}, seq {seq}, запросов времени {timingRequests}, " +
        $"повторов {resendRequests}, keep-alive {lastKeepAlive}{(failed ? ", ОШИБКА" : "")}";

    /// <summary>Sync packet: which RTP time is "now" (sent before the first packet and once per second).</summary>
    public void SendSync(uint rtpNow)
    {
        if (!IsStreaming || failed)
        {
            return;
        }
        var p = new byte[20];
        p[0] = firstSync ? (byte)0x90 : (byte)0x80;
        p[1] = 0xd4;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(2), 7);
        BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(4), rtpNow - LatencyFrames);
        BinaryPrimitives.WriteUInt64BigEndian(p.AsSpan(8), NtpClock.Now());
        BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(16), rtpNow);
        firstSync = false;
        Send(p, controlEndpoint!);
    }

    public bool NeedsFirstSync => firstSync;

    public void SendAudio(uint rtpTime, byte[] alacFrame)
    {
        if (!IsStreaming || failed)
        {
            return;
        }
        lastRtp = rtpTime;
        byte[] p;
        if (audioCipher != null)
        {
            // AirPlay 2: header | ciphertext | tag | 8 byte nonce; AAD = timestamp + ssrc (bytes 4 … 11)
            p = new byte[12 + alacFrame.Length + 16 + 8];
            WriteHeader(p, rtpTime);
            var nonce = new byte[12];
            BinaryPrimitives.WriteUInt64LittleEndian(nonce.AsSpan(4), audioNonce++);
            audioCipher.Encrypt(nonce, alacFrame, p.AsSpan(12, alacFrame.Length), p.AsSpan(12 + alacFrame.Length, 16), p.AsSpan(4, 8));
            nonce.AsSpan(4, 8).CopyTo(p.AsSpan(p.Length - 8));
        }
        else
        {
            var payload = cipher?.Encrypt(alacFrame) ?? alacFrame;
            p = new byte[12 + payload.Length];
            WriteHeader(p, rtpTime);
            payload.CopyTo(p, 12);
        }
        firstPacket = false;
        lock (sendLock)
        {
            history[seq % HistorySize] = p;
        }
        seq++;
        Send(p, audioEndpoint!);
    }

    private void WriteHeader(byte[] p, uint rtpTime)
    {
        p[0] = 0x80;
        p[1] = firstPacket ? (byte)0xe0 : (byte)0x60;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(2), seq);
        BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(4), rtpTime);
        BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(8), ssrc);
    }

    private void Send(byte[] packet, IPEndPoint to)
    {
        try
        {
            control!.Send(packet, packet.Length, to);
        }
        catch (SocketException)
        {
            // ICMP unreachable comes back as error on the next send; the RTSP keep-alive notices a dead device
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task TimingLoop(UdpClient s)
    {
        while (!cts.IsCancellationRequested)
        {
            try
            {
                var r = await s.ReceiveAsync(cts.Token).ConfigureAwait(false);
                var req = r.Buffer;
                if (req.Length < 32 || (req[1] & 0x7f) != 0x52)
                {
                    continue;
                }
                ulong received = NtpClock.Now();
                var p = new byte[32];
                p[0] = 0x80;
                p[1] = 0xd3;
                BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(2), 7);
                req.AsSpan(24, 8).CopyTo(p.AsSpan(8)); // origin = their transmit time
                BinaryPrimitives.WriteUInt64BigEndian(p.AsSpan(16), received);
                BinaryPrimitives.WriteUInt64BigEndian(p.AsSpan(24), NtpClock.Now());
                s.Send(p, p.Length, r.RemoteEndPoint);
                if (Interlocked.Increment(ref timingRequests) == 1)
                {
                    Log.Debug($"{device.Name}: первый запрос времени от {r.RemoteEndPoint}");
                }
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
            }
        }
    }

    private async Task ControlLoop(UdpClient s)
    {
        while (!cts.IsCancellationRequested)
        {
            try
            {
                var r = await s.ReceiveAsync(cts.Token).ConfigureAwait(false);
                var m = r.Buffer;
                if (m.Length < 8 || (m[1] & 0x7f) != 0x55)
                {
                    continue;
                }
                ushort first = BinaryPrimitives.ReadUInt16BigEndian(m.AsSpan(4));
                int count = BinaryPrimitives.ReadUInt16BigEndian(m.AsSpan(6));
                Interlocked.Increment(ref resendRequests);
                Log.Debug($"{device.Name}: повтор {first} +{count}");
                for (int i = 0; i < count && i < HistorySize; i++)
                {
                    ushort sq = (ushort)(first + i);
                    byte[]? orig;
                    lock (sendLock)
                    {
                        orig = history[sq % HistorySize];
                    }
                    if (orig == null || BinaryPrimitives.ReadUInt16BigEndian(orig.AsSpan(2)) != sq)
                    {
                        continue;
                    }
                    var p = new byte[4 + orig.Length];
                    p[0] = 0x80;
                    p[1] = 0xd6;
                    BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(2), 1);
                    orig.CopyTo(p, 4);
                    p[5] &= 0x7f; // no marker bit in a retransmitted packet
                    Send(p, controlEndpoint!);
                }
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
            }
        }
    }

    private void Fail(string message)
    {
        if (failed)
        {
            return;
        }
        failed = true;
        IsStreaming = false;
        Log.Warn($"{device.Name}: {message}");
        Failed?.Invoke(this, message);
    }

    /// <summary>TEARDOWN and close.</summary>
    public void Stop()
    {
        keepAlive?.Dispose();
        nowPlaying?.Dispose();
        if (IsStreaming && rtsp != null)
        {
            try
            {
                rtsp.Request("TEARDOWN");
            }
            catch
            {
                // device gone already
            }
        }
        IsStreaming = false;
        Log.Info($"{device.Name}: остановлено (запросов времени: {timingRequests}, запросов повтора: {resendRequests})");
        Dispose();
    }

    public void Dispose()
    {
        keepAlive?.Dispose();
        nowPlaying?.Dispose();
        cts.Cancel();
        rtsp?.Dispose();
        events?.Dispose();
        control?.Dispose();
        timing?.Dispose();
        cipher?.Dispose();
        audioCipher?.Dispose();
    }
}
