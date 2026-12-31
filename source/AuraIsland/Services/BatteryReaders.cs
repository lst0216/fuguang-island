using System.IO;
using System.Text;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace AuraIsland.Services;

/// <summary>华为 / 荣耀系耳机私有 SPP 电量协议（与 OpenFreebuds 的 HUAWEI SPP 实现一致）。</summary>
public static class HonorBatteryReader
{
    private static readonly Guid SppUuid = new("00001101-0000-1000-8000-00805f9b34fb");

    public static async Task<List<BatteryPart>?> ReadAsync(BluetoothDevice device)
    {
        try
        {
            var svcs = await device.GetRfcommServicesAsync(BluetoothCacheMode.Uncached);
            if (svcs.Error != BluetoothError.Success || svcs.Services.Count == 0) return null;
            var candidates = svcs.Services
                .Where(s => s.ServiceId.Uuid == SppUuid)
                .OrderBy(s => ChannelRank(s.ConnectionServiceName))
                .Take(4)
                .ToList();
            foreach (var svc in candidates)
            {
                var parts = await TryReadAsync(svc);
                if (parts != null && parts.Count > 0) return parts;
            }
            return null;
        }
        catch (Exception ex)
        {
            Log.Write("HONOR 电量读取失败: " + ex.Message);
            return null;
        }
    }

