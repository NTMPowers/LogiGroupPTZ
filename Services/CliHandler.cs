using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LogiGroupPTZ.Models;
using LogiGroupPTZ.Native;

namespace LogiGroupPTZ.Services;

public static class CliHandler
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    public static void AttachParentConsoleIfAvailable() => AttachConsole(-1);

    public static bool HasActionArguments(string[] args)
    {
        foreach (string a in args)
        {
            string lower = a.ToLowerInvariant();
            if (lower is "--help" or "-h" or "--list" or "--preset" or "--preset-index" or "--slot"
                or "--default" or "--home" or "--zoom" or "--focus" or "--autofocus"
                or "--pan-step" or "--tilt-step" or "--headless")
                return true;
        }
        return false;
    }

    public static async Task<CliResult> ExecuteStandaloneAsync(string[] args, AppConfig config)
    {
        if (args.Any(a => a is "--help" or "-h"))
            return new CliResult(0, GetHelpText());

        var cameras = CameraEnumerator.GetCameras(config.ShowAllCameras);
        if (args.Any(a => a.Equals("--list", StringComparison.OrdinalIgnoreCase)))
        {
            var sb = new StringBuilder();
            sb.AppendLine("Cameras:");
            foreach (var c in cameras) sb.AppendLine($"  [{c.Index}] {c.FriendlyName}");
            sb.AppendLine("Presets:");
            for (int i = 0; i < config.Presets.Count; i++)
            {
                var p = config.Presets[i];
                string slot = p.HardwareSlot.HasValue ? $"Slot {p.HardwareSlot}" : "Software";
                string def = p.IsDefault ? " [default]" : "";
                sb.AppendLine($"  [{i + 1}] {p.Name} ({slot}, P={p.Pan / 3600.0:0.##}d, T={p.Tilt / 3600.0:0.##}d, Z={p.Zoom / 100.0:0.0}x, AF={p.AutoFocus}, F={p.ManualFocus}){def}");
            }
            return new CliResult(0, sb.ToString());
        }

        if (cameras.Count == 0) return new CliResult(16, "No compatible cameras found.");
        string? camArg = GetArgValue(args, "--camera");
        CameraInfo targetCam = SelectCamera(cameras, camArg, config.LastSelectedCameraPath);

        using var session = new CameraSession(targetCam);
        return await ExecuteOnSessionAsync(args, config, session);
    }

    public static async Task<CliResult> ExecuteOnSessionAsync(string[] args, AppConfig config, CameraSession session)
    {
        if (args.Any(a => a.Equals("--home", StringComparison.OrdinalIgnoreCase)))
            return session.GoHome() ? new CliResult(0, "Moved home.") : new CliResult(16, "Failed to move home.");

        if (args.Any(a => a.Equals("--default", StringComparison.OrdinalIgnoreCase)))
        {
            var defPreset = config.Presets.FirstOrDefault(p =>
                p.IsDefault && (p.CameraDevicePath == "*" ||
                                string.Equals(p.CameraDevicePath, session.Info.DevicePath, StringComparison.OrdinalIgnoreCase)))
                ?? config.Presets.FirstOrDefault(p => p.IsDefault);

            if (defPreset == null) return new CliResult(8, "No default preset configured.");
            await ApplyPresetAsync(session, defPreset, config.DefaultImageSettings, config: config);
            return new CliResult(0, $"Loaded default preset '{defPreset.Name}'.");
        }

        string? presetName = GetArgValue(args, "--preset");
        if (!string.IsNullOrWhiteSpace(presetName))
        {
            var preset = config.Presets.FirstOrDefault(p => string.Equals(p.Name, presetName, StringComparison.OrdinalIgnoreCase));
            if (preset == null) return new CliResult(8, $"Preset '{presetName}' not found.");
            await ApplyPresetAsync(session, preset, config.DefaultImageSettings, config: config);
            return new CliResult(0, $"Loaded preset '{preset.Name}'.");
        }

        string? presetIdxStr = GetArgValue(args, "--preset-index");
        if (int.TryParse(presetIdxStr, out int pIdx) && pIdx >= 1 && pIdx <= config.Presets.Count)
        {
            var preset = config.Presets[pIdx - 1];
            await ApplyPresetAsync(session, preset, config.DefaultImageSettings, config: config);
            return new CliResult(0, $"Loaded preset #{pIdx} '{preset.Name}'.");
        }

        string? slotStr = GetArgValue(args, "--slot");
        if (int.TryParse(slotStr, out int slot))
        {
            if (slot is < 1 or > 8) return new CliResult(8, "Slot must be 1..8.");
            return session.RecallHardwarePreset(slot)
                ? new CliResult(0, $"Recalled slot {slot}.")
                : new CliResult(16, $"Failed to recall slot {slot}.");
        }

        bool didAny = false;
        string? zoomStr = GetArgValue(args, "--zoom");
        if (!string.IsNullOrWhiteSpace(zoomStr) && TryParseZoomInput(zoomStr, out int zoomRaw))
        {
            session.SetCameraControl(CamProp.Zoom, zoomRaw, false);
            didAny = true;
        }

        string? afStr = GetArgValue(args, "--autofocus");
        string? focusStr = GetArgValue(args, "--focus");
        if (!string.IsNullOrWhiteSpace(afStr) || int.TryParse(focusStr, out _))
        {
            bool af = afStr?.Equals("on", StringComparison.OrdinalIgnoreCase) == true
                      || afStr?.Equals("true", StringComparison.OrdinalIgnoreCase) == true;
            int focusVal = int.TryParse(focusStr, out int fv)
                ? fv
                : (session.GetCameraControl(CamProp.Focus)?.Value ?? session.GetCameraControlRange(CamProp.Focus).Default);
            if (int.TryParse(focusStr, out _)) af = false;
            session.SetCameraControl(CamProp.Focus, focusVal, af);
            didAny = true;
        }

        string? panStepStr = GetArgValue(args, "--pan-step");
        string? tiltStepStr = GetArgValue(args, "--tilt-step");
        if (int.TryParse(panStepStr, out int panStep) || int.TryParse(tiltStepStr, out int tiltStep))
        {
            int.TryParse(panStepStr, out panStep);
            int.TryParse(tiltStepStr, out tiltStep);
            await session.MoveRelativeStepAsync(panStep, tiltStep);
            didAny = true;
        }

        return didAny ? new CliResult(0, "Done.") : new CliResult(8, "No valid command specified. Use --help.");
    }

    public static bool TryParseZoomInput(string text, out int rawZoom)
    {
        rawZoom = 100;
        string clean = text.Trim().TrimEnd('x', 'X').Replace(',', '.');
        if (!double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            return false;
        rawZoom = val <= 20.0 ? (int)Math.Round(val * 100.0) : (int)Math.Round(val);
        return true;
    }

    public static async Task ApplyPresetAsync(
        CameraSession session, CameraPreset preset, ImageSnapshot? defaultImage = null, CancellationToken ct = default, AppConfig? config = null)
    {
        bool hadSlot = preset.HardwareSlot is >= 1 and <= 8;
        bool hadPtMove = hadSlot;
        int hwRefP = preset.Pan, hwRefT = preset.Tilt;
        bool haveHwRef = false;

        // Fast path: if the camera is already at this preset's position
        // (common at startup with the default preset), skip the recall and
        // the settle wait entirely instead of re-moving and re-settling.
        bool ptAlreadyThere = false;
        if (session.SupportsAbsolutePanTilt && session.GetAbsolutePanTilt(out int curP, out int curT))
        {
            int ptTolerance = 600;
            ptAlreadyThere = Math.Abs(curP - preset.Pan) <= ptTolerance && Math.Abs(curT - preset.Tilt) <= ptTolerance;
            hadPtMove = !ptAlreadyThere;
            if (ptAlreadyThere)
            {
                hwRefP = curP;
                hwRefT = curT;
                haveHwRef = true;
            }
        }

        if (ptAlreadyThere)
        {
            // Already at the preset position: no move, no settle wait.
        }
        else if (hadSlot)
            session.RecallHardwarePreset(preset.HardwareSlot!.Value);
        else if (session.SupportsAbsolutePanTilt)
            session.SetAbsolutePanTilt(preset.Pan, preset.Tilt);

        int? curZoom = session.GetCameraControl(CamProp.Zoom)?.Value;
        bool hadZoomMove = curZoom != preset.Zoom;

        if (hadPtMove && session.SupportsAbsolutePanTilt)
        {
            if (hadSlot)
            {
                // Measured motor latency is ~2-3s before movement even
                // starts; stable reads before that are the dead time, not
                // arrival. Never accept settle before 3s has elapsed.
                var settleSw = System.Diagnostics.Stopwatch.StartNew();
                await Task.Delay(900, ct);
                session.GetAbsolutePanTilt(out int prevP, out int prevT);
                int startP = prevP, startT = prevT;
                int stableReads = 0;
                bool hasMoved = false;
                for (int i = 0; i < 40; i++)
                {
                    await Task.Delay(300, ct);
                    if (session.GetAbsolutePanTilt(out int pNow, out int tNow))
                    {
                        bool atTarget = Math.Abs(pNow - preset.Pan) <= 600 && Math.Abs(tNow - preset.Tilt) <= 600;
                        if (pNow != startP || tNow != startT)
                            hasMoved = true;
                        if ((pNow != 0 || tNow != 0) && pNow == prevP && tNow == prevT)
                            stableReads++;
                        else
                            stableReads = 0;
                        prevP = pNow;
                        prevT = tNow;

                        if (settleSw.ElapsedMilliseconds < 3000)
                            continue;
                        if (stableReads >= 3 && atTarget)
                            break;
                        if (stableReads >= 5 && hasMoved)
                            break;
                        // Settled wherever it is (e.g. slot actual differs
                        // from stored by a step): never burn the full loop.
                        if (stableReads >= 10)
                            break;
                    }
                }
                if (prevP != 0 || prevT != 0)
                {
                    hwRefP = prevP;
                    hwRefT = prevT;
                    haveHwRef = true;
                }
            }
            else
            {
                var settleSw = System.Diagnostics.Stopwatch.StartNew();
                int inTargetReads = 0;
                for (int i = 0; i < 40; i++)
                {
                    await Task.Delay(300, ct);
                    if (session.GetAbsolutePanTilt(out int pNow, out int tNow) &&
                        Math.Abs(pNow - preset.Pan) <= 300 && Math.Abs(tNow - preset.Tilt) <= 300)
                    {
                        if (++inTargetReads >= 2 && settleSw.ElapsedMilliseconds >= 2500)
                            break;
                    }
                    else
                    {
                        inTargetReads = 0;
                    }
                }
            }

            // One-step absolute correction: if the settled readback is
            // within one degree of the stored position but not on it,
            // re-set the stored absolute position (absolute sets land
            // exact in measurements; XU relative steps do not reliably
            // move the motor). Larger errors are left alone -- for slot
            // presets the slot position is authoritative there.
            if (session.GetAbsolutePanTilt(out int settledP, out int settledT))
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    int errP = preset.Pan - settledP;
                    int errT = preset.Tilt - settledT;
                    if (errP == 0 && errT == 0)
                        break;
                    if (Math.Abs(errP) > 3600 || Math.Abs(errT) > 3600)
                        break;
                    session.SetAbsolutePanTilt(preset.Pan, preset.Tilt);
                    await Task.Delay(1500, ct);
                    if (!session.GetAbsolutePanTilt(out settledP, out settledT))
                        break;
                }
                if (hadSlot)
                {
                    hwRefP = settledP;
                    hwRefT = settledT;
                    haveHwRef = true;
                }
            }
            session.StopRelativeMotor(true, true);
        }

        curZoom = session.GetCameraControl(CamProp.Zoom)?.Value;
        if (curZoom != preset.Zoom)
        {
            session.SetCameraControl(CamProp.Zoom, preset.Zoom, false);
            hadZoomMove = true;
        }

        var focusRange = session.GetCameraControlRange(CamProp.Focus);
        int targetFocus = Math.Clamp(preset.ManualFocus ?? focusRange.Default, focusRange.Min, focusRange.Max);
        bool focusAlreadyExact = false;
        {
            var initialFocus = session.GetCameraControl(CamProp.Focus);
            focusAlreadyExact = !preset.AutoFocus && initialFocus != null && !initialFocus.IsAuto && initialFocus.Value == targetFocus;
        }
        int probeVal = preset.AutoFocus ? 40 : (targetFocus >= 15 ? targetFocus : 40);

        if (!preset.AutoFocus && !focusAlreadyExact)
            session.SetCameraControl(CamProp.Focus, targetFocus, false);

        if ((hadPtMove || hadZoomMove) && !focusAlreadyExact)
        {
            for (int i = 0; i < 50; i++)
            {
                await Task.Delay(300, ct);
                session.SetCameraControl(CamProp.Focus, probeVal, false);
                await Task.Delay(100, ct);
                var read = session.GetCameraControl(CamProp.Focus);
                if (read != null && !read.IsAuto &&
                    Math.Abs(read.Value - probeVal) <= 20 &&
                    (probeVal < 15 || read.Value >= 10))
                {
                    await Task.Delay(600, ct);
                    var verify = session.GetCameraControl(CamProp.Focus);
                    if (verify != null && !verify.IsAuto &&
                        Math.Abs(verify.Value - probeVal) <= 20 &&
                        (probeVal < 15 || verify.Value >= 10))
                        break;
                }
            }
        }

        var imgToApply = (preset.ApplyImageSettings && preset.ImageSettings != null)
            ? preset.ImageSettings
            : defaultImage;
        if (imgToApply != null)
            await ApplyImageSnapshotAsync(session, imgToApply, ct);

        // Final verify-and-correct for every preset type. The zoom/focus/image
        // phases above take seconds, during which the camera can overshoot or
        // slowly drift past the target; nothing previously re-checked the
        // position for hardware-slot presets, so the drift stuck until the
        // preset was pressed again.
        //
        // Hardware slots are corrected by re-recalling the slot and verified
        // against the position the slot actually settled at (hwRef), NOT the
        // stored preset.Pan/Tilt: forcing the stored absolute on top of a slot
        // whose true position differs by a step makes every press jump.
        // Single conditional pass here so loading finishes promptly; creep
        // that develops afterwards is handled by the caller's rolling
        // post-load watch, not by holding the load (and UI lock) open.
        if (hadPtMove && session.SupportsAbsolutePanTilt)
        {
            int targetP = hadSlot && haveHwRef ? hwRefP : preset.Pan;
            int targetT = hadSlot && haveHwRef ? hwRefT : preset.Tilt;

            for (int attempt = 0; attempt < 3; attempt++)
            {
                    if (!session.GetAbsolutePanTilt(out int endP, out int endT))
                        break;
                    if (Math.Abs(endP - targetP) <= 600 && Math.Abs(endT - targetT) <= 600)
                        break;

                    session.StopRelativeMotor(true, true);
                    if (hadSlot)
                    {
                        session.RecallHardwarePreset(preset.HardwareSlot!.Value);
                        await Task.Delay(900, ct);
                        int stableReads = 0;
                        int lastP = targetP, lastT = targetT;
                        for (int i = 0; i < 25; i++)
                        {
                            await Task.Delay(300, ct);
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
                        targetP = lastP;
                        targetT = lastT;
                    }
                    else
                    {
                        session.SetAbsolutePanTilt(preset.Pan, preset.Tilt);
                        int inTargetReads = 0;
                        for (int i = 0; i < 30; i++)
                        {
                            await Task.Delay(300, ct);
                            if (session.GetAbsolutePanTilt(out int pNow, out int tNow) &&
                                Math.Abs(pNow - preset.Pan) <= 300 && Math.Abs(tNow - preset.Tilt) <= 300)
                            {
                                if (++inTargetReads >= 2)
                                    break;
                            }
                            else
                            {
                                inTargetReads = 0;
                            }
                        }
                    }
            }
        }

        // Final focus set AFTER pan/tilt verify-and-correct, so a corrective
        // PT move cannot disturb focus afterwards with nothing re-setting it.
        var focusRead = session.GetCameraControl(CamProp.Focus);
        if (preset.AutoFocus)
        {
            session.SetCameraControl(CamProp.Focus, targetFocus, true);
        }
        else if (focusRead != null && !focusRead.IsAuto && focusRead.Value == targetFocus)
        {
            // Already exact (e.g. startup at the default preset): don't
            // touch it - setting the same value knocks it to its settled
            // undershoot (94 -> 91 in the logs).
        }
        else
        {
            // Settled-offset correction. Evidence from focus logs: a command
            // of 94 settles at 91 and 56 settles at 55, every time, even
            // though the readback passes through the target transiently
            // (~600-1000ms after the set). Repeating the same command, or
            // re-asserting the target after compensating, lands on the same
            // undershoot. So: set, wait for settle, command target+error,
            // wait for settle again, and leave the final command at the
            // compensated value.
            int cmd = targetFocus;
            session.SetCameraControl(CamProp.Focus, cmd, false);
            for (int i = 0; i < 5; i++)
            {
                await Task.Delay(800, ct);
                var settled = session.GetCameraControl(CamProp.Focus);
                if (settled != null && !settled.IsAuto && settled.Value == targetFocus)
                    break;
                cmd = settled != null && !settled.IsAuto
                    ? Math.Clamp(cmd + (targetFocus - settled.Value), focusRange.Min, focusRange.Max)
                    : targetFocus;
                session.SetCameraControl(CamProp.Focus, cmd, false);
            }
        }
    }

    public static void ApplyImageSnapshot(CameraSession session, ImageSnapshot img) =>
        ApplyImageSnapshotCore(session, img, delayMs: 15);

    public static async Task ApplyImageSnapshotAsync(CameraSession session, ImageSnapshot img, CancellationToken ct = default)
    {
        if (img.ExposureAuto.HasValue || img.Exposure.HasValue)
        {
            int exp = img.Exposure ?? session.GetCameraControlRange(CamProp.Exposure).Default;
            bool auto = img.ExposureAuto ?? true;
            var cur = session.GetCameraControl(CamProp.Exposure);
            if (cur == null || cur.IsAuto != auto || (!auto && cur.Value != exp))
            {
                session.SetCameraControl(CamProp.Exposure, exp, auto);
                await Task.Delay(20, ct);
            }
        }
        if (img.WhiteBalanceAuto.HasValue || img.WhiteBalance.HasValue)
        {
            int wb = img.WhiteBalance ?? session.GetProcAmpRange(ProcAmpProp.WhiteBalance).Default;
            bool auto = img.WhiteBalanceAuto ?? true;
            var cur = session.GetProcAmp(ProcAmpProp.WhiteBalance);
            if (cur == null || cur.IsAuto != auto || (!auto && cur.Value != wb))
            {
                session.SetProcAmp(ProcAmpProp.WhiteBalance, wb, auto);
                await Task.Delay(20, ct);
            }
        }

        var procPairs = new (ProcAmpProp prop, int? val)[]
        {
            (ProcAmpProp.Brightness, img.Brightness),
            (ProcAmpProp.Contrast, img.Contrast),
            (ProcAmpProp.Saturation, img.Saturation),
            (ProcAmpProp.Sharpness, img.Sharpness),
            (ProcAmpProp.Gain, img.Gain),
            (ProcAmpProp.BacklightCompensation, img.BacklightCompensation),
            (ProcAmpProp.PowerLineFrequency, img.PowerLineFrequency)
        };
        foreach (var (prop, val) in procPairs)
        {
            if (!val.HasValue) continue;
            var cur = session.GetProcAmp(prop);
            if (cur == null || cur.IsAuto || cur.Value != val.Value)
            {
                session.SetProcAmp(prop, val.Value, false);
                await Task.Delay(20, ct);
            }
        }
    }

    private static void ApplyImageSnapshotCore(CameraSession session, ImageSnapshot img, int delayMs)
    {
        if (img.ExposureAuto.HasValue || img.Exposure.HasValue)
        {
            int exp = img.Exposure ?? session.GetCameraControlRange(CamProp.Exposure).Default;
            session.SetCameraControl(CamProp.Exposure, exp, img.ExposureAuto ?? true);
            Thread.Sleep(delayMs);
        }
        if (img.WhiteBalanceAuto.HasValue || img.WhiteBalance.HasValue)
        {
            int wb = img.WhiteBalance ?? session.GetProcAmpRange(ProcAmpProp.WhiteBalance).Default;
            session.SetProcAmp(ProcAmpProp.WhiteBalance, wb, img.WhiteBalanceAuto ?? true);
            Thread.Sleep(delayMs);
        }
        if (img.Brightness.HasValue) { session.SetProcAmp(ProcAmpProp.Brightness, img.Brightness.Value, false); Thread.Sleep(delayMs); }
        if (img.Contrast.HasValue) { session.SetProcAmp(ProcAmpProp.Contrast, img.Contrast.Value, false); Thread.Sleep(delayMs); }
        if (img.Saturation.HasValue) { session.SetProcAmp(ProcAmpProp.Saturation, img.Saturation.Value, false); Thread.Sleep(delayMs); }
        if (img.Sharpness.HasValue) { session.SetProcAmp(ProcAmpProp.Sharpness, img.Sharpness.Value, false); Thread.Sleep(delayMs); }
        if (img.Gain.HasValue) { session.SetProcAmp(ProcAmpProp.Gain, img.Gain.Value, false); Thread.Sleep(delayMs); }
        if (img.BacklightCompensation.HasValue) { session.SetProcAmp(ProcAmpProp.BacklightCompensation, img.BacklightCompensation.Value, false); Thread.Sleep(delayMs); }
        if (img.PowerLineFrequency.HasValue) { session.SetProcAmp(ProcAmpProp.PowerLineFrequency, img.PowerLineFrequency.Value, false); }
    }

    public static CameraInfo SelectCamera(List<CameraInfo> cameras, string? selector, string? lastPath)
    {
        if (!string.IsNullOrWhiteSpace(selector))
        {
            if (int.TryParse(selector, out int idx) && idx >= 1 && idx <= cameras.Count) return cameras[idx - 1];
            var byName = cameras.FirstOrDefault(c => c.FriendlyName.Contains(selector, StringComparison.OrdinalIgnoreCase));
            if (byName != null) return byName;
        }
        if (!string.IsNullOrWhiteSpace(lastPath))
        {
            var last = cameras.FirstOrDefault(c => string.Equals(c.DevicePath, lastPath, StringComparison.OrdinalIgnoreCase));
            if (last != null) return last;
        }
        return cameras[0];
    }

    private static string? GetArgValue(string[] args, string flag)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) return args[i + 1];
            if (args[i].StartsWith(flag + "=", StringComparison.OrdinalIgnoreCase)) return args[i][(flag.Length + 1)..];
        }
        return null;
    }

    private static string GetHelpText() =>
        """
        LogiGroupPTZ command line options:
          --list                     List detected cameras and saved presets
          --camera <index|name>      Select camera by index or partial name
          --preset "<name>"          Load saved preset by name
          --preset-index <n>         Load preset by list order
          --slot <1..8>              Recall camera slot directly
          --default                  Load default preset
          --home                     Move camera to home position
          --zoom <1.0..10.0|raw>     Set zoom (e.g. 2.5 or 250)
          --autofocus <on|off>       Toggle autofocus
          --focus <value>            Set manual focus
          --pan-step <delta>         Relative pan step (-4480..4480)
          --tilt-step <delta>        Relative tilt step (-1920..1920)
          --minimized                Start minimized to tray
          --headless                 Run command without opening UI
        """;
}
