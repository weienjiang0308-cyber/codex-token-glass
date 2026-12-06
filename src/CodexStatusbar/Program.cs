using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace CodexStatusbar;

/// <summary>Parsed command line. Nothing here touches the UI, so <c>--no-overlay</c> stays headless.</summary>
internal sealed record CommandLineOptions(
    string SessionRoot,
    string? SettingsPath,
    string? ForcedThreadId,
    bool Debug,
    bool NoOverlay,
    bool Background,
    bool RestartWait,
    bool PositionFastDebug,
    int? DurationSeconds)
{
    public static CommandLineOptions Parse(IReadOnlyList<string> args)
    {
        string? settingsPath = null;
        string? threadId = null;
        var debug = false;
        var noOverlay = false;
        var background = false;
        var restartWait = false;
        var positionFastDebug = false;
        int? durationSeconds = null;

        for (var index = 0; index < args.Count; index++)
        {
            var argument = args[index];
            if (argument.Equals("--debug", StringComparison.OrdinalIgnoreCase))
            {
                debug = true;
            }
            else if (argument.Equals("--no-overlay", StringComparison.OrdinalIgnoreCase))
            {
                noOverlay = true;
            }
            else if (argument.Equals("--background", StringComparison.OrdinalIgnoreCase)
                || argument.Equals("--watch-codex", StringComparison.OrdinalIgnoreCase))
            {
                // What the HKCU Run value launches: no visible window, tray only, and the overlay
                // appears by itself when Codex does.
                background = true;
            }
            else if (argument.Equals("--restart-wait", StringComparison.OrdinalIgnoreCase))
            {
                // Internal: the tray's "Restart Statusbar" relaunches this exe while the old process
                // is still releasing the single-instance mutex.
                restartWait = true;
            }
            else if (argument.Equals("--position-fast-debug", StringComparison.OrdinalIgnoreCase))
            {
                // The manual counterpart of the tray's "Position diagnostics": summarise the position
                // pipeline every second instead of only when something changes. It implies --debug,
                // because the block is written to the debug log.
                positionFastDebug = true;
                debug = true;
            }
            else if (argument.Equals("--thread", StringComparison.OrdinalIgnoreCase))
            {
                threadId = TakeValue(args, ref index, "--thread");
            }
            else if (argument.Equals("--duration", StringComparison.OrdinalIgnoreCase))
            {
                var raw = TakeValue(args, ref index, "--duration");
                durationSeconds = int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
                    && seconds > 0
                        ? seconds
                        : throw new ArgumentException("--duration needs a positive number of seconds.", nameof(args));
            }
            else if (argument.Equals("--settings", StringComparison.OrdinalIgnoreCase))
            {
                var raw = TakeValue(args, ref index, "--settings");
                if (!Path.IsPathFullyQualified(raw))
                {
                    throw new ArgumentException("--settings only accepts an absolute settings file path.", nameof(args));
                }

                settingsPath = Path.GetFullPath(raw);
            }
        }

        return new CommandLineOptions(
            SessionPathResolver.Resolve(args),
            settingsPath,
            threadId,
            debug,
            noOverlay,
            background,
            restartWait,
            positionFastDebug,
            durationSeconds);
    }

    private static string TakeValue(IReadOnlyList<string> args, ref int index, string name)
    {
        if (index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]))
        {
            throw new ArgumentException($"{name} requires a value.", nameof(args));
        }

        index++;
        return args[index];
    }
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Codex.SpeedMetrics.HostTokenizer.Initialize();
        if (args.Length >= 2 && args[0] == "--composer-font-probe")
        {
            using var tracker = new ComposerDockTracker(() => new IntPtr(long.Parse(args[1]))) { Enabled = true };
            tracker.Start();
            var until = DateTime.UtcNow.AddSeconds(6);
            while (tracker.Latest.Typeface is null && DateTime.UtcNow < until) Thread.Sleep(50);
            Console.WriteLine(JsonSerializer.Serialize(new { tracker.Latest.Typeface, tracker.Latest.Source, tracker.Latest.Failure, tracker.Latest.PopupOpen }));
            return 0;
        }
        if(args.Length>=2 && args[0]=="--settings-controls-probe")return SettingsControlsProbe.Run(args[1]);
        if(args.Length>=2 && args[0]=="--font-probe")return FontProbe.Run(args[1]);
        if(args.Length>=3 && args[0]=="--visible-route-watch")
        {
            using var monitor=new VisibleConversationMonitor(()=>long.Parse(args[1]),StateDatabase.ResolvePath());monitor.Start();
            var end=DateTime.UtcNow.AddSeconds(double.Parse(args[2]));long previous=-1;
            while(DateTime.UtcNow<end){var sample=monitor.Latest;if(sample.Version!=previous){Console.WriteLine(JsonSerializer.Serialize(sample));Console.Out.Flush();previous=sample.Version;}Thread.Sleep(50);}
            return 0;
        }

        if(args.Length>=2 && args[0]=="--statistics-demo")return StatisticsPublicDemo.Run(args[1]);
        if(args.Length>=2 && args[0]=="--usage-record-json")
        {
            Codex.SpeedMetrics.IGatewayTimingLookup? gw = args.Length >= 3
                ? (args[2].Equals("none", StringComparison.OrdinalIgnoreCase) ? null : new Codex.SpeedMetrics.MagpieGatewayTimingStore(args[2]))
                : Codex.SpeedMetrics.MagpieGatewayTimingStore.TryCreateDefault();
            gw?.Refresh();
            var analyzer = new Codex.SpeedMetrics.ResponseSpeedAnalyzer(preferModern: false, gatewayLookup: gw);
            using (var stream = new FileStream(args[1], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                while (reader.ReadLine() is string line) analyzer.ObserveLine(line);
            }
            var current = analyzer.CurrentSegment;
            var totalTokens = current?.TotalTokens ?? analyzer.SessionTotalTokens;
            var inputTokens = current?.InputTokens ?? analyzer.SessionInputTokens;
            var outputTokens = current?.OutputTokens ?? analyzer.SessionOutputTokens;
            var cachedTokens = current?.CachedInputTokens ?? analyzer.SessionCachedInputTokens;
            var cacheKnownInput = current?.CacheKnownInputTokens ?? analyzer.SessionCacheKnownInputTokens;
            var cachePercent = cacheKnownInput > 0 ? 100d * cachedTokens / cacheKnownInput : (double?)null;
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                TotalTokens = totalTokens,
                InputTokens = inputTokens,
                OutputTokens = outputTokens,
                CachedInputTokens = cachedTokens,
                CacheKnownInputTokens = cacheKnownInput,
                CachePercent = cachePercent,
                CurrentModel = current?.ServedModel ?? current?.Model,
                CurrentRoute = current?.Route,
                SegmentIndex = current?.Index ?? 0,
                SegmentPending = analyzer.IsSegmentPending,
                SessionTotals = new
                {
                    TotalTokens = analyzer.SessionTotalTokens,
                    InputTokens = analyzer.SessionInputTokens,
                    OutputTokens = analyzer.SessionOutputTokens,
                    CachedInputTokens = analyzer.SessionCachedInputTokens,
                    CacheKnownInputTokens = analyzer.SessionCacheKnownInputTokens,
                    CachePercent = analyzer.SessionCacheKnownInputTokens > 0
                        ? 100d * analyzer.SessionCachedInputTokens / analyzer.SessionCacheKnownInputTokens
                        : (double?)null,
                    CompletedResponses = analyzer.SessionCompletedResponses
                },
                Segments = analyzer.Segments,
                SourceConflictCount = analyzer.SourceConflictCount
            }));
            return 0;
        }

        if(args.Length>=2 && args[0]=="--settings-corner-probe") return SettingsCornerProbe.Run(args[1],args.Length>=3?int.Parse(args[2]):0);
        if (args.Length >= 3 && args[0] == "--resolve-title-json")
        {
            if (args.Length >= 4)
            {
                // Optional fourth value: the IPC-followed thread, used only to pick among equal names.
                var unique = StateDatabase.TryReadUniqueDisplayName(args[1], args[2]);
                var route = VisibleConversationMonitor.Disambiguate(new(unique?.Id, args[2], "probe"), args[3], args[1]);
                Console.WriteLine(JsonSerializer.Serialize(new { Id = route.ThreadId, route.Source }));
                return 0;
            }
            Console.WriteLine(JsonSerializer.Serialize(StateDatabase.TryReadUniqueDisplayName(args[1], args[2])));
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--visible-route-json")
        {
            var resolver = new VisibleConversationResolver();
            using var monitor = new TokenLogMonitor(SessionPathResolver.Resolve()) { RequireVisibleConversation = true };
            var end = DateTime.UtcNow.AddSeconds(args.Length >= 3 ? double.Parse(args[2]) : 0);
            string? previous = null;
            do
            {
                var route = resolver.Read(long.Parse(args[1]), StateDatabase.ResolvePath());
                monitor.PreferredThreadId = route.ThreadId;
                var sample = monitor.Poll();
                var json = JsonSerializer.Serialize(new { route.ThreadId, route.Title, route.Source,
                    Tokens = sample?.TotalTokens, AverageTps = sample?.AverageTps });
                if (json != previous) { Console.WriteLine(json); Console.Out.Flush(); previous = json; }
                if (DateTime.UtcNow >= end) break;
                Thread.Sleep(250);
            } while (true);
            return 0;
        }

        if (args.Length >= 2 && args[0] == "--motion-probe") return SettingsMotionProbe.Run(args[1]);
        if (args.Contains("--speed-json")) return Codex.SpeedMetrics.SpeedCli.Run(args);
        if (args.Length >= 2 && args[0] == "--glass-preview") return GlassStatisticsPreview.Run(args[1]);
        if (args.Contains("--statistics-json"))
        {
            using var statistics = new UsageStatisticsService(SessionPathResolver.Resolve(), background: false);
            statistics.RefreshAsync(CancellationToken.None).GetAwaiter().GetResult();
            var state = statistics.Current!;
            Console.WriteLine(JsonSerializer.Serialize(new { Snapshot = state,
                ByThread = state.Entries.GroupBy(e => e.Thread).ToDictionary(g => g.Key, g => Codex.SpeedMetrics.UsageTotals.Sum(g)),
                Days = Codex.SpeedMetrics.UsageMerge.Combine(state.OfficialDays, state.Entries, DateOnly.FromDateTime(DateTime.UtcNow)) }));
            return statistics.Current?.Error is null ? 0 : 1;
        }
        CommandLineOptions options;
        try
        {
            options = CommandLineOptions.Parse(args);
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 2;
        }

        if(args.Contains("--control-exit"))return LocalControl.RequestExit()?0:3;
        if(args.Contains("--control-panel"))return LocalControl.Send(LocalControl.TogglePanelCommand)?0:3;
        if(args.Contains("--control-settings"))return LocalControl.Send(LocalControl.OpenSettingsCommand)?0:3;
        if(args.Contains("--control-close-settings"))return LocalControl.Send(LocalControl.CloseSettingsCommand)?0:3;
        if(args.Contains("--control-stats"))return LocalControl.Send(LocalControl.OpenStatisticsCommand)?0:3;
        if(args.Contains("--control-close-stats"))return LocalControl.Send(LocalControl.CloseStatisticsCommand)?0:3;
        if(args.Contains("--configure-ui"))
        {
            string? Value(string key){var index=Array.IndexOf(args,key);return index>=0&&index+1<args.Length?args[index+1]:null;}
            var language=Value("--language");
            if(language is not null)
            {
                if(language is not ("auto" or "zh" or "en"))return 2;
                CodexUi.Language=language;
            }
            var glass=Value("--glass-transparency");
            if(glass is not null)
            {
                if(!int.TryParse(glass,out var percent)||percent<0||percent>100)return 2;
                CodexUi.GlassTransparency=percent;
            }
            return 0;
        }

        if (ProbeRunner.TryRun(args, options.SessionRoot))
        {
            return ProbeRunner.LastExitCode;
        }

        // Startup registration is a plain CLI action: it needs no overlay, no tray and no mutex, and
        // it must stay usable from a script or a support session.
        if (StartupCommandLine.TryRun(args, options.SettingsPath))
        {
            return StartupCommandLine.LastExitCode;
        }

        if (options.NoOverlay)
        {
            return HeadlessRunner.Run(options);
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        // Single instance. A logon launch, a double-click and start-monitor.bat must never produce two
        // overlays, two trays or two IPC consumers. The second process exits quietly — except when it
        // is a deliberate restart, which waits for the outgoing process to release the name.
        using var singleInstanceMutex = AcquireSingleInstance(options.RestartWait);
        if (singleInstanceMutex is null)
        {
            return 0;
        }

        Application.Run(new OverlayContext(
            options.SessionRoot,
            options.SettingsPath,
            new DebugDiagnostics(options.Debug),
            options.ForcedThreadId,
            options.Background,
            options.PositionFastDebug));
        GC.KeepAlive(singleInstanceMutex);
        return 0;
    }

    /// <summary>Name of the single-instance object. <c>Local\</c>: one per logon session, no admin.</summary>
    internal const string SingleInstanceMutexName = "Local\\CodexStatusbar.SingleInstance";

    private static Mutex? AcquireSingleInstance(bool waitForRestart)
    {
        var deadline = DateTime.UtcNow.AddSeconds(waitForRestart ? 15 : 0);

        while (true)
        {
            var mutex = new Mutex(
                initiallyOwned: true,
                name: SingleInstanceMutexName,
                createdNew: out var createdNew);
            if (createdNew)
            {
                return mutex;
            }

            mutex.Dispose();
            if (DateTime.UtcNow >= deadline)
            {
                // Another instance owns the name. Nothing to do: it is already watching Codex.
                return null;
            }

            Thread.Sleep(200);
        }
    }
}