    private static int ChannelRank(string name)
    {
        try
        {
            var idx = name.LastIndexOf("RFCOMM:", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var hex = name.Substring(idx + 7).Trim();
                if (int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out int ch))
                {
                    // 实测 HONOR Earbuds Clip 使用 0；FreeBuds 部分型号为 1 / 16。优先 0、1，再其余。
                    if (ch == 0) return 0;
                    if (ch == 1) return 1;
                    return 10 + ch;
                }
            }
        }
        catch { }
        return 99;
    }

    private static async Task<List<BatteryPart>?> TryReadAsync(RfcommDeviceService svc)
    {
        try
        {
            using var sock = new StreamSocket();
            var connect = sock.ConnectAsync(svc.ConnectionHostName, svc.ConnectionServiceName).AsTask();
            if (await Task.WhenAny(connect, Task.Delay(2200)) != connect)
                return null;
            await connect;

            var stream = sock.InputStream.AsStreamForRead();
            var pre = await ReadForAsync(stream, 320);
            // 某些通道是 HFP（会回 AT+...），直接放弃
            if (pre.Count > 0 && Encoding.ASCII.GetString(pre.ToArray()).Contains("AT"))
                return null;

            var packet = Pack(0x01, 0x08, 0x01, 0x00, 0x02, 0x00, 0x03, 0x00);
            using (var dw = new DataWriter(sock.OutputStream))
            {
                dw.WriteBytes(packet);
                var store = dw.StoreAsync().AsTask();
                await Task.WhenAny(store, Task.Delay(1500));
                if (store.IsCompleted) await store;
            }
            var rx = await ReadForAsync(stream, 1400);
            return ParseFrames(rx);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<List<byte>> ReadForAsync(Stream s, int ms)
    {
        var got = new List<byte>();
        var tmp = new byte[512];
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end)
        {
            int remain = Math.Max(10, (int)(end - DateTime.UtcNow).TotalMilliseconds);
            var read = s.ReadAsync(tmp, 0, tmp.Length);
            if (await Task.WhenAny(read, Task.Delay(remain)) != read) break;
            try
            {
                int n = await read;
                if (n <= 0) break;
                for (int i = 0; i < n; i++) got.Add(tmp[i]);
                // 收到完整帧即可提前结束
                if (got.Count >= 7) break;
            }
            catch { break; }
        }
        return got;
    }

    private static byte[] Pack(params byte[] body)
    {
        var buf = new List<byte> { 0x5A, (byte)((body.Length + 1) >> 8), (byte)(body.Length + 1), 0x00 };
        buf.AddRange(body);
        ushort crc = Crc16(buf.ToArray());
        buf.Add((byte)(crc >> 8));
        buf.Add((byte)crc);
        return buf.ToArray();
    }

    private static ushort Crc16(byte[] data)
    {
        ushort crc = 0;
        foreach (var b in data)
        {
            crc ^= (ushort)(b << 8);
            for (int i = 0; i < 8; i++)
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
        }
        return crc;
    }

    public static List<BatteryPart>? ParseFrames(List<byte> data)
    {
        var b = data.ToArray();
        int i = 0;
        while (i + 8 <= b.Length)
        {
            if (b[i] != 0x5A) { i++; continue; }
            int len = (b[i + 1] << 8) | b[i + 2];
            int frameEnd = i + 3 + len + 2; // 含 CRC
            if (len < 4 || frameEnd > b.Length) { i++; continue; }
            byte cmd1 = b[i + 4], cmd2 = b[i + 5];
            if (!((cmd1 == 0x01 && (cmd2 == 0x27 || cmd2 == 0x08))))
            {
                i = frameEnd; continue;
            }
            int tlvStart = i + 6, tlvEnd = i + 3 + len;
            int p = tlvStart;
            int? total = null;
            int? left = null, right = null, box = null;
            int chargeMask = -1;
            while (p + 2 <= tlvEnd)
            {
                int type = b[p], plen = b[p + 1];
                if (p + 2 + plen > tlvEnd) break;
                if (type == 1 && plen >= 1) total = b[p + 2];
                else if (type == 2 && plen >= 3) { left = b[p + 2]; right = b[p + 3]; box = b[p + 4]; }
                else if (type == 3 && plen >= 1)
                {
                    chargeMask = 0;
                    for (int k = 0; k < Math.Min(plen, 3); k++)
                        if (b[p + 2 + k] == 1) chargeMask |= (1 << k);
                    if (plen == 1 && b[p + 2] == 1) chargeMask = 0b111;
                }
                p += 2 + plen;
            }
            var parts = BuildParts(total, left, right, box, chargeMask);
            if (parts != null) return parts;
            i = frameEnd;
        }
        return null;
    }

    private static List<BatteryPart>? BuildParts(int? total, int? left, int? right, int? box, int chargeMask)
    {
        int? Clean(int? v) => v.HasValue && v.Value <= 100 ? v : null;
        left = Clean(left); right = Clean(right); box = Clean(box); total = Clean(total);
        var parts = new List<BatteryPart>();
        if (left.HasValue || right.HasValue || box.HasValue)
        {
            if (left.HasValue) parts.Add(new BatteryPart { Label = "左", Level = left, Charging = (chargeMask & 1) != 0 });
            if (right.HasValue) parts.Add(new BatteryPart { Label = "右", Level = right, Charging = (chargeMask & 2) != 0 });
            if (box.HasValue && box.Value > 0) parts.Add(new BatteryPart { Label = "仓", Level = box, Charging = (chargeMask & 4) != 0 });
        }
        if (parts.Count == 0 && total.HasValue)
            parts.Add(new BatteryPart { Label = "电量", Level = total, Charging = chargeMask > 0 });
        return parts.Count > 0 ? parts : null;
    }
}

/// <summary>索尼 MDR (WH-1000XM4/XM5/XM6 等) 控制通道电量协议，移植自 harald 的 wh-1000xm5 驱动。</summary>
public static class SonyBatteryReader
{
    private static readonly Guid SonyServiceUuid = new("956c7b26-d49a-4ba8-b03f-b17d393cb6e2");
    private const byte Start = 0x3E, End = 0x3C, Esc = 0x3D, Data = 0x0C, Ack = 0x01;

