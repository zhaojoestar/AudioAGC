using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Agc.Audio;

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

    // ---------- 名称/ID 分类（纯逻辑，可单测） ----------

    public static bool IsCableOutputName(string name)
        => !string.IsNullOrWhiteSpace(name) &&
           name.Contains("CABLE Output", StringComparison.OrdinalIgnoreCase);

    /// 渲染侧“CABLE Input (…)”——注意不含“CABLE In 16ch”：该端点无采集侧，
    /// AGC 无法使用，不能作为“设为默认播放”的目标。
    public static bool IsCableRenderInputName(string name)
        => !string.IsNullOrWhiteSpace(name) &&
           name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase);

    /// 渲染侧路由需排除的任何 CABLE 端点（2ch/16ch 都属于虚拟线，路由回去会造成回环/死循环）
    public static bool IsCableRenderDeviceName(string name, string id)
        => (!string.IsNullOrWhiteSpace(name) && name.Contains("CABLE", StringComparison.OrdinalIgnoreCase))
           || id.Contains("vb-audio", StringComparison.OrdinalIgnoreCase);

    // ---------- 查询 ----------
    // 每次查询使用全新 MMDeviceEnumerator：共享枚举器可能持有陈旧的 COM 状态
    // （实机根因参考 SystemVolumeBinding 类注释），查询是低频路径，新枚举器可忽略开销。

    public bool IsVirtualCablePresent() => GetVirtualCableDevice() != null;

    public MMDevice? GetVirtualCableDevice()
        => Query(en => en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)
                        .FirstOrDefault(d => IsCableOutputName(d.FriendlyName)));

    /// 找出可用采集端点，并区分“未安装”与“已禁用”（声音设置里被用户/系统禁用）。
    /// 返回 (设备, 设备存在但被禁用)。
    public (MMDevice? Device, bool FoundButDisabled) FindVirtualCable()
    {
        var active = GetVirtualCableDevice();
        if (active != null) return (active, false);
        bool disabled = Query(en => en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Disabled)
                                            .Any(d => IsCableOutputName(d.FriendlyName)));
        return disabled ? (null, true) : (null, false);
    }

    /// 采集侧 CABLE Output 对应的渲染端点（CABLE Input）——设为系统默认播放设备用
    public MMDevice? GetVirtualCableRenderDevice()
        => Query(en => en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
                        .FirstOrDefault(d => IsCableRenderInputName(d.FriendlyName)));

    public IEnumerable<MMDevice> GetRenderDevices()
        => Query(en => en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList());

    public MMDevice? GetDefaultRenderDevice()
    {
        try { return Query(en => en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)); }
        catch (Exception) { return null; }
    }

    public void SetDefaultPlaybackDevice(string deviceId) => PolicyConfigClient.SetDefaultPlaybackDevice(deviceId);

    public void Dispose() => _enumerator.UnregisterEndpointNotificationCallback(_notifications);

    /// 设备对象为独立引用，释放枚举器不影响其有效性（同 SystemVolumeBinding.Reload
    /// 已验证的模式），真正回收由对象终结器接管。
    private static T Query<T>(Func<MMDeviceEnumerator, T> fn)
    {
        using var en = new MMDeviceEnumerator();
        return fn(en);
    }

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
