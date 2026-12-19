using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Threading.Tasks;

namespace LogiGroupPTZ.Native;

public sealed record CameraInfo(int Index, string FriendlyName, string DevicePath, bool IsLogitechConference);
public sealed record ControlRange(bool Supported, int Min, int Max, int Step, int Default, bool SupportsAuto, bool SupportsManual);
public sealed record ControlValue(int Value, bool IsAuto);

public enum CamProp { Pan = 0, Tilt = 1, Roll = 2, Zoom = 3, Exposure = 4, Iris = 5, Focus = 6 }

public enum ProcAmpProp
{
    Brightness = 0, Contrast = 1, Hue = 2, Saturation = 3, Sharpness = 4,
    Gamma = 5, ColorEnable = 6, WhiteBalance = 7, BacklightCompensation = 8,
    Gain = 9, PowerLineFrequency = 13
}

public static class CameraEnumerator
{
    private static readonly string[] PreferredTokens =
    {
        "logi group", "logitech group", "ptz pro", "logi rally",
        "logitech rally", "conferencecam", "cc3000e", "meetup"
    };

    public static List<CameraInfo> GetCameras(bool includeAll)
    {
        var all = new List<(string name, string path, bool preferred)>();
        object? devEnumObj = null;
        IEnumMoniker? enumMoniker = null;
        try
        {
            Type? devEnumType = Type.GetTypeFromCLSID(DirectShowGuids.ClsidSystemDeviceEnum);
            if (devEnumType == null) return new List<CameraInfo>();
            devEnumObj = Activator.CreateInstance(devEnumType);
            if (devEnumObj is not ICreateDevEnum devEnum) return new List<CameraInfo>();

            Guid cat = DirectShowGuids.ClsidVideoInputDeviceCategory;
            if (devEnum.CreateClassEnumerator(ref cat, out enumMoniker, 0) != 0 || enumMoniker == null)
                return new List<CameraInfo>();

            IMoniker[] monikers = new IMoniker[1];
            while (enumMoniker.Next(1, monikers, IntPtr.Zero) == 0)
            {
                IMoniker moniker = monikers[0];
                try
                {
                    Guid bagId = DirectShowGuids.IidIPropertyBag;
                    moniker.BindToStorage(null!, null!, ref bagId, out object bagObj);
                    if (bagObj is IPropertyBag bag)
                    {
                        string name = ReadBagString(bag, "FriendlyName") ?? "Unknown camera";
                        string path = ReadBagString(bag, "DevicePath") ?? name;
                        bool preferred = PreferredTokens.Any(t => name.Contains(t, StringComparison.OrdinalIgnoreCase));
                        all.Add((name, path, preferred));
                        Marshal.ReleaseComObject(bag);
                    }
                }
                catch { }
                finally { Marshal.ReleaseComObject(moniker); }
            }
        }
        finally
        {
            if (enumMoniker != null) Marshal.ReleaseComObject(enumMoniker);
            if (devEnumObj != null) Marshal.ReleaseComObject(devEnumObj);
        }

        var sorted = all.OrderByDescending(c => c.preferred)
            .ThenBy(c => c.name, StringComparer.OrdinalIgnoreCase).ToList();
        if (!includeAll && sorted.Any(c => c.preferred))
            sorted = sorted.Where(c => c.preferred).ToList();

        var result = new List<CameraInfo>(sorted.Count);
        for (int i = 0; i < sorted.Count; i++)
            result.Add(new CameraInfo(i + 1, sorted[i].name, sorted[i].path, sorted[i].preferred));
        return result;
    }