    public static async Task<List<BatteryPart>?> ReadAsync(BluetoothDevice device)
    {
        try
        {
            var svcs = await device.GetRfcommServicesAsync(BluetoothCacheMode.Uncached);
            if (svcs.Error != BluetoothError.Success) return null;
            var svc = svcs.Services.FirstOrDefault(s => s.ServiceId.Uuid == SonyServiceUuid);
            if (svc == null) return null;

            using var sock = new StreamSocket();
            var connect = sock.ConnectAsync(svc.ConnectionHostName, svc.ConnectionServiceName).AsTask();
            if (await Task.WhenAny(connect, Task.Delay(4500)) != connect) return null;
            await connect;

            var stream = sock.InputStream.AsStreamForRead();
            var link = new Link(sock, stream);
            var mdr = new Mdr(link);

            if (!await mdr.HandshakeAsync()) return null;
            var (level, charging) = await mdr.BatteryAsync();
            if (level < 0 || level > 100) return null;
            return new List<BatteryPart> { new() { Label = "电量", Level = level, Charging = charging } };
        }
        catch (Exception ex)
        {
            Log.Write("索尼电量读取失败: " + ex.Message);
            return null;
        }
    }

    private sealed class Link
    {
        private readonly StreamSocket _sock;
        private readonly Stream _in;
        public Link(StreamSocket sock, Stream input) { _sock = sock; _in = input; }

        public async Task WriteAsync(byte[] bytes)
        {
            using var dw = new DataWriter(_sock.OutputStream);
            dw.WriteBytes(bytes);
            var store = dw.StoreAsync().AsTask();
            await Task.WhenAny(store, Task.Delay(1500));
            try { await store; } catch { }
        }

        public async Task<byte[]> ReadAsync(TimeSpan timeout)
        {
            var buffer = new byte[1024];
            var read = _in.ReadAsync(buffer, 0, buffer.Length);
            if (await Task.WhenAny(read, Task.Delay(timeout)) != read) return Array.Empty<byte>();
            try
            {
                int n = await read;
                if (n <= 0) return Array.Empty<byte>();
                return buffer.Take(n).ToArray();
            }
            catch { return Array.Empty<byte>(); }
        }
    }

    private sealed class Mdr
    {
        private readonly Link _link;
        private int _seq = 0;
        private readonly List<byte> _buffer = new();

        public Mdr(Link link) { _link = link; }

        private static byte[] Frame(byte type, int seq, byte[] payload)
        {
            var body = new List<byte> { type, (byte)seq };
            body.Add((byte)(payload.Length >> 24)); body.Add((byte)(payload.Length >> 16));
            body.Add((byte)(payload.Length >> 8)); body.Add((byte)payload.Length);
            body.AddRange(payload);
            int sum = 0; foreach (var x in body) sum += x;
            body.Add((byte)(sum & 0xFF));
            var outBytes = new List<byte> { Start };
            foreach (var b in body)
            {
                if (b == Start || b == End || b == Esc) { outBytes.Add(Esc); outBytes.Add((byte)(b & 0xEF)); }
                else outBytes.Add(b);
            }
            outBytes.Add(End);
            return outBytes.ToArray();
        }

        private List<(byte Type, int Seq, byte[] Payload)> Feed(byte[] chunk)
        {
            _buffer.AddRange(chunk);
            var frames = new List<(byte, int, byte[])>();
            while (true)
            {
                int end = _buffer.IndexOf(End);
                if (end < 0) break;
                int start = _buffer.LastIndexOf(Start, end - 1);
                byte[]? raw = start >= 0 ? _buffer.GetRange(start + 1, end - start - 1).ToArray() : null;
                _buffer.RemoveRange(0, end + 1);
                if (raw == null) continue;
                // unframe
                var body = new List<byte>();
                bool escaped = false;
                foreach (var b in raw)
                {
                    if (escaped) { body.Add((byte)(b | 0x10)); escaped = false; }
                    else if (b == Esc) escaped = true;
                    else body.Add(b);
                }
                if (escaped || body.Count < 7) continue;
                int len = (body[2] << 24) | (body[3] << 16) | (body[4] << 8) | body[5];
                if (body.Count != 7 + len) continue;
                int sum = 0; for (int i = 0; i < body.Count - 1; i++) sum += body[i];
                if ((sum & 0xFF) != body[^1]) continue;
                var payload = body.GetRange(6, len).ToArray();
                frames.Add((body[0], body[1], payload));
            }
            int s = _buffer.IndexOf(Start);
            if (s > 0) _buffer.RemoveRange(0, s);
            else if (s < 0) _buffer.Clear();
            return frames;
        }

