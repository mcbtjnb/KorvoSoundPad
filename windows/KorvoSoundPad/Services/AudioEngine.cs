using KorvoSoundPad.Models;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace KorvoSoundPad.Services;

public sealed class AudioEngine : IDisposable
{
    private readonly object sync = new();
    private readonly object notificationSync = new();
    private readonly List<ActivePlayback> activePlaybacks = [];
    private readonly Dictionary<int, ApplicationShareChannel> applicationShares = [];
    private readonly Dictionary<string, HashSet<long>> pendingTriggers = [];
    private readonly Dictionary<long, CancellationTokenSource> pendingTriggerCancellations = [];
    private readonly Dictionary<string, DateTime> confirmations = [];
    private readonly HashSet<string> notifiedActiveKeys = [];
    private readonly LogService log;
    private long nextTriggerId;

    private AudioSettings settings = new();
    private WasapiCapture? capture;
    private WasapiOut? virtualOutput;
    private WasapiOut? monitorOutput;
    private MMDevice? captureDevice;
    private MMDevice? virtualDevice;
    private MMDevice? monitorDevice;
    private MicrophoneChannel? virtualMicrophone;
    private MicrophoneChannel? monitorMicrophone;
    private MixingSampleProvider? virtualMixer;
    private MixingSampleProvider? monitorMixer;
    private MixingSampleProvider? monitorEffectsMixer;
    private VolumeSampleProvider? virtualMicrophoneGain;
    private VolumeSampleProvider? monitorMicrophoneGain;
    private VolumeSampleProvider? monitorEffectsGain;
    private VolumeSampleProvider? monitorMasterGain;
    private MixingSampleProvider? shareVirtualMixer;
    private MixingSampleProvider? shareMonitorMixer;
    private VolumeSampleProvider? virtualShareGain;
    private VolumeSampleProvider? monitorShareGain;
    private bool stopping;

    public AudioEngine(LogService log)
    {
        this.log = log;
    }

    public event Action? StateChanged;
    public event Action? PlaybackChanged;
    public event Action<string, bool, bool>? KeyStateChanged;
    public event Action<double>? OutputLevelChanged;
    public event Action<double>? MicrophoneLevelChanged;
    public event Action? ApplicationShareChanged;

    public bool IsRunning { get; private set; }
    public bool Locked { get; set; }
    public int MaxPolyphony { get; set; } = 4;

    public int ActiveSoundCount
    {
        get
        {
            lock (sync)
            {
                return activePlaybacks.Count;
            }
        }
    }

    public string[] GetActiveKeyIds()
    {
        lock (sync)
        {
            return activePlaybacks.Select(playback => playback.KeyId).Distinct().ToArray();
        }
    }