    internal static object? BindFilterByPath(string devicePath)
    {
        object? devEnumObj = null;
        IEnumMoniker? enumMoniker = null;
        try
        {
            Type? devEnumType = Type.GetTypeFromCLSID(DirectShowGuids.ClsidSystemDeviceEnum);
            if (devEnumType == null) return null;
            devEnumObj = Activator.CreateInstance(devEnumType);
            if (devEnumObj is not ICreateDevEnum devEnum) return null;

            Guid cat = DirectShowGuids.ClsidVideoInputDeviceCategory;
            if (devEnum.CreateClassEnumerator(ref cat, out enumMoniker, 0) != 0 || enumMoniker == null)
                return null;

            IMoniker[] monikers = new IMoniker[1];
            while (enumMoniker.Next(1, monikers, IntPtr.Zero) == 0)
            {
                IMoniker moniker = monikers[0];
                try
                {
                    Guid bagId = DirectShowGuids.IidIPropertyBag;
                    moniker.BindToStorage(null!, null!, ref bagId, out object bagObj);
                    string? path = null;
                    if (bagObj is IPropertyBag bag)
                    {
                        string? name = ReadBagString(bag, "FriendlyName");
                        path = ReadBagString(bag, "DevicePath") ?? name;
                        Marshal.ReleaseComObject(bag);
                    }
                    if (string.Equals(path, devicePath, StringComparison.OrdinalIgnoreCase))
                    {
                        Guid filterId = DirectShowGuids.IidIBaseFilter;
                        moniker.BindToObject(null!, null!, ref filterId, out object filterObj);
                        return filterObj;
                    }
                }
                catch { }
                finally { Marshal.ReleaseComObject(moniker); }
            }
        }
        finally
        {
            if (enumMoniker != null) Marshal.ReleaseComObject(enumMoniker);
            if (devEnumObj != null) Marshal.ReleaseComObject(devEnumObj);
        }
        return null;
    }

    private static string? ReadBagString(IPropertyBag bag, string propName)
    {
        int hr = bag.Read(propName, out object? val, IntPtr.Zero);
        return hr == 0 ? val as string : null;
    }
}

public sealed class CameraSession : IDisposable
{
    private const int FlagAuto = 0x0001;
    private const int FlagManual = 0x0002;
    private const int FlagRelative = 0x0010;
    private const int PropPanRelative = 10;
    private const int PropTiltRelative = 11;

    private const uint KsPropertyTypeGet = 0x00000001;
    private const uint KsPropertyTypeSet = 0x00000002;
    private const uint KsPropertyTypeTopology = 0x10000000;

    private static readonly Guid LogitechPeripheralXuGuid = new("FFE52D21-8030-4E2C-82D9-F587D00540BD");
    private static readonly Guid KsNodeTypeDevSpecific = new("941C7AC0-C559-11D0-8A2B-00A0C9255AC1");

    private object? _filterObj;
    private IAMCameraControl? _camCtrl;
    private IAMVideoProcAmp? _procAmp;
    private IKsControl? _xuControl;
    private uint _xuNodeId;

    private readonly object _usbLock = new();
    private readonly SemaphoreSlim _xuStepLock = new(1, 1);
    private DateTime _lastXuStepUtc = DateTime.MinValue;
    private readonly Dictionary<CamProp, ControlRange> _camRangeCache = new();
    private readonly Dictionary<ProcAmpProp, ControlRange> _procRangeCache = new();

    private enum MotorMode { None, IamRelativeManual, IamRelativeFlag }
    private MotorMode _motorMode = MotorMode.None;

    public CameraInfo Info { get; }
    public bool SupportsLogitechXu => _xuControl != null;
    public bool SupportsAbsolutePanTilt { get; }
    public bool SupportsRelativePanTilt => _motorMode != MotorMode.None;

    public CameraSession(CameraInfo info)
    {
        Info = info;
        _filterObj = CameraEnumerator.BindFilterByPath(info.DevicePath);
        if (_filterObj == null)
            throw new InvalidOperationException($"Could not open camera: {info.FriendlyName}");

        _camCtrl = _filterObj as IAMCameraControl;
        _procAmp = _filterObj as IAMVideoProcAmp;

        FindLogitechXuNode();
        SupportsAbsolutePanTilt = GetAbsolutePanTilt(out _, out _);
        _motorMode = DetectMotorMode();
    }

    private void FindLogitechXuNode()
    {
        if (_filterObj is not IKsTopologyInfo topo) return;
        if (topo.get_NumNodes(out uint numNodes) != 0) return;

        for (uint nodeId = 0; nodeId < numNodes; nodeId++)
        {
            if (topo.get_NodeType(nodeId, out Guid nodeType) != 0) continue;
            if (nodeType != KsNodeTypeDevSpecific) continue;

            Guid ksCtrlIid = typeof(IKsControl).GUID;
            if (topo.CreateNodeInstance(nodeId, ref ksCtrlIid, out object nodeObj) != 0 || nodeObj is not IKsControl ks)
                continue;

            byte[] probe = new byte[4];
            if (CallProperty(ks, LogitechPeripheralXuGuid, nodeId, 0x01, KsPropertyTypeGet | KsPropertyTypeTopology, probe, out _) == 0)
            {
                _xuControl = ks;
                _xuNodeId = nodeId;
                return;
            }
            Marshal.ReleaseComObject(ks);
        }
    }

