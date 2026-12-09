using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace Wrist_Remote_for_Windows.Bluetooth;

/// <summary>
/// Сведения о Bluetooth-адаптере для пользователя. Их можно скопировать
/// и прислать, когда сервер не запускается или часы не видят компьютер.
/// </summary>
public static class BluetoothInfo
{
    // Свойства устройства (DEVPKEY_Device_*), у которых нет короткого имени.
    private const string ManufacturerKey = "{a45c254e-df1c-4efd-8020-67d146a850e0} 13";
    private const string DriverDateKey = "{a8b865dd-2e3d-4094-ad97-e593a70c75d6} 2";
    private const string DriverVersionKey = "{a8b865dd-2e3d-4094-ad97-e593a70c75d6} 3";
    private const string DriverProviderKey = "{a8b865dd-2e3d-4094-ad97-e593a70c75d6} 9";

    private const string DeviceInstanceIdKey = "System.Devices.DeviceInstanceId";

    // Ширина подписи, чтобы значения стояли в одну колонку.
    private const int LabelWidth = 19;

    public static async Task<string> GetReportAsync(BluetoothMouseServer server)
    {
        var report = new StringBuilder();

        var version = Assembly.GetExecutingAssembly().GetName().Version;

        report.AppendLine($"Amazfit Mouse {version?.ToString(3)}");
        report.AppendLine(
            $"Windows {Environment.OSVersion.Version}, " +
            $"{RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}");
        report.AppendLine();

        BluetoothAdapter? adapter = null;

        try
        {
            adapter = await BluetoothAdapter.GetDefaultAsync();
        }
        catch (Exception ex)
        {
            Add(report, "Adapter", $"error: {ex.Message}");
        }

        if (adapter is null)
        {
            Add(report, "Adapter", "not found");
        }
        else
        {
            await AddDeviceInfoAsync(report, adapter);

            Add(report, "Bluetooth", await GetRadioStateAsync(adapter));
            Add(report, "Low Energy", YesNo(adapter.IsLowEnergySupported));
            Add(report, "Peripheral role", YesNo(adapter.IsPeripheralRoleSupported));
            Add(report, "Central role", YesNo(adapter.IsCentralRoleSupported));
            Add(report, "Advert. offload", YesNo(adapter.IsAdvertisementOffloadSupported));
            Add(report, "Extended advert.", YesNo(adapter.IsExtendedAdvertisingSupported));
            Add(report, "Max advert. data", $"{adapter.MaxAdvertisementDataLength} bytes");
        }

        report.AppendLine();

        Add(report, "Server", server.IsRunning ? "running" : "stopped");
        Add(report, "Last advertising", FormatLastAdvertising(server));

        // Все статусы по попыткам: видно, был ли хоть раз Started.
        for (int i = 0; i < server.LastAdvertisingAttempts.Count; i++)
            Add(report, $"  attempt {i + 1}", server.LastAdvertisingAttempts[i]);

        return report.ToString().TrimEnd();
    }

    private static async Task AddDeviceInfoAsync(
        StringBuilder report,
        BluetoothAdapter adapter)
    {
        try
        {
            // adapter.DeviceId — это интерфейс адаптера. Модель и драйвер
            // хранятся у самого устройства, к нему ведёт DeviceInstanceId.
            var adapterInterface = await DeviceInformation.CreateFromIdAsync(
                adapter.DeviceId,
                new[] { DeviceInstanceIdKey },
                DeviceInformationKind.DeviceInterface);

            if (!adapterInterface.Properties.TryGetValue(DeviceInstanceIdKey, out var idValue) ||
                idValue is not string instanceId)
            {
                Add(report, "Adapter", adapterInterface.Name);
                return;
            }

            var device = await DeviceInformation.CreateFromIdAsync(
                instanceId,
                new[] { ManufacturerKey, DriverProviderKey, DriverVersionKey, DriverDateKey },
                DeviceInformationKind.Device);

            var manufacturer = GetProperty(device, ManufacturerKey);
            var driverProvider = GetProperty(device, DriverProviderKey);

            Add(report, "Adapter", device.Name);
            Add(report, "Manufacturer", manufacturer ?? "unknown");
            Add(report, "Driver", FormatDriver(device));

            // Чаще всего драйвер от того же производителя: не повторяем.
            if (driverProvider != null && driverProvider != manufacturer)
                Add(report, "Driver provider", driverProvider);

            Add(report, "Device ID", instanceId);
        }
        catch (Exception ex)
        {
            Add(report, "Adapter", $"unknown ({ex.Message})");
        }
    }

    private static async Task<string> GetRadioStateAsync(BluetoothAdapter adapter)
    {
        try
        {
            var radio = await adapter.GetRadioAsync();

            return radio?.State.ToString() ?? "no radio";
        }
        catch (Exception ex)
        {
            return $"unknown ({ex.Message})";
        }
    }

    private static string FormatDriver(DeviceInformation device)
    {
        var driver = GetProperty(device, DriverVersionKey) ?? "unknown version";

        if (device.Properties.TryGetValue(DriverDateKey, out var date) &&
            date is DateTimeOffset driverDate)
        {
            driver += $" ({driverDate:yyyy-MM-dd})";
        }

        return driver;
    }

    private static string FormatLastAdvertising(BluetoothMouseServer server)
    {
        if (server.LastAdvertisementStatus is not { } status)
            return "not started yet";

        return server.LastAdvertisementError == BluetoothError.Success
            ? status.ToString()
            : $"{status} ({server.LastAdvertisementError})";
    }

    private static string? GetProperty(DeviceInformation device, string key)
    {
        return device.Properties.TryGetValue(key, out var value)
            ? value?.ToString()
            : null;
    }

    private static string YesNo(bool value) => value ? "yes" : "no";

    private static void Add(StringBuilder report, string label, string value)
    {
        report.AppendLine($"{label + ":",-LabelWidth}{value}");
    }
}
