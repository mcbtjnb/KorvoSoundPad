using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wasapi.CoreAudioApi.Interfaces;
using NAudio.Wave;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace KorvoSoundPad.Services;

/// <summary>
/// 用 Windows 10 2004+ 的进程回环接口抓取一个应用（含子进程）正在播放的声音。
/// 输出固定为 48 kHz、16 bit、双声道 PCM。
/// </summary>
internal sealed class ProcessLoopbackCapture
{
    private const string ProcessLoopbackDevice = @"VAD\Process_Loopback";
    private const uint CoInitMultithreaded = 0x0;
    private const ushort VtBlob = 65;
    private const int MaxPacketBytes = 48000 * 4 * 2;

    private readonly int processId;
    private readonly Process targetProcess;
    private readonly Thread thread;
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int targetProcessReleased;
    private volatile bool stopping;

    public ProcessLoopbackCapture(int processId, string? displayName = null)
    {
        this.processId = processId;
        DisplayName = string.IsNullOrWhiteSpace(displayName) ? $"PID {processId}" : displayName;
        try
        {
            targetProcess = Process.GetProcessById(processId);
            thread = new Thread(CaptureThread)
            {
                IsBackground = true,
                Name = $"应用音频分享 {processId}"
            };
            thread.SetApartmentState(ApartmentState.MTA);
        }
        catch
        {
            targetProcess?.Dispose();
            throw;
        }
    }

    public string DisplayName { get; }
    public static readonly WaveFormat CaptureFormat = new(48000, 16, 2);

    public event Action<byte[], int>? DataAvailable;
    public event Action<string?>? Stopped;

    public Task StartAsync()
    {
        if ((thread.ThreadState & System.Threading.ThreadState.Unstarted) == 0)
        {
            throw new InvalidOperationException("应用音频捕获已经开始");
        }
        try
        {
            thread.Start();
        }
        catch
        {
            ReleaseTargetProcess();
            throw;
        }
        return started.Task;
    }

    public void RequestStop() => stopping = true;

    public bool WaitForExit(TimeSpan timeout) => thread.Join(timeout);

    private void CaptureThread()
    {
        var coInitialized = CoInitializeEx(IntPtr.Zero, CoInitMultithreaded) >= 0;
        AudioClient? client = null;
        string? stopError = null;
        var startedSuccessfully = false;
        try
        {
            client = ActivateAudioClient(processId);
            client.Initialize(
                AudioClientShareMode.Shared,
                AudioClientStreamFlags.Loopback | AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality,
                1_000_000,
                0,
                CaptureFormat,
                Guid.Empty);
            var captureClient = client.AudioCaptureClient;
            client.Start();
            startedSuccessfully = true;
            started.TrySetResult();
            stopError = ReadPackets(captureClient);
        }
        catch (Exception exception)
        {
            if (!startedSuccessfully)
            {
                started.TrySetException(exception);
            }
            else
            {
                stopError = IsProcessAlive() ? exception.Message : null;
            }
        }
        finally
        {
            try
            {
                client?.Stop();
            }
            catch (Exception)
            {
                // 停止时设备已经失效也无妨，下面照常释放。
            }
            try
            {
                client?.Dispose();
            }
            catch (Exception)
            {
            }
            if (coInitialized)
            {
                CoUninitialize();
            }
            if (startedSuccessfully)
            {
                try
                {
                    Stopped?.Invoke(stopping ? null : stopError);
                }
                catch (Exception)
                {
                }
            }
            ReleaseTargetProcess();
        }
    }

