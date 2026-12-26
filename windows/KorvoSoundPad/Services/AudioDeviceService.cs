using KorvoSoundPad.Models;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace KorvoSoundPad.Services;

public static class AudioDeviceService
{
    public static List<AudioDeviceItem> GetDevices(DataFlow flow)
    {
        using var enumerator = new MMDeviceEnumerator();
        return enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active)
            .Select(device => new AudioDeviceItem(device.ID, device.FriendlyName, flow))
            .OrderBy(device => device.Name)
            .ToList();
    }

    public static MMDevice GetDeviceOrDefault(string id, DataFlow flow)
    {
        var enumerator = new MMDeviceEnumerator();
        try
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                try
                {
                    return enumerator.GetDevice(id);
                }
                catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
                {
                }
            }
            return enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia);
        }
        catch
        {
            enumerator.Dispose();
            throw;
        }
    }

    public static MMDevice GetRequiredDevice(string id, DataFlow flow)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new InvalidOperationException(flow == DataFlow.Render
                ? "尚未选择虚拟声卡播放设备（通常为 CABLE Input）"
                : "尚未选择录音设备");
        }
        using var enumerator = new MMDeviceEnumerator();
        return enumerator.GetDevice(id);
    }

    public static string FindPreferredVirtualOutput()
    {
        var devices = GetDevices(DataFlow.Render);
        return devices.FirstOrDefault(device => device.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase))?.Id
            ?? devices.FirstOrDefault(device => device.Name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase))?.Id
            ?? "";
    }

    /// <summary>播放设备里有没有名字带 CABLE Input 的虚拟声卡。</summary>
    public static bool HasVirtualCable() => GetDevices(DataFlow.Render)
        .Any(device => device.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase));

    /// <summary>列出当前有音频会话的应用，供“音频分享控制台”选择。</summary>
    public static List<AudioShareAppInfo> GetAudioApplications()
    {
        var apps = new Dictionary<int, (string Name, string ProcessName, bool IsPlaying)>();
        using var enumerator = new MMDeviceEnumerator();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            try
            {
                var manager = device.AudioSessionManager;
                try
                {
                    manager.RefreshSessions();
                    var sessions = manager.Sessions;
                    for (var index = 0; index < sessions.Count; index++)
                    {
                        var session = sessions[index];
                        try
                        {
                            if (session.IsSystemSoundsSession) continue;
                            var processId = (int)session.GetProcessID;
                            if (processId <= 0 || processId == Environment.ProcessId) continue;
                            var state = session.State;
                            if (state == AudioSessionState.AudioSessionStateExpired) continue;

                            string processName;
                            try
                            {
                                processName = Process.GetProcessById(processId).ProcessName;
                            }
                            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
                            {
                                continue;
                            }

                            var playing = state == AudioSessionState.AudioSessionStateActive;
                            var name = "";
                            try
                            {
                                name = session.DisplayName;
                            }
                            catch (COMException)
                            {
                            }
                            if (string.IsNullOrWhiteSpace(name)) name = processName;

                            if (apps.TryGetValue(processId, out var existing))
                            {
                                apps[processId] = (string.IsNullOrWhiteSpace(existing.Name) ? name : existing.Name,
                                    existing.ProcessName, existing.IsPlaying || playing);
                            }
                            else
                            {
                                apps[processId] = (name, processName, playing);
                            }
                        }
                        catch (COMException)
                        {
                        }
                        finally
                        {
                            session.Dispose();
                        }
                    }
                }
                finally
                {
                    manager.Dispose();
                }
            }
            catch (COMException)
            {
            }
            finally
            {
                device.Dispose();
            }
        }

        return apps
            .Select(item => new AudioShareAppInfo(item.Key, item.Value.Name, item.Value.ProcessName, item.Value.IsPlaying))
            .OrderByDescending(item => item.IsPlaying)
            .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.ProcessId)
            .ToList();
    }
}
