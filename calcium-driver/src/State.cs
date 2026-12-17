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
    public volatile Tracker Target;
    public volatile int Speed = 100;
    public float SpeedFactor => Speed / 100f;
    public volatile bool CalibrateScale;
    public event Action OnCalibrationComplete;

    // Only a completed solve can replace the last known good mount on disk.
    readonly Lock _settingsGate = new();
    Mount _saved;

    Tracker ForSerial(string serial) => string.IsNullOrEmpty(serial) ? null
        : new Tracker(serial, _saved?.Serial == serial ? _saved : null);

    Device ConnectedTracker(string serial)
    {
        foreach (var (_, device) in Devices)
            if (device.IsTracker && device.SerialNumber == serial) return device;
        return null;
    }

    public bool Available(string serial) => !string.IsNullOrEmpty(ConnectedTracker(serial)?.TrackingSpace);

    public void Select(string serial)
    {
        lock (_settingsGate)
        {
            if (serial != null && ConnectedTracker(serial) == null) return;
            if (Target?.Serial == serial) return;
            Target = ForSerial(serial);
            WriteToDisk();
        }
    }

    public void StartCalibration()
    {
        lock (_settingsGate)
        {
            var current = Target;
            if (current == null || current.Calibration != null || !Available(current.Serial)) return;
            Target = new Tracker(current.Serial, calibration: new Calibration());
            Utilities.Log("Calibration started.");
        }
    }

    internal void FinishCalibration(Tracker session, Matrix4x4 offset, bool gravityAligned)
    {
        lock (_settingsGate)
        {
            if (Target != session) return;
            if (offset.IsIdentity || !Matrix4x4.Decompose(offset, out var scale, out var rotation, out var translation)
                || !float.IsFinite(scale.LengthSquared() + rotation.LengthSquared() + translation.LengthSquared()))
            {
                Target = ForSerial(session.Serial);
                Utilities.Log("Invalid calibration. Keeping the last successful mount.");
                return;
            }

            _saved = new Mount(session.Serial, offset, gravityAligned);
            Target = ForSerial(session.Serial);
            Utilities.Log($"Calibration complete. Scale: {scale}, rotation: {Utilities.EulerAngles(rotation)}, translation: {translation}");
            WriteToDisk();
            OnCalibrationComplete?.Invoke();
        }
    }

    public void Stop()
    {
        lock (_settingsGate) Target = null; // Only the running session stops on Quit.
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
        lock (_settingsGate)
        {
            // Never combine samples from before and after a disconnect.
            if (Target?.Calibration != null && Target.Serial == device.SerialNumber)
                Target = ForSerial(device.SerialNumber);
        }
        Utilities.Log("Device disconnected: " + id);
    }

    public void WriteToDisk()
    {
        lock (_settingsGate)
        {
            var path = Path.Combine(Utilities.GetDataPath(), "settings.ini");
            var temporary = path + ".tmp";
            try
            {
                File.WriteAllLines(temporary, [
                    $"TargetSerialNumber = {Target?.Serial}",
                    $"CalibratedSerialNumber = {_saved?.Serial}",
                    $"ActiveOffset = {Utilities.SerializeMatrix(_saved?.Offset ?? Matrix4x4.Identity)}",
                    $"GravityAligned = {_saved?.GravityAligned ?? false}",
                    $"Speed = {Speed}",
                    $"CalibrateScale = {CalibrateScale}"
                ]);
                File.Move(temporary, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Utilities.Log($"Could not save settings: {ex.Message}");
            }
        }
    }

    public void ReadFromDisk()
    {
        var path = Path.Combine(Utilities.GetDataPath(), "settings.ini");
        if (!File.Exists(path)) return;
        try
        {
            string selected = null, calibrated = null;
            var offset = Matrix4x4.Identity;
            bool gravity = false;
            foreach (var line in File.ReadLines(path))
            {
                var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
                if (parts.Length != 2) continue;
                var value = parts[1];
                switch (parts[0])
                {
                    case "TargetSerialNumber": selected = value; break;
                    case "CalibratedSerialNumber": calibrated = value; break;
                    case "ActiveOffset": offset = Utilities.DeserializeMatrix(value) ?? Matrix4x4.Identity; break;
                    case "GravityAligned": bool.TryParse(value, out gravity); break;
                    case "Speed" when int.TryParse(value, out var speed): Speed = Math.Clamp(speed, 1, 200); break;
                    case "CalibrateScale": CalibrateScale = bool.TryParse(value, out var enabled) && enabled; break;
                }
            }

            // Existing settings stored the mount against TargetSerialNumber.
            calibrated ??= selected;
            _saved = !offset.IsIdentity && !string.IsNullOrEmpty(calibrated) ? new Mount(calibrated, offset, gravity) : null;
            Target = ForSerial(selected);
            Utilities.Log($"Settings loaded. Speed {Speed}%, calibrated mount selected: {Target?.Mount != null}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Utilities.Log($"Could not read settings: {ex.Message}");
        }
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
