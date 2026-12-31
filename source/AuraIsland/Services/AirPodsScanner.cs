using System.Collections.Concurrent;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Storage.Streams;

namespace AuraIsland.Services;

public sealed class AirPodsReading
{
    public string Address { get; set; } = "";
    public string Model { get; set; } = "AirPods";
    public int? Left { get; set; }
    public int? Right { get; set; }
    public int? Case { get; set; }
    public bool LeftCharging { get; set; }
    public bool RightCharging { get; set; }
    public bool CaseCharging { get; set; }
    public int Rssi { get; set; }
    public DateTime LastSeen { get; set; }
}

/// <summary>监听 Apple Continuity 广播（0x004C / 0x07），解析 AirPods 左/右/仓电量。</summary>
public sealed class AirPodsScanner : IDisposable
{
    private BluetoothLEAdvertisementWatcher? _watcher;
    private readonly ConcurrentDictionary<string, byte> _seen = new();
    public event Action<AirPodsReading>? Reading;
    public bool IsRunning { get; private set; }
    public string LastError { get; private set; } = "";

    public void Start()
    {
        if (IsRunning) return;
        try
        {
            _watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
            _watcher.Received += OnReceived;
            _watcher.Start();
            IsRunning = true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Log.Write("AirPods 广播监听启动失败: " + ex.Message);
        }
    }

    private void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        try
        {
            foreach (var mfg in args.Advertisement.ManufacturerData)
            {
                if (mfg.CompanyId != 0x004C) continue;
                var buf = new byte[mfg.Data.Length];
                if (buf.Length == 0) continue;
                using (var reader = DataReader.FromBuffer(mfg.Data))
                    reader.ReadBytes(buf);
                var reading = Parse(buf, (short)args.RawSignalStrengthInDBm);
                if (reading == null) continue;
                reading.Address = args.BluetoothAddress.ToString("X12");
                reading.LastSeen = DateTime.Now;
                Reading?.Invoke(reading);
            }
        }
        catch { }
    }

    public static AirPodsReading? Parse(byte[] data, short rssi = 0)
    {
        // data = manufacturer data after company id, starts with message type 0x07
        if (data == null || data.Length < 27 || data[0] != 0x07) return null;
        string hex = Convert.ToHexString(data).ToLowerInvariant();
        if (hex.Length < 54) return null;

        string modelChar = hex[7].ToString();
        string model = modelChar switch
        {
            "2" => "AirPods (1st gen)",
            "f" => "AirPods (2nd gen)",
            "3" => "AirPods (3rd gen)",
            "e" => "AirPods Pro",
            "4" => "AirPods Pro 2",
            "a" => "AirPods Max",
            "5" => "AirPods",
            _ => "AirPods"
        };

        int? Nibble(int idx)
        {
            int v = Convert.ToInt32(hex[idx].ToString(), 16);
            return v > 10 ? null : v * 10;
        }

        bool flipped = (Convert.ToInt32(hex[10].ToString(), 16) & 0x02) == 0;
        int leftIdx = flipped ? 12 : 13;
        int rightIdx = flipped ? 13 : 12;
        int? left = Nibble(leftIdx), right = Nibble(rightIdx), box = Nibble(15);
        int charge = Convert.ToInt32(hex[14].ToString(), 16);
        int leftBit = flipped ? 0b0010 : 0b0001;
        int rightBit = flipped ? 0b0001 : 0b0010;

        return new AirPodsReading
        {
            Model = model,
            Left = left, Right = right, Case = box,
            LeftCharging = (charge & leftBit) != 0,
            RightCharging = (charge & rightBit) != 0,
            CaseCharging = (charge & 0b0100) != 0,
            Rssi = rssi
        };
    }

    public void Dispose()
    {
        try
        {
            if (_watcher != null)
            {
                _watcher.Received -= OnReceived;
                if (_watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started) _watcher.Stop();
                _watcher = null;
            }
        }
        catch { }
        IsRunning = false;
    }
}