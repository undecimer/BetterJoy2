using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BetterJoy.Controller.Switch2;
using BetterJoy.Logging;
using Tmds.DBus.Protocol;

namespace BetterJoy.Linux.Switch2.Ble;

public sealed record BleAdvertisementHit(string Address, ushort ProductId, bool IsPairingAd, byte[]? ReconnectMac);
public sealed record KnownBleController(string Address, ushort ProductId, string Name, DateTime LastSeenUtc);

/// <summary>
/// Pure-.NET BlueZ D-Bus LE advertisement scanner (via Tmds.DBus.Protocol).
/// Handles missing Bluetooth adapters gracefully and persists bonded Switch 2 devices.
/// </summary>
public sealed class LinuxBleScanner : IDisposable
{
    private const string BleMonAppPath = "/io/github/undecimer/BetterJoy2/blemon";
    private const string BleMonObjPath = "/io/github/undecimer/BetterJoy2/blemon/ns2";
    private const string BleMonManagerIface = "org.bluez.AdvertisementMonitorManager1";
    private const string BleMonIface = "org.bluez.AdvertisementMonitor1";

    private readonly ILogger? _logger;
    private readonly string _knownDevicesPath;
    private readonly object _knownLock = new();
    private readonly Dictionary<string, KnownBleController> _known = new(StringComparer.OrdinalIgnoreCase);

    private Connection? _conn;
    private string? _adapterPath;
    private string? _adapterMac;
    private IDisposable? _addedSub;
    private IDisposable? _propsSub;
    private bool _monHandlersAdded;
    private bool _monRegistered;
    private bool _discovering;
    private bool _disposed;

    public bool AdapterAvailable => !string.IsNullOrEmpty(_adapterPath) && !string.IsNullOrEmpty(_adapterMac);
    public string? AdapterPath => _adapterPath;
    public string? AdapterMac => _adapterMac;
    public bool SupportsAdvertisementMonitor { get; private set; }
    public bool UsingAdvertisementMonitor => _monRegistered;

    public event Action<BleAdvertisementHit>? Switch2Detected;

    public LinuxBleScanner(ILogger? logger = null, string? knownDevicesPath = null)
    {
        _logger = logger;
        var configDir = Path.Combine(
            Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
            "betterjoy");
        _knownDevicesPath = knownDevicesPath ?? Path.Combine(configDir, "known_ble_devices.json");
        LoadKnownDevices();
    }

    public static bool HasSystemBluetoothAdapter()
    {
        const string btClass = "/sys/class/bluetooth";
        if (!Directory.Exists(btClass)) return false;
        return Directory.EnumerateFileSystemEntries(btClass).Any(e => Path.GetFileName(e).StartsWith("hci", StringComparison.Ordinal));
    }

