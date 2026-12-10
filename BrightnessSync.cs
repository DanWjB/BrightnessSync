// BrightnessSync: mirrors the Windows brightness slider / brightness keys
// onto external monitors via DDC/CI. Tray app, no dependencies beyond .NET Framework.
using System;
using System.Drawing;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Native
{
    public delegate bool MonitorEnumProc(IntPtr hMon, IntPtr hdc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [DllImport("user32.dll")]
    public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("dxva2.dll")]
    public static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMon, out uint count);
    [DllImport("dxva2.dll")]
    public static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMon, uint count, [Out] PHYSICAL_MONITOR[] arr);
    [DllImport("dxva2.dll")]
    public static extern bool DestroyPhysicalMonitors(uint count, PHYSICAL_MONITOR[] arr);
    [DllImport("dxva2.dll")]
    public static extern bool GetMonitorBrightness(IntPtr h, out uint min, out uint cur, out uint max);
    [DllImport("dxva2.dll")]
    public static extern bool SetMonitorBrightness(IntPtr h, uint value);
}

// Receives the same power-setting notification Twinkle Tray uses for the Windows brightness slider.
class PowerWindow : NativeWindow
{
    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr RegisterPowerSettingNotification(IntPtr hWnd, ref Guid guid, int flags);

    static Guid GUID_VIDEO_CURRENT_MONITOR_BRIGHTNESS = new Guid("aded5e82-b909-4619-9949-f5d71dac0bcb");
    readonly Action<int> callback;
    readonly Action<int> keyCallback;   // +1 = brightness up, -1 = brightness down
    readonly Action<string> log;
    readonly System.Collections.Generic.Dictionary<IntPtr, IntPtr> preparsed = new System.Collections.Generic.Dictionary<IntPtr, IntPtr>();

    [StructLayout(LayoutKind.Sequential)]
    struct RAWINPUTDEVICE { public ushort usUsagePage; public ushort usUsage; public uint dwFlags; public IntPtr hwndTarget; }
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] p, uint n, uint size);
    [DllImport("user32.dll")]
    static extern uint GetRawInputData(IntPtr h, uint cmd, IntPtr data, ref uint size, uint headerSize);
    [DllImport("user32.dll")]
    static extern uint GetRawInputDeviceInfo(IntPtr dev, uint cmd, IntPtr data, ref uint size);
    [DllImport("hid.dll")]
    static extern int HidP_GetUsages(int type, ushort page, ushort link, [Out] ushort[] list, ref uint len, IntPtr pre, byte[] report, uint reportLen);
    [DllImport("hid.dll")]
    static extern uint HidP_MaxUsageListLength(int type, ushort page, IntPtr pre);

    public PowerWindow(Action<int> cb, Action<int> keyCb, Action<string> logger)
    {
        callback = cb; keyCallback = keyCb; log = logger;
        CreateHandle(new CreateParams());
        RegisterPowerSettingNotification(Handle, ref GUID_VIDEO_CURRENT_MONITOR_BRIGHTNESS, 0);
        // Consumer Control devices (media / brightness keys), received even when another app has focus.
        var rid = new RAWINPUTDEVICE[] { new RAWINPUTDEVICE { usUsagePage = 0x0C, usUsage = 0x01, dwFlags = 0x100, hwndTarget = Handle } };
        if (!RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE))))
            log("RegisterRawInputDevices failed: " + Marshal.GetLastWin32Error());
    }

    void HandleRawInput(IntPtr hRaw)
    {
        uint size = 0;
        GetRawInputData(hRaw, 0x10003, IntPtr.Zero, ref size, 24);
        if (size == 0) return;
        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputData(hRaw, 0x10003, buf, ref size, 24) != size) return;
            if (Marshal.ReadInt32(buf, 0) != 2) return;                 // RIM_TYPEHID
            IntPtr dev = Marshal.ReadIntPtr(buf, 8);
            IntPtr pre;
            if (!preparsed.TryGetValue(dev, out pre))
            {
                uint psz = 0;
                GetRawInputDeviceInfo(dev, 0x20000005, IntPtr.Zero, ref psz);
                pre = Marshal.AllocHGlobal((int)psz);
                GetRawInputDeviceInfo(dev, 0x20000005, pre, ref psz);
                preparsed[dev] = pre;
            }
            int hidSize = Marshal.ReadInt32(buf, 24), count = Marshal.ReadInt32(buf, 28);
            for (int i = 0; i < count; i++)
            {
                var report = new byte[hidSize];
                Marshal.Copy(IntPtr.Add(buf, 32 + i * hidSize), report, 0, hidSize);
                uint max = HidP_MaxUsageListLength(0, 0x0C, pre);
                if (max == 0) continue;
                var usages = new ushort[max];
                uint len = max;
                if (HidP_GetUsages(0, 0x0C, 0, usages, ref len, pre, report, (uint)hidSize) != 0x110000) continue;
                for (int u = 0; u < len; u++)
                {
                    log("consumer usage 0x" + usages[u].ToString("X"));
                    if (usages[u] == 0x6F) keyCallback(+1);
                    else if (usages[u] == 0x70) keyCallback(-1);
                }
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0xFF) { try { HandleRawInput(m.LParam); } catch (Exception ex) { log("rawinput error: " + ex.Message); } }
        // WM_POWERBROADCAST / PBT_POWERSETTINGCHANGE; Data DWORD sits at offset 20.
        if (m.Msg == 0x218 && m.WParam.ToInt64() == 0x8013)
            callback(Marshal.ReadInt32(m.LParam, 20));
        base.WndProc(ref m);
    }
}

