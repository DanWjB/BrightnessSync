// Tray popup that mimics the Windows 11 Quick Settings brightness slider:
// acrylic backdrop, rounded corners, WinUI slider metrics, system theme and accent colour.
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;

class Flyout : Window
{
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hWnd, int attr, ref int value, int size);
    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hWnd);

    const string Xaml = @"
<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
      xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' Margin='16,0,20,0'>
  <Grid.Resources>
    <Style x:Key='Bare' TargetType='RepeatButton'>
      <Setter Property='Focusable' Value='False'/>
      <Setter Property='IsTabStop' Value='False'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='RepeatButton'>
            <Border Background='Transparent'>
              <Border Height='4' CornerRadius='2' Background='{TemplateBinding Background}'/>
            </Border>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
  </Grid.Resources>
  <Grid.ColumnDefinitions>
    <ColumnDefinition Width='32'/>
    <ColumnDefinition Width='*'/>
  </Grid.ColumnDefinitions>
  <TextBlock Text='&#xE706;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='16'
             Foreground='{DynamicResource Fg}' VerticalAlignment='Center' HorizontalAlignment='Left'
             Margin='4,0,0,0'/>
  <Slider x:Name='Bar' Grid.Column='1' Minimum='0' Maximum='100' SmallChange='2' LargeChange='10'
          IsMoveToPointEnabled='True' VerticalAlignment='Center'>
    <Slider.Template>
      <ControlTemplate TargetType='Slider'>
        <Grid Height='32' Background='Transparent'>
          <Border Height='4' CornerRadius='2' VerticalAlignment='Center' Background='{DynamicResource Rail}'/>
          <Track x:Name='PART_Track'>
            <Track.DecreaseRepeatButton>
              <RepeatButton Style='{StaticResource Bare}' Command='Slider.DecreaseLarge'
                            Background='{DynamicResource Accent}' Margin='0,0,-10,0'/>
            </Track.DecreaseRepeatButton>
            <Track.IncreaseRepeatButton>
              <RepeatButton Style='{StaticResource Bare}' Command='Slider.IncreaseLarge' Background='Transparent'/>
            </Track.IncreaseRepeatButton>
            <Track.Thumb>
              <Thumb Width='20' Height='20' Focusable='False'>
                <Thumb.Template>
                  <ControlTemplate TargetType='Thumb'>
                    <Grid Background='Transparent'>
                      <Ellipse Fill='{DynamicResource Knob}' Stroke='{DynamicResource KnobEdge}' StrokeThickness='1'/>
                      <Ellipse x:Name='Dot' Width='12' Height='12' Fill='{DynamicResource Accent}'/>
                    </Grid>
                    <ControlTemplate.Triggers>
                      <Trigger Property='IsMouseOver' Value='True'>
                        <Setter TargetName='Dot' Property='Width' Value='14'/>
                        <Setter TargetName='Dot' Property='Height' Value='14'/>
                      </Trigger>
                      <Trigger Property='IsDragging' Value='True'>
                        <Setter TargetName='Dot' Property='Width' Value='10'/>
                        <Setter TargetName='Dot' Property='Height' Value='10'/>
                      </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Thumb.Template>
              </Thumb>
            </Track.Thumb>
          </Track>
        </Grid>
      </ControlTemplate>
    </Slider.Template>
  </Slider>
</Grid>";

    readonly Slider bar;
    DateTime hiddenAt = DateTime.MinValue;
    bool setting;

    public Flyout(Action<int> onUserChange)
    {
        Title = "Brightness";
        Width = 360;
        Height = 72;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            GlassFrameThickness = new Thickness(-1),
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(0),
            UseAeroCaptionButtons = false
        });

        var root = (Grid)XamlReader.Parse(Xaml);
        Content = root;
        bar = (Slider)root.FindName("Bar");

        bar.ValueChanged += delegate { if (!setting) onUserChange((int)Math.Round(bar.Value)); };
        // Pressing anywhere on the track should start a drag, like Quick Settings does.
        bar.PreviewMouseMove += delegate(object o, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            var track = (Track)bar.Template.FindName("PART_Track", bar);
            if (track.Thumb.IsDragging || Mouse.Captured != null) return;
            track.Thumb.RaiseEvent(new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
        };
        MouseWheel += delegate(object o, MouseWheelEventArgs e) { bar.Value += e.Delta > 0 ? 2 : -2; };
        Deactivated += delegate { hiddenAt = DateTime.UtcNow; Hide(); };
        PreviewKeyDown += delegate(object o, KeyEventArgs e) { if (e.Key == Key.Escape) { Hide(); e.Handled = true; } };
        // Closing (Alt+F4) would destroy the window for good; just hide it.
        Closing += delegate(object o, System.ComponentModel.CancelEventArgs e) { e.Cancel = true; Hide(); };
    }

    public bool Visible { get { return IsVisible; } }

    // True if the flyout just closed because of this same tray click.
    public bool JustHidden { get { return (DateTime.UtcNow - hiddenAt).TotalMilliseconds < 300; } }

    public void SetValue(int pct)
    {
        setting = true;
        bar.Value = Math.Max(0, Math.Min(100, pct));
        setting = false;
    }

    public void ShowNearTray()
    {
        IntPtr handle = new WindowInteropHelper(this).EnsureHandle();
        ApplyTheme(handle);

        var screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        var toDip = HwndSource.FromHwnd(handle).CompositionTarget.TransformFromDevice;
        var corner = toDip.Transform(new Point(screen.WorkingArea.Right, screen.WorkingArea.Bottom));
        Left = corner.X - Width - 12;
        Top = corner.Y - Height - 12;

        Show();
        SetForegroundWindow(handle);
        Activate();
        bar.Focus();
    }

    // Re-read on every open so theme and accent changes are picked up.
    void ApplyTheme(IntPtr handle)
    {
        bool light = false;
        using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            if (k != null) light = Convert.ToInt32(k.GetValue("SystemUsesLightTheme", 0)) == 1;

        // WinUI uses a lighter accent shade on dark backgrounds and a darker one on light.
        Color accent = light ? Color.FromRgb(0x00, 0x5F, 0xB8) : Color.FromRgb(0x60, 0xCD, 0xFF);
        using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
        {
            var p = k == null ? null : k.GetValue("AccentPalette") as byte[];
            int i = (light ? 4 : 1) * 4;
            if (p != null && p.Length >= i + 3) accent = Color.FromRgb(p[i], p[i + 1], p[i + 2]);
        }

        Resources["Accent"] = new SolidColorBrush(accent);
        Resources["Fg"] = Brush(light ? "#E4000000" : "#FFFFFFFF");
        Resources["Rail"] = Brush(light ? "#72000000" : "#8BFFFFFF");
        Resources["Knob"] = Brush(light ? "#FFFFFFFF" : "#FF454545");
        Resources["KnobEdge"] = Brush(light ? "#29000000" : "#18FFFFFF");

        int dark = light ? 0 : 1, round = 2, acrylic = 3;
        DwmSetWindowAttribute(handle, 20, ref dark, 4);     // immersive dark mode
        DwmSetWindowAttribute(handle, 33, ref round, 4);    // rounded corners
        if (DwmSetWindowAttribute(handle, 38, ref acrylic, 4) == 0)  // acrylic backdrop (Windows 11 22H2+)
        {
            HwndSource.FromHwnd(handle).CompositionTarget.BackgroundColor = Colors.Transparent;
            Background = Brushes.Transparent;
        }
        else Background = Brush(light ? "#FFF3F3F3" : "#FF2C2C2C");
    }

    static SolidColorBrush Brush(string hex)
    {
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    }
}