    private MotorMode DetectMotorMode()
    {
        if (_camCtrl != null)
        {
            if (_camCtrl.Set(PropPanRelative, 0, FlagManual) == 0 &&
                _camCtrl.Set(PropTiltRelative, 0, FlagManual) == 0)
                return MotorMode.IamRelativeManual;

            if (_camCtrl.Set(PropPanRelative, 0, FlagRelative) == 0 &&
                _camCtrl.Set(PropTiltRelative, 0, FlagRelative) == 0)
                return MotorMode.IamRelativeFlag;
        }
        return MotorMode.None;
    }

    public bool SetRelativeMotor(int panDir, int tiltDir)
    {
        if (_motorMode == MotorMode.None || _camCtrl == null) return false;
        int flags = _motorMode == MotorMode.IamRelativeManual ? FlagManual : FlagRelative;
        lock (_usbLock)
        {
            bool ok = true;
            if (panDir != 0) ok &= _camCtrl.Set(PropPanRelative, Math.Clamp(panDir, -1, 1), flags) == 0;
            if (tiltDir != 0) ok &= _camCtrl.Set(PropTiltRelative, Math.Clamp(tiltDir, -1, 1), flags) == 0;
            return ok;
        }
    }

    public bool StopRelativeMotor(bool stopPan, bool stopTilt)
    {
        if (_motorMode == MotorMode.None || _camCtrl == null) return false;
        int flags = _motorMode == MotorMode.IamRelativeManual ? FlagManual : FlagRelative;
        lock (_usbLock)
        {
            bool ok = true;
            if (stopPan) ok &= _camCtrl.Set(PropPanRelative, 0, flags) == 0;
            if (stopTilt) ok &= _camCtrl.Set(PropTiltRelative, 0, flags) == 0;
            return ok;
        }
    }

    public bool GetAbsolutePanTilt(out int panArcSec, out int tiltArcSec)
    {
        panArcSec = 0;
        tiltArcSec = 0;
        if (_xuControl == null) return false;
        lock (_usbLock)
        {
            byte[] data = new byte[8];
            int hr = CallProperty(_xuControl, LogitechPeripheralXuGuid, _xuNodeId, 0x0C,
                KsPropertyTypeGet | KsPropertyTypeTopology, data, out uint ret);
            if (hr != 0 || ret < 8) return false;
            panArcSec = BitConverter.ToInt32(data, 0);
            tiltArcSec = BitConverter.ToInt32(data, 4);
            return true;
        }
    }

    public bool SetAbsolutePanTilt(int panArcSec, int tiltArcSec)
    {
        if (_xuControl == null) return false;
        lock (_usbLock)
        {
            byte[] data = new byte[8];
            BitConverter.TryWriteBytes(data.AsSpan(0, 4), panArcSec);
            BitConverter.TryWriteBytes(data.AsSpan(4, 4), tiltArcSec);
            return CallProperty(_xuControl, LogitechPeripheralXuGuid, _xuNodeId, 0x0C,
                KsPropertyTypeSet | KsPropertyTypeTopology, data, out _) == 0;
        }
    }

    private static int CallProperty(IKsControl ks, Guid setGuid, uint nodeId, uint selector, uint flags, byte[] data, out uint bytesReturned)
    {
        var ksp = new KspNode { Set = setGuid, Id = selector, Flags = flags, NodeId = nodeId, Reserved = 0 };
        IntPtr propPtr = Marshal.AllocHGlobal(Marshal.SizeOf<KspNode>());
        IntPtr dataPtr = Marshal.AllocHGlobal(data.Length);
        try
        {
            Marshal.StructureToPtr(ksp, propPtr, false);
            Marshal.Copy(data, 0, dataPtr, data.Length);
            int hr = ks.KsProperty(propPtr, (uint)Marshal.SizeOf<KspNode>(), dataPtr, (uint)data.Length, out bytesReturned);
            if (hr == 0 && (flags & KsPropertyTypeGet) != 0)
                Marshal.Copy(dataPtr, data, 0, data.Length);
            return hr;
        }
        finally
        {
            Marshal.FreeHGlobal(dataPtr);
            Marshal.FreeHGlobal(propPtr);
        }
    }

