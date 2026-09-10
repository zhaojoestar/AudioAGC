using System.Runtime.InteropServices;

namespace Agc.Audio;

/// 通过 IPolicyConfig COM 把设备设为系统默认播放端点（无文档化 API 的常见互操作，社区标准做法）
internal static class PolicyConfigClient
{
    [ComImport, Guid("568b9108-44bf-40b4-9006-86afe5b5a620"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfigVista
    {
        int GetMixFormat(string deviceId, out IntPtr pp);
        int GetDeviceFormat(string deviceId, int f, out IntPtr pp);
        int ResetDeviceFormat(string deviceId);
        int SetDeviceFormat(string deviceId, int f, IntPtr p);
        int GetProcessingPeriod(string deviceId, int f, out IntPtr a, out IntPtr b);
        int SetProcessingPeriod(string deviceId, IntPtr a, IntPtr b);
        int GetShareMode(string deviceId, out int mode);
        int SetShareMode(string deviceId, int mode);
        int GetPropertyValue(string deviceId, int f, ref long pv);
        int SetPropertyValue(string deviceId, int f, ref long pv);
        int SetDefaultEndpoint(string deviceId, int role);
        int SetEndpointVisibility(string deviceId, int visible);
    }

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClientClass { }

    private const int EConsole = 0, EMultimedia = 1, EComm = 2;

    public static void SetDefaultPlaybackDevice(string deviceId)
    {
        var cfg = (IPolicyConfigVista)new PolicyConfigClientClass();
        int hr = cfg.SetDefaultEndpoint(deviceId, EMultimedia);
        if (hr != 0) Marshal.ThrowExceptionForHR(hr);
        cfg.SetDefaultEndpoint(deviceId, EConsole);
        cfg.SetDefaultEndpoint(deviceId, EComm);
    }
}