    public static WaveFormat CreateTargetFormat() => WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);

    public void Start(AudioSettings newSettings)
    {
        try
        {
            lock (sync)
            {
                if (IsRunning)
                {
                    return;
                }
                settings = newSettings;
                stopping = false;
                virtualDevice = AudioDeviceService.GetRequiredDevice(settings.VirtualDeviceId, DataFlow.Render);
                captureDevice = AudioDeviceService.GetDeviceOrDefault(settings.MicrophoneDeviceId, DataFlow.Capture);
                if (captureDevice.FriendlyName.Contains("CABLE Output", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("真实麦克风不能选择 CABLE Output，否则会形成音频回环");
                }
                capture = new WasapiCapture(captureDevice);
                virtualMicrophone = CreateMicrophoneChannel(capture.WaveFormat);
                monitorMicrophone = CreateMicrophoneChannel(capture.WaveFormat);

                virtualMixer = new MixingSampleProvider(CreateTargetFormat()) { ReadFully = true };
                virtualMicrophoneGain = new VolumeSampleProvider(virtualMicrophone.Samples);
                var microphoneMeter = new MeteringSampleProvider(virtualMicrophoneGain);
                microphoneMeter.PeakChanged += peak => MicrophoneLevelChanged?.Invoke(peak);
                virtualMixer.AddMixerInput(microphoneMeter);

                monitorMixer = new MixingSampleProvider(CreateTargetFormat()) { ReadFully = true };
                monitorEffectsMixer = new MixingSampleProvider(CreateTargetFormat()) { ReadFully = true };
                monitorEffectsGain = new VolumeSampleProvider(monitorEffectsMixer);
                monitorMixer.AddMixerInput(monitorEffectsGain);
                monitorMicrophoneGain = new VolumeSampleProvider(monitorMicrophone.Samples);
                monitorMixer.AddMixerInput(monitorMicrophoneGain);
                monitorMasterGain = new VolumeSampleProvider(monitorMixer);

                shareVirtualMixer = new MixingSampleProvider(CreateTargetFormat()) { ReadFully = true };
                shareMonitorMixer = new MixingSampleProvider(CreateTargetFormat()) { ReadFully = true };
                virtualShareGain = new VolumeSampleProvider(shareVirtualMixer);
                monitorShareGain = new VolumeSampleProvider(shareMonitorMixer);
                virtualMixer.AddMixerInput(virtualShareGain);
                monitorMixer.AddMixerInput(monitorShareGain);

                capture.DataAvailable += OnMicrophoneData;
                capture.RecordingStopped += OnRecordingStopped;

                var outputMeter = new MeteringSampleProvider(virtualMixer);
                outputMeter.PeakChanged += peak => OutputLevelChanged?.Invoke(peak);
                virtualOutput = new WasapiOut(virtualDevice, AudioClientShareMode.Shared, true, 120);
                virtualOutput.PlaybackStopped += OnVirtualPlaybackStopped;
                virtualOutput.Init(outputMeter.ToWaveProvider());
                IsRunning = true;
                ApplyVolumes();
                virtualOutput.Play();
                EnsureMonitorOutput();
                capture.StartRecording();
                log.Info("音频引擎已启动：48 kHz 混音，虚拟麦克风持续输出");
            }
        }
        catch
        {
            Stop();
            throw;
        }
    }

    public void Stop() => StopInternal(null);

    private void StopInternal(object? expectedSource)
    {
        string[] confirmationIds;
        bool sharesStopped;
        List<CancellationTokenSource> cancellations;
        lock (sync)
        {
            if (stopping ||
                expectedSource is WasapiCapture expectedCapture && !ReferenceEquals(capture, expectedCapture) ||
                expectedSource is WasapiOut expectedOutput && !ReferenceEquals(virtualOutput, expectedOutput))
            {
                return;
            }
            stopping = true;
            IsRunning = false;
            cancellations = DrainAllPendingCancellationsLocked();
            confirmationIds = confirmations.Keys.ToArray();
            confirmations.Clear();
            foreach (var playback in activePlaybacks.ToArray())
            {
                DetachPlayback(playback);
            }
            activePlaybacks.Clear();
            var shareCaptures = DetachAllApplicationSharesLocked();
            foreach (var capture in shareCaptures)
            {
                capture.RequestStop();
            }
            sharesStopped = shareCaptures.Count > 0;

            if (capture is not null)
            {
                capture.DataAvailable -= OnMicrophoneData;
                capture.RecordingStopped -= OnRecordingStopped;
                TryStop(capture.StopRecording);
                capture.Dispose();
                capture = null;
            }
            StopMonitorOutput();
            if (virtualOutput is not null)
            {
                virtualOutput.PlaybackStopped -= OnVirtualPlaybackStopped;
                TryStop(virtualOutput.Stop);
                virtualOutput.Dispose();
                virtualOutput = null;
            }
            captureDevice?.Dispose();
            virtualDevice?.Dispose();
            captureDevice = null;
            virtualDevice = null;
            virtualMicrophone = null;
            monitorMicrophone = null;
            virtualMixer = null;
            monitorMixer = null;
            monitorEffectsMixer = null;
            shareVirtualMixer = null;
            shareMonitorMixer = null;
            virtualShareGain = null;
            monitorShareGain = null;
            stopping = false;
        }
        CancelPendingCancellations(cancellations);
        if (sharesStopped)
        {
            ApplicationShareChanged?.Invoke();
        }
        foreach (var keyId in confirmationIds)
        {
            KeyStateChanged?.Invoke(keyId, false, false);
        }
        RaisePlaybackChanged();
        StateChanged?.Invoke();
    }

    public void UpdateSettings(AudioSettings newSettings)
    {
        lock (sync)
        {
            settings = newSettings;
            ApplyVolumes();
            if (IsRunning)
            {
                EnsureMonitorOutput();
            }
        }
    }

    public async Task HandleKeyEventAsync(SoundKey key, string eventName)
    {
        if (eventName.Equals("up", StringComparison.OrdinalIgnoreCase))
        {
            if (key.TriggerMode is TriggerMode.HoldToPlay or TriggerMode.HoldToLoop)
            {
                StopKeyInside(key.Id);
            }
            return;
        }
        if (key.LongPressMs > 0)
        {
            if (!eventName.Equals("armed", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }
        else if (!eventName.Equals("down", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        await TriggerInside(key);
    }

    public Task TriggerFromWindowsAsync(SoundKey key) => TriggerInside(key);

    public Task StopKeyAsync(string keyId)
    {
        StopKeyInside(keyId);
        return Task.CompletedTask;
    }

    public Task StopAllAsync()
    {
        string[] confirmationIds;
        List<CancellationTokenSource> cancellations;
        lock (sync)
        {
            cancellations = DrainAllPendingCancellationsLocked();
            confirmationIds = confirmations.Keys.ToArray();
            confirmations.Clear();
            foreach (var playback in activePlaybacks.ToArray())
            {
                DetachPlayback(playback);
            }
            activePlaybacks.Clear();
        }
        CancelPendingCancellations(cancellations);
        foreach (var keyId in confirmationIds)
        {
            KeyStateChanged?.Invoke(keyId, false, false);
        }
        RaisePlaybackChanged();
        return Task.CompletedTask;
    }

    public bool IsApplicationSharing(int processId)
    {
        lock (sync)
        {
            return applicationShares.ContainsKey(processId);
        }
    }

    public int[] GetApplicationShareProcessIds()
    {
        lock (sync)
        {
            return applicationShares.Keys.ToArray();
        }
    }

    public async Task StartApplicationShareAsync(int processId, string displayName)
    {
        ApplicationShareChannel? channel = null;
        try
        {
            lock (sync)
            {
                if (!IsRunning)
                {
                    throw new InvalidOperationException("请先启动音频引擎");
                }
                if (applicationShares.ContainsKey(processId))
                {
                    return;
                }
                if (shareVirtualMixer is null || shareMonitorMixer is null)
                {
                    throw new InvalidOperationException("音频引擎还没有准备好");
                }

                var virtualBuffer = CreateShareBuffer();
                var monitorBuffer = CreateShareBuffer();
                var virtualSamples = virtualBuffer.ToSampleProvider();
                var monitorSamples = monitorBuffer.ToSampleProvider();
                var capture = new ProcessLoopbackCapture(processId, displayName);
                var activeChannel = new ApplicationShareChannel(processId, displayName, capture, virtualBuffer, monitorBuffer,
                    virtualSamples, monitorSamples);
                channel = activeChannel;
                shareVirtualMixer.AddMixerInput(virtualSamples);
                shareMonitorMixer.AddMixerInput(monitorSamples);
                applicationShares[processId] = activeChannel;
                capture.DataAvailable += (data, count) => AddApplicationShareData(activeChannel, data, count);
                capture.Stopped += error => OnApplicationShareStopped(activeChannel, error);
            }

            await channel.Capture.StartAsync();
            bool stillSharing;
            lock (sync)
            {
                stillSharing = applicationShares.TryGetValue(processId, out var current) &&
                               ReferenceEquals(current, channel);
            }
            if (!stillSharing)
            {
                channel.Capture.RequestStop();
                return;
            }
            log.Info($"开始分享应用音频：{displayName}（PID {processId}）");
            ApplicationShareChanged?.Invoke();
        }
        catch
        {
            RemoveApplicationShare(channel);
            throw;
        }
    }

    public void StopAllApplicationShares()
    {
        List<ProcessLoopbackCapture> captures;
        lock (sync)
        {
            if (applicationShares.Count == 0)
            {
                return;
            }
            captures = applicationShares.Values.Select(channel => channel.Capture).ToList();
            foreach (var channel in applicationShares.Values)
            {
                shareVirtualMixer?.RemoveMixerInput(channel.VirtualSamples);
                shareMonitorMixer?.RemoveMixerInput(channel.MonitorSamples);
            }
            applicationShares.Clear();
        }

        foreach (var capture in captures)
        {
            capture.RequestStop();
        }
        log.Info("已停止所有应用音频分享");
        ApplicationShareChanged?.Invoke();
    }

    private static BufferedWaveProvider CreateShareBuffer() => new(new WaveFormat(48000, 16, 2))
    {
        BufferDuration = TimeSpan.FromMilliseconds(600),
        DiscardOnBufferOverflow = true,
        ReadFully = true
    };

    private void AddApplicationShareData(ApplicationShareChannel channel, byte[] data, int count)
    {
        lock (sync)
        {
            if (!applicationShares.TryGetValue(channel.ProcessId, out var current) ||
                !ReferenceEquals(current, channel))
            {
                return;
            }
            channel.VirtualBuffer.AddSamples(data, 0, count);
            if (monitorOutput is not null && settings.MonitorEffects)
            {
                channel.MonitorBuffer.AddSamples(data, 0, count);
            }
        }
    }

    private void RemoveApplicationShare(ApplicationShareChannel? channel)
    {
        if (channel is null)
        {
            return;
        }
        var removed = false;
        lock (sync)
        {
            if (applicationShares.TryGetValue(channel.ProcessId, out var current) &&
                ReferenceEquals(current, channel))
            {
                applicationShares.Remove(channel.ProcessId);
                removed = true;
            }
            shareVirtualMixer?.RemoveMixerInput(channel.VirtualSamples);
            shareMonitorMixer?.RemoveMixerInput(channel.MonitorSamples);
        }
        channel.Capture.RequestStop();
        if (removed)
        {
            ApplicationShareChanged?.Invoke();
        }
    }

    private void OnApplicationShareStopped(ApplicationShareChannel channel, string? error)
    {
        var removed = false;
        lock (sync)
        {
            if (applicationShares.TryGetValue(channel.ProcessId, out var current) &&
                ReferenceEquals(current, channel))
            {
                applicationShares.Remove(channel.ProcessId);
                shareVirtualMixer?.RemoveMixerInput(channel.VirtualSamples);
                shareMonitorMixer?.RemoveMixerInput(channel.MonitorSamples);
                removed = true;
            }
        }
        if (!removed)
        {
            return;
        }
        if (!string.IsNullOrWhiteSpace(error))
        {
            log.Error($"应用音频分享停止：{channel.DisplayName}：{error}");
        }
        else
        {
            log.Info($"已停止分享应用音频：{channel.DisplayName}");
        }
        ApplicationShareChanged?.Invoke();
    }

    /// <summary>停止音频引擎时摘下所有分享通道；调用方负责请求捕获线程退出。</summary>
    private List<ProcessLoopbackCapture> DetachAllApplicationSharesLocked()
    {
        var captures = new List<ProcessLoopbackCapture>();
        if (applicationShares.Count == 0)
        {
            return captures;
        }
        foreach (var channel in applicationShares.Values)
        {
            captures.Add(channel.Capture);
            shareVirtualMixer?.RemoveMixerInput(channel.VirtualSamples);
            shareMonitorMixer?.RemoveMixerInput(channel.MonitorSamples);
        }
        applicationShares.Clear();
        return captures;
    }

    private async Task TriggerInside(SoundKey key)
    {
        if (key.Disabled || Locked)
        {
            return;
        }
        if (!IsRunning)
        {
            log.Warn("音频引擎未运行，按键未触发");
            return;
        }
        if (string.IsNullOrWhiteSpace(key.AudioPath))
        {
            log.Warn($"按钮“{key.Label}”尚未配置音频");
            return;
        }

        var keyId = key.Id;
        var label = key.Label;
        var audioPath = key.AudioPath;
        var loop = key.TriggerMode is TriggerMode.HoldToLoop or TriggerMode.ToggleLoop;
        var volume = (float)key.Volume;
        long triggerId = 0;
        var awaitingConfirmation = false;
        var confirmationCompleted = false;
        var stopOnly = false;
        var ignored = false;
        CancellationTokenSource? triggerCancellation = null;
        List<CancellationTokenSource> cancellations = [];

        lock (sync)
        {
            if (!IsRunning || key.Disabled || Locked)
            {
                return;
            }
            if (key.RequireConfirmation)
            {
                if (!confirmations.TryGetValue(keyId, out var requestedAt) ||
                    DateTime.UtcNow - requestedAt > TimeSpan.FromSeconds(2))
                {
                    confirmations[keyId] = DateTime.UtcNow;
                    awaitingConfirmation = true;
                }
                else
                {
                    confirmations.Remove(keyId);
                    confirmationCompleted = true;
                }
            }

            if (!awaitingConfirmation)
            {
                var hasExisting = activePlaybacks.Any(playback => playback.KeyId == keyId) ||
                                  pendingTriggers.TryGetValue(keyId, out var existingPending) && existingPending.Count > 0;
                if ((key.TriggerMode is TriggerMode.Toggle or TriggerMode.ToggleLoop) && hasExisting)
                {
                    StopKeyLocked(keyId, cancellations);
                    stopOnly = true;
                }
                else if (hasExisting)
                {
                    switch (key.RetriggerMode)
                    {
                        case RetriggerMode.Ignore:
                            ignored = true;
                            break;
                        case RetriggerMode.Stop:
                            StopKeyLocked(keyId, cancellations);
                            stopOnly = true;
                            break;
                        case RetriggerMode.Restart:
                            StopKeyLocked(keyId, cancellations);
                            break;
                        case RetriggerMode.Overlap:
                            break;
                    }
                }

                if (!stopOnly && !ignored)
                {
                    if (!key.AllowOverlapWithOthers)
                    {
                        foreach (var otherKeyId in pendingTriggers.Keys.Where(id => id != keyId).ToArray())
                        {
                            RemovePendingKeyLocked(otherKeyId, cancellations);
                        }
                        foreach (var playback in activePlaybacks.Where(playback => playback.KeyId != keyId).ToArray())
                        {
                            DetachPlayback(playback);
                            activePlaybacks.Remove(playback);
                        }
                    }

                    triggerId = ++nextTriggerId;
                    if (!pendingTriggers.TryGetValue(keyId, out var pending))
                    {
                        pending = [];
                        pendingTriggers[keyId] = pending;
                    }
                    pending.Add(triggerId);
                    triggerCancellation = new CancellationTokenSource();
                    pendingTriggerCancellations[triggerId] = triggerCancellation;
                }
            }
        }

        CancelPendingCancellations(cancellations);
        if (awaitingConfirmation)
        {
            KeyStateChanged?.Invoke(keyId, false, true);
            log.Info($"按钮“{label}”需要在 2 秒内再按一次确认");
            return;
        }
        if (confirmationCompleted)
        {
            KeyStateChanged?.Invoke(keyId, false, false);
        }
        if (ignored)
        {
            return;
        }
        if (stopOnly)
        {
            KeyStateChanged?.Invoke(keyId, false, false);
            RaisePlaybackChanged();
            return;
        }

        var tokenSource = triggerCancellation!;
        PcmSound sound;
        try
        {
            sound = await PcmSoundLoader.LoadAsync(audioPath, tokenSource.Token);
        }
        catch (Exception exception)
        {
            bool reportError;
            lock (sync)
            {
                reportError = RemovePendingTriggerLocked(keyId, triggerId);
            }
            if (reportError && exception is not OperationCanceledException)
            {
                log.Error($"无法播放“{label}”：{exception.Message}");
            }
            return;
        }
        finally
        {
            tokenSource.Dispose();
        }

        lock (sync)
        {
            if (!RemovePendingTriggerLocked(keyId, triggerId) || !IsRunning ||
                virtualMixer is null || monitorEffectsMixer is null)
            {
                return;
            }
            while (activePlaybacks.Count >= settingsPolyphony())
            {
                DetachPlayback(activePlaybacks[0]);
                activePlaybacks.RemoveAt(0);
            }
            var playback = new ActivePlayback(keyId, label, sound, loop, volume);
            playback.ApplyMasterVolume((float)settings.EffectsVolume);
            playback.VirtualCursor.Completed += () => Task.Run(() => FinishPlayback(playback));
            virtualMixer.AddMixerInput(playback.VirtualVolume);
            monitorEffectsMixer.AddMixerInput(playback.MonitorVolume);
            activePlaybacks.Add(playback);
        }
        log.Info($"播放：{label}（{sound.Duration.TotalSeconds:0.0} 秒{(loop ? "，循环" : "")}）");
        RaisePlaybackChanged();
    }

    private int settingsPolyphony() => Math.Clamp(MaxPolyphony, 1, 16);

    private List<CancellationTokenSource> DrainAllPendingCancellationsLocked()
    {
        var cancellations = pendingTriggerCancellations.Values.ToList();
        pendingTriggerCancellations.Clear();
        pendingTriggers.Clear();
        return cancellations;
    }

    private static void CancelPendingCancellations(List<CancellationTokenSource> cancellations)
    {
        foreach (var cancellation in cancellations)
        {
            try
            {
                cancellation.Cancel();
            }
            catch (Exception)
            {
            }
        }
    }

    private bool RemovePendingTriggerLocked(string keyId, long triggerId)
    {
        if (!pendingTriggers.TryGetValue(keyId, out var pending) || !pending.Remove(triggerId))
        {
            return false;
        }
        pendingTriggerCancellations.Remove(triggerId);
        if (pending.Count == 0)
        {
            pendingTriggers.Remove(keyId);
        }
        return true;
    }

    private void RemovePendingKeyLocked(string keyId, List<CancellationTokenSource> cancellations)
    {
        if (!pendingTriggers.TryGetValue(keyId, out var pending))
        {
            return;
        }
        foreach (var pendingTriggerId in pending)
        {
            if (pendingTriggerCancellations.Remove(pendingTriggerId, out var cancellation))
            {
                cancellations.Add(cancellation);
            }
        }
        pendingTriggers.Remove(keyId);
    }

    private void FinishPlayback(ActivePlayback playback)
    {
        var removed = false;
        lock (sync)
        {
            if (activePlaybacks.Remove(playback))
            {
                DetachPlayback(playback);
                removed = true;
            }
        }
        if (removed)
        {
            RaisePlaybackChanged();
        }
    }

    private void StopKeyLocked(string keyId, List<CancellationTokenSource> cancellations)
    {
        RemovePendingKeyLocked(keyId, cancellations);
        confirmations.Remove(keyId);
        foreach (var playback in activePlaybacks.Where(playback => playback.KeyId == keyId).ToArray())
        {
            DetachPlayback(playback);
            activePlaybacks.Remove(playback);
        }
    }

    private void StopKeyInside(string keyId)
    {
        List<CancellationTokenSource> cancellations = [];
        lock (sync)
        {
            StopKeyLocked(keyId, cancellations);
        }
        CancelPendingCancellations(cancellations);
        KeyStateChanged?.Invoke(keyId, false, false);
        RaisePlaybackChanged();
    }

    private void DetachPlayback(ActivePlayback playback)
    {
        virtualMixer?.RemoveMixerInput(playback.VirtualVolume);
        monitorEffectsMixer?.RemoveMixerInput(playback.MonitorVolume);
    }

    private void RaisePlaybackChanged()
    {
        lock (notificationSync)
        {
            string[] stoppedIds;
            string[] startedIds;
            lock (sync)
            {
                var activeIds = activePlaybacks.Select(playback => playback.KeyId).ToHashSet();
                stoppedIds = notifiedActiveKeys.Except(activeIds).ToArray();
                startedIds = activeIds.Except(notifiedActiveKeys).ToArray();
                notifiedActiveKeys.Clear();
                notifiedActiveKeys.UnionWith(activeIds);
            }
            foreach (var keyId in stoppedIds)
            {
                KeyStateChanged?.Invoke(keyId, false, false);
            }
            foreach (var keyId in startedIds)
            {
                KeyStateChanged?.Invoke(keyId, true, false);
            }
            PlaybackChanged?.Invoke();
            StateChanged?.Invoke();
        }
    }

    private void ApplyVolumes()
    {
        if (virtualMicrophoneGain is not null)
        {
            virtualMicrophoneGain.Volume = settings.MicrophoneMuted ? 0 : (float)settings.MicrophoneVolume;
        }
        if (monitorMicrophoneGain is not null)
        {
            monitorMicrophoneGain.Volume = settings.MonitorMicrophone && !settings.MicrophoneMuted
                ? (float)settings.MicrophoneVolume : 0;
        }
        if (monitorEffectsGain is not null)
        {
            monitorEffectsGain.Volume = settings.MonitorEffects ? 1 : 0;
        }
        if (monitorMasterGain is not null)
        {
            monitorMasterGain.Volume = (float)settings.MonitorVolume;
        }
        if (virtualShareGain is not null)
        {
            virtualShareGain.Volume = (float)settings.ShareVolume;
        }
        if (monitorShareGain is not null)
        {
            monitorShareGain.Volume = settings.MonitorEffects ? (float)settings.ShareVolume : 0;
        }
        if (settings.MicrophoneMuted)
        {
            virtualMicrophone?.Buffer.ClearBuffer();
            monitorMicrophone?.Buffer.ClearBuffer();
        }
        else if (!settings.MonitorMicrophone)
        {
            monitorMicrophone?.Buffer.ClearBuffer();
        }
        lock (sync)
        {
            foreach (var playback in activePlaybacks)
            {
                playback.ApplyMasterVolume((float)settings.EffectsVolume);
            }
            if (!settings.MonitorEffects || monitorOutput is null)
            {
                foreach (var channel in applicationShares.Values)
                {
                    channel.MonitorBuffer.ClearBuffer();
                }
            }
        }
    }

    private void EnsureMonitorOutput()
    {
        var shouldRun = IsRunning && (settings.MonitorEffects || settings.MonitorMicrophone);
        if (!shouldRun)
        {
            StopMonitorOutput();
            return;
        }
        if (monitorOutput is not null || monitorMasterGain is null)
        {
            return;
        }
        try
        {
            monitorDevice = AudioDeviceService.GetDeviceOrDefault(settings.MonitorDeviceId, DataFlow.Render);
            if (virtualDevice is not null && monitorDevice.ID == virtualDevice.ID)
            {
                log.Warn("本地监听输出不能与虚拟麦克风相同，已阻止重复混音");
                StopMonitorOutput();
                return;
            }
            monitorOutput = new WasapiOut(monitorDevice, AudioClientShareMode.Shared, true, 120);
            monitorOutput.PlaybackStopped += OnMonitorPlaybackStopped;
            monitorOutput.Init(monitorMasterGain.ToWaveProvider());
            monitorMicrophone?.Buffer.ClearBuffer();
            foreach (var playback in activePlaybacks)
            {
                playback.AlignMonitorCursor();
            }
            foreach (var channel in applicationShares.Values)
            {
                channel.MonitorBuffer.ClearBuffer();
            }
            monitorOutput.Play();
        }
        catch (Exception exception)
        {
            log.Warn($"本地监听不可用：{exception.Message}");
            StopMonitorOutput();
        }
    }

    private void StopMonitorOutput()
    {
        if (monitorOutput is not null)
        {
            monitorOutput.PlaybackStopped -= OnMonitorPlaybackStopped;
            TryStop(monitorOutput.Stop);
            monitorOutput.Dispose();
            monitorOutput = null;
        }
        monitorDevice?.Dispose();
        monitorDevice = null;
        foreach (var channel in applicationShares.Values)
        {
            channel.MonitorBuffer.ClearBuffer();
        }
    }

    private MicrophoneChannel CreateMicrophoneChannel(WaveFormat sourceFormat)
    {
        var buffer = new BufferedWaveProvider(sourceFormat)
        {
            BufferDuration = TimeSpan.FromMilliseconds(600),
            DiscardOnBufferOverflow = true,
            ReadFully = true
        };
        ISampleProvider samples = buffer.ToSampleProvider();
        if (sourceFormat.Channels != 2)
        {
            samples = new ChannelToStereoSampleProvider(samples);
        }
        if (sourceFormat.SampleRate != 48000)
        {
            samples = new WdlResamplingSampleProvider(samples, 48000);
        }
        return new MicrophoneChannel(buffer, samples);
    }

    private void OnMicrophoneData(object? sender, WaveInEventArgs eventArgs)
    {
        virtualMicrophone?.Buffer.AddSamples(eventArgs.Buffer, 0, eventArgs.BytesRecorded);
        if (monitorOutput is not null && settings.MonitorMicrophone)
        {
            monitorMicrophone?.Buffer.AddSamples(eventArgs.Buffer, 0, eventArgs.BytesRecorded);
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs eventArgs)
    {
        if (sender is not WasapiCapture stoppedCapture || stopping) return;
        if (eventArgs.Exception is not null)
        {
            log.Error($"麦克风采集停止：{eventArgs.Exception.Message}");
        }
        Task.Run(() => StopInternal(stoppedCapture));
    }

    private void OnVirtualPlaybackStopped(object? sender, StoppedEventArgs eventArgs)
    {
        if (sender is not WasapiOut stoppedOutput || stopping) return;
        if (eventArgs.Exception is not null)
        {
            log.Error($"虚拟麦克风输出停止：{eventArgs.Exception.Message}");
        }
        Task.Run(() => StopInternal(stoppedOutput));
    }

    private void OnMonitorPlaybackStopped(object? sender, StoppedEventArgs eventArgs)
    {
        if (sender is not WasapiOut stoppedOutput || stopping) return;
        if (eventArgs.Exception is not null)
        {
            log.Warn($"本地监听停止：{eventArgs.Exception.Message}");
        }
        Task.Run(() =>
        {
            lock (sync)
            {
                if (!stopping && ReferenceEquals(monitorOutput, stoppedOutput))
                {
                    StopMonitorOutput();
                }
            }
        });
    }

    private void TryStop(Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            log.Warn($"停止音频设备时出现异常：{exception.Message}");
        }
    }

    public void Dispose()
    {
        Stop();
    }

    private sealed class ApplicationShareChannel
    {
        public ApplicationShareChannel(int processId, string displayName, ProcessLoopbackCapture capture,
            BufferedWaveProvider virtualBuffer, BufferedWaveProvider monitorBuffer,
            ISampleProvider virtualSamples, ISampleProvider monitorSamples)
        {
            ProcessId = processId;
            DisplayName = displayName;
            Capture = capture;
            VirtualBuffer = virtualBuffer;
            MonitorBuffer = monitorBuffer;
            VirtualSamples = virtualSamples;
            MonitorSamples = monitorSamples;
        }

        public int ProcessId { get; }
        public string DisplayName { get; }
        public ProcessLoopbackCapture Capture { get; }
        public BufferedWaveProvider VirtualBuffer { get; }
        public BufferedWaveProvider MonitorBuffer { get; }
        public ISampleProvider VirtualSamples { get; }
        public ISampleProvider MonitorSamples { get; }
    }

    private sealed class MicrophoneChannel
    {
        public MicrophoneChannel(BufferedWaveProvider buffer, ISampleProvider samples)
        {
            Buffer = buffer;
            Samples = samples;
        }

        public BufferedWaveProvider Buffer { get; }
        public ISampleProvider Samples { get; }
    }

    private sealed class ActivePlayback
    {
        private readonly float perKeyVolume;

        public ActivePlayback(string keyId, string label, PcmSound sound, bool loop, float perKeyVolume)
        {
            KeyId = keyId;
            Label = label;
            this.perKeyVolume = perKeyVolume;
            VirtualCursor = new PcmSampleProvider(sound, loop);
            MonitorCursor = new PcmSampleProvider(sound, loop);
            VirtualVolume = new VolumeSampleProvider(VirtualCursor);
            MonitorVolume = new VolumeSampleProvider(MonitorCursor);
        }

        public string KeyId { get; }
        public string Label { get; }
        public PcmSampleProvider VirtualCursor { get; }
        public PcmSampleProvider MonitorCursor { get; }
        public VolumeSampleProvider VirtualVolume { get; }
        public VolumeSampleProvider MonitorVolume { get; }

        public void AlignMonitorCursor() => MonitorCursor.Position = VirtualCursor.Position;

        public void ApplyMasterVolume(float value)
        {
            VirtualVolume.Volume = perKeyVolume * value;
            MonitorVolume.Volume = perKeyVolume * value;
        }
    }
}
