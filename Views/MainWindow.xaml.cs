using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LogiGroupPTZ.Models;
using LogiGroupPTZ.Native;
using LogiGroupPTZ.Services;

namespace LogiGroupPTZ.Views;

public partial class MainWindow : Window
{
    private readonly AppConfig _config;
    private readonly HotkeyService _hotkeys = new();
    private readonly TrayIconHelper _tray;
    private readonly ObservableCollection<PresetItemView> _presetItems = new();
    private readonly List<Action> _imageReloadActions = new();
    private readonly List<Action> _imageResetActions = new();

    private readonly DispatcherTimer _zoomIdleTimer;
    private bool _zoomDragging;

    private readonly DispatcherTimer _focusFlushTimer;
    private DateTime _lastFocusSentUtc = DateTime.MinValue;
    private int _pendingFocus;
    private bool _hasPendingFocus;

    private List<CameraInfo> _cameras = new();
    private CameraSession? _session;
    private bool _suppressUiEvents;
    private bool _isExiting;
    private bool _isBusy;
    private CancellationTokenSource? _driftWatchCts;

    private bool _fineLocked;
    private bool _ctrlHeld;
    private bool _suppressFineUi;
    private CancellationTokenSource? _fineHoldCts;

    private bool _padMotorActive;
    private bool _tapPending;
    private int _padPanDir;
    private int _padTiltDir;
    private CancellationTokenSource? _holdDelayCts;

    private Point _dragStartPoint;
    private PresetItemView? _draggedItem;

    public MainWindow(AppConfig config, bool startMinimized)
    {
        _config = config;
        InitializeComponent();
        LoadWindowIcon();
        PresetListBox.ItemsSource = _presetItems;

        _zoomIdleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        _zoomIdleTimer.Tick += (_, _) =>
        {
            _zoomIdleTimer.Stop();
            SendSliderZoomNow();
        };

        _focusFlushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
        _focusFlushTimer.Tick += (_, _) =>
        {
            _focusFlushTimer.Stop();
            if (_hasPendingFocus && _session != null)
            {
                _hasPendingFocus = false;
                _session.SetCameraControl(CamProp.Focus, _pendingFocus, false);
                _lastFocusSentUtc = DateTime.UtcNow;
            }
        };

        _tray = new TrayIconHelper(
            showWindow: RestoreFromTray,
            exitApp: ExitApplication,
            recallPreset: p => Dispatcher.InvokeAsync(() => RecallPresetWithUiUpdateAsync(p)),
            recallDefault: () => Dispatcher.InvokeAsync(RecallDefaultAsync),
            goHome: () => Dispatcher.InvokeAsync(GoHomeAsync));

        RestoreWindowState();
        Loaded += async (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            _hotkeys.Attach(hwnd);
            RegisterAllHotkeys();
            await RefreshCamerasAsync(isStartup: true);
            if (startMinimized) HideToTray();
        };
    }