internal static class SessionPathResolver
{
    public static string Resolve(IReadOnlyList<string>? arguments = null)
    {
        if (arguments is not null)
        {
            for (var index = 0; index < arguments.Count - 1; index++)
            {
                if (arguments[index].Equals("--sessions", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(arguments[index + 1]))
                {
                    return Normalize(arguments[index + 1]);
                }
            }
        }

        var codexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(codexHome))
        {
            codexHome = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".codex");
        }

        return Path.Combine(Normalize(codexHome), "sessions");
    }

    public static string Normalize(string path)
    {
        var expanded = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (expanded.Equals("~", StringComparison.Ordinal)
            || expanded.StartsWith($"~{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
        {
            expanded = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                expanded.Length == 1 ? string.Empty : expanded[2..]);
        }

        return Path.GetFullPath(expanded);
    }
}

/// <summary>
/// One immutable view of the active conversation. Every numeric member is official Codex data;
/// nothing is estimated. Optional members default so existing probe JSON keeps deserialising.
/// </summary>
internal sealed record TokenSnapshot(
    string ThreadId,
    string LogPath,
    long TotalTokens,
    long InputTokens,
    long CachedInputTokens,
    long OutputTokens,
    long ReasoningOutputTokens,
    long ContextUsedTokens,
    long ContextWindowTokens,
    DateTime UpdatedAtUtc,
    string Title = "",
    string? TurnId = null,
    bool Streaming = false,
    long TurnGenerationMs = 0,
    long TurnOutputTokens = 0,
    long? FirstItemStartMs = null,
    long? LastItemEndMs = null,
    double? Tps = null,
    double? LastTurnTps = null,
    double? TtftMs = null,
    bool TpsHeld = false,
    string BaselineSource = "none",
    string Source = "none",
    long RolloutOffset = 0,
    IReadOnlyList<string>? Warnings = null,
    int CodexProcessId = 0,
    string CodexVersion = "unknown",
    string TpsState = "idle",
    long MergedModelElapsedMs = 0,
    IReadOnlyList<string>? ModelIntervals = null,
    string Carrier = "none",
    int DedupIgnored = 0,
    long? TurnElapsedMs = null,
    double? PeakTps = null,
    double? AverageTps = null,
    int TimedResponseCount = 0,
    int CompletedResponseCount = 0,
    bool LiveEstimateConnected = false,
    bool ToolRunning = false,
    string? Activity = null,
    double? LastResponseTps = null,
    int GatewayMatchedResponseCount = 0,
    int HiddenReasoningResponseCount = 0,
    int BufferedBurstResponseCount = 0,
    double? EndToEndAverageTps = null,
    string TimingSource = "rollout",
    long CacheKnownInputTokens = -1,
    string? ActiveModel = null,
    string? ActiveRoute = null,
    int SegmentIndex = 0,
    bool SpeedMayReadHigh = false)
{
    public long EffectiveCacheInputDenominator => CacheKnownInputTokens >= 0 ? CacheKnownInputTokens : InputTokens;

    public double? CacheHitPercent => MetricFormat.CacheHitPercent(EffectiveCacheInputDenominator, CachedInputTokens);

    /// <summary>Cache-hit rate as a plain number for the layout code (0 when undefined).</summary>
    public double CacheHitPercentValue => CacheHitPercent ?? 0d;

    public double ContextPercent => ContextWindowTokens <= 0
        ? 0
        : Math.Clamp(ContextUsedTokens * 100d / ContextWindowTokens, 0, 100);

    public long UncachedInputTokens => Math.Max(0, EffectiveCacheInputDenominator - CachedInputTokens);

    public bool HasUsage => TotalTokens > 0 || InputTokens > 0 || OutputTokens > 0;
}