        private async Task<(bool Acked, byte[]? Reply)> ExchangeAsync(byte[] payload, byte[] expect, double seconds)
        {
            int sent = _seq;
            await _link.WriteAsync(Frame(Data, sent, payload));
            bool acked = false;
            byte[]? reply = null;
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (!(acked && reply != null))
            {
                var remain = deadline - DateTime.UtcNow;
                if (remain <= TimeSpan.Zero) break;
                var chunk = await _link.ReadAsync(remain);
                if (chunk.Length == 0) break;
                foreach (var (type, seq, body) in Feed(chunk))
                {
                    if (type == Ack)
                    {
                        if (!acked && seq == 1 - sent) { acked = true; _seq = seq; }
                        continue;
                    }
                    await _link.WriteAsync(Frame(Ack, seq ^ 1, Array.Empty<byte>()));
                    if (type == Data && reply == null && body.Length >= expect.Length && body.AsSpan(0, expect.Length).SequenceEqual(expect))
                        reply = body;
                }
            }
            if (reply != null && !acked) _seq = 1 - sent;
            return (acked, reply);
        }

        public async Task<bool> HandshakeAsync()
        {
            foreach (var timeout in new[] { 1.4, 3.2 })
            {
                var (_, reply) = await ExchangeAsync(new byte[] { 0x00, 0x00 }, new byte[] { 0x01 }, timeout);
                if (reply != null) return true;
            }
            return false;
        }

        public async Task<(int Level, bool Charging)> BatteryAsync()
        {
            var (_, reply) = await ExchangeAsync(new byte[] { 0x22, 0x00 }, new byte[] { 0x23, 0x00 }, 3.2);
            if (reply == null || reply.Length < 4) return (-1, false);
            return (reply[2], reply[3] == 1);
        }
    }
}

/// <summary>标准 BLE GATT 电池服务（BAS 0x180F / 0x2A19），适用于 Xbox 手柄、ROG 鼠标、键盘等。</summary>
public static class GattBatteryReader
{
    public static async Task<List<BatteryPart>?> ReadAsync(ulong address, BluetoothLEDevice? existing = null)
    {
        BluetoothLEDevice? dev = null;
        bool owns = false;
        try
        {
            dev = existing;
            if (dev == null)
            {
                dev = await BluetoothLEDevice.FromBluetoothAddressAsync(address);
                owns = true;
            }
            if (dev == null) return null;
            var servicesResult = await dev.GetGattServicesAsync(BluetoothCacheMode.Uncached);
            if (servicesResult.Status != GattCommunicationStatus.Success) return null;
            foreach (var svc in servicesResult.Services)
            {
                if (svc.Uuid != GattServiceUuids.Battery) continue;
                var charsResult = await svc.GetCharacteristicsAsync(BluetoothCacheMode.Uncached);
                if (charsResult.Status != GattCommunicationStatus.Success) continue;
                foreach (var ch in charsResult.Characteristics)
                {
                    if (ch.Uuid != GattCharacteristicUuids.BatteryLevel) continue;
                    var read = await ch.ReadValueAsync(BluetoothCacheMode.Uncached);
                    if (read.Status != GattCommunicationStatus.Success) continue;
                    var buf = new byte[1];
                    DataReader.FromBuffer(read.Value).ReadBytes(buf);
                    int level = buf[0];
                    if (level <= 100)
                        return new List<BatteryPart> { new() { Label = "电量", Level = level, Charging = false } };
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write("GATT 电量读取失败: " + ex.Message);
        }
        finally
        {
            if (owns)
            {
                try { dev?.Dispose(); } catch { }
            }
        }
        return null;
    }
}