    public static bool TryParseNintendoManufacturerData(ReadOnlySpan<byte> data, out ushort vendorId, out ushort productId, out bool isPairingAd, out byte[]? reconnectMac)
    {
        vendorId = 0;
        productId = 0;
        isPairingAd = false;
        reconnectMac = null;

        if (data.Length < 7) return false;
        vendorId = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(3, 2));
        productId = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(5, 2));
        if (vendorId != Ns2Protocol.VendorId || !Ns2Protocol.IsSwitch2Pid(productId))
        {
            return false;
        }

        if (data.Length >= 16)
        {
            var mac = data.Slice(10, 6).ToArray();
            reconnectMac = mac;
            isPairingAd = mac.All(b => b == 0);
        }
        else
        {
            isPairingAd = true;
        }

        return true;
    }

    public IReadOnlyList<KnownBleController> GetKnownDevices()
    {
        lock (_knownLock) return [.. _known.Values];
    }

    public void RememberDevice(string address, ushort productId, string name)
    {
        lock (_knownLock)
        {
            _known[address] = new KnownBleController(address.ToUpperInvariant(), productId, name, DateTime.UtcNow);
            SaveKnownDevicesUnsafe();
        }
    }

    public async Task<bool> InitializeAsync(CancellationToken ct = default)
    {
        if (!HasSystemBluetoothAdapter())
        {
            _adapterPath = null;
            _adapterMac = null;
            return false;
        }

        try
        {
            if (_conn == null)
            {
                _conn = new Connection(Address.System!);
                await _conn.ConnectAsync().ConfigureAwait(false);
            }

            var objects = await _conn.CallMethodAsync(CreateGetManagedObjectsMessage(_conn), (m, _) => ReadAdapterInfo(m)).ConfigureAwait(false);
            if (objects.Path == null || objects.Mac == null)
            {
                return false;
            }

            _adapterPath = objects.Path;
            _adapterMac = objects.Mac;
            SupportsAdvertisementMonitor = objects.HasAdvMonitor;
            return true;
        }
        catch (Exception e)
        {
            _logger?.Log($"BlueZ D-Bus init failed: {e.Message}", LogLevel.Debug);
            return false;
        }
    }

    private static MessageBuffer CreateGetManagedObjectsMessage(Connection conn)
    {
        using var writer = conn.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: "org.bluez",
            path: "/",
            @interface: "org.freedesktop.DBus.ObjectManager",
            member: "GetManagedObjects");
        return writer.CreateMessage();
    }

    private static MessageBuffer CreateSetDiscoveryFilterMessage(Connection conn, string adapterPath)
    {
        using var filterWriter = conn.GetMessageWriter();
        filterWriter.WriteMethodCallHeader(
            destination: "org.bluez",
            path: adapterPath,
            @interface: "org.bluez.Adapter1",
            signature: "a{sv}",
            member: "SetDiscoveryFilter");
        var dict = filterWriter.WriteDictionaryStart();
        filterWriter.WriteDictionaryEntryStart();
        filterWriter.WriteString("Transport");
        filterWriter.WriteVariantString("le");
        filterWriter.WriteDictionaryEntryStart();
        filterWriter.WriteString("DuplicateData");
        filterWriter.WriteVariantBool(true);
        filterWriter.WriteDictionaryEnd(dict);
        return filterWriter.CreateMessage();
    }

    private static MessageBuffer CreateAdapterCallMessage(Connection conn, string adapterPath, string member)
    {
        using var writer = conn.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: "org.bluez",
            path: adapterPath,
            @interface: "org.bluez.Adapter1",
            member: member);
        return writer.CreateMessage();
    }

    private static (string? Path, string? Mac, bool HasAdvMonitor) ReadAdapterInfo(Message message)
    {
        var reader = message.GetBodyReader();
        var objectsEnd = reader.ReadDictionaryStart();
        string? foundPath = null;
        string? foundMac = null;
        bool hasAdvMon = false;

        while (reader.HasNext(objectsEnd))
        {
            var path = reader.ReadObjectPathAsString();
            var ifacesEnd = reader.ReadDictionaryStart();
            bool sawAdapterOnPath = false;
            bool sawMonOnPath = false;
            string? addrOnPath = null;
            while (reader.HasNext(ifacesEnd))
            {
                var iface = reader.ReadString();
                var propsEnd = reader.ReadDictionaryStart();
                while (reader.HasNext(propsEnd))
                {
                    var prop = reader.ReadString();
                    if (iface == "org.bluez.Adapter1" && prop == "Address")
                    {
                        var val = reader.ReadVariantValue();
                        addrOnPath = val.GetString();
                    }
                    else
                    {
                        reader.ReadVariantValue();
                    }
                }
                if (iface == "org.bluez.Adapter1")
                {
                    sawAdapterOnPath = true;
                }
                else if (iface == BleMonManagerIface)
                {
                    sawMonOnPath = true;
                }
            }
            if (sawAdapterOnPath && foundPath == null)
            {
                foundPath = path;
                foundMac = addrOnPath;
                hasAdvMon = sawMonOnPath;
            }
        }

        return (foundPath, foundMac, hasAdvMon);
    }

    private async Task EnsureSignalSubscriptionsAsync()
    {
        if (_conn == null) return;

        _addedSub ??= await _conn.AddMatchAsync(
            new MatchRule
            {
                Type = MessageType.Signal,
                Sender = "org.bluez",
                Interface = "org.freedesktop.DBus.ObjectManager",
                Member = "InterfacesAdded"
            },
            (Message m, object? _) => ReadInterfacesAdded(m),
            (Exception? _, object? __, object? ___, object? ____) => { },
            readerState: null,
            emitOnCapturedContext: false,
            flags: ObserverFlags.None).ConfigureAwait(false);

        _propsSub ??= await _conn.AddMatchAsync(
            new MatchRule
            {
                Type = MessageType.Signal,
                Sender = "org.bluez",
                Interface = "org.freedesktop.DBus.Properties",
                Member = "PropertiesChanged"
            },
            (Message m, object? _) => ReadPropertiesChanged(m),
            (Exception? _, object? __, object? ___, object? ____) => { },
            readerState: null,
            emitOnCapturedContext: false,
            flags: ObserverFlags.None).ConfigureAwait(false);
    }

    public async Task StartBackgroundScanAsync(CancellationToken ct = default)
    {
        if (!AdapterAvailable || _conn == null || _adapterPath == null) return;
        await EnsureSignalSubscriptionsAsync().ConfigureAwait(false);

        if (SupportsAdvertisementMonitor)
        {
            if (await StartPassiveMonitorAsync(ct).ConfigureAwait(false))
            {
                return;
            }
        }

        await StartDiscoveryAsync(ct).ConfigureAwait(false);
    }

    public async Task<bool> StartPassiveMonitorAsync(CancellationToken ct = default)
    {
        if (!AdapterAvailable || _conn == null || _adapterPath == null) return false;
        if (_monRegistered) return true;

        if (!_monHandlersAdded)
        {
            _conn.AddMethodHandler(new BleMonObjectManagerHandler());
            _conn.AddMethodHandler(new BleMonMonitorHandler(this));
            _monHandlersAdded = true;
        }

        try
        {
            var msg = BuildMonitorManagerMessage(_conn, _adapterPath, "RegisterMonitor");
            await _conn.CallMethodAsync(msg).ConfigureAwait(false);
            _monRegistered = true;
            _logger?.Log("Switch 2 BLE passive AdvertisementMonitor1 active (0x0553 filter).", LogLevel.Info);
            return true;
        }
        catch (Exception e)
        {
            _monRegistered = false;
            _logger?.Log($"BlueZ AdvertisementMonitor1 unavailable ({e.Message}); falling back to active LE discovery.", LogLevel.Debug);
            return false;
        }
    }

    public async Task StopPassiveMonitorAsync()
    {
        if (!_monRegistered || _conn == null || _adapterPath == null) return;
        _monRegistered = false;

        try
        {
            var msg = BuildMonitorManagerMessage(_conn, _adapterPath, "UnregisterMonitor");
            await _conn.CallMethodAsync(msg).ConfigureAwait(false);
        }
        catch { }
    }

    private static MessageBuffer BuildMonitorManagerMessage(Connection conn, string adapterPath, string member)
    {
        using var writer = conn.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: "org.bluez",
            path: adapterPath,
            @interface: BleMonManagerIface,
            signature: "o",
            member: member);
        writer.WriteObjectPath(BleMonAppPath);
        return writer.CreateMessage();
    }

    public async Task StopAllScanningAsync()
    {
        await StopDiscoveryAsync().ConfigureAwait(false);
        await StopPassiveMonitorAsync().ConfigureAwait(false);
    }

    public async Task StartDiscoveryAsync(CancellationToken ct = default)
    {
        if (!AdapterAvailable || _conn == null || _adapterPath == null) return;

        await EnsureSignalSubscriptionsAsync().ConfigureAwait(false);

        try
        {
            await _conn.CallMethodAsync(CreateSetDiscoveryFilterMessage(_conn, _adapterPath)).ConfigureAwait(false);
        }
        catch { }

        try
        {
            await _conn.CallMethodAsync(CreateAdapterCallMessage(_conn, _adapterPath, "StartDiscovery")).ConfigureAwait(false);
            _discovering = true;
        }
        catch (Exception e)
        {
            if (!e.Message.Contains("InProgress", StringComparison.OrdinalIgnoreCase))
            {
                _logger?.Log($"BlueZ StartDiscovery failed: {e.Message}", LogLevel.Debug);
            }
            else
            {
                _discovering = true;
            }
        }
    }

    public async Task RestartDiscoveryAsync(CancellationToken ct = default)
    {
        if (!AdapterAvailable) return;
        await StopDiscoveryAsync().ConfigureAwait(false);
        await Task.Delay(150, ct).ConfigureAwait(false);
        await StartDiscoveryAsync(ct).ConfigureAwait(false);
    }

    public async Task StopDiscoveryAsync()
    {
        if (!_discovering || _conn == null || _adapterPath == null) return;
        _discovering = false;

        try
        {
            await _conn.CallMethodAsync(CreateAdapterCallMessage(_conn, _adapterPath, "StopDiscovery")).ConfigureAwait(false);
        }
        catch { }
    }

    private object? ReadInterfacesAdded(Message m)
    {
        try
        {
            var reader = m.GetBodyReader();
            _ = reader.ReadObjectPathAsString();
            var ifacesEnd = reader.ReadDictionaryStart();
            while (reader.HasNext(ifacesEnd))
            {
                var iface = reader.ReadString();
                if (iface == "org.bluez.Device1")
                {
                    ParseDevice1Properties(ref reader);
                }
                else
                {
                    var skip = reader.ReadDictionaryStart();
                    while (reader.HasNext(skip))
                    {
                        _ = reader.ReadString();
                        reader.ReadVariantValue();
                    }
                }
            }
        }
        catch { }
        return null;
    }

    private object? ReadPropertiesChanged(Message m)
    {
        try
        {
            var reader = m.GetBodyReader();
            var iface = reader.ReadString();
            if (iface != "org.bluez.Device1") return null;

            var objPath = m.PathAsString ?? string.Empty;
            string? fallbackAddr = null;
            var devIdx = objPath.IndexOf("/dev_", StringComparison.Ordinal);
            if (devIdx >= 0 && objPath.Length >= devIdx + 22)
            {
                fallbackAddr = objPath.Substring(devIdx + 5, 17).Replace('_', ':');
            }

            ParseDevice1Properties(ref reader, fallbackAddr);
        }
        catch { }
        return null;
    }

    private void ParseDevice1Properties(ref Reader reader, string? fallbackAddr = null)
    {
        var propsEnd = reader.ReadDictionaryStart();
        string? addr = fallbackAddr;
        byte[]? nintendoData = null;
        var hasLiveRssi = false;

        while (reader.HasNext(propsEnd))
        {
            var key = reader.ReadString();
            if (key == "Address")
            {
                addr = reader.ReadVariantValue().GetString();
            }
            else if (key == "RSSI")
            {
                _ = reader.ReadVariantValue();
                hasLiveRssi = true;
            }
            else if (key == "ManufacturerData")
            {
                var mdVariant = reader.ReadVariantValue();
                if (mdVariant.Type == VariantValueType.Dictionary)
                {
                    foreach (var entry in mdVariant.GetDictionary<ushort, VariantValue>())
                    {
                        if (entry.Key == Ns2Protocol.BleManufacturerId && entry.Value.Type == VariantValueType.Array)
                        {
                            nintendoData = entry.Value.GetArray<byte>();
                            break;
                        }
                    }
                }
            }
            else
            {
                reader.ReadVariantValue();
            }
        }

        if (addr != null && nintendoData != null &&
            TryParseNintendoManufacturerData(nintendoData, out _, out var pid, out var isPairing, out var reconnectMac))
        {
            var upperAddr = addr.ToUpperInvariant();
            _logger?.Log($"[LinuxBLE] Adv {upperAddr} PID=0x{pid:X4} pairing={isPairing}", LogLevel.Debug);
            Switch2Detected?.Invoke(new BleAdvertisementHit(upperAddr, pid, isPairing, reconnectMac));
        }
        else if (addr != null && hasLiveRssi)
        {
            var upperAddr = addr.ToUpperInvariant();
            KnownBleController? known;
            lock (_knownLock)
            {
                _known.TryGetValue(upperAddr, out known);
            }
            if (known != null)
            {
                _logger?.Log($"[LinuxBLE] Known adv RSSI {upperAddr} PID=0x{known.ProductId:X4}", LogLevel.Debug);
                Switch2Detected?.Invoke(new BleAdvertisementHit(known.Address, known.ProductId, IsPairingAd: false, ReconnectMac: null));
            }
        }
    }

    private void LoadKnownDevices()
    {
        try
        {
            if (!File.Exists(_knownDevicesPath)) return;
            var json = File.ReadAllText(_knownDevicesPath);
            var list = JsonSerializer.Deserialize<List<KnownBleController>>(json);
            if (list == null) return;
            lock (_knownLock)
            {
                foreach (var item in list)
                {
                    _known[item.Address] = item;
                }
            }
        }
        catch { }
    }

    private void SaveKnownDevicesUnsafe()
    {
        try
        {
            var dir = Path.GetDirectoryName(_knownDevicesPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(_knownDevicesPath, JsonSerializer.Serialize(_known.Values.ToList(), new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { Task.Run(StopAllScanningAsync).Wait(300); } catch { }
        try { _addedSub?.Dispose(); } catch { }
        try { _propsSub?.Dispose(); } catch { }
        try { _conn?.Dispose(); } catch { }
    }

    private sealed class BleMonObjectManagerHandler : IMethodHandler
    {
        public string Path => BleMonAppPath;
        public bool RunMethodHandlerSynchronously(Message message) => true;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            if (context.Request.InterfaceAsString == "org.freedesktop.DBus.ObjectManager" &&
                context.Request.MemberAsString == "GetManagedObjects")
            {
                var reply = context.CreateReplyWriter("a{oa{sa{sv}}}");
                try
                {
                    var outer = reply.WriteDictionaryStart();
                    reply.WriteDictionaryEntryStart();
                    reply.WriteObjectPath(BleMonObjPath);
                    var ifaces = reply.WriteDictionaryStart();
                    reply.WriteDictionaryEntryStart();
                    reply.WriteString(BleMonIface);
                    WriteMonitorProperties(ref reply);
                    reply.WriteDictionaryEnd(ifaces);
                    reply.WriteDictionaryEnd(outer);
                    context.Reply(reply.CreateMessage());
                }
                finally
                {
                    reply.Dispose();
                }
                return ValueTask.CompletedTask;
            }

            context.ReplyError("org.freedesktop.DBus.Error.UnknownMethod", "Unknown method");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class BleMonMonitorHandler(LinuxBleScanner owner) : IMethodHandler
    {
        public string Path => BleMonObjPath;
        public bool RunMethodHandlerSynchronously(Message message) => true;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            var iface = context.Request.InterfaceAsString;
            var member = context.Request.MemberAsString;

            if (iface == "org.freedesktop.DBus.Properties")
            {
                if (member == "GetAll")
                {
                    var reply = context.CreateReplyWriter("a{sv}");
                    try
                    {
                        WriteMonitorProperties(ref reply);
                        context.Reply(reply.CreateMessage());
                    }
                    finally
                    {
                        reply.Dispose();
                    }
                    return ValueTask.CompletedTask;
                }
                if (member == "Get")
                {
                    var reader = context.Request.GetBodyReader();
                    _ = reader.ReadString();
                    var prop = reader.ReadString();
                    var reply = context.CreateReplyWriter("v");
                    try
                    {
                        if (prop == "Type")
                        {
                            reply.WriteVariantString("or_patterns");
                        }
                        else if (prop == "Patterns")
                        {
                            reply.WriteSignature("a(yyay)");
                            WriteNs2Patterns(ref reply);
                        }
                        else
                        {
                            reply.WriteVariantString(string.Empty);
                        }
                        context.Reply(reply.CreateMessage());
                    }
                    finally
                    {
                        reply.Dispose();
                    }
                    return ValueTask.CompletedTask;
                }
            }
            else if (iface == BleMonIface)
            {
                if (member == "Release")
                {
                    owner._monRegistered = false;
                }
                // DeviceFound/DeviceLost/Activate are acknowledged; actual ManufacturerData arrives via InterfacesAdded/PropertiesChanged.
                using var reply = context.CreateReplyWriter(null);
                context.Reply(reply.CreateMessage());
                return ValueTask.CompletedTask;
            }

            context.ReplyError("org.freedesktop.DBus.Error.UnknownMethod", "Unknown method");
            return ValueTask.CompletedTask;
        }
    }

    private static void WriteMonitorProperties(ref MessageWriter writer)
    {
        var props = writer.WriteDictionaryStart();
        writer.WriteDictionaryEntryStart();
        writer.WriteString("Type");
        writer.WriteVariantString("or_patterns");
        writer.WriteDictionaryEntryStart();
        writer.WriteString("Patterns");
        writer.WriteSignature("a(yyay)");
        WriteNs2Patterns(ref writer);
        writer.WriteDictionaryEnd(props);
    }

    private static void WriteNs2Patterns(ref MessageWriter writer)
    {
        // AD type 0xFF (Manufacturer Specific Data), offset 0, Nintendo Switch 2 Company ID 0x0553 (little-endian: 0x53, 0x05)
        var arr = writer.WriteArrayStart(DBusType.Struct);
        writer.WriteStructureStart();
        writer.WriteByte(0);
        writer.WriteByte(0xFF);
        var pat = writer.WriteArrayStart(DBusType.Byte);
        writer.WriteByte(0x53);
        writer.WriteByte(0x05);
        writer.WriteArrayEnd(pat);
        writer.WriteArrayEnd(arr);
    }
}
