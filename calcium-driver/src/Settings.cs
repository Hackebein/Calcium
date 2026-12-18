using System.Numerics;

// Only preferences survive a restart. A calibration in progress is never saved.
sealed class Settings
{
    static string FilePath => Path.Combine(Utilities.GetDataPath(), "settings.ini");

    public Mount SavedMount;
    public volatile int Speed = 100;
    public volatile bool CalibrateScale;

    public void Save(string selected)
    {
        var path = FilePath;
        var temporary = path + ".tmp";
        try
        {
            File.WriteAllLines(temporary, [
                $"TargetSerialNumber = {selected}",
                $"CalibratedSerialNumber = {SavedMount?.Serial}",
                $"ActiveOffset = {Utilities.SerializeMatrix(SavedMount?.Offset ?? Matrix4x4.Identity)}",
                $"GravityAligned = {SavedMount?.GravityAligned ?? false}",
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

    public bool TryLoad(out string selected)
    {
        selected = null;
        var path = FilePath;
        if (!File.Exists(path)) return false;
        try
        {
            string calibrated = null;
            var offset = Matrix4x4.Identity;
            bool gravity = false;
            foreach (var line in File.ReadLines(path))
            {
                if (line.Split('=', 2, StringSplitOptions.TrimEntries) is not [var key, var value]) continue;
                switch (key)
                {
                    case "TargetSerialNumber": selected = value; break;
                    case "CalibratedSerialNumber": calibrated = value; break;
                    case "ActiveOffset": offset = Utilities.DeserializeMatrix(value) ?? Matrix4x4.Identity; break;
                    case "GravityAligned": bool.TryParse(value, out gravity); break;
                    case "Speed" when int.TryParse(value, out var speed): Speed = Math.Clamp(speed, 1, 200); break;
                    case "CalibrateScale": CalibrateScale = bool.TryParse(value, out var enabled) && enabled; break;
                }
            }

            // Older settings stored the mount against TargetSerialNumber.
            calibrated ??= selected;
            SavedMount = !offset.IsIdentity && !string.IsNullOrEmpty(calibrated) ? new Mount(calibrated, offset, gravity) : null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Utilities.Log($"Could not read settings: {ex.Message}");
            return false;
        }
    }
}
