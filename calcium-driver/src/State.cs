using System.Collections.Concurrent;
using System.Numerics;

public sealed record Mount(string Serial, Matrix4x4 Offset, bool GravityAligned);

// A tracker change replaces the entire live session. An in-flight pose can never
// publish its filter, partial calibration or correction into a different session.
public sealed class Tracker(string serial, Mount mount = null, Calibration calibration = null)
{
    public readonly string Serial = serial;
    public readonly Mount Mount = mount;
    public readonly Calibration Calibration = calibration;
    public readonly CorrectionFilter Filter = new();
    public readonly PooledAtomicStrongBox<Matrix4x4> Correction = new(32, Matrix4x4.Identity);
    public volatile string TrackingSpace;
}

public class State
{
    public static State Current { get; } = new();
    public readonly PoseHandler PoseHandler = new();
    public readonly ConcurrentDictionary<uint, Device> Devices = new();
    readonly Lock _gate = new();
    readonly Settings _settings = new();
    volatile Tracker _target;

    public Tracker Target => _target;
    public int Speed => _settings.Speed;
    public float SpeedFactor => Speed / 100f;
    public bool CalibrateScale => _settings.CalibrateScale;
    public event Action OnCalibrationComplete;

    // Always start a fresh session. Only the matching tracker can use the saved mount.
    void ResetTracker(string serial)
    {
        var mount = _settings.SavedMount;
        _target = string.IsNullOrEmpty(serial) ? null
            : new Tracker(serial, mount?.Serial == serial ? mount : null);
    }

    public void ReadFromDisk()
    {
        using var guard = _gate.EnterScope();
        if (!_settings.TryLoad(out var selected)) return;
        ResetTracker(selected);
        Utilities.Log($"Settings loaded. Speed {Speed}%, calibrated mount selected: {Target?.Mount != null}.");
    }

    public void SetSpeed(int percent)
    {
        using var guard = _gate.EnterScope();
        _settings.Speed = percent;
        _settings.Save(Target?.Serial);
    }

    Device ConnectedTracker(string serial)
    {
        foreach (var (_, device) in Devices)
            if (device.IsTracker && device.SerialNumber == serial) return device;
        return null;
    }

    public (Tracker Target, bool Available, bool CanCalibrate) GetTrackerStatus()
    {
        var target = Target;
        bool available = target != null && !string.IsNullOrEmpty(ConnectedTracker(target.Serial)?.TrackingSpace);
        return (target, available, available && target.Calibration == null);
    }

    public void Select(string serial)
    {
        using var guard = _gate.EnterScope();
        if (serial != null && ConnectedTracker(serial) == null) return;
        if (Target?.Serial == serial) return;
        ResetTracker(serial);
        _settings.Save(serial);
    }

    public void StartCalibration()
    {
        using var guard = _gate.EnterScope();
        var (current, _, canCalibrate) = GetTrackerStatus();
        if (!canCalibrate) return;
        _target = new Tracker(current.Serial, calibration: new Calibration());
        Utilities.Log("Calibration started.");
    }

    internal void FinishCalibration(Tracker session, Matrix4x4 offset, bool gravityAligned)
    {
        using var guard = _gate.EnterScope();
        if (Target != session) return;
        if (offset.IsIdentity || !Matrix4x4.Decompose(offset, out var scale, out var rotation, out var translation)
            || !float.IsFinite(scale.LengthSquared() + rotation.LengthSquared() + translation.LengthSquared()))
        {
            ResetTracker(session.Serial);
            Utilities.Log("Invalid calibration. Keeping the last successful mount.");
            return;
        }

        _settings.SavedMount = new Mount(session.Serial, offset, gravityAligned);
        ResetTracker(session.Serial);
        Utilities.Log($"Calibration complete. Scale: {scale}, rotation: {Utilities.EulerAngles(rotation)}, translation: {translation}");
        _settings.Save(session.Serial);
        OnCalibrationComplete?.Invoke();
    }

    public void Stop()
    {
        lock (_gate) _target = null; // Only the running session stops on Quit.
    }

    public void InsertDevice(uint id)
    {
        var ct = DeviceProperties.GetContainer(id);
        var trackingSpace = DeviceProperties.GetString(ct, id, OpenVr.PropTrackingSystemName);
        var serialNumber = DeviceProperties.GetString(ct, id, OpenVr.PropSerialNumber);
        var deviceClass = DeviceProperties.GetInt(ct, id, OpenVr.PropDeviceClass);
        if (Devices.TryAdd(id, new Device(id, trackingSpace, serialNumber, deviceClass)))
            Utilities.Log($"Added device: ID={id}, TrackingSpace={trackingSpace}, SerialNumber={serialNumber}, DeviceClass={deviceClass}");
    }

    public void RemoveDevice(uint id)
    {
        if (!Devices.TryRemove(id, out var device)) return;
        lock (_gate)
        {
            // Never combine samples from before and after a disconnect.
            if (Target?.Calibration != null && Target.Serial == device.SerialNumber)
                ResetTracker(device.SerialNumber);
        }
        Utilities.Log("Device disconnected: " + id);
    }
}

public class Device(uint id, string trackingSpace, string serialNumber, int deviceClass)
{
    public uint ID { get; } = id;
    public readonly Lock PoseGate = new();
    public readonly Outliers Outliers = new();
    public PooledAtomicStrongBox<Matrix4x4> LastPose { get; } = new(16, Matrix4x4.Identity);

    public readonly string TrackingSpace = trackingSpace;
    public readonly string SerialNumber = serialNumber;
    public readonly int DeviceClass = deviceClass;
    public bool IsKnownHandTracking => SerialNumber.StartsWith("VRLINKQ_Hand") || SerialNumber == "HANDL" || SerialNumber == "HANDR";
    public bool IsTracker => DeviceClass == OpenVr.DeviceClassGenericTracker && !string.IsNullOrEmpty(SerialNumber) && !IsKnownHandTracking;
}
