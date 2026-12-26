using KorvoSoundPad.Models;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace KorvoSoundPad.Services;

public sealed class SerialLinkService : IDisposable
{
    private const string ExpectedBoard = "ESP32-S31-Korvo-1";
    private const int ExpectedProtocol = 1;
    private const int MaxLineLength = 16 * 1024;
    private const int MaxKeyIdLength = 64;
    private const int MaxRequestedPage = 10000;
    private const int MaxMessagesPerWindow = 100;
    private const long RateWindowMilliseconds = 1000;
    private const long ReadyDebounceMilliseconds = 1000;
    private const long PageRequestDebounceMilliseconds = 200;
    private const long HeartbeatTimeoutMilliseconds = 6000;

    private readonly LogService log;
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly object portLock = new();
    private readonly object messageLock = new();
    private readonly CancellationTokenSource cancellation = new();
    private readonly JsonSerializerOptions jsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private SerialPort? port;
    private Task? runTask;
    private volatile string selectedPort = "";
    private long lastMessageTimestamp;
    private long windowStartTimestamp;
    private int messagesInWindow;
    private long lastReadyTimestamp;
    private long lastPageRequestTimestamp;
    private bool readyNotificationSent;
    private volatile bool isConnected;
    private bool disposed;

    public SerialLinkService(LogService log)
    {
        this.log = log;
        var now = Environment.TickCount64;
        lastMessageTimestamp = now;
        windowStartTimestamp = now;
    }

    public event Action? ConnectionChanged;
    public event Action? ReadyReceived;
    public event Action<string, string>? KeyEventReceived;
    public event Action<int>? PageRequested;
    public event Action? StopAllRequested;
    public event Action<bool>? LockChanged;

    public bool IsConnected { get => isConnected; private set => isConnected = value; }
    /// <summary>开发板是可选的。关闭时只保持串口关闭，不搜索端口。</summary>
    public bool Enabled { get; set; }
    public string CurrentPortName { get; private set; } = "";
    public string SelectedPort { get => selectedPort; set => selectedPort = value ?? ""; }

    public static IReadOnlyList<string> GetPortNames() => SerialPort.GetPortNames()
        .OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();

    public void Reconnect() => CloseCurrent();

    public void Start()
    {
        if (runTask is null)
        {
            runTask = Task.Run(RunAsync);
        }
    }

