using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Agc.App;

public sealed class DeviceManager : IDisposable
{
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly NotificationClient _notifications = new();

    public event Action? DevicesChanged;

    public DeviceManager()
    {
        _notifications.Changed += () => DevicesChanged?.Invoke();
        _enumerator.RegisterEndpointNotificationCallback(_notifications);
    }

    public static bool IsCableOutputName(string name)
        => !string.IsNullOrWhiteSpace(name) &&
           name.Contains("CABLE Output", StringComparison.OrdinalIgnoreCase);

    public bool IsVirtualCablePresent() => GetVirtualCableDevice() != null;

    public MMDevice? GetVirtualCableDevice()
    {
        foreach (var dev in _enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            if (IsCableOutputName(dev.FriendlyName)) return dev;
        return null;
    }

    public IEnumerable<MMDevice> GetRenderDevices()
        => _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);

    public MMDevice? GetDefaultRenderDevice()
    {
        try { return _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); }
        catch (Exception) { return null; }
    }

    public void SetDefaultPlaybackDevice(string deviceId) => PolicyConfigClient.SetDefaultPlaybackDevice(deviceId);

    public void Dispose() => _enumerator.UnregisterEndpointNotificationCallback(_notifications);

    private sealed class NotificationClient : IMMNotificationClient
    {
        public event Action? Changed;
        public void OnDeviceStateChanged(string deviceId, DeviceState newState) => Changed?.Invoke();
        public void OnDeviceAdded(string deviceId) => Changed?.Invoke();
        public void OnDeviceRemoved(string deviceId) => Changed?.Invoke();
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) => Changed?.Invoke();
        public void OnPropertyValueChanged(string deviceId, PropertyKey key) { }
    }
}