    private bool SetXuByte(uint selector, byte value)
    {
        if (_xuControl == null) return false;
        lock (_usbLock)
        {
            byte[] buf = new[] { value };
            return CallProperty(_xuControl, LogitechPeripheralXuGuid, _xuNodeId, selector,
                KsPropertyTypeSet | KsPropertyTypeTopology, buf, out _) == 0;
        }
    }

    public bool GoHome() => SetXuByte(0x02, 0x03);
    public bool SaveHardwarePreset(int slot1To8) => slot1To8 is >= 1 and <= 8 && SetXuByte(0x02, (byte)(0x03 + slot1To8));
    public bool RecallHardwarePreset(int slot1To8) => slot1To8 is >= 1 and <= 8 && SetXuByte(0x02, (byte)(0x0B + slot1To8));

    public async Task<bool> MoveRelativeStepAsync(int panDelta, int tiltDelta, CancellationToken ct = default)
    {
        if (_xuControl == null) return false;
        short pan = (short)Math.Clamp(panDelta, -4480, 4480);
        short tilt = (short)Math.Clamp(tiltDelta, -1920, 1920);
        if (pan == 0 && tilt == 0) return true;

        await _xuStepLock.WaitAsync(ct);
        try
        {
            var elapsed = DateTime.UtcNow - _lastXuStepUtc;
            var minCadence = TimeSpan.FromMilliseconds(700);
            if (elapsed < minCadence) await Task.Delay(minCadence - elapsed, ct);

            lock (_usbLock)
            {
                byte[] payload = new byte[4];
                BitConverter.TryWriteBytes(payload.AsSpan(0, 2), pan);
                BitConverter.TryWriteBytes(payload.AsSpan(2, 2), tilt);
                int hr = CallProperty(_xuControl, LogitechPeripheralXuGuid, _xuNodeId, 0x01,
                    KsPropertyTypeSet | KsPropertyTypeTopology, payload, out _);
                _lastXuStepUtc = DateTime.UtcNow;
                return hr == 0;
            }
        }
        finally { _xuStepLock.Release(); }
    }

    public ControlRange GetCameraControlRange(CamProp prop)
    {
        if (_camCtrl == null) return new ControlRange(false, 0, 0, 1, 0, false, false);
        lock (_usbLock)
        {
            if (_camRangeCache.TryGetValue(prop, out var cached)) return cached;
            int hr = _camCtrl.GetRange((int)prop, out int min, out int max, out int step, out int def, out int caps);
            var range = hr == 0
                ? new ControlRange(true, min, max, Math.Max(1, step), def, (caps & FlagAuto) != 0, (caps & FlagManual) != 0)
                : new ControlRange(false, 0, 0, 1, 0, false, false);
            _camRangeCache[prop] = range;
            return range;
        }
    }

    public ControlValue? GetCameraControl(CamProp prop)
    {
        if (_camCtrl == null) return null;
        lock (_usbLock)
        {
            return _camCtrl.Get((int)prop, out int val, out int flags) == 0
                ? new ControlValue(val, (flags & FlagAuto) != 0) : null;
        }
    }

    public bool SetCameraControl(CamProp prop, int value, bool auto)
    {
        if (_camCtrl == null) return false;
        var range = GetCameraControlRange(prop);
        if (!range.Supported) return false;
        int clamped = Math.Clamp(value, range.Min, range.Max);
        int flags = auto && range.SupportsAuto ? FlagAuto : FlagManual;
        lock (_usbLock)
        {
            return _camCtrl.Set((int)prop, clamped, flags) == 0;
        }
    }

    public ControlRange GetProcAmpRange(ProcAmpProp prop)
    {
        if (_procAmp == null) return new ControlRange(false, 0, 0, 1, 0, false, false);
        lock (_usbLock)
        {
            if (_procRangeCache.TryGetValue(prop, out var cached)) return cached;
            int hr = _procAmp.GetRange((int)prop, out int min, out int max, out int step, out int def, out int caps);
            var range = hr == 0
                ? new ControlRange(true, min, max, Math.Max(1, step), def, (caps & FlagAuto) != 0, (caps & FlagManual) != 0)
                : new ControlRange(false, 0, 0, 1, 0, false, false);
            _procRangeCache[prop] = range;
            return range;
        }
    }

    public ControlValue? GetProcAmp(ProcAmpProp prop)
    {
        if (_procAmp == null) return null;
        lock (_usbLock)
        {
            return _procAmp.Get((int)prop, out int val, out int flags) == 0
                ? new ControlValue(val, (flags & FlagAuto) != 0) : null;
        }
    }

