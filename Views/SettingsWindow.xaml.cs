using System;
using System.Windows;
using System.Windows.Controls;
using LogiGroupPTZ.Models;

namespace LogiGroupPTZ.Views;

public partial class SettingsWindow : Window
{
    private readonly AppConfig _config;
    private readonly Action _onRefreshCameras;
    public bool CameraFilterChanged { get; private set; }

    public SettingsWindow(AppConfig config, Action onRefreshCameras)
    {
        _config = config;
        _onRefreshCameras = onRefreshCameras;
        InitializeComponent();

        foreach (ComboBoxItem item in ThemeCombo.Items)
        {
            if (string.Equals(item.Content?.ToString(), config.Theme, StringComparison.OrdinalIgnoreCase))
            {
                ThemeCombo.SelectedItem = item;
                break;
            }
        }
        if (ThemeCombo.SelectedIndex < 0) ThemeCombo.SelectedIndex = 0;

        HomeStartupCheck.IsChecked = config.HomeOnStartup;
        StartupDefaultCheck.IsChecked = config.ApplyDefaultOnStartup;
        ConnectDefaultCheck.IsChecked = config.ApplyDefaultOnCameraConnect;
        MinTrayCheck.IsChecked = config.MinimizeToTray;
        CloseTrayCheck.IsChecked = config.CloseToTray;
        ShowAllCamsCheck.IsChecked = config.ShowAllCameras;
        UseXuCheck.IsChecked = config.UseXuSteps;
        PulseMsBox.Text = config.MotorPulseMs.ToString();
        FinePulseMsBox.Text = config.FinePulseMs.ToString();
        PanStepBox.Text = config.DefaultPanStep.ToString();
        TiltStepBox.Text = config.DefaultTiltStep.ToString();
    }

    private void RefreshCameras_Click(object sender, RoutedEventArgs e)
    {
        _config.ShowAllCameras = ShowAllCamsCheck.IsChecked == true;
        _onRefreshCameras();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        bool prevShowAll = _config.ShowAllCameras;
        _config.Theme = (ThemeCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "System";
        _config.HomeOnStartup = HomeStartupCheck.IsChecked == true;
        _config.ApplyDefaultOnStartup = StartupDefaultCheck.IsChecked == true;
        _config.ApplyDefaultOnCameraConnect = ConnectDefaultCheck.IsChecked == true;
        _config.MinimizeToTray = MinTrayCheck.IsChecked == true;
        _config.CloseToTray = CloseTrayCheck.IsChecked == true;
        _config.ShowAllCameras = ShowAllCamsCheck.IsChecked == true;
        _config.UseXuSteps = UseXuCheck.IsChecked == true;

        if (int.TryParse(PulseMsBox.Text, out int ms)) _config.MotorPulseMs = Math.Clamp(ms, 20, 500);
        if (int.TryParse(FinePulseMsBox.Text, out int fms)) _config.FinePulseMs = Math.Clamp(fms, 20, 200);
        if (int.TryParse(PanStepBox.Text, out int p)) _config.DefaultPanStep = Math.Clamp(p, 1, 4480);
        if (int.TryParse(TiltStepBox.Text, out int t)) _config.DefaultTiltStep = Math.Clamp(t, 1, 1920);

        CameraFilterChanged = prevShowAll != _config.ShowAllCameras;
        DialogResult = true;
    }
}