    private async Task RunAsync()
    {
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                if (!Enabled)
                {
                    CloseCurrent();
                    await Task.Delay(500, cancellation.Token);
                    continue;
                }
                if (port is null)
                {
                    var configuredPort = selectedPort;
                    var candidates = string.IsNullOrWhiteSpace(configuredPort)
                        ? GetPortNames()
                        : [configuredPort];
                    foreach (var candidate in candidates)
                    {
                        if (await TryConnect(candidate))
                        {
                            break;
                        }
                        await Task.Delay(150, cancellation.Token);
                    }
                }
                else
                {
                    if (Environment.TickCount64 - Interlocked.Read(ref lastMessageTimestamp) >
                        HeartbeatTimeoutMilliseconds)
                    {
                        log.Warn("开发板心跳超时，正在重新连接");
                        CloseCurrent();
                    }
                    else if (IsConnected)
                    {
                        await SendMessage(new { type = "ping" });
                    }
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                if (!string.IsNullOrWhiteSpace(selectedPort))
                {
                    log.Warn($"串口连接失败：{exception.Message}");
                }
                CloseCurrent();
            }

            try
            {
                await Task.Delay(1500, cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task<bool> TryConnect(string portName)
    {
        SerialPort? candidate = null;
        try
        {
            candidate = new SerialPort(portName, 921600, Parity.None, 8, StopBits.One)
            {
                Handshake = Handshake.None,
                DtrEnable = false,
                RtsEnable = false,
                ReadTimeout = 500,
                WriteTimeout = 1000,
                Encoding = new UTF8Encoding(false),
                NewLine = "\n"
            };
            candidate.Open();
            lock (portLock)
            {
                port = candidate;
                CurrentPortName = portName;
            }
            Interlocked.Exchange(ref lastMessageTimestamp, Environment.TickCount64);
            _ = Task.Run(() => ReadLoop(candidate, cancellation.Token));
            await WriteLine(candidate, new { type = "hello", protocol = 1, application = "KorvoSoundPad" });

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
            while (DateTime.UtcNow < deadline && !cancellation.IsCancellationRequested)
            {
                if (IsConnected)
                {
                    log.Info($"开发板已连接：{portName}");
                    return true;
                }
                if (port is null)
                {
                    break;
                }
                await Task.Delay(50, cancellation.Token);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            if (!string.IsNullOrWhiteSpace(selectedPort))
            {
                log.Warn($"无法打开 {portName}：{exception.Message}");
            }
        }
        CloseCurrent();
        candidate?.Dispose();
        return false;
    }

    private async Task ReadLoop(SerialPort readerPort, CancellationToken token)
    {
        var buffer = new byte[4096];
        var line = new List<byte>(1024);
        var discarding = false;
        try
        {
            while (!token.IsCancellationRequested && ReferenceEquals(port, readerPort))
            {
                var read = await readerPort.BaseStream.ReadAsync(buffer, token);
                if (read == 0)
                {
                    break;
                }
                for (var i = 0; i < read; i++)
                {
                    var value = buffer[i];
                    if (value == '\n')
                    {
                        if (!discarding && line.Count > 0)
                        {
                            if (line[^1] == '\r')
                            {
                                line.RemoveAt(line.Count - 1);
                            }
                            ProcessMessage(Encoding.UTF8.GetString(line.ToArray()));
                        }
                        line.Clear();
                        discarding = false;
                    }
                    else if (!discarding)
                    {
                        if (line.Count >= MaxLineLength)
                        {
                            line.Clear();
                            discarding = true;
                        }
                        else
                        {
                            line.Add(value);
                        }
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            if (!token.IsCancellationRequested && exception is not OperationCanceledException)
            {
                log.Warn($"串口读取中断：{exception.Message}");
            }
        }
        finally
        {
            if (ReferenceEquals(port, readerPort))
            {
                CloseCurrent();
            }
        }
    }

    private void ProcessMessage(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var typeElement) ||
                typeElement.ValueKind != JsonValueKind.String)
            {
                return;
            }

            var type = typeElement.GetString();
            var now = Environment.TickCount64;
            lock (messageLock)
            {
                if (!AllowMessageLocked(now))
                {
                    return;
                }
            }

            switch (type)
            {
                case "ready":
                    if (!TryGetInt32(root, "protocol", out var protocol) || protocol != ExpectedProtocol ||
                        !TryGetInt32(root, "slots", out var slots) || slots != SoundPage.SlotCount ||
                        !root.TryGetProperty("board", out var boardElement) ||
                        boardElement.ValueKind != JsonValueKind.String ||
                        !string.Equals(boardElement.GetString(), ExpectedBoard, StringComparison.Ordinal))
                    {
                        return;
                    }
                    bool becameConnected;
                    bool notifyReady;
                    lock (messageLock)
                    {
                        Interlocked.Exchange(ref lastMessageTimestamp, now);
                        becameConnected = !IsConnected;
                        if (becameConnected)
                        {
                            IsConnected = true;
                        }
                        notifyReady = !readyNotificationSent ||
                                      now - lastReadyTimestamp >= ReadyDebounceMilliseconds;
                        if (notifyReady)
                        {
                            lastReadyTimestamp = now;
                            readyNotificationSent = true;
                        }
                    }
                    if (becameConnected)
                    {
                        ConnectionChanged?.Invoke();
                    }
                    if (notifyReady)
                    {
                        ReadyReceived?.Invoke();
                    }
                    break;
                case "pong":
                    if (IsConnected) TouchHeartbeat(now);
                    break;
                case "key":
                    if (!IsConnected ||
                        !root.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.String ||
                        !root.TryGetProperty("event", out var eventElement) || eventElement.ValueKind != JsonValueKind.String)
                    {
                        return;
                    }
                    var id = idElement.GetString() ?? "";
                    var eventName = eventElement.GetString() ?? "";
                    if (string.IsNullOrWhiteSpace(id) || id.Length > MaxKeyIdLength || !IsKeyEvent(eventName))
                    {
                        return;
                    }
                    TouchHeartbeat(now);
                    KeyEventReceived?.Invoke(id, eventName);
                    break;
                case "page_request":
                    if (!IsConnected || !TryGetInt32(root, "page", out var page) ||
                        page < 0 || page > MaxRequestedPage)
                    {
                        return;
                    }
                    bool notifyPageRequest;
                    lock (messageLock)
                    {
                        Interlocked.Exchange(ref lastMessageTimestamp, now);
                        notifyPageRequest = now - lastPageRequestTimestamp >= PageRequestDebounceMilliseconds;
                        if (notifyPageRequest)
                        {
                            lastPageRequestTimestamp = now;
                        }
                    }
                    if (notifyPageRequest)
                    {
                        PageRequested?.Invoke(page);
                    }
                    break;
                case "stop_all":
                    if (!IsConnected) return;
                    TouchHeartbeat(now);
                    StopAllRequested?.Invoke();
                    break;
                case "lock_changed":
                    if (!IsConnected ||
                        !root.TryGetProperty("locked", out var lockedElement) ||
                        (lockedElement.ValueKind != JsonValueKind.True && lockedElement.ValueKind != JsonValueKind.False))
                    {
                        return;
                    }
                    TouchHeartbeat(now);
                    LockChanged?.Invoke(lockedElement.GetBoolean());
                    break;
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
        }
    }

    private bool AllowMessageLocked(long now)
    {
        if (now < windowStartTimestamp || now - windowStartTimestamp >= RateWindowMilliseconds)
        {
            windowStartTimestamp = now;
            messagesInWindow = 0;
        }
        if (messagesInWindow >= MaxMessagesPerWindow)
        {
            return false;
        }
        messagesInWindow++;
        return true;
    }

    private void TouchHeartbeat(long now)
    {
        lock (messageLock)
        {
            Interlocked.Exchange(ref lastMessageTimestamp, now);
        }
    }

    private static bool IsKeyEvent(string eventName) =>
        eventName.Equals("down", StringComparison.OrdinalIgnoreCase) ||
        eventName.Equals("armed", StringComparison.OrdinalIgnoreCase) ||
        eventName.Equals("up", StringComparison.OrdinalIgnoreCase);

    private static bool TryGetInt32(JsonElement root, string name, out int value)
    {
        value = 0;
        return root.TryGetProperty(name, out var element) &&
               element.ValueKind == JsonValueKind.Number &&
               element.TryGetInt32(out value);
    }

    public async Task SendPage(SoundProfile profile, int pageIndex)
    {
        if (!IsConnected || pageIndex < 0 || pageIndex >= profile.Pages.Count)
        {
            return;
        }
        var page = profile.Pages[pageIndex];
        var payloads = PreparePagePayloads(page);
        await writeLock.WaitAsync();
        try
        {
            await WriteMessageNoLock(new
            {
                type = "page_begin",
                page = pageIndex,
                pageCount = profile.Pages.Count,
                pageName = page.Name,
                profileName = profile.Name
            });
            for (var slot = 0; slot < SoundPage.SlotCount; slot++)
            {
                var key = page.Keys[slot];
                var payload = payloads[slot];
                await WriteMessageNoLock(new
                {
                    type = "key",
                    slot,
                    id = key.Id,
                    label = TruncateUtf8(key.Label, 63),
                    color = ImageConverter.ParseColor(key.Color),
                    textColor = ImageConverter.ParseColor(key.TextColor),
                    longPressMs = Math.Clamp(key.LongPressMs, 0, 10000),
                    confirmation = key.RequireConfirmation,
                    disabled = key.Disabled || string.IsNullOrWhiteSpace(key.AudioPath),
                    icon = payload
                });
            }
            await WriteMessageNoLock(new { type = "page_end" });
        }
        finally
        {
            writeLock.Release();
        }
    }

    private static string[] PreparePagePayloads(SoundPage page)
    {
        string[] ConvertOnUiThread()
        {
            var result = new string[SoundPage.SlotCount];
            for (var i = 0; i < result.Length; i++)
            {
                var key = page.Keys[i];
                if (!string.IsNullOrWhiteSpace(key.ImagePath) && File.Exists(key.ImagePath))
                {
                    try
                    {
                        result[i] = ImageConverter.ToRgb565Base64(key.ImagePath, key.Color);
                    }
                    catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException or NotSupportedException)
                    {
                    }
                }
            }
            return result;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            return ConvertOnUiThread();
        }
        return dispatcher.Invoke(ConvertOnUiThread);
    }

    public Task SendKeyState(string keyId, bool active, bool confirmation) => SendMessage(new
    {
        type = "key_state",
        id = keyId,
        active,
        confirmation
    });

    public Task SendState(bool audioRunning, int activeSounds, bool locked) => SendMessage(new
    {
        type = "state",
        audioRunning,
        activeSounds,
        locked
    });

    public Task SendLock(bool locked) => SendMessage(new { type = "lock", locked });

    private async Task SendMessage(object message)
    {
        if (!IsConnected)
        {
            return;
        }
        await writeLock.WaitAsync();
        try
        {
            await WriteMessageNoLock(message);
        }
        finally
        {
            writeLock.Release();
        }
    }

    private Task WriteMessageNoLock(object message)
    {
        var current = port;
        if (current is null || !current.IsOpen)
        {
            return Task.CompletedTask;
        }
        return WriteLine(current, message);
    }

    private async Task WriteLine(SerialPort target, object message)
    {
        var json = JsonSerializer.Serialize(message, jsonOptions);
        var bytes = Encoding.UTF8.GetBytes(json + "\n");
        await target.BaseStream.WriteAsync(bytes, cancellation.Token);
    }

    private void CloseCurrent()
    {
        SerialPort? old;
        lock (portLock)
        {
            old = port;
            port = null;
            CurrentPortName = "";
        }
        var wasConnected = IsConnected;
        IsConnected = false;
        if (old is not null)
        {
            try
            {
                if (old.IsOpen)
                {
                    old.Close();
                }
            }
            catch (IOException)
            {
            }
            old.Dispose();
        }
        if (wasConnected)
        {
            ConnectionChanged?.Invoke();
        }
    }

    private static string TruncateUtf8(string value, int maximumBytes)
    {
        if (Encoding.UTF8.GetByteCount(value) <= maximumBytes)
        {
            return value;
        }
        var builder = new StringBuilder();
        var count = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            var size = rune.Utf8SequenceLength;
            if (count + size > maximumBytes)
            {
                break;
            }
            builder.Append(rune.ToString());
            count += size;
        }
        return builder.ToString();
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        cancellation.Cancel();
        CloseCurrent();
        cancellation.Dispose();
        writeLock.Dispose();
    }
}
