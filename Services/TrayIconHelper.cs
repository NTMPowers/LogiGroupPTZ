using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using LogiGroupPTZ.Models;
using WinForms = System.Windows.Forms;

namespace LogiGroupPTZ.Services;

public sealed class TrayIconHelper : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly Icon _icon;
    private readonly Action _showWindow;
    private readonly Action _exitApp;
    private readonly Action<CameraPreset> _recallPreset;
    private readonly Action _recallDefault;
    private readonly Action _goHome;

    public TrayIconHelper(
        Action showWindow,
        Action exitApp,
        Action<CameraPreset> recallPreset,
        Action recallDefault,
        Action goHome)
    {
        _showWindow = showWindow;
        _exitApp = exitApp;
        _recallPreset = recallPreset;
        _recallDefault = recallDefault;
        _goHome = goHome;

        _icon = CreateCameraIcon();
        _notifyIcon = new WinForms.NotifyIcon { Icon = _icon, Text = "LogiGroup PTZ", Visible = true };
        _notifyIcon.DoubleClick += (_, _) => _showWindow();
    }

    public void RebuildMenu(IEnumerable<CameraPreset> presets)
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open LogiGroup PTZ", null, (_, _) => _showWindow());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Load default preset", null, (_, _) => _recallDefault());
        menu.Items.Add("Camera home", null, (_, _) => _goHome());
        menu.Items.Add(new WinForms.ToolStripSeparator());

        foreach (var preset in presets)
        {
            var p = preset;
            string label = p.IsDefault ? $"\u2605 {p.Name}" : p.Name;
            menu.Items.Add(label, null, (_, _) => _recallPreset(p));
        }

        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => _exitApp());

        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.ContextMenuStrip = menu;
    }

    private static Icon CreateCameraIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var bgBrush = new SolidBrush(Color.FromArgb(0, 120, 212));
        g.FillEllipse(bgBrush, 2, 2, 28, 28);
        using var ringPen = new Pen(Color.White, 2.5f);
        g.DrawEllipse(ringPen, 8, 8, 16, 16);
        using var lensBrush = new SolidBrush(Color.White);
        g.FillEllipse(lensBrush, 13, 13, 6, 6);
        return Icon.FromHandle(bmp.GetHicon());
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.Dispose();
        _icon.Dispose();
    }
}
