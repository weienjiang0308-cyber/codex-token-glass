using System.Runtime.InteropServices;

namespace CodexStatusbar;
internal static class GlassMotion
{
    public const int FrameMilliseconds=16;
    public const double PressScale=1.07;
    public const double EntrySeconds=.24;
    public const double FeedbackSeconds=1.2;
    public const int PositionSettleMilliseconds=100;
}

internal static class DisplayRefreshRate
{
    private const int EnumCurrentSettings = -1;

    /// <summary>Detects the real refresh rate (Hz) of the monitor hosting <paramref name="control"/>,
    /// clamped to [60, 240] Hz so animations match the display without ever over-rendering.</summary>
    public static int ForControl(Control? control)
    {
        try
        {
            var screen = control is { IsDisposed: false } ? Screen.FromControl(control) : Screen.PrimaryScreen;
            if (screen is not null)
            {
                var mode = new DevMode { dmSize = (ushort)Marshal.SizeOf<DevMode>() };
                if (EnumDisplaySettings(screen.DeviceName, EnumCurrentSettings, ref mode) && mode.dmDisplayFrequency >= 30)
                    return Math.Clamp((int)mode.dmDisplayFrequency, 60, 240);
            }
        }
        catch { }
        return 60;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DevMode lpDevMode);
}

/// <summary>One animation cadence across the UI. Automatically paces to the host monitor's refresh
/// rate and requests fine Windows timer resolution only while visible animation is running.</summary>
internal sealed class UiFrameClock : IDisposable
{
    private readonly System.Threading.Timer _timer;
    private SynchronizationContext? _context;
    private volatile bool _active;
    private int _posted;
    private long _deadline;
    private long _frameTicks = System.Diagnostics.Stopwatch.Frequency / 60;
    private int _pollMs = 4;
    private bool _fineResolution;
    private bool _disposed;
    public bool Enabled => _active;
    public event EventHandler? Tick;
    public UiFrameClock(){_timer=new System.Threading.Timer(Pulse,null,Timeout.Infinite,Timeout.Infinite);}
    public void SetTargetRefreshHz(int hz)
    {
        var clamped = Math.Clamp(hz, 30, 240);
        Interlocked.Exchange(ref _frameTicks, Math.Max(1L, System.Diagnostics.Stopwatch.Frequency / clamped));
        _pollMs = clamped >= 120 ? 1 : clamped > 30 ? 3 : 8;
        if (_active && !_disposed) _timer.Change(0, _pollMs);
    }
    public void Start()
    {
        if(_active||_disposed)return;
        _context??=SynchronizationContext.Current??new WindowsFormsSynchronizationContext();
        _fineResolution=timeBeginPeriod(1)==0;_active=true;_deadline=0;_timer.Change(0,_pollMs);
    }
    private void Pulse(object? state)
    {
        if(!_active||System.Diagnostics.Stopwatch.GetTimestamp()<Interlocked.Read(ref _deadline)||Interlocked.CompareExchange(ref _posted,1,0)!=0)return;
        try{_context!.Post(_=>
        {
            try
            {
                if(!_active)return;
                Interlocked.Exchange(ref _deadline,System.Diagnostics.Stopwatch.GetTimestamp()+Interlocked.Read(ref _frameTicks));
                Tick?.Invoke(this,EventArgs.Empty);
            }
            finally{Interlocked.Exchange(ref _posted,0);}
        },null);}
        catch(Exception error)when(error is ObjectDisposedException or System.ComponentModel.InvalidAsynchronousStateException)
        {Interlocked.Exchange(ref _posted,0);}
    }
    public void Stop(){if(_disposed)return;_active=false;_timer.Change(Timeout.Infinite,Timeout.Infinite);if(_fineResolution){timeEndPeriod(1);_fineResolution=false;}}
    public void Dispose(){if(_disposed)return;Stop();_disposed=true;_timer.Dispose();}
    [DllImport("winmm.dll")]private static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")]private static extern uint timeEndPeriod(uint ms);
}
