using System.Collections.ObjectModel;
using System.Windows.Threading;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace AuraIsland.Services;

public sealed class BluetoothService : IDisposable
{
    public ObservableCollection<DeviceInfo> Devices { get; } = new();
    public event Action<DeviceInfo>? DeviceConnected;
    public event Action<DeviceInfo>? DeviceDisconnected;
    public event Action? DevicesChanged;

    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<string, DeviceRecord> _byAddress = new();
    private readonly object _gate = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly SemaphoreSlim _pollLock = new(1, 1);
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private readonly AirPodsScanner _airPods = new();
    private bool _visible = true;
    private bool _paused;
    private bool _firstPollDone = false;
    private string _lastScanInfo = "";

    public string StatusInfo => _lastScanInfo;

    public BluetoothService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    private sealed class DeviceRecord
    {
        public DeviceInfo Info = new();
        public ulong Address;
        public BluetoothDevice? Classic;
        public BluetoothLEDevice? Le;
        public bool HasClassic;
        public bool HasLe;
        public DateTime LastBatteryUtc = DateTime.MinValue;
        public DateTime LastSeenUtc = DateTime.MinValue;
        public bool LastConnected;
        public bool IsAirPods => Info.KindHint == "airpods";
        public bool BatteryBusy;
    }

    public async Task StartAsync()
    {
        _cts = new CancellationTokenSource();
        await LoadPairedAsync();
        _airPods.Reading += OnAirPodsReading;
        _airPods.Start();
        _loop = Task.Run(() => PollLoopAsync(_cts.Token));
    }

    public void SetVisible(bool visible)
    {
        _visible = visible;
        _wake.Release();
    }

