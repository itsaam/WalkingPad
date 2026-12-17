using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace WalkingPad;

internal sealed record PadCandidate(ulong Address, BluetoothAddressType AddressType, string Name, string Protocol, short Rssi)
{
    public override string ToString() => $"{Name}  ·  {Protocol}";
}

internal readonly record struct PadReading(PadSample Sample, DateTimeOffset ReceivedAt);

internal interface IPad : IAsyncDisposable
{
    string Name { get; }
    PadFamily Family { get; }
    SpeedRange? Limits { get; }
    bool CanMove { get; }
    bool CanStop { get; }
    bool TryRead(out PadReading reading);
    Task PollAsync();
    Task StartAsync(int speed, CancellationToken token);
    Task StopAsync(bool pause);
    Task SetSpeedAsync(int speed, CancellationToken token);
}

internal sealed class PadConnection : IPad
{
    private static readonly Guid ClassicService = Uuid(0xFE00);
    private static readonly Guid FtmsService = Uuid(0x1826);
    private static readonly Guid KingSmithNew = Uuid(0x1234);
    private static readonly Guid FitShow = Uuid(0xFFF0);
    private readonly BluetoothLEDevice device;
    private readonly GattSession session;
    private readonly GattDeviceService service;
    private readonly GattCharacteristic updates;
    private GattCharacteristic? commands;
    private readonly SemaphoreSlim operation = new(1, 1);
    private readonly Channel<PadReading> readings = Channel.CreateBounded<PadReading>(
        new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private volatile TaskCompletionSource<byte[]>? pendingReply;
    private volatile byte requestedOpcode;
    private volatile bool disposed;
    private int closing;
    private bool requestControl = true;
    private bool controlUncertain;

    private PadConnection(BluetoothLEDevice device, GattSession session, GattDeviceService service, GattCharacteristic updates,
        GattCharacteristic? commands, PadCandidate candidate, PadFamily family, SpeedRange? limits)
    {
        this.device = device;
        this.session = session;
        this.service = service;
        this.updates = updates;
        this.commands = commands;
        Family = family;
        Limits = limits;
        Name = string.IsNullOrWhiteSpace(device.Name) ? candidate.Name : device.Name;
    }

    public string Name { get; }
    public PadFamily Family { get; }
    public SpeedRange? Limits { get; }
    public bool CanMove => commands is not null && Limits is not null && !controlUncertain;
    public bool CanStop => commands is not null;
    public bool TryRead(out PadReading reading) => readings.Reader.TryRead(out reading);

    public static async Task<IReadOnlyList<PadCandidate>> ScanAsync(CancellationToken token)
    {
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        var seen = new ConcurrentDictionary<ulong, PadCandidate>();
        watcher.Received += (_, e) =>
        {
            string name = e.Advertisement.LocalName;
            var advertised = e.Advertisement.ServiceUuids;
            string hint = advertised.Contains(ClassicService) ? "WalkingPad classique" :
                advertised.Contains(FtmsService) ? "FTMS" :
                advertised.Contains(KingSmithNew) ? "KingSmith récent" :
                advertised.Contains(FitShow) ? "FitShow" : "À identifier";
            if (name.Length == 0 && hint == "À identifier") return;
            var candidate = new PadCandidate(e.BluetoothAddress, e.BluetoothAddressType, name, hint, e.RawSignalStrengthInDBm);
            seen.AddOrUpdate(e.BluetoothAddress, candidate, (_, existing) => candidate with
            {
                Name = name.Length == 0 ? existing.Name : name,
                Protocol = hint == "À identifier" ? existing.Protocol : hint,
                AddressType = candidate.AddressType == BluetoothAddressType.Unspecified ? existing.AddressType : candidate.AddressType
            });
        };
        var scanFailure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.Stopped += (_, e) =>
        {
            if (e.Error != BluetoothError.Success)
                scanFailure.TrySetException(new InvalidOperationException($"Bluetooth indisponible ({e.Error})."));
        };
        watcher.Start();
        try { await await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(4), token), scanFailure.Task); }
        finally { watcher.Stop(); }
        return seen.Values
            .Select(c => c.Name.Length == 0 ? c with { Name = $"Tapis {c.Address & 0xFFFF:X4}" } : c)
            .OrderByDescending(c => c.Protocol != "À identifier" || c.Name.Contains("WalkingPad", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(c => c.Rssi).ToArray();
    }

    public static async Task<IPad> ConnectAsync(PadCandidate candidate)
    {
        var device = candidate.AddressType is BluetoothAddressType.Public or BluetoothAddressType.Random
            ? await BluetoothLEDevice.FromBluetoothAddressAsync(candidate.Address, candidate.AddressType)
            : await BluetoothLEDevice.FromBluetoothAddressAsync(candidate.Address);
        if (device is null) throw new InvalidOperationException("Tapis introuvable. Relance la recherche.");
        GattSession? connection = null;
        bool attached = false;
        bool recognized = false;
        string? failure = null;
        try
        {
            connection = await GattSession.FromDeviceIdAsync(device.BluetoothDeviceId);
            if (connection is null) throw new InvalidOperationException("Windows ne peut pas ouvrir de session Bluetooth avec ce tapis.");
            if (connection.CanMaintainConnection) connection.MaintainConnection = true;
            Guid? advertised = candidate.Protocol switch
            {
                "WalkingPad classique" => ClassicService,
                "FTMS" => FtmsService,
                _ => null
            };
            foreach (var cache in new[] { BluetoothCacheMode.Cached, BluetoothCacheMode.Uncached })
            {
                var found = advertised is { } uuid
                    ? await device.GetGattServicesForUuidAsync(uuid, cache)
                    : await device.GetGattServicesAsync(cache);
                GattDeviceService? usedService = null;
                try
                {
                    if (found.Status != GattCommunicationStatus.Success)
                    {
                        failure = DescribeGattFailure(found.Status, "Recherche du service");
                        continue;
                    }
                    var supported = found.Services.Where(s => s.Uuid == ClassicService || s.Uuid == FtmsService)
                        .OrderByDescending(s => s.Uuid == FtmsService);
                    foreach (var service in supported)
                    {
                        recognized = true;
                        PadConnection? pad;
                        string? issue;
                        try { (pad, issue) = await OpenServiceAsync(device, connection, service, candidate, cache); }
                        catch (COMException e)
                        {
                            System.Diagnostics.Debug.WriteLine($"GATT {service.Uuid}, {cache}: {e}");
                            failure = "Windows n’a pas pu ouvrir le service Bluetooth.";
                            continue;
                        }
                        if (pad is null)
                        {
                            failure = issue;
                            continue;
                        }
                        usedService = service;
                        attached = true;
                        return pad;
                    }
                }
                finally
                {
                    foreach (var service in found.Services)
                        if (!ReferenceEquals(service, usedService)) service.Dispose();
                }
            }
            if (recognized || advertised is not null || failure is not null)
                throw new InvalidOperationException(
                    (failure ?? "Le service Bluetooth annoncé ne répond pas.") + " Ferme Belt Control et KS Fit, puis réessaie.");
            throw new NotSupportedException($"{candidate.Protocol} : aucun service WalkingPad classique ou FTMS trouvé.");
        }
        finally
        {
            if (!attached)
            {
                if (connection is { CanMaintainConnection: true }) connection.MaintainConnection = false;
                connection?.Dispose();
                device.Dispose();
            }
        }
    }

    private static async Task<(PadConnection? Pad, string? Issue)> OpenServiceAsync(BluetoothLEDevice device,
        GattSession connection, GattDeviceService service, PadCandidate candidate, BluetoothCacheMode cache)
    {
        var family = service.Uuid == ClassicService ? PadFamily.Classic : PadFamily.Ftms;
        // Explicit shared access avoids the implicit exclusive open of GetCharacteristicsAsync.
        var access = await service.OpenAsync(GattSharingMode.SharedReadAndWrite);
        if (access is not (GattOpenStatus.Success or GattOpenStatus.AlreadyOpened))
            return (null, access switch
            {
                GattOpenStatus.SharingViolation => "Le service Bluetooth est déjà utilisé.",
                GattOpenStatus.AccessDenied => "Windows refuse l’accès au service Bluetooth.",
                _ => $"Ouverture du service Bluetooth impossible ({access})."
            });
        var result = await service.GetCharacteristicsAsync(cache);
        if (result.Status != GattCommunicationStatus.Success)
            return (null, DescribeGattFailure(result.Status, "Lecture des canaux Bluetooth"));
        var updates = result.Characteristics.FirstOrDefault(c =>
            c.Uuid == Uuid(family == PadFamily.Classic ? 0xFE01 : 0x2ACD));
        var commands = result.Characteristics.FirstOrDefault(c =>
            c.Uuid == Uuid(family == PadFamily.Classic ? 0xFE02 : 0x2AD9) &&
            (c.CharacteristicProperties & (family == PadFamily.Classic
                ? GattCharacteristicProperties.Write | GattCharacteristicProperties.WriteWithoutResponse
                : GattCharacteristicProperties.Write)) != 0);
        if (updates is null || family == PadFamily.Classic && commands is null)
            return (null, "Canal de mesure ou de commande introuvable.");

        SpeedRange? limits = family == PadFamily.Classic ? SpeedRange.Classic : null;
        if (family == PadFamily.Ftms && result.Characteristics.FirstOrDefault(c => c.Uuid == Uuid(0x2AD4)) is { } range)
        {
            var read = await range.ReadValueAsync(cache);
            if (read.Status == GattCommunicationStatus.Success) limits = SpeedRange.FromFtms(ToBytes(read.Value));
        }

        var pad = new PadConnection(device, connection, service, updates, commands, candidate, family, limits);
        updates.ValueChanged += pad.DataChanged;
        if (family == PadFamily.Ftms && commands is not null)
        {
            commands.ValueChanged += pad.ReplyChanged;
            if (!await SubscribeAsync(commands, indicate: true))
            {
                commands.ValueChanged -= pad.ReplyChanged;
                pad.commands = null;
            }
        }
        if (await SubscribeAsync(updates, indicate: false)) return (pad, null);
        updates.ValueChanged -= pad.DataChanged;
        if (commands is not null) commands.ValueChanged -= pad.ReplyChanged;
        return (null, "Le tapis refuse l’envoi des mesures Bluetooth.");
    }

    private static string DescribeGattFailure(GattCommunicationStatus status, string stage) => status switch
    {
        GattCommunicationStatus.Unreachable => $"{stage} : le tapis ne répond pas.",
        GattCommunicationStatus.AccessDenied => $"{stage} : Windows refuse l’accès.",
        _ => $"{stage} impossible ({status})."
    };

    public async Task PollAsync()
    {
        if (Family != PadFamily.Classic || disposed || !operation.Wait(0)) return;
        try { await WriteAsync(PadProtocol.ClassicCommand(0x00)); }
        finally { operation.Release(); }
    }

    public async Task StartAsync(int speed, CancellationToken token)
    {
        speed = BoundSpeed(speed);
        await operation.WaitAsync(token);
        try
        {
            if (Family == PadFamily.Classic)
            {
                // Wake the manual controller before issuing the documented start sequence.
                await WriteAsync(PadProtocol.ClassicCommand(0x00), token);
                await Task.Delay(140, token);
                await WriteAsync(PadProtocol.ClassicCommand(0x02, 0x01), token);
                await Task.Delay(450, token);
                await WriteAsync(PadProtocol.ClassicCommand(0x04, 0x01), token);
                await Task.Delay(350, token);
                await WriteAsync(PadProtocol.ClassicCommand(0x01, (byte)(speed / 10)), token);
            }
            else
            {
                await OwnFtmsAsync(token);
                // The selected target must be accepted before a possibly higher stored target can start the belt.
                await FtmsAsync(PadProtocol.FtmsTargetSpeed(speed), token);
                await FtmsAsync([0x07], token);
            }
        }
        finally { operation.Release(); }
    }

    public async Task StopAsync(bool pause)
    {
        await operation.WaitAsync();
        try
        {
            if (Family == PadFamily.Classic)
                await WriteAsync(PadProtocol.ClassicCommand(0x01));
            else
            {
                await OwnFtmsAsync(CancellationToken.None);
                try { await FtmsAsync([0x08, pause ? (byte)0x02 : (byte)0x01], CancellationToken.None); }
                catch (FtmsRejected e) when (pause && e.Result is 0x02 or 0x03)
                {
                    await FtmsAsync([0x08, 0x01], CancellationToken.None);
                }
                requestControl = true;
            }
        }
        finally { operation.Release(); }
    }

    public async Task SetSpeedAsync(int speed, CancellationToken token)
    {
        speed = BoundSpeed(speed);
        await operation.WaitAsync(token);
        try
        {
            if (Family == PadFamily.Classic)
                await WriteAsync(PadProtocol.ClassicCommand(0x01, (byte)(speed / 10)), token);
            else
            {
                await OwnFtmsAsync(token);
                await FtmsAsync(PadProtocol.FtmsTargetSpeed(speed), token);
            }
        }
        finally { operation.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref closing, 1) != 0) return;
        disposed = true;
        pendingReply?.TrySetCanceled();
        await operation.WaitAsync();
        try
        {
            updates.ValueChanged -= DataChanged;
            if (commands is not null) commands.ValueChanged -= ReplyChanged;
            readings.Writer.TryComplete();
            if (session.CanMaintainConnection) session.MaintainConnection = false;
            service.Dispose();
            session.Dispose();
            device.Dispose();
        }
        finally { operation.Release(); }
    }

