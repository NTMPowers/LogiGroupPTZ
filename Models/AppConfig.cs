using System;
using System.Collections.Generic;

namespace LogiGroupPTZ.Models;

public sealed class AppConfig
{
    public int LayoutVersion { get; set; } = 7;
    public string Theme { get; set; } = "System";
    public bool AlwaysOnTop { get; set; } = false;
    public bool MinimizeToTray { get; set; } = true;
    public bool CloseToTray { get; set; } = false;
    public bool HomeOnStartup { get; set; } = false;
    public bool ApplyDefaultOnStartup { get; set; } = true;
    public bool ApplyDefaultOnCameraConnect { get; set; } = false;
    public int MotorPulseMs { get; set; } = 70;
    public int FinePulseMs { get; set; } = 45;
    public bool UseXuSteps { get; set; } = false;
    public int DefaultPanStep { get; set; } = 50;
    public int DefaultTiltStep { get; set; } = 35;
    public bool ShowAllCameras { get; set; } = false;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public string? LastSelectedCameraPath { get; set; }
    public ImageSnapshot? DefaultImageSettings { get; set; } = null;
    public List<CameraPreset> Presets { get; set; } = new();
}

public sealed class CameraPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string CameraDevicePath { get; set; } = "*";
    public int? HardwareSlot { get; set; } = null;
    public bool IsDefault { get; set; } = false;
    public int Pan { get; set; } = 0;
    public int Tilt { get; set; } = 0;
    public int Zoom { get; set; } = 100;
    public bool AutoFocus { get; set; } = true;
    public int? ManualFocus { get; set; } = null;
    public string Hotkey { get; set; } = "";
    public bool ApplyImageSettings { get; set; } = false;
    public ImageSnapshot? ImageSettings { get; set; } = null;
}

public sealed class ImageSnapshot
{
    public int? Brightness { get; set; }
    public int? Contrast { get; set; }
    public int? Saturation { get; set; }
    public int? Sharpness { get; set; }
    public int? Gain { get; set; }
    public int? BacklightCompensation { get; set; }
    public bool? WhiteBalanceAuto { get; set; }
    public int? WhiteBalance { get; set; }
    public bool? ExposureAuto { get; set; }
    public int? Exposure { get; set; }
    public int? PowerLineFrequency { get; set; }
}