class App : ApplicationContext
{
    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    Flyout flyout;

    void ToggleFlyout()
    {
        if (flyout.Visible || flyout.JustHidden) { flyout.Hide(); return; }
        int current = ReadCurrent();
        if (current >= 0) level = current;
        flyout.SetValue(level < 0 ? 50 : level);
        flyout.ShowNearTray();
    }

    // Moving the tray slider is a direct request, so it works even when sync is unticked.
    void OnSlider(int pct)
    {
        level = pct;
        Interlocked.Exchange(ref pending, pct);
        signal.Set();
    }

    static void Log(string s)
    {
        try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "BrightnessSync.log"),
            DateTime.Now.ToString("HH:mm:ss.fff ") + s + "\r\n"); } catch { }
    }
    PowerWindow powerWindow;
    int level = -1;
    const int Step = 10;

    void OnKey(int dir)
    {
        if (!enabled) return;
        if (level < 0) level = ReadCurrent();
        if (level < 0) level = 50;
        level = Math.Max(0, Math.Min(100, level + dir * Step));
        Request("key", level);
        if (flyout.Visible) flyout.SetValue(level);
    }

    // Current brightness (%) of the first DDC-capable monitor, or -1.
    static int ReadCurrent()
    {
        int result = -1;
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr hMon, IntPtr hdc, IntPtr r, IntPtr d)
        {
            uint n;
            if (!Native.GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out n) || n == 0) return true;
            var arr = new Native.PHYSICAL_MONITOR[n];
            if (!Native.GetPhysicalMonitorsFromHMONITOR(hMon, n, arr)) return true;
            foreach (var m in arr)
            {
                uint min, cur, max;
                if (result < 0 && Native.GetMonitorBrightness(m.hPhysicalMonitor, out min, out cur, out max) && max > min)
                    result = (int)((cur - min) * 100.0 / (max - min) + 0.5);
            }
            Native.DestroyPhysicalMonitors(n, arr);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    void Request(string source, int pct)
    {
        level = pct;
        Log(source + " brightness=" + pct);
        if (!enabled || pct < 0 || pct > 100) return;
        Interlocked.Exchange(ref pending, pct);
        signal.Set();
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "BrightnessSync";

    readonly NotifyIcon tray = new NotifyIcon();
    readonly ToolStripMenuItem syncItem = new ToolStripMenuItem("Sync brightness to external monitors");
    readonly ToolStripMenuItem startupItem = new ToolStripMenuItem("Start with Windows");
    readonly AutoResetEvent signal = new AutoResetEvent(false);
    int pending = -1;
    volatile bool enabled = true;
    ManagementEventWatcher watcher;

    [STAThread]
    static void Main()
    {
        bool created;
        using (new Mutex(true, "BrightnessSync.SingleInstance", out created))
        {
            if (!created) return;
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.Run(new App());
        }
    }

    App()
    {
        syncItem.Checked = true;
        syncItem.CheckOnClick = true;
        syncItem.CheckedChanged += delegate { enabled = syncItem.Checked; };

        startupItem.CheckOnClick = true;
        startupItem.Checked = IsStartup();
        startupItem.CheckedChanged += delegate { SetStartup(startupItem.Checked); };

        var menu = new ContextMenuStrip();
        menu.Items.Add(syncItem);
        menu.Items.Add(startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, delegate { Shutdown(); });

        tray.Icon = MakeIcon();
        tray.Text = "Brightness Sync";
        tray.ContextMenuStrip = menu;
        flyout = new Flyout(OnSlider);
        tray.MouseClick += delegate(object o, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ToggleFlyout(); };
        tray.Visible = true;

        var worker = new Thread(Worker);
        worker.IsBackground = true;
        worker.Start();

        // Windows sends the current slider value right after registering; ignore that initial one
        // so launching the app doesn't reset your monitors.
        var started = DateTime.UtcNow;
        powerWindow = new PowerWindow(delegate(int p)
        {
            if ((DateTime.UtcNow - started).TotalSeconds < 2) { Log("ignored initial power value " + p); return; }
            Request("power", p);
        }, OnKey, Log);

        try
        {
            watcher = new ManagementEventWatcher(
                new ManagementScope(@"root\wmi"),
                new WqlEventQuery("SELECT * FROM WmiMonitorBrightnessEvent"));
            watcher.EventArrived += OnBrightnessEvent;
            watcher.Start();
        }
        catch (Exception ex)
        {
            tray.ShowBalloonTip(5000, "Brightness Sync",
                "Could not watch the Windows brightness slider: " + ex.Message, ToolTipIcon.Error);
        }
    }

    void OnBrightnessEvent(object sender, EventArrivedEventArgs e)
    {
        Request("wmi", Convert.ToInt32(e.NewEvent["Brightness"]));
    }

    // DDC/CI calls are slow; always apply only the latest requested value.
    void Worker()
    {
        while (true)
        {
            signal.WaitOne();
            int pct = Interlocked.Exchange(ref pending, -1);
            if (pct < 0) continue;
            try { Apply(pct); } catch { }
        }
    }

    static void Apply(int pct)
    {
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr hMon, IntPtr hdc, IntPtr r, IntPtr d)
        {
            uint n;
            if (!Native.GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out n) || n == 0) return true;
            var arr = new Native.PHYSICAL_MONITOR[n];
            if (!Native.GetPhysicalMonitorsFromHMONITOR(hMon, n, arr)) return true;
            foreach (var m in arr)
            {
                uint min, cur, max;
                // Internal panels and non-DDC displays simply fail here and are skipped.
                bool ok = Native.GetMonitorBrightness(m.hPhysicalMonitor, out min, out cur, out max) && max > min;
                if (ok) ok = Native.SetMonitorBrightness(m.hPhysicalMonitor, (uint)(min + (max - min) * pct / 100.0 + 0.5));
                Log("  monitor '" + m.szPhysicalMonitorDescription + "' set " + pct + "% -> " + (ok ? "ok" : "skipped/failed"));
            }
            Native.DestroyPhysicalMonitors(n, arr);
            return true;
        }, IntPtr.Zero);
    }

    static bool IsStartup()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
            return k != null && k.GetValue(RunName) != null;
    }

    static void SetStartup(bool on)
    {
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
        {
            if (on) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\"");
            else k.DeleteValue(RunName, false);
        }
    }

    static Icon MakeIcon()
    {
        var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var p = new Pen(Color.White, 2.5f))
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    g.DrawLine(p, 16 + (float)Math.Cos(a) * 9, 16 + (float)Math.Sin(a) * 9,
                                  16 + (float)Math.Cos(a) * 14, 16 + (float)Math.Sin(a) * 14);
                }
            g.FillEllipse(Brushes.White, 9, 9, 14, 14);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    void Shutdown()
    {
        tray.Visible = false;
        if (watcher != null) { try { watcher.Stop(); } catch { } }
        ExitThread();
    }
}