    private void LoadWindowIcon()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                using var ico = System.Drawing.Icon.ExtractAssociatedIcon(exe);
                if (ico != null)
                {
                    Icon = Imaging.CreateBitmapSourceFromHIcon(
                        ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                }
            }
        }
        catch { }
    }

    private void RestoreWindowState()
    {
        _suppressUiEvents = true;
        PinToggle.IsChecked = _config.AlwaysOnTop;
        Topmost = _config.AlwaysOnTop;

        if (_config.WindowLeft.HasValue && _config.WindowTop.HasValue)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = _config.WindowLeft.Value;
            Top = _config.WindowTop.Value;
        }
        _suppressUiEvents = false;
    }

    private void SaveWindowGeometry()
    {
        if (WindowState == WindowState.Normal)
        {
            _config.WindowLeft = Left;
            _config.WindowTop = Top;
        }
        ConfigService.Save(_config);
    }

    private async Task RefreshCamerasAsync(bool isStartup)
    {
        _suppressUiEvents = true;
        string? prevPath = _session?.Info.DevicePath ?? _config.LastSelectedCameraPath;
        _session?.Dispose();
        _session = null;

        _cameras = CameraEnumerator.GetCameras(_config.ShowAllCameras);
        CameraCombo.ItemsSource = _cameras.Select(c => c.FriendlyName).ToList();
        CameraBar.Visibility = _cameras.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

        if (_cameras.Count == 0)
        {
            CameraCombo.SelectedIndex = -1;
            _suppressUiEvents = false;
            RefreshPresetList();
            ImageControlsHost.Children.Clear();
            SetStatus("No camera found.");
            return;
        }

        int selectedIdx = 0;
        if (!string.IsNullOrEmpty(prevPath))
        {
            int match = _cameras.FindIndex(c => string.Equals(c.DevicePath, prevPath, StringComparison.OrdinalIgnoreCase));
            if (match >= 0) selectedIdx = match;
        }

        CameraCombo.SelectedIndex = selectedIdx;
        _suppressUiEvents = false;

        bool doHome = isStartup && _config.HomeOnStartup;
        bool doDefault = isStartup && _config.ApplyDefaultOnStartup;
        await ConnectToCameraAsync(_cameras[selectedIdx], doHome, doDefault);
    }

    private async Task ConnectToCameraAsync(CameraInfo cam, bool doHome, bool doDefault)
    {
        CancelDriftWatch();
        _session?.Dispose();
        _session = null;
        try
        {
            _session = new CameraSession(cam);
            _config.LastSelectedCameraPath = cam.DevicePath;
            ConfigService.Save(_config);

            if (_config.DefaultImageSettings != null)
                CliHandler.ApplyImageSnapshot(_session, _config.DefaultImageSettings);

            RefreshPanTiltUi();
            LoadZoomAndFocusUi();
            BuildImageControlsTab();
            RefreshPresetList();
            SetStatus($"Connected: {cam.FriendlyName}");

            if (doHome && _session.GoHome())
            {
                await WaitForPanTiltSettleAsync(0, 0);
                RefreshPanTiltUi();
            }
            if (doDefault)
            {
                await RecallDefaultAsync();
            }
        }
        catch (Exception ex) { SetStatus($"Error: {ex.Message}"); }
    }

    private void RefreshPanTiltUi()
    {
        if (_session != null && _session.GetAbsolutePanTilt(out int p, out int t))
        {
            PanValBtn.Content = FormatDeg(p);
            TiltValBtn.Content = FormatDeg(t);
            PanValBtn.IsEnabled = true;
            TiltValBtn.IsEnabled = true;
        }
        else
        {
            PanValBtn.Content = "N/A";
            TiltValBtn.Content = "N/A";
            PanValBtn.IsEnabled = false;
            TiltValBtn.IsEnabled = false;
        }
    }

    private static string FormatDeg(int arcSec) =>
        $"{(arcSec / 3600.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}\u00B0";

    private void LoadZoomAndFocusUi()
    {
        if (_session == null) return;
        _suppressUiEvents = true;

        var zRange = _session.GetCameraControlRange(CamProp.Zoom);
        ZoomSlider.IsEnabled = zRange.Supported;
        ZoomValBtn.IsEnabled = zRange.Supported;
        if (zRange.Supported)
        {
            ZoomSlider.Minimum = zRange.Min;
            ZoomSlider.Maximum = zRange.Max;
            int currentZoom = _session.GetCameraControl(CamProp.Zoom)?.Value ?? zRange.Default;
            ZoomSlider.Value = currentZoom;
            ZoomValBtn.Content = FormatZoom(currentZoom);
        }
        else ZoomValBtn.Content = "N/A";

        var fRange = _session.GetCameraControlRange(CamProp.Focus);
        AutoFocusCheck.IsEnabled = fRange.Supported && fRange.SupportsAuto;
        FocusSlider.IsEnabled = fRange.Supported;
        FocusValBtn.IsEnabled = fRange.Supported;
        if (fRange.Supported)
        {
            FocusSlider.Minimum = fRange.Min;
            FocusSlider.Maximum = fRange.Max;
            var fVal = _session.GetCameraControl(CamProp.Focus);
            bool isAf = fVal?.IsAuto ?? false;
            int currentFocus = fVal?.Value ?? fRange.Default;
            AutoFocusCheck.IsChecked = isAf;
            FocusSlider.Value = currentFocus;
            FocusValBtn.Content = currentFocus.ToString();
            UpdateFocusInputState(isAf);
        }
        else FocusValBtn.Content = "N/A";

        _suppressUiEvents = false;
    }

    private static string FormatZoom(int rawZoom) =>
        $"{(rawZoom / 100.0).ToString("0.0", CultureInfo.InvariantCulture)}x";

    private void UpdateFocusInputState(bool isAutoFocus)
    {
        bool manual = !isAutoFocus;
        FocusSlider.IsEnabled = manual;
        FocusMinusBtn.IsEnabled = manual;
        FocusPlusBtn.IsEnabled = manual;
        FocusValBtn.IsEnabled = manual;
    }

    private async void CameraCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || CameraCombo.SelectedIndex < 0 || CameraCombo.SelectedIndex >= _cameras.Count) return;
        await ConnectToCameraAsync(_cameras[CameraCombo.SelectedIndex], doHome: false, doDefault: _config.ApplyDefaultOnCameraConnect);
    }

    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != MainTabs) return;

        if (MainTabs.SelectedIndex != 1 && _ctrlHeld)
        {
            _ctrlHeld = false;
            UpdateFineVisual();
        }

        if (MainTabs.SelectedIndex == 1)
        {
            RefreshPanTiltUi();
            LoadZoomAndFocusUi();
        }
        else if (MainTabs.SelectedIndex == 2)
        {
            foreach (var act in _imageReloadActions) act();
        }
    }

    private void FineToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressFineUi) return;
        if (!_ctrlHeld)
            _fineLocked = FineToggle.IsChecked == true;
    }

    private void UpdateFineVisual()
    {
        _suppressFineUi = true;
        FineToggle.IsChecked = _fineLocked || _ctrlHeld;
        _suppressFineUi = false;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (MainTabs.SelectedIndex != 1) return;
        if (e.Key is Key.LeftCtrl or Key.RightCtrl && !_ctrlHeld)
        {
            _ctrlHeld = true;
            UpdateFineVisual();
        }
    }

    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftCtrl or Key.RightCtrl && _ctrlHeld)
        {
            _ctrlHeld = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && MainTabs.SelectedIndex == 1;
            UpdateFineVisual();
        }
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        _fineHoldCts?.Cancel();
        _holdDelayCts?.Cancel();
        if (_ctrlHeld)
        {
            _ctrlHeld = false;
            UpdateFineVisual();
        }
    }

    private async void Pad_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_session == null || _isBusy || sender is not Button btn || btn.Tag is not string tag) return;
        CancelDriftWatch();
        var parts = tag.Split(',');
        int panDir = int.Parse(parts[0]);
        int tiltDir = int.Parse(parts[1]);

        bool ctrlNow = MainTabs.SelectedIndex == 1 && Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (ctrlNow != _ctrlHeld) { _ctrlHeld = ctrlNow; UpdateFineVisual(); }
        bool isFine = _fineLocked || _ctrlHeld;

        if (isFine && _session.SupportsRelativePanTilt)
        {
            _fineHoldCts?.Cancel();
            _fineHoldCts = new CancellationTokenSource();
            btn.CaptureMouse();
            _ = RunFinePulseLoopAsync(panDir, tiltDir, _fineHoldCts.Token);
            return;
        }

        if (!_config.UseXuSteps && _session.SupportsRelativePanTilt)
        {
            _holdDelayCts?.Cancel();
            _holdDelayCts = new CancellationTokenSource();
            _tapPending = true;
            _padMotorActive = false;
            _padPanDir = panDir;
            _padTiltDir = tiltDir;
            btn.CaptureMouse();
            _ = StartSmoothHoldAfterDelayAsync(panDir, tiltDir, _holdDelayCts.Token);
            return;
        }

        SetStatus("Stepping...");
        await _session.MoveRelativeStepAsync(panDir * _config.DefaultPanStep, tiltDir * _config.DefaultTiltStep);
        await RefreshPanTiltAfterSettleAsync();
        SetStatus("Ready");
    }

    private async Task StartSmoothHoldAfterDelayAsync(int panDir, int tiltDir, CancellationToken ct)
    {
        try
        {
            await Task.Delay(400, ct);
            if (_session == null || ct.IsCancellationRequested) return;
            _tapPending = false;
            _padMotorActive = true;
            _session.SetRelativeMotor(panDir, tiltDir);
            SetStatus("Moving...");
        }
        catch (OperationCanceledException) { }
    }

    private async Task RunFinePulseLoopAsync(int panDir, int tiltDir, CancellationToken ct)
    {
        try
        {
            SetStatus($"Fine pulse ({_config.FinePulseMs} ms)...");
            while (_session != null)
            {
                _session.SetRelativeMotor(panDir, tiltDir);
                await Task.Delay(_config.FinePulseMs);
                _session.StopRelativeMotor(panDir != 0, tiltDir != 0);
                if (ct.IsCancellationRequested) break;
                await Task.Delay(280, ct);
                RefreshPanTiltUi();
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            await RefreshPanTiltAfterSettleAsync();
            SetStatus("Ready");
        }
    }

    private async void Pad_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Button btn && btn.IsMouseCaptured) btn.ReleaseMouseCapture();
        await HandlePadReleaseAsync();
    }

    private async void Pad_LostCapture(object sender, MouseEventArgs e)
    {
        await HandlePadReleaseAsync();
    }

    private async Task HandlePadReleaseAsync()
    {
        _fineHoldCts?.Cancel();
        _holdDelayCts?.Cancel();

        if (_padMotorActive)
        {
            _padMotorActive = false;
            _session?.StopRelativeMotor(_padPanDir != 0, _padTiltDir != 0);
            SetStatus("Ready");
            await RefreshPanTiltAfterSettleAsync();
        }
        else if (_tapPending)
        {
            _tapPending = false;
            if (_session != null)
            {
                _session.SetRelativeMotor(_padPanDir, _padTiltDir);
                await Task.Delay(_config.MotorPulseMs);
                _session.StopRelativeMotor(_padPanDir != 0, _padTiltDir != 0);
            }
            SetStatus("Ready");
            await RefreshPanTiltAfterSettleAsync();
        }
    }

    private async Task RefreshPanTiltAfterSettleAsync()
    {
        if (_session == null || !_session.SupportsAbsolutePanTilt) return;
        _session.GetAbsolutePanTilt(out int prevP, out int prevT);

        await Task.Delay(200);
        if (_padMotorActive || _isBusy) return;
        RefreshPanTiltUi();

        for (int i = 0; i < 4; i++)
        {
            await Task.Delay(450);
            if (_padMotorActive || _isBusy || _session == null) return;
            if (_session.GetAbsolutePanTilt(out int nowP, out int nowT))
            {
                RefreshPanTiltUi();
                if ((nowP != prevP || nowT != prevT) && i >= 1) break;
                prevP = nowP;
                prevT = nowT;
            }
        }
    }

    private async void Home_Click(object sender, RoutedEventArgs e) => await GoHomeAsync();

    private async Task GoHomeAsync()
    {
        if (_session == null || _isBusy) return;
        CancelDriftWatch();
        _isBusy = true;
        SetControlsLocked(true);
        try
        {
            if (_session.GoHome())
            {
                SetStatus("Moving home...");
                await WaitForPanTiltSettleAsync(0, 0);
                RefreshPanTiltUi();
                SetStatus("Moved home.");
            }
        }
        finally { SetControlsLocked(false); _isBusy = false; }
    }

    private async Task WaitForPanTiltSettleAsync(int targetPan, int targetTilt)
    {
        if (_session == null || !_session.SupportsAbsolutePanTilt) return;
        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(250);
            if (_session.GetAbsolutePanTilt(out int p, out int t) &&
                Math.Abs(p - targetPan) <= 300 && Math.Abs(t - targetTilt) <= 300)
                break;
        }
    }

    private void PanValBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null || !_session.GetAbsolutePanTilt(out int p, out _)) return;
        PanValBtn.Visibility = Visibility.Collapsed;
        PanEditBox.Text = (p / 3600.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        PanEditBox.Visibility = Visibility.Visible;
        PanEditBox.Focus();
        PanEditBox.SelectAll();
    }

    private void PanEditBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; _ = CommitPanEditAsync(); }
        else if (e.Key == Key.Escape) { e.Handled = true; ClosePanEdit(); }
    }

    private void PanEditBox_LostFocus(object sender, RoutedEventArgs e) => ClosePanEdit();

    private void ClosePanEdit()
    {
        PanEditBox.Visibility = Visibility.Collapsed;
        PanValBtn.Visibility = Visibility.Visible;
        Keyboard.ClearFocus();
    }

    private async Task CommitPanEditAsync()
    {
        if (_session != null && _session.GetAbsolutePanTilt(out _, out int curT) &&
            double.TryParse(PanEditBox.Text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double deg))
        {
            int targetP = (int)Math.Round(Math.Clamp(deg, -90, 90) * 3600);
            CancelDriftWatch();
            ClosePanEdit();
            _session.SetAbsolutePanTilt(targetP, curT);
            await WaitForPanTiltSettleAsync(targetP, curT);
            RefreshPanTiltUi();
        }
        else ClosePanEdit();
    }

    private void TiltValBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null || !_session.GetAbsolutePanTilt(out _, out int t)) return;
        TiltValBtn.Visibility = Visibility.Collapsed;
        TiltEditBox.Text = (t / 3600.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        TiltEditBox.Visibility = Visibility.Visible;
        TiltEditBox.Focus();
        TiltEditBox.SelectAll();
    }

    private void TiltEditBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; _ = CommitTiltEditAsync(); }
        else if (e.Key == Key.Escape) { e.Handled = true; CloseTiltEdit(); }
    }

    private void TiltEditBox_LostFocus(object sender, RoutedEventArgs e) => CloseTiltEdit();

    private void CloseTiltEdit()
    {
        TiltEditBox.Visibility = Visibility.Collapsed;
        TiltValBtn.Visibility = Visibility.Visible;
        Keyboard.ClearFocus();
    }

    private async Task CommitTiltEditAsync()
    {
        if (_session != null && _session.GetAbsolutePanTilt(out int curP, out _) &&
            double.TryParse(TiltEditBox.Text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double deg))
        {
            int targetT = (int)Math.Round(Math.Clamp(deg, -40, 30) * 3600);
            CancelDriftWatch();
            CloseTiltEdit();
            _session.SetAbsolutePanTilt(curP, targetT);
            await WaitForPanTiltSettleAsync(curP, targetT);
            RefreshPanTiltUi();
        }
        else CloseTiltEdit();
    }

    private void ZoomSlider_MouseDown(object sender, MouseButtonEventArgs e) => _zoomDragging = true;

    private void ZoomSlider_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_zoomDragging) return;
        _zoomDragging = false;
        _zoomIdleTimer.Stop();
        SendSliderZoomNow();
    }

    private void ZoomSlider_LostCapture(object sender, MouseEventArgs e)
    {
        if (!_zoomDragging) return;
        _zoomDragging = false;
        _zoomIdleTimer.Stop();
        SendSliderZoomNow();
    }

    private void ZoomSlider_KeyUp(object sender, KeyEventArgs e) => SendSliderZoomNow();

    private void ZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressUiEvents || _session == null) return;
        int raw = (int)Math.Round(e.NewValue);
        ZoomValBtn.Content = FormatZoom(raw);

        if (!_zoomDragging)
        {
            _zoomIdleTimer.Stop();
            _zoomIdleTimer.Start();
        }
    }

    private void SendSliderZoomNow()
    {
        if (_suppressUiEvents || _session == null) return;
        int raw = (int)Math.Round(ZoomSlider.Value);
        _session.SetCameraControl(CamProp.Zoom, raw, false);
    }

    private void ZoomMinus_Click(object sender, RoutedEventArgs e) => NudgeZoom(-10);
    private void ZoomPlus_Click(object sender, RoutedEventArgs e) => NudgeZoom(10);

    private void NudgeZoom(int rawDelta)
    {
        if (_session == null) return;
        var r = _session.GetCameraControlRange(CamProp.Zoom);
        ApplyZoomImmediately(Math.Clamp((int)Math.Round(ZoomSlider.Value) + rawDelta, r.Min, r.Max));
    }

    private void ZoomValBtn_Click(object sender, RoutedEventArgs e)
    {
        ZoomValBtn.Visibility = Visibility.Collapsed;
        ZoomEditBox.Text = ((int)Math.Round(ZoomSlider.Value) / 100.0).ToString("0.0", CultureInfo.InvariantCulture);
        ZoomEditBox.Visibility = Visibility.Visible;
        ZoomEditBox.Focus();
        ZoomEditBox.SelectAll();
    }

    private void ZoomEditBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (CliHandler.TryParseZoomInput(ZoomEditBox.Text, out int raw)) ApplyZoomImmediately(raw);
            CloseZoomEdit();
        }
        else if (e.Key == Key.Escape) { e.Handled = true; CloseZoomEdit(); }
    }

    private void ZoomEditBox_LostFocus(object sender, RoutedEventArgs e) => CloseZoomEdit();

    private void CloseZoomEdit()
    {
        ZoomEditBox.Visibility = Visibility.Collapsed;
        ZoomValBtn.Visibility = Visibility.Visible;
        Keyboard.ClearFocus();
    }

    private void ApplyZoomImmediately(int raw)
    {
        if (_session == null) return;
        var r = _session.GetCameraControlRange(CamProp.Zoom);
        raw = Math.Clamp(raw, r.Min, r.Max);
        _zoomIdleTimer.Stop();
        _suppressUiEvents = true;
        ZoomSlider.Value = raw;
        ZoomValBtn.Content = FormatZoom(raw);
        _suppressUiEvents = false;
        _session.SetCameraControl(CamProp.Zoom, raw, false);
    }

    private async void AutoFocusCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _session == null) return;
        bool af = AutoFocusCheck.IsChecked == true;
        UpdateFocusInputState(af);
        _focusFlushTimer.Stop();
        _hasPendingFocus = false;
        _session.SetCameraControl(CamProp.Focus, (int)Math.Round(FocusSlider.Value), af);

        if (af)
        {
            await Task.Delay(900);
            if (_session == null || AutoFocusCheck.IsChecked != true) return;
            var cur = _session.GetCameraControl(CamProp.Focus);
            if (cur != null)
            {
                _suppressUiEvents = true;
                FocusSlider.Value = cur.Value;
                FocusValBtn.Content = cur.Value.ToString();
                _suppressUiEvents = false;
            }
        }
        else
        {
            await Task.Delay(250);
            if (_session == null || AutoFocusCheck.IsChecked != false) return;
            var cur = _session.GetCameraControl(CamProp.Focus);
            if (cur != null && cur.IsAuto)
                _session.SetCameraControl(CamProp.Focus, (int)Math.Round(FocusSlider.Value), false);
        }
    }

    private void FocusSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressUiEvents || _session == null) return;
        int val = (int)Math.Round(e.NewValue);
        FocusValBtn.Content = val.ToString();

        if ((DateTime.UtcNow - _lastFocusSentUtc).TotalMilliseconds >= 35)
        {
            _hasPendingFocus = false;
            _focusFlushTimer.Stop();
            _session.SetCameraControl(CamProp.Focus, val, false);
            _lastFocusSentUtc = DateTime.UtcNow;
        }
        else
        {
            _pendingFocus = val;
            _hasPendingFocus = true;
            _focusFlushTimer.Stop();
            _focusFlushTimer.Start();
        }
    }

    private void FocusMinus_Click(object sender, RoutedEventArgs e) => NudgeFocus(-1);
    private void FocusPlus_Click(object sender, RoutedEventArgs e) => NudgeFocus(1);

    private void NudgeFocus(int dir)
    {
        if (_session == null) return;
        var r = _session.GetCameraControlRange(CamProp.Focus);
        ApplyManualFocusImmediately(Math.Clamp((int)Math.Round(FocusSlider.Value) + dir * Math.Max(1, r.Step), r.Min, r.Max));
    }

    private void FocusValBtn_Click(object sender, RoutedEventArgs e)
    {
        FocusValBtn.Visibility = Visibility.Collapsed;
        FocusEditBox.Text = ((int)Math.Round(FocusSlider.Value)).ToString();
        FocusEditBox.Visibility = Visibility.Visible;
        FocusEditBox.Focus();
        FocusEditBox.SelectAll();
    }

    private void FocusEditBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (int.TryParse(FocusEditBox.Text, out int val)) ApplyManualFocusImmediately(val);
            CloseFocusEdit();
        }
        else if (e.Key == Key.Escape) { e.Handled = true; CloseFocusEdit(); }
    }

    private void FocusEditBox_LostFocus(object sender, RoutedEventArgs e) => CloseFocusEdit();

    private void CloseFocusEdit()
    {
        FocusEditBox.Visibility = Visibility.Collapsed;
        FocusValBtn.Visibility = Visibility.Visible;
        Keyboard.ClearFocus();
    }

    private void ApplyManualFocusImmediately(int val)
    {
        if (_session == null) return;
        var r = _session.GetCameraControlRange(CamProp.Focus);
        val = Math.Clamp(val, r.Min, r.Max);
        _focusFlushTimer.Stop();
        _hasPendingFocus = false;
        _suppressUiEvents = true;
        AutoFocusCheck.IsChecked = false;
        UpdateFocusInputState(false);
        FocusSlider.Value = val;
        FocusValBtn.Content = val.ToString();
        _suppressUiEvents = false;
        _session.SetCameraControl(CamProp.Focus, val, false);
        _lastFocusSentUtc = DateTime.UtcNow;
    }

    private List<CameraPreset> GetActiveCameraPresets()
    {
        string? activePath = _session?.Info.DevicePath;
        return _config.Presets.Where(p =>
            p.CameraDevicePath == "*" ||
            (activePath != null && string.Equals(p.CameraDevicePath, activePath, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    private int? GetNextFreeHardwareSlot()
    {
        var used = GetActiveCameraPresets()
            .Where(p => p.HardwareSlot is >= 1 and <= 8)
            .Select(p => p.HardwareSlot!.Value)
            .ToHashSet();

        for (int s = 1; s <= 8; s++)
            if (!used.Contains(s)) return s;

        return null;
    }

    private void RefreshPresetList()
    {
        _presetItems.Clear();
        foreach (var p in GetActiveCameraPresets()) _presetItems.Add(new PresetItemView(p));
        _tray.RebuildMenu(GetActiveCameraPresets());
    }

    private void AddPreset_Click(object sender, RoutedEventArgs e)
    {
        int p = 0, t = 0;
        _session?.GetAbsolutePanTilt(out p, out t);

        var preset = new CameraPreset
        {
            Name = "",
            CameraDevicePath = _session?.Info.DevicePath ?? "*",
            HardwareSlot = GetNextFreeHardwareSlot(),
            Pan = p,
            Tilt = t,
            Zoom = (int)Math.Round(ZoomSlider.Value),
            AutoFocus = AutoFocusCheck.IsChecked == true,
            ManualFocus = (int)Math.Round(FocusSlider.Value)
        };

        var dlg = new PresetEditorWindow(preset, _session, isNew: true,
            onCaptureCurrent: () => CaptureCurrentIntoPreset(preset),
            onDelete: null) { Owner = this };

        if (dlg.ShowDialog() == true)
        {
            if (preset.HardwareSlot is >= 1 and <= 8) _session?.SaveHardwarePreset(preset.HardwareSlot.Value);
            _config.Presets.Add(preset);
            ConfigService.Save(_config);
            RefreshPresetList();
            RegisterAllHotkeys();
            SetStatus($"Saved '{preset.Name}'.");
        }
    }

    private void EditPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        var preset = _config.Presets.FirstOrDefault(p => p.Id == id);
        if (preset == null) return;

        bool deleted = false;
        var dlg = new PresetEditorWindow(preset, _session, isNew: false,
            onCaptureCurrent: () => CaptureCurrentIntoPreset(preset),
            onDelete: () => { _config.Presets.Remove(preset); deleted = true; }) { Owner = this };

        bool? res = dlg.ShowDialog();
        if (deleted)
        {
            ConfigService.Save(_config);
            RefreshPresetList();
            RegisterAllHotkeys();
            SetStatus($"Deleted '{preset.Name}'.");
        }
        else if (res == true)
        {
            ConfigService.Save(_config);
            RefreshPresetList();
            RegisterAllHotkeys();
            SetStatus($"Updated '{preset.Name}'.");
        }
    }

    private void CaptureCurrentIntoPreset(CameraPreset preset)
    {
        if (_session == null) return;
        if (_session.GetAbsolutePanTilt(out int p, out int t)) { preset.Pan = p; preset.Tilt = t; }
        preset.AutoFocus = AutoFocusCheck.IsChecked == true;
        preset.ManualFocus = (int)Math.Round(FocusSlider.Value);
        preset.Zoom = (int)Math.Round(ZoomSlider.Value);
        if (preset.HardwareSlot is >= 1 and <= 8) _session.SaveHardwarePreset(preset.HardwareSlot.Value);
        if (preset.ApplyImageSettings) preset.ImageSettings = CaptureImageSnapshot(_session);
    }

    private void ToggleDefault_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        var preset = _config.Presets.FirstOrDefault(p => p.Id == id);
        if (preset == null) return;
        bool newState = !preset.IsDefault;
        ClearDefaultForCamera(preset.CameraDevicePath);
        preset.IsDefault = newState;
        ConfigService.Save(_config);
        RefreshPresetList();
    }

    private void ClearDefaultForCamera(string camPath, string? exceptId = null)
    {
        foreach (var p in _config.Presets)
        {
            if (p.Id == exceptId) continue;
            if (p.CameraDevicePath == "*" || camPath == "*" ||
                string.Equals(p.CameraDevicePath, camPath, StringComparison.OrdinalIgnoreCase))
                p.IsDefault = false;
        }
    }

    private async void PresetRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        var preset = _config.Presets.FirstOrDefault(p => p.Id == id);
        if (preset != null) await RecallPresetWithUiUpdateAsync(preset);
    }

    private async Task RecallDefaultAsync()
    {
        var def = GetActiveCameraPresets().FirstOrDefault(p => p.IsDefault);
        if (def == null) { SetStatus("No default preset set."); return; }
        await RecallPresetWithUiUpdateAsync(def);
    }

    private async Task RecallPresetWithUiUpdateAsync(CameraPreset preset)
    {
        if (_session == null || _isBusy) return;
        CancelDriftWatch();
        _isBusy = true;
        SetControlsLocked(true);
        try
        {
            SetStatus($"Loading '{preset.Name}'...");
            await CliHandler.ApplyPresetAsync(_session, preset, _config.DefaultImageSettings, config: _config);
            RefreshPanTiltUi();
            LoadZoomAndFocusUi();
            foreach (var reload in _imageReloadActions) reload();
            SetStatus($"Loaded: {preset.Name}");
            StartDriftWatch(preset);
        }
        finally { SetControlsLocked(false); _isBusy = false; }
    }

    private void Tile_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideSmallTileButton(e.OriginalSource as DependencyObject)) return;
        _dragStartPoint = e.GetPosition(null);
        if (sender is FrameworkElement { DataContext: PresetItemView item }) _draggedItem = item;
    }

    private void Tile_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedItem == null) return;
        Vector diff = _dragStartPoint - e.GetPosition(null);
        if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            DragDrop.DoDragDrop(PresetListBox, _draggedItem, DragDropEffects.Move);
            _draggedItem = null;
        }
    }

    private static bool IsInsideSmallTileButton(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is Button btn && btn.ToolTip is string tt &&
                (tt == "Set as default" || tt == "Edit preset"))
                return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    private void PresetListBox_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(PresetItemView)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void PresetListBox_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(PresetItemView)) is not PresetItemView sourceItem) return;
        var targetContainer = FindAncestor<ListBoxItem>((DependencyObject)e.OriginalSource);
        if (targetContainer?.DataContext is not PresetItemView targetItem || ReferenceEquals(sourceItem, targetItem)) return;

        int srcIdx = _config.Presets.FindIndex(p => p.Id == sourceItem.Id);
        int dstIdx = _config.Presets.FindIndex(p => p.Id == targetItem.Id);
        if (srcIdx < 0 || dstIdx < 0) return;

        var moved = _config.Presets[srcIdx];
        _config.Presets.RemoveAt(srcIdx);
        _config.Presets.Insert(dstIdx, moved);
        ConfigService.Save(_config);
        RefreshPresetList();
    }

    private static T? FindAncestor<T>(DependencyObject current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match) return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void BuildImageControlsTab()
    {
        ImageControlsHost.Children.Clear();
        _imageReloadActions.Clear();
        _imageResetActions.Clear();
        if (_session == null) return;

        AddImageCamRow("Exposure", CamProp.Exposure);
        AddImageProcRow("White balance", ProcAmpProp.WhiteBalance);
        AddImageProcRow("Brightness", ProcAmpProp.Brightness);
        AddImageProcRow("Contrast", ProcAmpProp.Contrast);
        AddImageProcRow("Saturation", ProcAmpProp.Saturation);
        AddImageProcRow("Sharpness", ProcAmpProp.Sharpness);
        AddImageProcRow("Gain", ProcAmpProp.Gain);
        AddImageProcRow("Backlight comp", ProcAmpProp.BacklightCompensation);
        AddPowerLineRow();
    }

    private void AddImageCamRow(string label, CamProp prop)
    {
        if (_session == null) return;
        var range = _session.GetCameraControlRange(prop);
        if (!range.Supported) return;
        AddImageSliderRow(label, range, () => _session.GetCameraControl(prop), (v, auto) => _session.SetCameraControl(prop, v, auto));
    }

    private void AddImageProcRow(string label, ProcAmpProp prop)
    {
        if (_session == null) return;
        var range = _session.GetProcAmpRange(prop);
        if (!range.Supported) return;
        AddImageSliderRow(label, range, () => _session.GetProcAmp(prop), (v, auto) => _session.SetProcAmp(prop, v, auto));
    }

    private void AddImageSliderRow(string label, ControlRange range, Func<ControlValue?> getter, Action<int, bool> setter)
    {
        var header = new Grid { Margin = new Thickness(0, 0, 0, 1) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        CheckBox? autoChk = null;
        if (range.SupportsAuto)
        {
            autoChk = new CheckBox
            {
                Content = label,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            autoChk.SetResourceReference(ForegroundProperty, "AppTextBrush");
            header.Children.Add(autoChk);
        }
        else
        {
            var tb = new TextBlock
            {
                Text = label,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "AppTextBrush");
            header.Children.Add(tb);
        }

        var valBtn = new Button { Style = (Style)FindResource("InlineValBtnStyle") };
        var editBox = new TextBox { Width = 52, Visibility = Visibility.Collapsed, Style = (Style)FindResource("CompactBoxStyle") };
        Grid.SetColumn(valBtn, 1);
        Grid.SetColumn(editBox, 1);
        header.Children.Add(valBtn);
        header.Children.Add(editBox);

        var slider = new Slider
        {
            Minimum = range.Min, Maximum = range.Max, TickFrequency = range.Step,
            IsSnapToTickEnabled = true, Margin = new Thickness(0, 0, 0, 6)
        };

        bool suppress = false;
        void Load()
        {
            suppress = true;
            var cur = getter();
            int v = cur?.Value ?? range.Default;
            bool isAuto = cur?.IsAuto ?? false;
            slider.Value = v;
            valBtn.Content = v.ToString();
            if (autoChk != null) { autoChk.IsChecked = isAuto; slider.IsEnabled = !isAuto; valBtn.IsEnabled = !isAuto; }
            suppress = false;
        }

        slider.ValueChanged += (_, e) =>
        {
            if (suppress) return;
            int v = (int)Math.Round(e.NewValue);
            valBtn.Content = v.ToString();
            setter(v, false);
        };

        valBtn.Click += (_, _) =>
        {
            valBtn.Visibility = Visibility.Collapsed;
            editBox.Text = ((int)Math.Round(slider.Value)).ToString();
            editBox.Visibility = Visibility.Visible;
            editBox.Focus();
            editBox.SelectAll();
        };

        void CloseEdit()
        {
            editBox.Visibility = Visibility.Collapsed;
            valBtn.Visibility = Visibility.Visible;
            Keyboard.ClearFocus();
        }

        editBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && int.TryParse(editBox.Text, out int v))
            {
                e.Handled = true;
                v = Math.Clamp(v, range.Min, range.Max);
                suppress = true;
                slider.Value = v;
                valBtn.Content = v.ToString();
                if (autoChk != null) { autoChk.IsChecked = false; slider.IsEnabled = true; valBtn.IsEnabled = true; }
                suppress = false;
                setter(v, false);
                CloseEdit();
            }
            else if (e.Key == Key.Escape) { e.Handled = true; CloseEdit(); }
        };
        editBox.LostFocus += (_, _) => CloseEdit();

        if (autoChk != null)
        {
            autoChk.Checked += async (_, _) =>
            {
                if (suppress) return;
                slider.IsEnabled = false; valBtn.IsEnabled = false;
                setter((int)Math.Round(slider.Value), true);
                await Task.Delay(900);
                if (autoChk.IsChecked == true) Load();
            };
            autoChk.Unchecked += (_, _) =>
            {
                if (suppress) return;
                slider.IsEnabled = true; valBtn.IsEnabled = true;
                setter((int)Math.Round(slider.Value), false);
            };
        }

        Load();
        _imageReloadActions.Add(Load);
        _imageResetActions.Add(() => setter(range.Default, range.SupportsAuto));
        ImageControlsHost.Children.Add(header);
        ImageControlsHost.Children.Add(slider);
    }

    private void AddPowerLineRow()
    {
        if (_session == null) return;
        var range = _session.GetProcAmpRange(ProcAmpProp.PowerLineFrequency);
        if (!range.Supported) return;

        var panel = new Grid { Margin = new Thickness(0, 4, 0, 6) };
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });

        var lbl = new TextBlock { Text = "Anti-flicker", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        lbl.SetResourceReference(TextBlock.ForegroundProperty, "AppTextBrush");
        panel.Children.Add(lbl);

        var combo = new ComboBox();
        var options = new[] { (0, "Off"), (1, "50 Hz"), (2, "60 Hz"), (3, "Auto") };
        foreach (var o in options)
            if (o.Item1 >= range.Min && o.Item1 <= range.Max)
                combo.Items.Add(new ComboBoxItem { Content = o.Item2, Tag = o.Item1 });

        bool suppress = false;
        void Load()
        {
            suppress = true;
            int cur = _session.GetProcAmp(ProcAmpProp.PowerLineFrequency)?.Value ?? range.Default;
            foreach (ComboBoxItem item in combo.Items)
                if ((int)item.Tag == cur) { combo.SelectedItem = item; break; }
            suppress = false;
        }

        combo.SelectionChanged += (_, _) =>
        {
            if (suppress || combo.SelectedItem is not ComboBoxItem item) return;
            _session.SetProcAmp(ProcAmpProp.PowerLineFrequency, (int)item.Tag, false);
        };

        Load();
        _imageReloadActions.Add(Load);
        _imageResetActions.Add(() => _session.SetProcAmp(ProcAmpProp.PowerLineFrequency, range.Default, false));
        Grid.SetColumn(combo, 1);
        panel.Children.Add(combo);
        ImageControlsHost.Children.Add(panel);
    }

    private void SaveDefaultImage_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        _config.DefaultImageSettings = CaptureImageSnapshot(_session);
        ConfigService.Save(_config);
        SetStatus("Saved default image settings.");
    }

    private void ResetImageDefaults_Click(object sender, RoutedEventArgs e)
    {
        foreach (var reset in _imageResetActions) reset();
        foreach (var reload in _imageReloadActions) reload();
    }

    private void PinToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _config.AlwaysOnTop = PinToggle.IsChecked == true;
        Topmost = _config.AlwaysOnTop;
        ConfigService.Save(_config);
    }

    private async void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsWindow(_config, () => _ = RefreshCamerasAsync(isStartup: false)) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            App.ApplyTheme(_config.Theme);
            ConfigService.Save(_config);
            RegisterAllHotkeys();
            if (dlg.CameraFilterChanged)
                await RefreshCamerasAsync(isStartup: false);
        }
    }

    private void RegisterAllHotkeys()
    {
        _hotkeys.UnregisterAll();
        foreach (var preset in _config.Presets)
        {
            if (string.IsNullOrWhiteSpace(preset.Hotkey)) continue;
            var p = preset;
            _hotkeys.TryRegister(p.Hotkey, () => Dispatcher.InvokeAsync(() => RecallPresetWithUiUpdateAsync(p)));
        }
    }

    public async Task<CliResult> HandleExternalCliAsync(string[] args)
    {
        if (args.Length == 0 || args.All(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase))) { RestoreFromTray(); return new CliResult(0, ""); }
        if (_session == null) return await CliHandler.ExecuteStandaloneAsync(args, _config);

        bool lockedHere = !_isBusy;
        if (lockedHere) SetControlsLocked(true);
        try
        {
            var res = await CliHandler.ExecuteOnSessionAsync(args, _config, _session);
            RefreshPanTiltUi();
            LoadZoomAndFocusUi();
            if (!string.IsNullOrWhiteSpace(res.Message)) SetStatus(res.Message);
            return res;
        }
        finally
        {
            if (lockedHere) SetControlsLocked(false);
        }
    }

    public static ImageSnapshot CaptureImageSnapshot(CameraSession s) => new()
    {
        Brightness = s.GetProcAmp(ProcAmpProp.Brightness)?.Value,
        Contrast = s.GetProcAmp(ProcAmpProp.Contrast)?.Value,
        Saturation = s.GetProcAmp(ProcAmpProp.Saturation)?.Value,
        Sharpness = s.GetProcAmp(ProcAmpProp.Sharpness)?.Value,
        Gain = s.GetProcAmp(ProcAmpProp.Gain)?.Value,
        BacklightCompensation = s.GetProcAmp(ProcAmpProp.BacklightCompensation)?.Value,
        PowerLineFrequency = s.GetProcAmp(ProcAmpProp.PowerLineFrequency)?.Value,
        WhiteBalanceAuto = s.GetProcAmp(ProcAmpProp.WhiteBalance)?.IsAuto,
        WhiteBalance = s.GetProcAmp(ProcAmpProp.WhiteBalance)?.Value,
        ExposureAuto = s.GetCameraControl(CamProp.Exposure)?.IsAuto,
        Exposure = s.GetCameraControl(CamProp.Exposure)?.Value
    };

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && _config.MinimizeToTray) HideToTray();
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        CancelDriftWatch();
        SaveWindowGeometry();
        if (!_isExiting && _config.CloseToTray) { e.Cancel = true; HideToTray(); return; }
        _zoomIdleTimer.Stop();
        _focusFlushTimer.Stop();
        _fineHoldCts?.Cancel();
        _holdDelayCts?.Cancel();
        _hotkeys.Dispose();
        _tray.Dispose();
        _session?.Dispose();
        Application.Current.Shutdown();
    }

    private void HideToTray() => Hide();
    private void RestoreFromTray() { Show(); WindowState = WindowState.Normal; Activate(); }
    private void ExitApplication() { _isExiting = true; Close(); }
    private void SetStatus(string msg) => StatusText.Text = msg;

    private void CancelDriftWatch()
    {
        try { _driftWatchCts?.Cancel(); } catch { }
        try { _driftWatchCts?.Dispose(); } catch { }
        _driftWatchCts = null;
    }

    // Rolling post-load watchdog: runs in the background (UI stays unlocked)
    // for 10 seconds after a preset is set, checking every second. Drift is
    // detected from the reported position (XU absolute read, or DirectShow
    // absolute pan/tilt when available), but the reported position can stay
    // pinned at the commanded target while the physical camera creeps (seen
    // in logs for Standard), so the move is also blindly re-issued on a
    // ~2.5 second cadence, three times in total, the third being the final
    // reset before the watch finishes. Any correction re-references and,
    // when drift was actually detected, checks for another 10 seconds
    // (hard cap 60s). Any manual PTZ input, home, new preset, or camera
    // switch cancels it.
    private void StartDriftWatch(CameraPreset preset)
    {
        CancelDriftWatch();
        var session = _session;
        if (session == null || !session.SupportsAbsolutePanTilt) return;

        var cts = new CancellationTokenSource();
        _driftWatchCts = cts;
        var token = cts.Token;
        int? slot = preset.HardwareSlot;
        int presetP = preset.Pan, presetT = preset.Tilt;

        _ = RunDriftWatchAsync(session, slot, presetP, presetT, token);
    }

    // Runs on the UI synchronization context (started from the UI thread):
    // camera COM objects were created on the STA UI thread, and calling them
    // from a threadpool thread can fail. Awaiting Task.Delay keeps the loop
    // from blocking the UI thread between checks.
    private async Task RunDriftWatchAsync(CameraSession session, int? slot, int presetP, int presetT, CancellationToken token)
    {
        try
        {
                int refP = presetP, refT = presetT;
                if (slot != null && session.GetAbsolutePanTilt(out int curP, out int curT))
                {
                    refP = curP;
                    refT = curT;
                }
                int? refDsP = session.GetCameraControl(CamProp.Pan)?.Value;
                int? refDsT = session.GetCameraControl(CamProp.Tilt)?.Value;

                var started = DateTime.UtcNow;
                var hardStop = started.AddSeconds(60);
                var deadline = started.AddSeconds(10);
                var lastRefresh = started;
                int blindRefreshes = 0;

                while (!token.IsCancellationRequested && (DateTime.UtcNow < deadline || blindRefreshes < 3) && DateTime.UtcNow < hardStop)
                {
                    await Task.Delay(1000, token);
                    if (token.IsCancellationRequested || !ReferenceEquals(_session, session))
                        break;

                    bool drifted = false;
                    if (session.GetAbsolutePanTilt(out int p, out int t) &&
                        (Math.Abs(p - refP) > 600 || Math.Abs(t - refT) > 600))
                        drifted = true;

                    var dsP = session.GetCameraControl(CamProp.Pan)?.Value;
                    var dsT = session.GetCameraControl(CamProp.Tilt)?.Value;
                    if (!drifted && refDsP.HasValue && refDsT.HasValue && dsP.HasValue && dsT.HasValue &&
                        (Math.Abs(dsP.Value - refDsP.Value) >= 1 || Math.Abs(dsT.Value - refDsT.Value) >= 1))
                        drifted = true;

                    bool wasDetected = drifted;
                    bool blindDue = blindRefreshes < 3 &&
                                    DateTime.UtcNow - lastRefresh >= TimeSpan.FromSeconds(2.5);
                    if (!drifted && !blindDue)
                        continue;

                    session.StopRelativeMotor(true, true);
                    if (slot != null)
                        session.RecallHardwarePreset(slot.Value);
                    else
                        session.SetAbsolutePanTilt(presetP, presetT);

                    await Task.Delay(900, token);
                    int stableReads = 0;
                    int lastP = refP, lastT = refT;
                    for (int i = 0; i < 25 && !token.IsCancellationRequested; i++)
                    {
                        await Task.Delay(300, token);
                        if (session.GetAbsolutePanTilt(out int pNow, out int tNow))
                        {
                            if (pNow == lastP && tNow == lastT && (pNow != 0 || tNow != 0))
                                stableReads++;
                            else
                                stableReads = 0;
                            lastP = pNow;
                            lastT = tNow;
                            if (stableReads >= 3)
                                break;
                        }
                    }
                    if (token.IsCancellationRequested || !ReferenceEquals(_session, session))
                        break;

                    // One-step absolute correction after slot recall (see
                    // CliHandler): if settled readback is within one degree
                    // of the stored position but not on it, set the stored
                    // absolute position once.
                    if (slot != null && !token.IsCancellationRequested)
                    {
                        int errP = presetP - lastP;
                        int errT = presetT - lastT;
                        if ((errP != 0 || errT != 0) && Math.Abs(errP) <= 3600 && Math.Abs(errT) <= 3600)
                        {
                            session.SetAbsolutePanTilt(presetP, presetT);
                            await Task.Delay(1500, token);
                            if (session.GetAbsolutePanTilt(out int offP, out int offT))
                            {
                                lastP = offP;
                                lastT = offT;
                            }
                        }
                    }

                    if (slot != null)
                    {
                        refP = lastP;
                        refT = lastT;
                    }
                    refDsP = session.GetCameraControl(CamProp.Pan)?.Value;
                    refDsT = session.GetCameraControl(CamProp.Tilt)?.Value;
                    lastRefresh = DateTime.UtcNow;
                    if (!wasDetected)
                        blindRefreshes++;

                    if (wasDetected)
                    {
                        var newDeadline = DateTime.UtcNow.AddSeconds(10);
                        deadline = newDeadline < hardStop ? newDeadline : hardStop;
                    }

                    if (ReferenceEquals(_session, session))
                        RefreshPanTiltUi();
                }
        }
        catch { }
    }

    private readonly Dictionary<UIElement, (bool Enabled, double Opacity)> _lockedControlStates = new();

    // Disable only the controls that must not be used while a preset load
    // is running (presets, PTZ/zoom/focus, image controls, camera selector,
    // settings). Tabs and window chrome stay usable; no wait cursor.
    // Each control's own IsEnabled/Opacity is saved and restored, so
    // range-based disabling (e.g. focus slider in autofocus) survives.
    private void SetControlsLocked(bool locked)
    {
        if (locked)
        {
            if (_lockedControlStates.Count > 0) return;
            foreach (var control in BlockableControls())
            {
                _lockedControlStates[control] = (control.IsEnabled, control.Opacity);
                control.IsEnabled = false;
                control.Opacity = 0.45;
            }
        }
        else
        {
            foreach (var (control, state) in _lockedControlStates)
            {
                control.IsEnabled = state.Enabled;
                control.Opacity = state.Opacity;
            }
            _lockedControlStates.Clear();
        }
    }

    private IEnumerable<UIElement> BlockableControls()
    {
        yield return CameraCombo;
        yield return PresetListBox;
        yield return AddPresetBtn;
        yield return DPadUpBtn;
        yield return DPadDownBtn;
        yield return DPadLeftBtn;
        yield return DPadRightBtn;
        yield return HomeBtn;
        yield return FineToggle;
        yield return PanValBtn;
        yield return TiltValBtn;
        yield return PanEditBox;
        yield return TiltEditBox;
        yield return ZoomValBtn;
        yield return ZoomEditBox;
        yield return ZoomSlider;
        yield return ZoomMinusBtn;
        yield return ZoomPlusBtn;
        yield return AutoFocusCheck;
        yield return FocusValBtn;
        yield return FocusEditBox;
        yield return FocusSlider;
        yield return FocusMinusBtn;
        yield return FocusPlusBtn;
        yield return ImageControlsHost;
        yield return SaveDefaultImageBtn;
        yield return ResetImageDefaultsBtn;
        yield return SettingsBtn;
    }
}

public sealed class PresetItemView
{
    public string Id { get; }
    public string Name { get; }
    public string StarText { get; }

    public PresetItemView(CameraPreset p)
    {
        Id = p.Id;
        Name = p.Name;
        StarText = p.IsDefault ? "\u2605" : "\u2606";
    }
}