    /// <summary>关闭灵动岛时暂停轮询与 AirPods 广播监听，重新开启时恢复。</summary>
    public void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            if (_paused)
            {
                _paused = false;
                _airPods.Start();
                RequestPoll();
            }
        }
        else
        {
            _paused = true;
            _airPods.Dispose();
        }
    }

    public void RequestPoll()
    {
        try { _wake.Release(); } catch { }
    }

    private async Task LoadPairedAsync()
    {
        int classicCount = 0, leCount = 0;
        var newRecords = new List<DeviceRecord>();

        // 经典蓝牙已配对设备
        try
        {
            var infos = await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelector());
            foreach (var di in infos)
            {
                BluetoothDevice? bt = null;
                try { bt = await BluetoothDevice.FromIdAsync(di.Id); } catch { }
                if (bt == null) continue;
                string name = !string.IsNullOrWhiteSpace(bt.Name) ? bt.Name : di.Name;
                if (string.IsNullOrWhiteSpace(name)) { try { bt.Dispose(); } catch { } continue; }
                var (brand, category, supported) = DeviceClassifier.Classify(name);
                if (!supported || (brand == "apple" && category == "earbuds"))
                {
                    try { bt.Dispose(); } catch { }
                    continue; // 手机/平板等跳过；AirPods 交给广播监听
                }
                string addrKey = bt.BluetoothAddress.ToString("X12");
                var rec = _byAddress.Values.FirstOrDefault(r => r.Address == bt.BluetoothAddress);
                if (rec == null)
                {
                    rec = new DeviceRecord
                    {
                        Address = bt.BluetoothAddress,
                        Info = new DeviceInfo
                        {
                            Id = "classic:" + addrKey,
                            Name = name,
                            Address = addrKey,
                            Brand = brand,
                            Category = category,
                            KindHint = "classic"
                        }
                    };
                    _byAddress[addrKey] = rec;
                }
                rec.Classic = bt;
                rec.HasClassic = true;
                rec.Info.Name = name;
                rec.Info.Brand = brand;
                rec.Info.Category = category;
                try { bt.ConnectionStatusChanged += OnClassicStatusChanged; } catch { }
                classicCount++;
            }
        }
        catch (Exception ex) { Log.Write("枚举经典蓝牙失败: " + ex.Message); }

        // BLE 已配对设备（Xbox 手柄、ROG 鼠标、K75 键盘等）
        try
        {
            var leInfos = await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true));
            foreach (var di in leInfos)
            {
                BluetoothLEDevice? le = null;
                try { le = await BluetoothLEDevice.FromIdAsync(di.Id); } catch { }
                if (le == null) continue;
                string name = !string.IsNullOrWhiteSpace(le.Name) ? le.Name : di.Name;
                if (string.IsNullOrWhiteSpace(name))
                {
                    // 从 PnP 设备名猜测
                    string pnp = di.Id ?? "";
                    if (pnp.Contains("Xbox", StringComparison.OrdinalIgnoreCase)) name = "Xbox Wireless Controller";
                }
                if (string.IsNullOrWhiteSpace(name)) { try { le.Dispose(); } catch { } continue; }
                var (brand, category, supported) = DeviceClassifier.Classify(name);
                if (!supported || (brand == "apple" && category == "earbuds"))
                {
                    try { le.Dispose(); } catch { }
                    continue;
                }
                string addrKey = le.BluetoothAddress.ToString("X12");
                DeviceRecord? rec;
                lock (_gate) rec = _byAddress.TryGetValue(addrKey, out var r) ? r : null;
                if (rec == null)
                {
                    rec = _byAddress.Values.FirstOrDefault(r => r.Address == le.BluetoothAddress);
                }
                if (rec == null)
                {
                    rec = new DeviceRecord
                    {
                        Address = le.BluetoothAddress,
                        Info = new DeviceInfo
                        {
                            Id = "le:" + addrKey,
                            Name = name,
                            Address = addrKey,
                            Brand = brand,
                            Category = category,
                            KindHint = "le"
                        }
                    };
                    _byAddress[addrKey] = rec;
                }
                rec.Le = le;
                rec.HasLe = true;
                if (string.IsNullOrWhiteSpace(rec.Info.Name) || rec.Info.KindHint == "le")
                {
                    rec.Info.Name = name;
                    rec.Info.Brand = brand;
                    rec.Info.Category = category;
                }
                rec.Info.KindHint = rec.HasClassic && rec.HasLe ? "dual" : (rec.HasLe ? "le" : "classic");
                try { le.ConnectionStatusChanged += OnLeStatusChanged; } catch { }
                leCount++;
            }
        }
        catch (Exception ex) { Log.Write("枚举 BLE 蓝牙失败: " + ex.Message); }

        lock (_gate)
        {
            foreach (var r in _byAddress.Values) r.Info.IsConnected = false;
        }
        await _dispatcher.InvokeAsync(() =>
        {
            foreach (var r in _byAddress.Values)
            {
                r.Info.StatusText = "未连接";
                Devices.Add(r.Info);
            }
        });
        _lastScanInfo = $"已配对：经典 {classicCount} 个 · BLE {leCount} 个";
        Log.Write("蓝牙枚举完成: " + _lastScanInfo);
        DevicesChanged?.Invoke();
    }

    private void OnClassicStatusChanged(BluetoothDevice sender, object args) => RequestPoll();
    private void OnLeStatusChanged(BluetoothLEDevice sender, object args) => RequestPoll();

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (!_paused)
            {
                try { await PollAsync(); } catch (Exception ex) { Log.Write("轮询异常: " + ex.Message); }
            }
            int wait = _paused ? 9000 : (_visible ? 2600 : 6500);
            try { await _wake.WaitAsync(wait, ct); } catch (OperationCanceledException) { break; }
        }
    }

    private async Task PollAsync()
    {
        if (_paused) return;
        if (!await _pollLock.WaitAsync(0)) return;
        try
        {
            var now = DateTime.UtcNow;
            List<DeviceRecord> records;
            lock (_gate) records = _byAddress.Values.ToList();

            foreach (var rec in records)
            {
                if (rec.IsAirPods)
                {
                    bool alive = (now - rec.LastSeenUtc).TotalSeconds < 40;
                    if (rec.Info.IsConnected != alive)
                        ApplyConnection(rec, alive);
                    continue;
                }
                bool connected = false;
                try
                {
                    if (rec.Classic != null && rec.Classic.ConnectionStatus == BluetoothConnectionStatus.Connected) connected = true;
                    if (!connected && rec.Le != null && rec.Le.ConnectionStatus == BluetoothConnectionStatus.Connected) connected = true;
                }
                catch { connected = false; }

                if (rec.Info.IsConnected != connected)
                    ApplyConnection(rec, connected);

                if (connected && (rec.LastBatteryUtc == DateTime.MinValue || (now - rec.LastBatteryUtc).TotalSeconds > 75))
                {
                    if (!rec.BatteryBusy)
                    {
                        rec.LastBatteryUtc = now;
                        rec.BatteryBusy = true;
                        _ = Task.Run(() => RefreshBatteryAsync(rec));
                    }
                }
            }
            _firstPollDone = true;
        }
        finally
        {
            _pollLock.Release();
        }
    }

    private void ApplyConnection(DeviceRecord rec, bool connected)
    {
        bool isFirst = !_firstPollDone;
        rec.Info.IsConnected = connected;
        rec.Info.StatusText = connected ? "已连接" : "未连接";
        if (connected)
        {
            rec.Info.UpdatedAt = DateTime.Now;
            rec.LastSeenUtc = DateTime.UtcNow;
            rec.LastBatteryUtc = DateTime.MinValue; // 触发立即读电量
        }
        else
        {
            rec.LastBatteryUtc = DateTime.MinValue;
        }
        bool was = rec.LastConnected;
        rec.LastConnected = connected;
        _dispatcher.BeginInvoke(() =>
        {
            DevicesChanged?.Invoke();
            if (isFirst) return;
            if (connected && !was)
            {
                if (rec.Info.Parts.Count > 0 && rec.IsAirPods) rec.Info.NotifyBatteryChanged();
                DeviceConnected?.Invoke(rec.Info);
            }
            else if (!connected && was)
            {
                DeviceDisconnected?.Invoke(rec.Info);
            }
        });
    }

    private void OnAirPodsReading(AirPodsReading reading)
    {
        DeviceRecord? rec;
        bool created = false;
        lock (_gate)
        {
            string key = "AP:" + reading.Address;
            if (!_byAddress.TryGetValue(key, out rec))
            {
                rec = new DeviceRecord
                {
                    Address = 0,
                    LastSeenUtc = DateTime.UtcNow,
                    Info = new DeviceInfo
                    {
                        Id = "airpods:" + reading.Address,
                        Name = reading.Model,
                        Address = reading.Address,
                        Brand = "apple",
                        Category = "earbuds",
                        KindHint = "airpods",
                        Source = "AirPods 广播",
                        StatusText = "已感应"
                    }
                };
                _byAddress[key] = rec;
                created = true;
            }
        }
        rec.LastSeenUtc = DateTime.UtcNow;
        rec.Info.Name = reading.Model;

        _dispatcher.BeginInvoke(() =>
        {
            bool wasConnected = rec.LastConnected;
            rec.LastConnected = true;
            if (created) Devices.Add(rec.Info);
            rec.Info.Name = reading.Model;
            rec.Info.IsConnected = true;
            rec.Info.StatusText = "已感应";
            rec.Info.UpdatedAt = DateTime.Now;
            rec.Info.Source = "AirPods 广播";
            var parts = new List<BatteryPart>();
            if (reading.Left.HasValue) parts.Add(new BatteryPart { Label = "左", Level = reading.Left, Charging = reading.LeftCharging });
            if (reading.Right.HasValue) parts.Add(new BatteryPart { Label = "右", Level = reading.Right, Charging = reading.RightCharging });
            if (reading.Case.HasValue) parts.Add(new BatteryPart { Label = "仓", Level = reading.Case, Charging = reading.CaseCharging });
            rec.Info.Parts.Clear();
            foreach (var p in parts) rec.Info.Parts.Add(p);
            rec.Info.NotifyBatteryChanged();
            if (!wasConnected && _firstPollDone)
                DeviceConnected?.Invoke(rec.Info);
            DevicesChanged?.Invoke();
        });
    }

    private async Task RefreshBatteryAsync(DeviceRecord rec)
    {
        try
        {
            if (!rec.Info.IsConnected)
            {
                // 断开时仅保留连接状态，清空陈旧电量
                _dispatcher.BeginInvoke(() =>
                {
                    if (!rec.Info.IsConnected)
                    {
                        rec.Info.Parts.Clear();
                        rec.Info.NotifyBatteryChanged();
                    }
                });
                return;
            }
            List<BatteryPart>? parts = null;
            string source = "";
            var info = rec.Info;

            if (DeviceClassifier.IsHuaweiFamily(info.Brand) && info.Category == "earbuds")
            {
                var dev = await GetClassicAsync(rec);
                if (dev != null)
                {
                    parts = await HonorBatteryReader.ReadAsync(dev);
                    if (parts != null) source = "HONOR 私有协议";
                }
                if (parts == null && rec.Le != null)
                {
                    parts = await GattBatteryReader.ReadAsync(rec.Address, rec.Le);
                    if (parts != null) source = "BLE GATT";
                }
            }
            else if (info.Brand == "sony" && info.Category == "headphones")
            {
                var dev = await GetClassicAsync(rec);
                if (dev != null)
                {
                    parts = await SonyBatteryReader.ReadAsync(dev);
                    if (parts != null) source = "Sony MDR 协议";
                }
                if (parts == null && rec.Le != null)
                {
                    parts = await GattBatteryReader.ReadAsync(rec.Address, rec.Le);
                    if (parts != null) source = "BLE GATT";
                }
            }
            else if (info.Brand == "apple")
            {
                parts = null;
            }
            else
            {
                if (rec.Le != null)
                {
                    parts = await GattBatteryReader.ReadAsync(rec.Address, rec.Le);
                    if (parts != null) source = "BLE GATT";
                }
            }

            if (parts != null)
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    if (!rec.Info.IsConnected) return;
                    rec.Info.Parts.Clear();
                    foreach (var p in parts) rec.Info.Parts.Add(p);
                    rec.Info.Source = source;
                    rec.Info.StatusText = "实时电量";
                    rec.Info.UpdatedAt = DateTime.Now;
                    rec.Info.NotifyBatteryChanged();
                    DevicesChanged?.Invoke();
                });
            }
            else
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    if (rec.Info.Parts.Count == 0)
                    {
                        rec.Info.Source = "";
                        rec.Info.NotifyBatteryChanged();
                    }
                });
            }
        }
        catch (Exception ex)
        {
            Log.Write("刷新电量异常: " + ex.Message);
        }
        finally
        {
            rec.BatteryBusy = false;
        }
    }

    private async Task<BluetoothDevice?> GetClassicAsync(DeviceRecord rec)
    {
        if (rec.Classic != null) return rec.Classic;
        try { return await BluetoothDevice.FromBluetoothAddressAsync(rec.Address); }
        catch { return null; }
    }

    /// <summary>供设置页“刷新设备”立即触发一次扫描。</summary>
    public async Task RefreshNowAsync()
    {
        await PollAsync();
        RequestPoll();
    }

    /// <summary>产生一个“动效预览”设备，不写入真实设备列表。</summary>
    public DeviceInfo MakeDemoDevice(string category)
    {
        var demo = new DeviceInfo { IsDemo = true, IsConnected = true, Id = "demo:" + category, StatusText = "动效预览", Source = "预览" };
        switch (category)
        {
            case "earbuds":
                demo.Name = "HONOR Earbuds Clip"; demo.Brand = "honor"; demo.Category = "earbuds";
                demo.Parts.Add(new BatteryPart { Label = "左", Level = 100 });
                demo.Parts.Add(new BatteryPart { Label = "右", Level = 100 });
                demo.Parts.Add(new BatteryPart { Label = "仓", Level = 85 });
                break;
            case "headphones":
                demo.Name = "WH-1000XM6"; demo.Brand = "sony"; demo.Category = "headphones";
                demo.Parts.Add(new BatteryPart { Label = "电量", Level = 82 });
                break;
            case "controller":
                demo.Name = "DualSense Wireless Controller"; demo.Brand = "playstation"; demo.Category = "controller";
                demo.Parts.Add(new BatteryPart { Label = "电量", Level = 76 });
                break;
            case "mouse":
                demo.Name = "ROG GIII WIRELESS AIMPOINT"; demo.Brand = "rog"; demo.Category = "mouse";
                demo.Parts.Add(new BatteryPart { Label = "电量", Level = 64 });
                break;
            case "airpods":
                demo.Name = "AirPods Pro 2"; demo.Brand = "apple"; demo.Category = "earbuds";
                demo.Parts.Add(new BatteryPart { Label = "左", Level = 80 });
                demo.Parts.Add(new BatteryPart { Label = "右", Level = 80 });
                demo.Parts.Add(new BatteryPart { Label = "仓", Level = 70 });
                break;
            default:
                demo.Name = "K75 5.0"; demo.Brand = "keychron"; demo.Category = "keyboard";
                demo.Parts.Add(new BatteryPart { Label = "电量", Level = 90 });
                break;
        }
        demo.NotifyBatteryChanged();
        return demo;
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        _airPods.Reading -= OnAirPodsReading;
        _airPods.Dispose();
        lock (_gate)
        {
            foreach (var r in _byAddress.Values)
            {
                try { if (r.Classic != null) { r.Classic.ConnectionStatusChanged -= OnClassicStatusChanged; r.Classic.Dispose(); } } catch { }
                try { if (r.Le != null) { r.Le.ConnectionStatusChanged -= OnLeStatusChanged; r.Le.Dispose(); } } catch { }
            }
        }
    }
}