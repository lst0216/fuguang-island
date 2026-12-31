using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AuraIsland.Services;

/// <summary>
/// 仅提供本机回环运行状态检测，供启动器确认浮光岛是否在线。
/// 不读取系统通知、不接收消息、不开放任何消息写入接口。
/// </summary>
public sealed class LocalStatusService : IDisposable
{
    public const int DefaultPort = 18765;
    private int _port = DefaultPort;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;

    public void Start(int port)
    {
        _port = port is > 1024 and < 65535 ? port : DefaultPort;
        StartListener();
    }

    public void SetPort(int port)
    {
        port = port is > 1024 and < 65535 ? port : DefaultPort;
        if (port == _port && _listener != null) return;
        _port = port;
        StartListener();
    }

    private void StartListener()
    {
        StopListener();
        for (int candidate = _port; candidate < Math.Min(65535, _port + 40); candidate++)
        {
            try
            {
                _cts = new CancellationTokenSource();
                var listener = new TcpListener(IPAddress.Loopback, candidate);
                listener.Start();
                _listener = listener;
                var ct = _cts.Token;
                _ = Task.Run(() => AcceptLoopAsync(listener, ct), ct);
                Log.Write($"本机状态服务已监听 127.0.0.1:{candidate}");
                return;
            }
            catch (Exception ex)
            {
                if (candidate == _port + 39) Log.Write("本机状态服务启动失败: " + ex.Message);
            }
        }
    }

    private static async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch { try { client?.Close(); } catch { } }
        }
    }

    private static async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            using (client)
            {
                client.ReceiveTimeout = 2500;
                client.SendTimeout = 2500;
                using var stream = client.GetStream();
                var buffer = new byte[4096];
                int total = 0;
                while (total < buffer.Length && !Encoding.ASCII.GetString(buffer, 0, total).Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct);
                    if (read <= 0) break;
                    total += read;
                }
                if (total <= 0) return;

                string request = Encoding.ASCII.GetString(buffer, 0, total);
                string firstLine = request.Split("\r\n", StringSplitOptions.None)[0];
                string[] requestParts = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                bool isPing = requestParts.Length >= 2
                    && string.Equals(requestParts[0], "GET", StringComparison.Ordinal)
                    && string.Equals(requestParts[1], "/ping", StringComparison.Ordinal);
                byte[] payload = isPing
                    ? Encoding.UTF8.GetBytes("{\"ok\":true,\"name\":\"浮光岛\"}")
                    : Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"not_found\"}");
                string head = $"HTTP/1.1 {(isPing ? "200 OK" : "404 Not Found")}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
                await stream.WriteAsync(payload, ct);
            }
        }
        catch { }
    }

    private void StopListener()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _cts?.Dispose();
        _cts = null;
        _listener = null;
    }

    public void Dispose() => StopListener();
}
