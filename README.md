<div align="center">

<img src="img/logo.png" width="72" alt="CalciumTray">

# CalciumTray

**[Download CalciumTray for Windows x64](https://github.com/Hackebein/CalciumTray/releases/latest/download/calcium-win-x64.zip)** · [Release notes](https://github.com/Hackebein/CalciumTray/releases/latest)

</div>

CalciumTray keeps Lighthouse devices aligned with an inside-out tracked headset in SteamVR. It runs in the Windows tray. You need a Lighthouse tracker mounted firmly to your headset.

## Install or update

1. Quit SteamVR. Disable any other space calibrators in SteamVR’s startup apps and add-ons.
2. Extract the **entire ZIP** and double-click `Install.cmd`.
3. Start SteamVR. Click the CalciumTray icon in the Windows tray. Check the hidden icons if you don’t see it.

CalciumTray loads your existing Calcium settings and calibration automatically.

## Calibrate

<img align="right" src="img/tray.png" width="217" alt="CalciumTray menu showing a calibrated tracker and correction speed set to 100%">

1. Turn on the headset tracker. Open **Tracker** and select its serial number.
2. Click **Calibrate**. Slowly turn around, tilt your head, and move up and down, side to side, and forward and back.
3. Watch the percentage or dismiss the menu and listen for the completion sound. If progress stalls, slow down.

Calibrate again if the mount moves. Switching trackers keeps your last good calibration until a new one succeeds.

<br clear="right">

## Tray controls

Left-click or right-click the icon to open the same menu. The screenshot shows the `tray` branch. The v2-tray.2 download still uses the name Calcium and a speed slider.

- **Tracker** lists connected trackers. Choose **Disable Space Correction** to pause correction without losing the saved calibration.
- **Correction Speed** shows the current percentage. Choose a preset to apply and save it immediately. Start at 100%. Lower values smooth out adjustments. Higher values correct drift faster and may introduce overshoot.
- **Quit** stops correction until you restart SteamVR. Press **Esc** or click outside the menu to dismiss it and keep tracking.

## Troubleshooting

- **SteamVR not found** — Drag your SteamVR folder onto the script.
- **Waiting for tracker** — Check that the selected tracker is on and visible to the base stations. Controllers and hands are excluded from the list.
- **Missing tray icon** — Check that SteamVR has enabled the `01calcium` add-on. The driver log and `settings.ini` are in `%LOCALAPPDATA%\Calcium`.

To remove CalciumTray, quit SteamVR and double-click `Uninstall.cmd` in the extracted folder. Your settings and calibration stay on disk.

<details>
<summary>Build from source</summary>

Use Windows x64, the .NET 11 SDK, and Visual Studio’s Desktop development with C++ workload. Run `.\build-zip.ps1` in PowerShell from the `tray` branch.

The build produces `dist\calcium-win-x64.zip` and prints its SHA-256 checksum. Extract the archive and follow the installation steps above.

</details>

CalciumTray is Hackebein’s fork of [Calcium by PiMaker](https://github.com/PiMaker/Calcium). [MIT license](LICENSE.md).
