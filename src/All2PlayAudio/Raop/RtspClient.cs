using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace All2PlayAudio.Raop;

public sealed record RtspResponse(int Status, string Reason, Dictionary<string, string> Headers, byte[] Body)
{
    public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
}

/// <summary>A minimal RTSP client for RAOP: one request at a time, with digest/basic auth when the device asks.</summary>
public sealed class RtspClient : IDisposable
{
    private readonly TcpClient tcp;
    private readonly NetworkStream network;
    private Stream stream;
    private readonly object sync = new();
    private readonly byte[] readBuffer = new byte[8192];
    private readonly List<byte> pending = [];
    private int cseq;
    private string? realm;
    private string? nonce;
    private bool basicAuth;

    public IPAddress LocalAddress { get; }
    public IPAddress RemoteAddress { get; }
    public string Url { get; }
    public string? Session { get; set; }
    public string? Password { get; set; }
    public Dictionary<string, string> CommonHeaders { get; } = new(StringComparer.OrdinalIgnoreCase);

    public RtspClient(IPEndPoint endpoint, int timeoutMs = 5000)
    {
        tcp = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        if (!tcp.ConnectAsync(endpoint.Address, endpoint.Port).Wait(timeoutMs))
        {
            tcp.Dispose();
            throw new IOException(L.NoConnection(endpoint.ToString()));
        }
        network = tcp.GetStream();
        network.ReadTimeout = 10000;
        network.WriteTimeout = 5000;
        stream = network;
        LocalAddress = ((IPEndPoint)tcp.Client.LocalEndPoint!).Address.MapToIPv4();
        RemoteAddress = endpoint.Address;
        Url = $"rtsp://{LocalAddress}/{(uint)Random.Shared.Next()}";
    }

    public bool Connected => tcp.Connected;

    /// <summary>From now on every request and response goes through the encrypted channel (after pairing).</summary>
    public void EnableEncryption(byte[] writeKey, byte[] readKey)
    {
        lock (sync)
        {
            stream = new HapStream(network, writeKey, readKey);
        }
    }

    public RtspResponse Request(string method, string? uri = null, IDictionary<string, string>? headers = null,
        byte[]? body = null, string? contentType = null)
    {
        lock (sync)
        {
            uri ??= Url;
            var response = Send(method, uri, headers, body, contentType);
            if (response.Status == 401 && Password != null)
            {
                ParseChallenge(response.Header("WWW-Authenticate"));
                response = Send(method, uri, headers, body, contentType);
            }
            return response;
        }
    }

    private void ParseChallenge(string? header)
    {
        if (header == null)
        {
            return;
        }
        basicAuth = header.TrimStart().StartsWith("Basic", StringComparison.OrdinalIgnoreCase);
        realm = Param(header, "realm");
        nonce = Param(header, "nonce");
    }

    private static string? Param(string header, string name)
    {
        int i = header.IndexOf(name + "=\"", StringComparison.OrdinalIgnoreCase);
        if (i < 0)
        {
            return null;
        }
        i += name.Length + 2;
        int end = header.IndexOf('"', i);
        return end < 0 ? null : header[i..end];
    }

    private string? Authorization(string method, string uri)
    {
        if (Password == null || (realm == null && !basicAuth))
        {
            return null;
        }
        const string user = "iTunes";
        if (basicAuth)
        {
            return "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{Password}"));
        }
        string ha1 = Md5($"{user}:{realm}:{Password}");
        string ha2 = Md5($"{method}:{uri}");
        string resp = Md5($"{ha1}:{nonce}:{ha2}");
        return $"Digest username=\"{user}\", realm=\"{realm}\", nonce=\"{nonce}\", uri=\"{uri}\", response=\"{resp}\"";
    }

    private static string Md5(string s) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(s)));

    private RtspResponse Send(string method, string uri, IDictionary<string, string>? headers, byte[]? body, string? contentType)
    {
        var sb = new StringBuilder();
        sb.Append(method).Append(' ').Append(uri).Append(" RTSP/1.0\r\n");
        sb.Append("CSeq: ").Append(++cseq).Append("\r\n");
        foreach (var (k, v) in CommonHeaders)
        {
            sb.Append(k).Append(": ").Append(v).Append("\r\n");
        }
        if (Session != null)
        {
            sb.Append("Session: ").Append(Session).Append("\r\n");
        }
        var auth = Authorization(method, uri);
        if (auth != null)
        {
            sb.Append("Authorization: ").Append(auth).Append("\r\n");
        }
        if (headers != null)
        {
            foreach (var (k, v) in headers)
            {
                sb.Append(k).Append(": ").Append(v).Append("\r\n");
            }
        }
        if (body is { Length: > 0 })
        {
            if (contentType != null)
            {
                sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
            }
            sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
        }
        sb.Append("\r\n");
        var head = Encoding.UTF8.GetBytes(sb.ToString());
        stream.Write(head);
        if (body is { Length: > 0 })
        {
            stream.Write(body);
        }
        stream.Flush();
        Log.Debug($"RTSP > {method} {uri}");
        var r = ReadResponse();
        Log.Debug($"RTSP < {r.Status} {r.Reason}");
        return r;
    }

    private RtspResponse ReadResponse()
    {
        int headerEnd;
        while ((headerEnd = FindHeaderEnd()) < 0)
        {
            Fill();
        }
        var headText = Encoding.UTF8.GetString(pending.GetRange(0, headerEnd).ToArray());
        pending.RemoveRange(0, headerEnd + 4);
        var lines = headText.Split("\r\n");
        var status = lines[0].Split(' ', 3);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            int i = line.IndexOf(':');
            if (i > 0)
            {
                headers[line[..i].Trim()] = line[(i + 1)..].Trim();
            }
        }
        int length = headers.TryGetValue("Content-Length", out var l) && int.TryParse(l, out var n) ? n : 0;
        while (pending.Count < length)
        {
            Fill();
        }
        var body = pending.GetRange(0, length).ToArray();
        pending.RemoveRange(0, length);
        int code = status.Length > 1 && int.TryParse(status[1], out var c) ? c : 0;
        return new RtspResponse(code, status.Length > 2 ? status[2] : "", headers, body);
    }

    private int FindHeaderEnd()
    {
        for (int i = 0; i + 3 < pending.Count; i++)
        {
            if (pending[i] == '\r' && pending[i + 1] == '\n' && pending[i + 2] == '\r' && pending[i + 3] == '\n')
            {
                return i;
            }
        }
        return -1;
    }

    private void Fill()
    {
        int n = stream.Read(readBuffer, 0, readBuffer.Length);
        if (n <= 0)
        {
            throw new IOException(L.ConnectionClosed);
        }
        pending.AddRange(readBuffer.AsSpan(0, n).ToArray());
    }

    public void Dispose()
    {
        stream.Dispose();
        network.Dispose();
        tcp.Dispose();
    }
}

