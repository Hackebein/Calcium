using System.Numerics;

public class PoseHandler
{
    readonly Matrix4x4 _targetRemovalOffset = Matrix4x4.CreateTranslation(0, 9002, 0); // way up high to hide it

    public void HandleIncomingPose(uint deviceIndex, ref DriverPose_t pose)
    {
        var state = State.Current;
        if (!state.Devices.TryGetValue(deviceIndex, out var selfDevice))
        {
            if (pose.deviceIsConnected == 0) return;
            state.InsertDevice(deviceIndex);
            if (!state.Devices.TryGetValue(deviceIndex, out selfDevice)) return;
        }

        if (selfDevice.IsKnownHandTracking) return;
        if (pose.deviceIsConnected == 0)
        {
            state.RemoveDevice(deviceIndex);
            return;
        }
        var space = selfDevice.TrackingSpace;
        if (string.IsNullOrEmpty(space)) return;

        var poseMatrix = Utilities.GetPoseMatrix(pose);
        var target = state.Target;
        var isActiveTracker = target != null && selfDevice.SerialNumber == target.Serial && selfDevice.IsTracker;
        if (isActiveTracker) target.TrackingSpace = space;
        var applyCorrection = target?.Mount != null && target.TrackingSpace == space;

        if (selfDevice.DeviceClass == OpenVr.DeviceClassTrackingReference)
        {
            // basestations should still be shifted, but aren't needed for calibration
            selfDevice.LastPose.Set(poseMatrix);
            if (applyCorrection)
                Utilities.ApplyWorldTransform(ref pose, target.Correction.Value);
            return;
        }

        lock (selfDevice.PoseGate)
        {
            var isValid = pose.poseIsValid != 0;
            var isInterp = pose.result != OpenVr.TrackingResultRunningOk;
            var outlierState = selfDevice.Outliers.IsOutlier(poseMatrix, ref pose, state.SpeedFactor);

            if (isValid && !isInterp && outlierState == Outliers.State.Valid)
            {
                selfDevice.LastPose.Set(poseMatrix);

                // handle running correction and calibration
                if (isActiveTracker)
                    HandleValidActiveTrackerPose(state, target, poseMatrix);
            }
            else if (deviceIndex == 0 /* HMD */)
            {
                // ignore outlier/error pose, reset LastPose to indicate for calibration to skip a step
                selfDevice.LastPose.Set(Matrix4x4.Identity);
            }
            else
            {
                // Hold the last known pose during tracking loss.
                if (outlierState == Outliers.State.LostTracking)
                {
                    var lastPose = selfDevice.LastPose.Value;
                    Utilities.SetPoseMatrix(ref pose, lastPose);
                    pose.poseIsValid = 1;
                }
                else
                {
                    selfDevice.LastPose.Set(poseMatrix);
                }
            }

            if (deviceIndex != 0 && applyCorrection)
            {
                // apply the latest correction data to the pose
                Utilities.ApplyWorldTransform(ref pose, target.Correction.Value);

                // hide active target tracker
                if (isActiveTracker)
                    Utilities.ApplyWorldTransform(ref pose, _targetRemovalOffset);
            }
        }

        // always set last update time for the filter, even if the pose was invalid or rejected
        if (isActiveTracker)
            target.Filter.UpdateTime();
    }

    // Called with the selected tracker locked.
    static void HandleValidActiveTrackerPose(State state, Tracker target, Matrix4x4 poseMatrix)
    {
        if (target.Mount == null && target.Calibration == null) return;
        // check if we and the HMD have a valid, recent pose
        if (!Matrix4x4.Invert(poseMatrix, out var activeInverse) ||
            !state.Devices.TryGetValue(0, out var hmdDevice))
        {
            return;
        }

        var hmdPose = hmdDevice.LastPose.Value;
        if (hmdPose.IsIdentity) return;

        if (target.Calibration is { } calibration)
        {
            var solved = calibration.Update(activeInverse, hmdPose, out var offset, out var gravityAligned);
            if (calibration.CollectedSampleCount >= Calibration.MaxSamples)
                state.FinishCalibration(target, solved ? offset : Matrix4x4.Identity, gravityAligned);
            return;
        }

        // Tracker space -> tracker mount -> HMD pivot -> headset space.
        var correction = activeInverse * target.Mount.Offset * hmdPose;
        var filtered = target.Filter.ApplyFilter(target.Correction.Value, correction, hmdPose.Translation,
            target.Mount.GravityAligned, false, state.SpeedFactor);
        target.Correction.Set(filtered);
    }
}