    private void DataChanged(GattCharacteristic _, GattValueChangedEventArgs e)
    {
        if (disposed) return;
        var bytes = ToBytes(e.CharacteristicValue);
        var sample = Family == PadFamily.Classic ? PadProtocol.ParseClassic(bytes) : PadProtocol.ParseFtms(bytes);
        if (sample is { } data) readings.Writer.TryWrite(new(data, e.Timestamp));
    }

    private void ReplyChanged(GattCharacteristic _, GattValueChangedEventArgs e)
    {
        byte[] bytes = ToBytes(e.CharacteristicValue);
        if (bytes.Length >= 3 && bytes[0] == 0x80 && bytes[1] == requestedOpcode)
            pendingReply?.TrySetResult(bytes);
    }

    private async Task OwnFtmsAsync(CancellationToken token)
    {
        if (!requestControl) return;
        await FtmsAsync([0x00], token);
        requestControl = false;
    }

    private async Task FtmsAsync(byte[] payload, CancellationToken token)
    {
        var reply = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        requestedOpcode = payload[0];
        pendingReply = reply;
        try
        {
            await WriteAsync(payload, token);
            byte[] answer = await reply.Task.WaitAsync(TimeSpan.FromSeconds(4), token);
            if (answer[2] == 0x05) requestControl = true;
            if (answer[2] != 0x01) throw new FtmsRejected(answer[2]);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            controlUncertain = true;
            throw;
        }
        finally { pendingReply = null; }
    }