    private string? ReadPackets(AudioCaptureClient captureClient)
    {
        var lastProcessCheck = Environment.TickCount64;
        while (!stopping)
        {
            var hadPacket = false;
            while (true)
            {
                var packetSize = captureClient.GetNextPacketSize();
                if (packetSize <= 0) break;
                hadPacket = true;
                byte[]? data = null;
                var gotBuffer = false;
                var frames = 0;
                try
                {
                    var pointer = captureClient.GetBuffer(out frames, out var flags, out _, out _);
                    gotBuffer = true;
                    var byteCount = (long)frames * CaptureFormat.BlockAlign;
                    if (frames < 0 || byteCount > MaxPacketBytes)
                    {
                        throw new InvalidDataException($"进程音频数据包大小异常：{frames} 帧");
                    }
                    var count = (int)byteCount;
                    data = new byte[count];
                    if (count > 0 && (flags & AudioClientBufferFlags.Silent) == 0 && pointer != IntPtr.Zero)
                    {
                        Marshal.Copy(pointer, data, 0, count);
                    }
                }
                finally
                {
                    if (gotBuffer)
                    {
                        try
                        {
                            captureClient.ReleaseBuffer(frames);
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
                if (data is { Length: > 0 })
                {
                    try
                    {
                        DataAvailable?.Invoke(data, data.Length);
                    }
                    catch (Exception)
                    {
                    }
                }
            }

            if ((Environment.TickCount64 - lastProcessCheck) >= 1000)
            {
                lastProcessCheck = Environment.TickCount64;
                if (!IsProcessAlive())
                {
                    return null;
                }
            }
            if (!hadPacket)
            {
                Thread.Sleep(10);
            }
        }
        return null;
    }

    private bool IsProcessAlive()
    {
        try
        {
            return !targetProcess.HasExited;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private void ReleaseTargetProcess()
    {
        if (Interlocked.Exchange(ref targetProcessReleased, 1) == 0)
        {
            try
            {
                targetProcess.Dispose();
            }
            catch (Exception)
            {
            }
        }
    }

    private static AudioClient ActivateAudioClient(int processId)
    {
        var activationParams = new AudioClientActivationParams
        {
            ActivationType = AudioClientActivationType.ProcessLoopback,
            ProcessLoopbackParams = new AudioClientProcessLoopbackParams
            {
                TargetProcessId = (uint)processId,
                ProcessLoopbackMode = ProcessLoopbackMode.IncludeTargetProcessTree
            }
        };
        var size = Marshal.SizeOf<AudioClientActivationParams>();
        var parametersPointer = Marshal.AllocHGlobal(size);
        IActivateAudioInterfaceAsyncOperation? operation = null;
        try
        {
            Marshal.StructureToPtr(activationParams, parametersPointer, false);
            var propVariant = PropVariant.FromBlob(parametersPointer, (uint)size);
            using var handler = new ActivationHandler();
            var audioClientId = typeof(IAudioClient).GUID;
            var result = ActivateAudioInterfaceAsync(
                ProcessLoopbackDevice,
                ref audioClientId,
                ref propVariant,
                handler,
                out operation);
            Marshal.ThrowExceptionForHR(result);
            var audioClient = handler.WaitForAudioClient();
            try
            {
                return new AudioClient(audioClient);
            }
            catch
            {
                ReleaseComObject(audioClient);
                throw;
            }
        }
        finally
        {
            if (operation is not null)
            {
                try
                {
                    Marshal.ReleaseComObject(operation);
                }
                catch (Exception)
                {
                }
            }
            Marshal.FreeHGlobal(parametersPointer);
        }
    }

    [DllImport("Mmdevapi.dll", EntryPoint = "ActivateAudioInterfaceAsync", CharSet = CharSet.Unicode,
        ExactSpelling = true, PreserveSig = true)]
    private static extern int ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
        ref Guid riid,
        ref PropVariant activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler,
        out IActivateAudioInterfaceAsyncOperation activationOperation);

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioClientProcessLoopbackParams
    {
        public uint TargetProcessId;
        public ProcessLoopbackMode ProcessLoopbackMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioClientActivationParams
    {
        public AudioClientActivationType ActivationType;
        public AudioClientProcessLoopbackParams ProcessLoopbackParams;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public uint CbSize;
        public IntPtr PBlobData;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Vt;
        [FieldOffset(2)] public ushort Reserved1;
        [FieldOffset(4)] public ushort Reserved2;
        [FieldOffset(6)] public ushort Reserved3;
        [FieldOffset(8)] public Blob Blob;

        public static PropVariant FromBlob(IntPtr data, uint size) => new()
        {
            Vt = VtBlob,
            Blob = new Blob { CbSize = size, PBlobData = data }
        };
    }

    private enum AudioClientActivationType
    {
        Default = 0,
        ProcessLoopback = 1
    }

    private enum ProcessLoopbackMode
    {
        IncludeTargetProcessTree = 0,
        ExcludeTargetProcessTree = 1
    }

    private static void ReleaseComObject(object? instance)
    {
        if (instance is null)
        {
            return;
        }
        try
        {
            if (Marshal.IsComObject(instance))
            {
                Marshal.ReleaseComObject(instance);
            }
        }
        catch (Exception)
        {
        }
    }

    [ComVisible(true)]
    private sealed class ActivationHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject, IDisposable
    {
        private readonly object sync = new();
        private readonly ManualResetEventSlim completed = new(false);
        private IAudioClient? audioClient;
        private Exception? error;
        private bool abandoned;

        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation)
        {
            object? activatedInterface = null;
            IAudioClient? client = null;
            Exception? activationError = null;
            try
            {
                operation.GetActivateResult(out var result, out activatedInterface);
                if (result < 0)
                {
                    ReleaseComObject(activatedInterface);
                    activatedInterface = null;
                    Marshal.ThrowExceptionForHR(result);
                }
                client = activatedInterface as IAudioClient
                    ?? throw new InvalidCastException("进程音频接口没有返回 IAudioClient");
                activatedInterface = null;
            }
            catch (Exception exception)
            {
                activationError = exception;
                if (client is null)
                {
                    ReleaseComObject(activatedInterface);
                }
            }

            var deliver = false;
            lock (sync)
            {
                if (!abandoned)
                {
                    audioClient = client;
                    error = activationError;
                    deliver = true;
                }
            }
            if (!deliver)
            {
                ReleaseComObject(client);
                return;
            }
            try
            {
                completed.Set();
            }
            catch (Exception)
            {
            }
        }

        public IAudioClient WaitForAudioClient()
        {
            if (!completed.Wait(TimeSpan.FromSeconds(5)))
            {
                IAudioClient? lateClient;
                lock (sync)
                {
                    abandoned = true;
                    lateClient = audioClient;
                    audioClient = null;
                }
                ReleaseComObject(lateClient);
                throw new TimeoutException("等待应用音频接口超时");
            }

            IAudioClient? resultClient;
            Exception? resultError;
            lock (sync)
            {
                resultClient = audioClient;
                audioClient = null;
                resultError = error;
            }
            if (resultError is not null)
            {
                ReleaseComObject(resultClient);
                throw resultError;
            }
            return resultClient ?? throw new InvalidOperationException("应用音频接口激活失败");
        }

        public void Dispose()
        {
            IAudioClient? unclaimedClient;
            lock (sync)
            {
                abandoned = true;
                unclaimedClient = audioClient;
                audioClient = null;
            }
            ReleaseComObject(unclaimedClient);
            // completed 保留不释放，避免超时后的晚到回调在 Set 时遭遇已释放对象。
        }
    }
}

[ComImport]
[ComVisible(true)]
[Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAgileObject
{
}