internal sealed record ActiveThreadRouteStatus(
    string? ThreadId,
    int ActiveWindowCount,
    bool IsConnected,
    long Version,
    string? LastError);

/// <summary>
/// Connects read-only to the Windows named pipe <c>\\.\pipe\codex-ipc</c> and follows
/// <c>thread-stream-following-changed</c> broadcasts to learn which conversation Codex Desktop has
/// open. Framing is a 4-byte little-endian length prefix followed by UTF-8 JSON.
/// </summary>
internal sealed class CodexIpcActiveThreadMonitor : IDisposable
{
    private const int MaximumWireFrameBytes = 256 * 1024 * 1024;
    private const int MaximumJsonFrameBytes = 4 * 1024 * 1024;
    private const string SourceClientId = "codex-statusbar";

    private readonly object _sync = new();
    private readonly Dictionary<string, ActiveConversation> _activeByWindow = new(StringComparer.Ordinal);
    private CancellationTokenSource? _cancellation;
    private Task? _runner;
    private string? _activeThreadId;
    private string? _lastError;
    private bool _isConnected;
    private long _sequence;
    private long _version;

    /// <summary>
    /// Constructs the monitor without connecting. The pipe is only worth opening while Codex is
    /// running — an idle reconnect loop against a pipe that does not exist is exactly the background
    /// cost this project refuses to pay when Codex is closed.
    /// </summary>
    public CodexIpcActiveThreadMonitor()
    {
    }