    private async Task WriteAsync(byte[] payload, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(disposed, this);
        if (commands is null) throw new InvalidOperationException("Ce tapis ne permet pas la commande Bluetooth.");
        var writeType = Family == PadFamily.Classic &&
            commands.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse)
                ? GattWriteOption.WriteWithoutResponse : GattWriteOption.WriteWithResponse;
        using var buffer = new DataWriter();
        buffer.WriteBytes(payload);
        var result = await commands.WriteValueWithResultAsync(buffer.DetachBuffer(), writeType);
        if (result.Status != GattCommunicationStatus.Success)
            throw new InvalidOperationException($"Ordre Bluetooth non acquitté ({result.Status}).");
    }

    private int BoundSpeed(int speed) => CanMove && Limits is { } limits
        ? limits.Fit(speed) : throw new InvalidOperationException("Plage de vitesse inconnue.");

    private static async Task<bool> SubscribeAsync(GattCharacteristic characteristic, bool indicate)
    {
        var properties = characteristic.CharacteristicProperties;
        if (indicate && !properties.HasFlag(GattCharacteristicProperties.Indicate)) return false;
        bool notify = !indicate && properties.HasFlag(GattCharacteristicProperties.Notify);
        if (!notify && !properties.HasFlag(GattCharacteristicProperties.Indicate)) return false;
        return await characteristic.WriteClientCharacteristicConfigurationDescriptorAsync(notify
            ? GattClientCharacteristicConfigurationDescriptorValue.Notify
            : GattClientCharacteristicConfigurationDescriptorValue.Indicate) == GattCommunicationStatus.Success;
    }

    private static byte[] ToBytes(IBuffer value)
    {
        using var reader = DataReader.FromBuffer(value);
        var bytes = new byte[reader.UnconsumedBufferLength];
        reader.ReadBytes(bytes);
        return bytes;
    }

    private static Guid Uuid(int id) => Guid.Parse($"0000{id:x4}-0000-1000-8000-00805f9b34fb");

    private sealed class FtmsRejected(byte result) : InvalidOperationException($"Ordre refusé par le tapis (FTMS {result:X2}).")
    {
        public byte Result { get; } = result;
    }
}
