using System;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Input;
using LogiGroupPTZ.Models;
using LogiGroupPTZ.Native;
using LogiGroupPTZ.Services;

namespace LogiGroupPTZ.Views;

public partial class PresetEditorWindow : Window
{
    private readonly CameraPreset _preset;
    private readonly CameraSession? _session;
    private readonly Action _onCaptureCurrent;
    private readonly Action? _onDelete;

    public PresetEditorWindow(
        CameraPreset preset,
        CameraSession? session,
        bool isNew,
        Action onCaptureCurrent,
        Action? onDelete)
    {
        _preset = preset;
        _session = session;
        _onCaptureCurrent = onCaptureCurrent;
        _onDelete = onDelete;

        InitializeComponent();
        Title = isNew ? "New preset" : "Edit preset";

        SlotCombo.Items.Add("None");
        for (int i = 1; i <= 8; i++) SlotCombo.Items.Add($"Slot {i}");

        EditActionsRow.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;

        NameBox.Text = preset.Name;
        SlotCombo.SelectedIndex = preset.HardwareSlot is >= 1 and <= 8 ? preset.HardwareSlot.Value : 0;
        PanBox.Text = (preset.Pan / 3600.0).ToString("0.##", CultureInfo.InvariantCulture);
        TiltBox.Text = (preset.Tilt / 3600.0).ToString("0.##", CultureInfo.InvariantCulture);
        ZoomBox.Text = (preset.Zoom / 100.0).ToString("0.0", CultureInfo.InvariantCulture);
        AutoFocusCheck.IsChecked = preset.AutoFocus;
        FocusBox.Text = (preset.ManualFocus ?? 0).ToString();
        FocusBox.IsEnabled = !preset.AutoFocus;
        CaptureImageCheck.IsChecked = preset.ApplyImageSettings;
        HotkeyBox.Text = preset.Hotkey;

        if (isNew) Loaded += (_, _) => NameBox.Focus();
    }

    private void AutoFocusCheck_Changed(object sender, RoutedEventArgs e)
    {
        FocusBox.IsEnabled = AutoFocusCheck.IsChecked != true;
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        if (key == Key.Back && Keyboard.Modifiers == ModifierKeys.None) return;

        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.None) return;

        e.Handled = true;
        var sb = new StringBuilder();
        if (mods.HasFlag(ModifierKeys.Control)) sb.Append("Ctrl+");
        if (mods.HasFlag(ModifierKeys.Alt)) sb.Append("Alt+");
        if (mods.HasFlag(ModifierKeys.Shift)) sb.Append("Shift+");
        if (mods.HasFlag(ModifierKeys.Windows)) sb.Append("Win+");

        string keyName = key is >= Key.D0 and <= Key.D9 ? ((int)(key - Key.D0)).ToString() : key.ToString();
        sb.Append(keyName);
        HotkeyBox.Text = sb.ToString();
    }

    private void ClearHotkey_Click(object sender, RoutedEventArgs e) => HotkeyBox.Text = "";

    private void UpdateFromCam_Click(object sender, RoutedEventArgs e)
    {
        _preset.HardwareSlot = SlotCombo.SelectedIndex > 0 ? SlotCombo.SelectedIndex : null;
        _preset.ApplyImageSettings = CaptureImageCheck.IsChecked == true;
        _onCaptureCurrent();

        PanBox.Text = (_preset.Pan / 3600.0).ToString("0.##", CultureInfo.InvariantCulture);
        TiltBox.Text = (_preset.Tilt / 3600.0).ToString("0.##", CultureInfo.InvariantCulture);
        ZoomBox.Text = (_preset.Zoom / 100.0).ToString("0.0", CultureInfo.InvariantCulture);
        AutoFocusCheck.IsChecked = _preset.AutoFocus;
        FocusBox.Text = (_preset.ManualFocus ?? 0).ToString();
        FocusBox.IsEnabled = !_preset.AutoFocus;
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        _onDelete?.Invoke();
        DialogResult = false;
        Close();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        string name = NameBox.Text.Trim();
        if (string.IsNullOrEmpty(name))
        {
            MessageBox.Show(this, "Please enter a preset name.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string hk = HotkeyBox.Text.Trim();
        if (!string.IsNullOrEmpty(hk) && !HotkeyService.TryParseShortcut(hk, out _, out _))
        {
            MessageBox.Show(this, "Invalid hotkey format. Try e.g. Ctrl+Alt+1.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _preset.Name = name;
        _preset.HardwareSlot = SlotCombo.SelectedIndex > 0 ? SlotCombo.SelectedIndex : null;
        if (double.TryParse(PanBox.Text.Trim(), System.Globalization.NumberStyles.Float, CultureInfo.InvariantCulture, out double pDeg))
            _preset.Pan = (int)Math.Round(Math.Clamp(pDeg, -90, 90) * 3600);
        if (double.TryParse(TiltBox.Text.Trim(), System.Globalization.NumberStyles.Float, CultureInfo.InvariantCulture, out double tDeg))
            _preset.Tilt = (int)Math.Round(Math.Clamp(tDeg, -40, 30) * 3600);
        if (CliHandler.TryParseZoomInput(ZoomBox.Text, out int rawZoom)) _preset.Zoom = rawZoom;
        _preset.AutoFocus = AutoFocusCheck.IsChecked == true;
        if (int.TryParse(FocusBox.Text, out int f)) _preset.ManualFocus = f;
        _preset.Hotkey = hk;

        bool captureImg = CaptureImageCheck.IsChecked == true;
        _preset.ApplyImageSettings = captureImg;
        if (captureImg && _session != null && _preset.ImageSettings == null)
            _preset.ImageSettings = MainWindow.CaptureImageSnapshot(_session);

        DialogResult = true;
    }
}
