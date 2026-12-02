namespace MediaEngine.Api.Services.LiveTv;

/// <summary>Lists the USB devices on this computer. A seam: the tests use a fake, and an operating system the Engine cannot scan reports so.</summary>
internal interface IUsbDeviceLister
{
    /// <summary>False when the Engine cannot scan USB devices on this operating system.</summary>
    bool CanScan { get; }

    IReadOnlyList<UsbDevice> List();
}
