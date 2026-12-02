using System.Globalization;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Services.LiveTv;

/// <summary>A USB device the computer sees, by its vendor and product ids (lower case hex, four digits).</summary>
internal sealed record UsbDevice(string VendorId, string ProductId);

/// <summary>Reads USB devices from the Linux device tree. Other systems cannot be scanned from the Engine yet.</summary>
internal sealed class SystemUsbDeviceLister : IUsbDeviceLister
{
    private const string LinuxUsbRoot = "/sys/bus/usb/devices";

    public bool CanScan => OperatingSystem.IsLinux() && Directory.Exists(LinuxUsbRoot);

    public IReadOnlyList<UsbDevice> List()
    {
        if (!CanScan)
        {
            return [];
        }

        var devices = new List<UsbDevice>();
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(LinuxUsbRoot))
            {
                var vendor = ReadId(Path.Combine(directory, "idVendor"));
                var product = ReadId(Path.Combine(directory, "idProduct"));
                if (vendor is not null && product is not null)
                {
                    devices.Add(new UsbDevice(vendor, product));
                }
            }
        }
        catch (IOException)
        {
            // The device tree changed while it was being read (a device was unplugged); what was read so far is the answer.
        }

        return devices;
    }

    private static string? ReadId(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim().ToLowerInvariant() : null;
        }
        catch (IOException)
        {
            // The device went away between listing and reading.
            return null;
        }
    }
}

/// <summary>
/// Which USB tuners Library supports on this operating system and which of them the computer sees (spec live-tv-and-dvr: the spec lists which are
/// supported per operating system). The supported list is only what <c>config/live_tv.json</c> says; a device not on it is never offered.
/// </summary>
internal sealed class UsbTunerService(IUsbDeviceLister lister, IConfigurationLoader configuration)
{
    public UsbTunersResponse Scan()
    {
        var supported = SupportedForThisSystem(configuration.LoadLiveTv().UsbTuners);
        var response = new UsbTunersResponse
        {
            ScanSupported = lister.CanScan,
            SupportedModels = [.. supported.Select(model => model.Name).Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)],
        };

        if (supported.Count == 0)
        {
            response.Note = "No USB tuner models are supported on this operating system yet.";
            return response;
        }

        if (!lister.CanScan)
        {
            response.Note = "Library cannot look for USB tuners on this operating system yet.";
            return response;
        }

        var seen = lister.List();
        foreach (var model in supported)
        {
            var vendor = Normalize(model.VendorId);
            var product = Normalize(model.ProductId);
            if (vendor is not null && product is not null && seen.Any(device => device.VendorId == vendor && device.ProductId == product))
            {
                response.Found.Add(new UsbTunerDto { Name = model.Name, VendorId = vendor, ProductId = product });
            }
        }

        if (response.Found.Count == 0)
        {
            response.Note = "No supported USB tuner was found. Plug it in and check again.";
        }

        return response;
    }

    private static IReadOnlyList<UsbTunerModel> SupportedForThisSystem(UsbTunerSupport support) =>
        OperatingSystem.IsWindows() ? support.Windows
        : OperatingSystem.IsMacOS() ? support.MacOs
        : OperatingSystem.IsLinux() ? support.Linux
        : [];

    private static string? Normalize(string? id) =>
        id is { Length: 4 } && int.TryParse(id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _) ? id.ToLowerInvariant() : null;
}