    /// <summary>True while the reader task is running.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_sync)
            {
                return _runner is not null;
            }
        }
    }

    /// <summary>Starts the reader if it is not already running. Idempotent.</summary>
    public void Start()
    {
        lock (_sync)
        {
            if (_runner is not null)
            {
                return;
            }

            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;
            _runner = Task.Run(() => RunAsync(token));
        }
    }

    /// <summary>
    /// Stops the reader and clears every conversation it had resolved, so a later Codex start can
    /// never inherit a stale thread id or connection state.
    /// </summary>
    public void Stop()
    {
        CancellationTokenSource? cancellation;
        Task? runner;
        lock (_sync)
        {
            cancellation = _cancellation;
            runner = _runner;
            _cancellation = null;
            _runner = null;
        }

        try
        {
            cancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already torn down.
        }

        try
        {
            runner?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // Cancelling the background reader during a detach is normal.
        }

        cancellation?.Dispose();

        // Reset the observable state and drop the resolved conversation.
        lock (_sync)
        {
            _lastError = null;
        }

        MarkDisconnected(null);
    }

    /// <summary>
    /// Diagnostic tap: receives one line for every IPC lifecycle event and frame. Used by
    /// <c>--ipc-probe</c> to show exactly what Codex sends, which is what a future Codex update
    /// needs to be diagnosed against. Null in normal operation.
    /// </summary>
    public static Action<string>? FrameObserver { get; set; }

    public ActiveThreadRouteStatus GetStatus()
    {
        lock (_sync)
        {
            return new ActiveThreadRouteStatus(
                _activeThreadId,
                _activeByWindow.Count,
                _isConnected,
                _version,
                _lastError);
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var retryDelay = TimeSpan.FromMilliseconds(350);

        while (!cancellationToken.IsCancellationRequested)
        {
            if (!Codex.SpeedMetrics.CodexLiveStream.PipeExists("codex-ipc"))
            {
                MarkDisconnected("codex-ipc pipe not present");
                try
                {
                    await Task.Delay(retryDelay, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                retryDelay = TimeSpan.FromMilliseconds(Math.Min(30_000, retryDelay.TotalMilliseconds * 2));
                continue;
            }

            try
            {
                using var pipe = new NamedPipeClientStream(
                    ".",
                    "codex-ipc",
                    PipeDirection.InOut,
                    PipeOptions.Asynchronous);

                await pipe.ConnectAsync(2500, cancellationToken).ConfigureAwait(false);
                FrameObserver?.Invoke("connected to \\\\.\\pipe\\codex-ipc");
                MarkConnected();
                retryDelay = TimeSpan.FromMilliseconds(350);
                await SendInitializeAsync(pipe, cancellationToken).ConfigureAwait(false);
                FrameObserver?.Invoke("sent initialize");

                while (!cancellationToken.IsCancellationRequested && pipe.IsConnected)
                {
                    var prefix = new byte[sizeof(uint)];
                    if (!await ReadExactlyAsync(pipe, prefix, cancellationToken).ConfigureAwait(false))
                    {
                        break;
                    }

                    var frameLength = BinaryPrimitives.ReadUInt32LittleEndian(prefix);
                    if (frameLength == 0 || frameLength > MaximumWireFrameBytes)
                    {
                        throw new InvalidDataException($"Invalid Codex IPC frame length: {frameLength}");
                    }

                    if (frameLength > MaximumJsonFrameBytes)
                    {
                        await DrainExactlyAsync(pipe, frameLength, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    var payload = new byte[(int)frameLength];
                    if (!await ReadExactlyAsync(pipe, payload, cancellationToken).ConfigureAwait(false))
                    {
                        break;
                    }

                    try
                    {
                        ProcessFrame(payload);
                    }
                    catch (Exception exception) when (exception is JsonException or InvalidOperationException)
                    {
                        // A single unknown or incomplete message must not kill the whole IPC listener.
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or InvalidDataException or JsonException or InvalidOperationException or TimeoutException)
            {
                FrameObserver?.Invoke("error " + exception.GetType().Name + ": " + exception.Message);
                MarkDisconnected(exception.Message);
            }

            FrameObserver?.Invoke("disconnected");

            MarkDisconnected(null);
            try
            {
                await Task.Delay(retryDelay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            retryDelay = TimeSpan.FromMilliseconds(Math.Min(30_000, retryDelay.TotalMilliseconds * 2));
        }
    }

    private static async Task SendInitializeAsync(Stream pipe, CancellationToken cancellationToken)
    {
        var request = new
        {
            type = "request",
            requestId = Guid.NewGuid().ToString(),
            sourceClientId = SourceClientId,
            version = 0,
            method = "initialize",
            @params = new { clientType = SourceClientId }
        };
        var payload = JsonSerializer.SerializeToUtf8Bytes(request);
        var prefix = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(prefix, (uint)payload.Length);
        await pipe.WriteAsync(prefix.AsMemory(), cancellationToken).ConfigureAwait(false);
        await pipe.WriteAsync(payload.AsMemory(), cancellationToken).ConfigureAwait(false);
        await pipe.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private void ProcessFrame(byte[] payload)
    {
        FrameObserver?.Invoke("recv " + Encoding.UTF8.GetString(payload));
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        if (!root.TryGetProperty("type", out var type)
            || type.ValueKind != JsonValueKind.String
            || type.GetString() != "broadcast"
            || !root.TryGetProperty("method", out var method)
            || method.ValueKind != JsonValueKind.String
            || !root.TryGetProperty("params", out var parameters)
            || parameters.ValueKind != JsonValueKind.Object)
        {
            // client-discovery-request and initialize responses are intentionally ignored.
            return;
        }

        var methodName = method.GetString();
        if (methodName == "client-status-changed")
        {
            ProcessClientStatusChanged(parameters);
            return;
        }

        // Our read-only telemetry followers are not application windows and must never select
        // the active chat merely because they subscribed to it.
        if (parameters.TryGetProperty("speedObserver", out var observer) && observer.ValueKind == JsonValueKind.True)
            return;

        if (methodName != "thread-stream-following-changed"
            || !parameters.TryGetProperty("conversationId", out var conversationIdElement)
            || !parameters.TryGetProperty("hostId", out var hostIdElement)
            || !parameters.TryGetProperty("following", out var followingElement)
            || conversationIdElement.ValueKind != JsonValueKind.String
            || hostIdElement.ValueKind != JsonValueKind.String
            || followingElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return;
        }

        var conversationId = conversationIdElement.GetString();
        var hostId = hostIdElement.GetString();
        var sourceClientId = root.TryGetProperty("sourceClientId", out var sourceElement)
            && sourceElement.ValueKind == JsonValueKind.String
            ? sourceElement.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(conversationId) || string.IsNullOrWhiteSpace(hostId))
        {
            return;
        }

        // The client id identifies the window; a broadcast that omits it is still followed.
        var key = $"{sourceClientId ?? "unattributed"}\u001f{hostId}";
        lock (_sync)
        {
            if (followingElement.GetBoolean())
            {
                _activeByWindow[key] = new ActiveConversation(conversationId, ++_sequence);
            }
            else if (_activeByWindow.TryGetValue(key, out var active)
                && active.ThreadId.Equals(conversationId, StringComparison.OrdinalIgnoreCase))
            {
                _activeByWindow.Remove(key);
            }

            RecomputeActiveThread();
        }
    }

    private void ProcessClientStatusChanged(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("status", out var statusElement)
            || statusElement.ValueKind != JsonValueKind.String
            || statusElement.GetString() != "disconnected"
            || !parameters.TryGetProperty("clientId", out var clientIdElement)
            || clientIdElement.ValueKind != JsonValueKind.String)
        {
            return;
        }

        var clientId = clientIdElement.GetString();
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return;
        }

        var keyPrefix = $"{clientId}\u001f";
        lock (_sync)
        {
            foreach (var key in _activeByWindow.Keys
                .Where(key => key.StartsWith(keyPrefix, StringComparison.Ordinal))
                .ToArray())
            {
                _activeByWindow.Remove(key);
            }

            RecomputeActiveThread();
        }
    }

    private void MarkConnected()
    {
        lock (_sync)
        {
            _activeByWindow.Clear();
            _activeThreadId = null;
            _lastError = null;
            _isConnected = true;
            _version++;
        }
    }

    private void MarkDisconnected(string? error)
    {
        lock (_sync)
        {
            var changed = _isConnected || _activeByWindow.Count > 0 || _activeThreadId is not null;
            _isConnected = false;
            _activeByWindow.Clear();
            _activeThreadId = null;
            if (!string.IsNullOrWhiteSpace(error))
            {
                _lastError = error;
            }

            if (changed)
            {
                _version++;
            }
        }
    }

    private void RecomputeActiveThread()
    {
        var nextThreadId = _activeByWindow.Values
            .OrderByDescending(item => item.Sequence)
            .Select(item => item.ThreadId)
            .FirstOrDefault();
        if (!string.Equals(nextThreadId, _activeThreadId, StringComparison.OrdinalIgnoreCase))
        {
            _activeThreadId = nextThreadId;
            _version++;
        }
    }

    private static async Task<bool> ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }

    private static async Task DrainExactlyAsync(Stream stream, uint bytesToDrain, CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        var remaining = (long)bytesToDrain;
        while (remaining > 0)
        {
            var requested = (int)Math.Min(buffer.Length, remaining);
            var read = await stream.ReadAsync(buffer.AsMemory(0, requested), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException("Codex IPC closed before a complete frame arrived.");
            }

            remaining -= read;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Stop();
    }

    private int _disposed;
    private sealed record ActiveConversation(string ThreadId, long Sequence);
}

/// <summary>
/// Resolves the active conversation to a rollout file and keeps an incrementally parsed view of it.
///
/// The active thread comes from the IPC <c>conversationId</c>. Restart recovery reads only the last
/// 4 MB of that thread's rollout and then tracks appends from that byte offset. If the IPC is down,
/// the most recently viewed non-archived thread from state_5.sqlite is used instead — never an
/// aggregate across all of ~/.codex.
/// </summary>
internal sealed class TokenLogMonitor : IDisposable
{
    private readonly Codex.SpeedMetrics.SpeedObserver _speedObserver;
    private readonly Codex.SpeedMetrics.ResponseSpeedDisplay _responseSpeedDisplay = new();
    private static readonly TimeSpan StateDatabaseRefreshInterval = TimeSpan.FromSeconds(5);

    private readonly string _sessionRoot;
    private readonly string _stateDatabasePath;
    private readonly FileSystemWatcher? _watcher;
    private readonly ConcurrentQueue<string> _changedPaths = new();
    private readonly ConcurrentDictionary<string, bool> _rootSessionCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (RolloutReader Reader, string Path, string Baseline)> _readers = new(StringComparer.Ordinal);

    private RolloutReader? _reader;
    private StateThreadRecord? _stateRecord;
    private string? _readerPath;
    private string? _selectedThreadId;
    private string _selectionSource = "none";
    private string _baselineSource = "none";
    private string? _cachedSignature;
    private TokenSnapshot? _lastSnapshot;
    private bool _initialSnapshotPending;
    private DateTime _lastStateDatabaseQueryUtc = DateTime.MinValue;

    // Resolved once: enumerating processes on every poll would be wasteful, and the client's PID
    // and package version do not change while it runs.
    private CodexDesktopInfo _codexInfo = CodexDesktopInfo.Unknown;
    private bool _codexInfoResolved;

    public TokenLogMonitor(string? sessionRoot = null, string? stateDatabasePath = null)
    {
        _sessionRoot = sessionRoot ?? SessionPathResolver.Resolve();
        _speedObserver = new Codex.SpeedMetrics.SpeedObserver(
            string.Equals(Path.GetFullPath(_sessionRoot), Path.GetFullPath(SessionPathResolver.Resolve()), StringComparison.OrdinalIgnoreCase));
        _stateDatabasePath = stateDatabasePath ?? StateDatabase.ResolvePathForSessionsRoot(_sessionRoot);

        if (!Directory.Exists(_sessionRoot))
        {
            return;
        }

        _watcher = new FileSystemWatcher(_sessionRoot, "*.jsonl")
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName
                | NotifyFilters.CreationTime | NotifyFilters.Size,
            EnableRaisingEvents = true
        };
        _watcher.Changed += OnLogChanged;
        _watcher.Created += OnLogChanged;
        _watcher.Renamed += (_, eventArgs) => _changedPaths.Enqueue(eventArgs.FullPath);
    }

    public long ActiveSessionVersion { get; private set; }

    public string? ActiveThreadId => _selectedThreadId;

    public string? PreferredThreadId { get; set; }

    public bool PinActiveSession { get; set; }
    public bool RequireVisibleConversation { get; set; }

    /// <summary>
    /// True when <c>--thread</c> pinned this monitor to one conversation. An explicit pin is trusted
    /// even for a session that is not a Codex Desktop root session (for example a <c>codex exec</c>
    /// rollout), which is what makes headless live tracing and troubleshooting possible.
    /// </summary>
    public bool IsForcedPin { get; set; }

    /// <summary>Bytes parsed from the current rollout file (for the debug log).</summary>
    public long RolloutOffset => _reader?.Offset ?? 0;

    /// <summary>True when the active conversation came from the state_5.sqlite fallback.</summary>
    public bool UsedStateDatabaseFallback => _selectionSource == "sqlite-fallback";

    public TokenSnapshot? Poll(bool forceFullScan = false)
    {
        var preferred = PreferredThreadId;
        var hasPreferred = !string.IsNullOrWhiteSpace(preferred);

        if (RequireVisibleConversation && !PinActiveSession && !hasPreferred)
        {
            if (_selectedThreadId is not null) SwitchActiveLog(null, null, "visible-unresolved");
            _speedObserver.Watch(Array.Empty<string>());
            while (_changedPaths.TryDequeue(out _)) { }
            return null;
        }

        if (PinActiveSession && hasPreferred && _selectedThreadId is null)
        {
            // --thread: pin immediately instead of waiting for a state-database round trip. Without
            // this the first poll would select an unrelated conversation from the database and the
            // pinned thread would never be read until something else changed.
            SelectPreferredRootSession(preferred!, "forced");
        }
        else if (!PinActiveSession && hasPreferred)
        {
            SelectPreferredRootSession(preferred!, "ipc");
        }
        else if (PinActiveSession && _selectedThreadId is not null)
        {
            // Pinned to one conversation: never follow another.
        }
        else if (forceFullScan
            || _selectedThreadId is null
            || DateTime.UtcNow - _lastStateDatabaseQueryUtc > StateDatabaseRefreshInterval)
        {
            // No IPC route (or none yet): state_5.sqlite recency order is the documented fallback.
            SelectFromStateDatabase();
        }

        if (_initialSnapshotPending)
        {
            _initialSnapshotPending = false;
            return BuildSnapshot(readHistory: false);
        }
        DrainChangedPaths();
        EnsureReader();
        RefreshReader();

        return BuildSnapshot();
    }

    /// <summary>Reads only newly appended bytes; re-seeds from the tail when the file was replaced.</summary>
    private void RefreshReader()
    {
        if (_reader is null)
        {
            return;
        }

        try
        {
            if (_reader.TryUpdate() is RolloutUpdateResult.NeedsReinitialize)
            {
                _reader.Initialize();
                if (_reader.RecoveredFromRollout)
                {
                    _baselineSource = "rollout-tail";
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Codex is rotating the file; the next poll retries.
        }
    }

    private void EnsureReader()
    {
        if (_selectedThreadId is null || _reader is not null)
        {
            return;
        }

        var path = _readerPath ?? FindRolloutPath(_selectedThreadId);
        if (path is null)
        {
            // Brand-new empty conversation: no rollout file yet. Show "-- tok/s", "-- tok", "Cache --"
            // and pick it up as soon as the file appears.
            return;
        }

        try
        {
            _reader = new RolloutReader(path);
            _reader.Initialize();
            if (_reader.TailWasExtended)
            {
                // The 4 MB fast path found no usage, so the window was widened. Visible in the debug
                // log because it means the bounded read was not enough for this session.
                _reader.State.Warnings.Add($"tail-window-extended:{_reader.TailWindowBytes / (1024 * 1024)}MB");
            }

            _readerPath = path;
            _baselineSource = _reader.RecoveredFromRollout ? "rollout-tail" : "none";
            if (!_reader.RecoveredFromRollout && _stateRecord is not null)
            {
                // Whatever the tail still holds is authoritative; state_5.sqlite only fills a void.
                _reader.State.ApplyStateDatabaseBaseline(_stateRecord.TokensUsed);
                if (_reader.State.HasCumulativeUsage)
                {
                    _baselineSource = "state-db";
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _reader = null;
            _readerPath = null;
        }
    }

    private void OnLogChanged(object sender, FileSystemEventArgs eventArgs) => _changedPaths.Enqueue(eventArgs.FullPath);

    private void DrainChangedPaths()
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (_changedPaths.TryDequeue(out var path))
        {
            if (!visited.Add(path))
            {
                continue;
            }

            if (_reader is not null && path.Equals(_readerPath, StringComparison.OrdinalIgnoreCase))
            {
                RefreshReader();
            }
            else if (_selectedThreadId is null && IsRootDesktopSession(path))
            {
                SwitchActiveLog(path, ExtractThreadId(path), "rollout");
            }
        }
    }

    private void SelectPreferredRootSession(string threadId, string source)
    {
        if (_selectedThreadId?.Equals(threadId, StringComparison.OrdinalIgnoreCase) == true)
        {
            // Same conversation, but the caller is now the authority that selected it. Without this
            // the source label would stay "sqlite-fallback" forever whenever the very first poll
            // happened before the IPC connection came up — which is the common case, since connecting
            // to the pipe is asynchronous while the state database answers immediately.
            _selectionSource = source;
            EnsureReader();
            return;
        }

        SwitchActiveLog(FindRolloutPath(threadId, requireDesktopRoot: !IsForcedPin), threadId, source);
    }

    /// <summary>Maps a thread id to its rollout file by searching ~/.codex/sessions recursively.</summary>
    /// <param name="requireDesktopRoot">
    /// When true (the normal case) only a root Codex Desktop session is accepted: sub-agent rollouts
    /// replay the parent's session, and CLI/VSCode sessions are not what the strip follows. An
    /// explicit <c>--thread</c> pin passes false, because an operator instruction to look at one
    /// specific conversation should be honoured whatever produced it.
    /// </param>
    private string? FindRolloutPath(string threadId, bool requireDesktopRoot = true)
    {
        if (!Directory.Exists(_sessionRoot) || !IsPlausibleThreadId(threadId))
        {
            return null;
        }

        try
        {
            // The database already maps IDs to rollout paths; directory traversal is recovery only.
            var known = StateDatabase.TryReadThread(_stateDatabasePath, threadId)?.RolloutPath;
            if (!string.IsNullOrWhiteSpace(known) && File.Exists(known)
                && (!requireDesktopRoot || IsRootDesktopSession(known))) return known;
            if (_readers.TryGetValue(threadId, out var cached) && File.Exists(cached.Path)) return cached.Path;
            return Directory.EnumerateFiles(_sessionRoot, $"*{threadId}.jsonl", SearchOption.AllDirectories)
                .Where(path => !requireDesktopRoot || IsRootDesktopSession(path))
                .OrderByDescending(SafeGetLastWriteUtc)
                .FirstOrDefault();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException)
        {
            return null;
        }
    }

    private static bool IsPlausibleThreadId(string threadId) =>
        threadId.Length is >= 8 and <= 64
        && threadId.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    private void SelectFromStateDatabase()
    {
        _lastStateDatabaseQueryUtc = DateTime.UtcNow;
        var record = StateDatabase.TryReadMostRecentThread(_stateDatabasePath);
        if (record is null || string.IsNullOrWhiteSpace(record.Id))
        {
            return;
        }

        if (_selectedThreadId?.Equals(record.Id, StringComparison.OrdinalIgnoreCase) == true)
        {
            return;
        }

        var path = !string.IsNullOrWhiteSpace(record.RolloutPath) && File.Exists(record.RolloutPath)
            ? record.RolloutPath
            : FindRolloutPath(record.Id);
        SwitchActiveLog(path, record.Id, "sqlite-fallback", record);
    }

    private bool IsRootDesktopSession(string path)
    {
        if (_rootSessionCache.ContainsKey(path))
        {
            return true;
        }

        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(
                stream,
                Encoding.UTF8,
                detectEncodingFromByteOrderMarks: true,
                bufferSize: 64 * 1024);
            var firstLine = reader.ReadLine();
            if (string.IsNullOrWhiteSpace(firstLine))
            {
                // A Created event can land before Codex writes the first line; do not cache the miss.
                return false;
            }

            using var document = JsonDocument.Parse(firstLine);
            var root = document.RootElement;
            if (!root.TryGetProperty("type", out var type) || type.GetString() != "session_meta"
                || !root.TryGetProperty("payload", out var payload))
            {
                return false;
            }

            // Sub-agent rollouts replay the parent's session, so ONLY the first physical line is
            // authoritative. Desktop root sessions carry originator == "Codex Desktop"; their source
            // field is "vscode" for Desktop too, so nothing else may be required.
            if (!payload.TryGetProperty("originator", out var originator)
                || originator.ValueKind != JsonValueKind.String
                || !string.Equals(originator.GetString(), "Codex Desktop", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            _rootSessionCache[path] = true;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or JsonException)
        {
            return false;
        }
    }

    private void SwitchActiveLog(string? path, string? threadId, string source, StateThreadRecord? record = null)
    {
        if (_selectedThreadId is { } previous && _reader is not null && _readerPath is not null)
        {
            _readers.Remove(previous);
            _readers[previous] = (_reader, _readerPath, _baselineSource);
            while (_readers.Count > 8) _readers.Remove(_readers.Keys.First());
        }
        _selectedThreadId = threadId;
        _speedObserver.Watch(threadId is null ? Array.Empty<string>() : new[] { threadId });
        _selectionSource = source;
        _stateRecord = record ?? TryReadStateRecord(threadId);
        _reader = null;
        _readerPath = null;
        _baselineSource = "none";
        _cachedSignature = null;
        _lastSnapshot = null;
        ActiveSessionVersion++;
        _initialSnapshotPending = true;
        if (threadId is not null && _readers.TryGetValue(threadId, out var restored)
            && string.Equals(restored.Path, path, StringComparison.OrdinalIgnoreCase))
        {
            _reader = restored.Reader; _readerPath = restored.Path; _baselineSource = restored.Baseline;
            return;
        }
        if (path is not null)
        {
            _readerPath = path;
        }
    }

    private StateThreadRecord? TryReadStateRecord(string? threadId)
    {
        if (string.IsNullOrWhiteSpace(threadId))
        {
            return null;
        }

        try
        {
            return StateDatabase.TryReadThread(_stateDatabasePath, threadId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private TokenSnapshot BuildSnapshot(bool readHistory = true)
    {
        var state = _reader?.State;
        var threadId = _selectedThreadId ?? string.Empty;
        var tracker = state?.Tps;

        var baselineSource = _baselineSource;
        if (state is not null && state.HasCumulativeUsage && baselineSource == "none")
        {
            baselineSource = "rollout-tail";
        }

        var total = state?.TotalTokens ?? 0;
        var input = state?.InputTokens ?? 0;
        var cached = state?.CachedInputTokens ?? 0;
        var cacheKnownInput = state?.CacheKnownInputTokens ?? -1;
        var output = state?.OutputTokens ?? 0;
        var reasoning = state?.ReasoningOutputTokens ?? 0;
        string? activeModel = state?.CurrentModel;
        string? activeRoute = null;
        var segmentIndex = 0;
        if (state is null && _stateRecord is not null)
        {
            // No rollout file yet (or unreadable): state_5.sqlite's official thread total is the only
            // number available, and it is a cumulative (input + output) total.
            total = _stateRecord.TokensUsed;
            cacheKnownInput = 0;
            baselineSource = _stateRecord.TokensUsed > 0 ? "state-db" : baselineSource;
        }

        Codex.SpeedMetrics.SpeedReading? speed = null;
        if (!string.IsNullOrEmpty(threadId))
        {
            _speedObserver.Watch(new[] { threadId });
            speed = readHistory && !string.IsNullOrEmpty(_readerPath)
                ? _speedObserver.Read(threadId, _readerPath) : _speedObserver.ReadLive(threadId);
        }
        var useSegmentLedger = speed is { HasSegmentUsage: true };
        if (useSegmentLedger)
        {
            total = speed!.SegmentTotalTokens;
            input = speed.SegmentInputTokens;
            cached = speed.SegmentCachedInputTokens;
            cacheKnownInput = speed.SegmentCacheKnownInputTokens;
            output = speed.SegmentOutputTokens;
            reasoning = speed.SegmentReasoningOutputTokens;
            activeModel = speed.CurrentModel ?? activeModel;
            activeRoute = speed.CurrentRoute;
            segmentIndex = speed.SegmentIndex;
            baselineSource = speed.SegmentIndex > 1 ? "segment-ledger" : (baselineSource == "none" ? "rollout-ledger" : baselineSource);
        }

        // Desktop IPC broadcasts whole-thread cumulative usage. Only supplement an unswitched single
        // segment before its latest rollout line flushes; never overwrite a switched model/route segment.
        var allowIpcThreadTotal = !useSegmentLedger || (speed!.SegmentIndex <= 1 && !speed.SegmentPending);
        if (allowIpcThreadTotal && _speedObserver.ReadUsage(threadId) is { } liveUsage && liveUsage.Total >= total)
        {
            total = liveUsage.Total; input = liveUsage.Input; cached = liveUsage.Cached;
            cacheKnownInput = liveUsage.Input;
            output = liveUsage.Output; reasoning = liveUsage.Reasoning; baselineSource = "ipc-usage";
        }
        var display = speed is null ? (Rate: (double?)null, Held: false) : _responseSpeedDisplay.Read(speed);
        var tps = display.Rate;
        var lastTurnTps = speed?.AverageTps;
        var warnings = state is null ? null : state.Warnings.ToArray();
        var path = _readerPath ?? string.Empty;

        // The unioned model-output windows, rendered as "[start,end] [start,end]".
        var intervals = tracker is null
            ? null
            : tracker.ModelIntervals
                .Take(12)
                .Select(interval => string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{interval.Start},{interval.End}]"))
                .ToArray();

        var dedupIgnored = (state?.DuplicateUsageReadingsIgnored ?? 0)
            + (tracker?.DuplicateResponseSamplesIgnored ?? 0);

        // Re-detect while Codex is not running, so the debug log starts reporting a PID and version
        // as soon as it starts (and after a Codex restart).
        if (!_codexInfoResolved || _codexInfo.ProcessId == 0)
        {
            _codexInfo = CodexDesktopInfo.Detect();
            _codexInfoResolved = _codexInfo.ProcessId != 0;
        }

        var signature = string.Join(
            '\u001f',
            threadId,
            _selectionSource,
            path,
            baselineSource,
            state?.CurrentTurnId ?? string.Empty,
            state?.Streaming == true ? "1" : "0",
            total.ToString(CultureInfo.InvariantCulture),
            input.ToString(CultureInfo.InvariantCulture),
            cached.ToString(CultureInfo.InvariantCulture),
            output.ToString(CultureInfo.InvariantCulture),
            tracker?.TurnGenerationMs.ToString(CultureInfo.InvariantCulture) ?? "0",
            tracker?.TurnOutputTokens.ToString(CultureInfo.InvariantCulture) ?? "0",
            tracker?.TtftMs?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            tps is null ? string.Empty : tps.Value.ToString("0.000", CultureInfo.InvariantCulture),
            lastTurnTps is null ? string.Empty : lastTurnTps.Value.ToString("0.000", CultureInfo.InvariantCulture),
            tracker?.IsHeld == true ? "1" : "0",
            _reader?.Offset.ToString(CultureInfo.InvariantCulture) ?? "0",
            warnings is null ? string.Empty : string.Join(',', warnings),
            _codexInfo.ProcessId.ToString(CultureInfo.InvariantCulture),
            _codexInfo.Version,
            tracker?.StateDescription ?? "idle",
            tracker?.MergedModelElapsedMs.ToString(CultureInfo.InvariantCulture) ?? "0",
            state?.Carrier ?? "none",
            dedupIgnored.ToString(CultureInfo.InvariantCulture));

        var turnElapsedMs = state?.TurnElapsedMs(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        signature += "|elapsed:" + (turnElapsedMs / 1000)?.ToString(CultureInfo.InvariantCulture);
        signature += "|speed:" + tps?.ToString("0.0", CultureInfo.InvariantCulture) + ":" +
            speed?.AverageTps?.ToString("0.000", CultureInfo.InvariantCulture) + ":" + speed?.AverageCoverage +
            ":last:" + speed?.LastResponseTps?.ToString("0.0", CultureInfo.InvariantCulture) +
            ":peak:" + speed?.PeakResponseTps?.ToString("0.0", CultureInfo.InvariantCulture) +
            ":gw:" + speed?.GatewayMatchedResponses + ":hid:" + speed?.HiddenReasoningResponses +
            ":bst:" + speed?.BufferedBurstResponses + ":src:" + speed?.TimingSource +
            ":ttft:" + (speed?.LastTtftMs ?? speed?.AverageTtftMs)?.ToString("0", CultureInfo.InvariantCulture) +
            ":held:" + display.Held + ":activity:" + speed?.Activity +
            ":seg:" + segmentIndex + ":" + activeModel + ":" + activeRoute + ":cki:" + cacheKnownInput;
        if (signature == _cachedSignature && _lastSnapshot is not null)
        {
            return _lastSnapshot;
        }

        _cachedSignature = signature;
        _lastSnapshot = new TokenSnapshot(
            threadId,
            path,
            total,
            input,
            cached,
            output,
            reasoning,
            state?.ContextUsedTokens ?? 0,
            state?.ContextWindowTokens ?? 0,
            SafeGetLastWriteUtc(path),
            _stateRecord?.Title ?? string.Empty,
            state?.CurrentTurnId,
            state?.Streaming == true,
            tracker?.TurnGenerationMs ?? 0,
            tracker?.TurnOutputTokens ?? 0,
            tracker?.FirstItemStartMs,
            tracker?.LastItemEndMs,
            tps,
            lastTurnTps,
            tracker?.TtftMs,
            tracker?.IsHeld == true,
            baselineSource,
            _selectionSource,
            _reader?.Offset ?? 0,
            warnings,
            _codexInfo.ProcessId,
            _codexInfo.Version,
            tracker?.StateDescription ?? "idle",
            tracker?.MergedModelElapsedMs ?? 0,
            intervals,
            state?.Carrier ?? "none",
            dedupIgnored,
            turnElapsedMs,
            tracker?.PeakTps,
            tracker?.AverageTps);
        if (speed is not null)
            _lastSnapshot = _lastSnapshot with
            {
                Tps = display.Rate,
                Streaming = speed.LiveConnected ? speed.Streaming : _lastSnapshot.Streaming,
                LastTurnTps = speed.AverageTps,
                AverageTps = speed.AverageTps,
                PeakTps = speed.PeakResponseTps,
                TtftMs = speed.LastTtftMs ?? speed.AverageTtftMs ?? _lastSnapshot.TtftMs,
                TurnGenerationMs = speed.TimedMilliseconds,
                MergedModelElapsedMs = speed.TimedMilliseconds,
                TpsHeld = display.Held,
                TpsState = display.Held
                    ? $"completed-response-throughput-retained({speed.TimingSource})"
                    : $"completed-response-throughput({speed.TimingSource})",
                TimedResponseCount = speed.TimedResponses,
                CompletedResponseCount = speed.CompletedResponses,
                LiveEstimateConnected = speed.LiveConnected,
                ToolRunning = speed.ToolRunning, Activity = speed.Activity,
                LastResponseTps = speed.LastResponseTps,
                GatewayMatchedResponseCount = speed.GatewayMatchedResponses,
                HiddenReasoningResponseCount = speed.HiddenReasoningResponses,
                BufferedBurstResponseCount = speed.BufferedBurstResponses,
                EndToEndAverageTps = speed.EndToEndAverageTps,
                TimingSource = speed.TimingSource,
                CacheKnownInputTokens = cacheKnownInput,
                ActiveModel = activeModel,
                ActiveRoute = activeRoute,
                SegmentIndex = segmentIndex,
                SpeedMayReadHigh = speed.ThinkingUnverified && CodexEndpoint.UsesProxy(speed.CurrentRoute)
            };
        else
            _lastSnapshot = _lastSnapshot with
            {
                CacheKnownInputTokens = cacheKnownInput,
                ActiveModel = activeModel,
                ActiveRoute = activeRoute,
                SegmentIndex = segmentIndex
            };
        return _lastSnapshot;
    }

    private static DateTime SafeGetLastWriteUtc(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return DateTime.MinValue;
        }

        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    internal static string ExtractThreadId(string path)
    {
        var fileName = Path.GetFileNameWithoutExtension(path);
        return fileName.Length >= 36 ? fileName[^36..] : fileName;
    }

    public void Dispose() { _watcher?.Dispose(); _speedObserver.Dispose(); }
}

/// <summary>
/// <c>--no-overlay</c>: runs the monitor with no window so the pipeline can be tested automatically.
/// With <c>--debug</c> it emits the diagnostics block on every state change.
/// </summary>
internal static class HeadlessRunner
{
    public static int Run(CommandLineOptions options)
    {
        using var routeMonitor = new CodexIpcActiveThreadMonitor();
        routeMonitor.Start();
        using var monitor = new TokenLogMonitor(options.SessionRoot);
        var diagnostics = new DebugDiagnostics(options.Debug);

        if (!string.IsNullOrWhiteSpace(options.ForcedThreadId))
        {
            monitor.PinActiveSession = true;
            monitor.IsForcedPin = true;
            monitor.PreferredThreadId = options.ForcedThreadId;
        }

        var deadline = options.DurationSeconds is int seconds
            ? DateTime.UtcNow.AddSeconds(seconds)
            : DateTime.MaxValue;

        TokenSnapshot? previous = null;
        var lastBlock = string.Empty;
        while (DateTime.UtcNow < deadline)
        {
            var snapshot = PollAndReport(routeMonitor, monitor, diagnostics, options, previous);
            var block = DebugDiagnostics.Build(snapshot);
            if (block != lastBlock)
            {
                lastBlock = block;
                previous = snapshot;
            }

            Thread.Sleep(500);
        }

        var final = PollAndReport(routeMonitor, monitor, diagnostics, options, previous);
        var finalBlock = DebugDiagnostics.Build(final);
        if (finalBlock != lastBlock)
        {
            diagnostics.Write(final);
        }

        Console.Out.WriteLine(finalBlock);
        Console.Out.Flush();
        return 0;
    }

    private static TokenSnapshot? PollAndReport(
        CodexIpcActiveThreadMonitor routeMonitor,
        TokenLogMonitor monitor,
        DebugDiagnostics diagnostics,
        CommandLineOptions options,
        TokenSnapshot? previous)
    {
        if (string.IsNullOrWhiteSpace(options.ForcedThreadId))
        {
            var route = routeMonitor.GetStatus();
            if (!string.IsNullOrWhiteSpace(route.ThreadId))
            {
                monitor.PreferredThreadId = route.ThreadId;
            }
            else if (!route.IsConnected)
            {
                monitor.PreferredThreadId = null;
            }
        }

        var snapshot = monitor.Poll();
        if (!ReferenceEquals(snapshot, previous))
        {
            diagnostics.Write(snapshot);
        }

        return snapshot;
    }
}