    public bool SetProcAmp(ProcAmpProp prop, int value, bool auto)
    {
        if (_procAmp == null) return false;
        var range = GetProcAmpRange(prop);
        if (!range.Supported) return false;
        int clamped = Math.Clamp(value, range.Min, range.Max);
        int flags = auto && range.SupportsAuto ? FlagAuto : FlagManual;
        lock (_usbLock)
        {
            return _procAmp.Set((int)prop, clamped, flags) == 0;
        }
    }

    public void Dispose()
    {
        if (_xuControl != null) { Marshal.ReleaseComObject(_xuControl); _xuControl = null; }
        if (_filterObj != null) { Marshal.ReleaseComObject(_filterObj); _filterObj = null; }
        _camCtrl = null;
        _procAmp = null;
        _xuStepLock.Dispose();
    }
}

internal static class DirectShowGuids
{
    public static readonly Guid ClsidSystemDeviceEnum = new("62BE5D10-60EB-11D0-BD3B-00A0C911CE86");
    public static readonly Guid ClsidVideoInputDeviceCategory = new("860BB310-5D01-11D0-BD3B-00A0C911CE86");
    public static readonly Guid IidIBaseFilter = new("56A86895-0AD4-11CE-B03A-0020AF0BA770");
    public static readonly Guid IidIPropertyBag = new("55272A00-42CB-11CE-8135-00AA004BB851");
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct KspNode { public Guid Set; public uint Id; public uint Flags; public uint NodeId; public uint Reserved; }

[ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ICreateDevEnum
{
    [PreserveSig] int CreateClassEnumerator(ref Guid pType, out IEnumMoniker? ppEnumMoniker, int dwFlags);
}

[ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyBag
{
    [PreserveSig] int Read([MarshalAs(UnmanagedType.LPWStr)] string pszPropName, [MarshalAs(UnmanagedType.Struct)] out object pVar, IntPtr pErrorLog);
    [PreserveSig] int Write([MarshalAs(UnmanagedType.LPWStr)] string pszPropName, [MarshalAs(UnmanagedType.Struct)] ref object pVar);
}

[ComImport, Guid("C6E13370-30AC-11D0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAMCameraControl
{
    [PreserveSig] int GetRange(int Property, out int pMin, out int pMax, out int pSteppingDelta, out int pDefault, out int pCapsFlags);
    [PreserveSig] int Set(int Property, int lValue, int Flags);
    [PreserveSig] int Get(int Property, out int lValue, out int Flags);
}

[ComImport, Guid("C6E13360-30AC-11D0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAMVideoProcAmp
{
    [PreserveSig] int GetRange(int Property, out int pMin, out int pMax, out int pSteppingDelta, out int pDefault, out int pCapsFlags);
    [PreserveSig] int Set(int Property, int lValue, int Flags);
    [PreserveSig] int Get(int Property, out int lValue, out int Flags);
}

[ComImport, Guid("720D4AC0-7533-11D0-A5D6-28DB04C10000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IKsTopologyInfo
{
    [PreserveSig] int get_NumCategories(out uint pdwNumCategories);
    [PreserveSig] int get_Category(uint dwIndex, out Guid pCategory);
    [PreserveSig] int get_NumConnections(out uint pdwNumConnections);
    [PreserveSig] int get_ConnectionInfo(uint dwIndex, IntPtr pConnectionInfo);
    [PreserveSig] int get_NodeName(uint dwNodeId, IntPtr pwchNodeName, uint dwBufSize, out uint pdwNameLen);
    [PreserveSig] int get_NumNodes(out uint pdwNumNodes);
    [PreserveSig] int get_NodeType(uint dwNodeId, out Guid pNodeType);
    [PreserveSig] int CreateNodeInstance(uint dwNodeId, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object ppvObject);
}

[ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IKsControl
{
    [PreserveSig] int KsProperty(IntPtr Property, uint PropertyLength, IntPtr PropertyData, uint DataLength, out uint BytesReturned);
    [PreserveSig] int KsMethod(IntPtr Method, uint MethodLength, IntPtr MethodData, uint DataLength, out uint BytesReturned);
    [PreserveSig] int KsEvent(IntPtr Event, uint EventLength, IntPtr EventData, uint DataLength, out uint BytesReturned);
}
