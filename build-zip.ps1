$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
dotnet publish "$root\calcium-driver\calcium-driver.csproj" -c Release -r win-x64
if ($LASTEXITCODE) { throw 'Driver publish failed.' }

$driver = 'calcium-driver\bin\Release\net11.0\win-x64\publish\driver_01calcium.dll'
$files = [ordered]@{
    'Install.cmd'                             = 'packaging\Install.cmd'
    'Uninstall.cmd'                           = 'packaging\Uninstall.cmd'
    '01calcium/bin/win64/driver_01calcium.dll' = $driver
    '01calcium/driver.vrdrivermanifest'         = 'driver.vrdrivermanifest'
    '01calcium/settings/default.vrsettings'     = 'default.vrsettings'
    'Licenses/Calcium.md'                     = 'LICENSE.md'
    'Licenses/SharpDisasm.txt'                = 'packaging\SharpDisasm.txt'
    'Licenses/MinHook.NET.txt'                = 'vendor\minhook.net\LICENSE'
    'Licenses/win32-simple-gui.md'            = 'vendor\win32-simple-gui\LICENSE.md'
}

# Explicit entries keep debug symbols and leftovers from older builds out of releases.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$null = New-Item -ItemType Directory -Force -Path "$root\dist"
$path = "$root\dist\calcium-win-x64.zip"
$stream = [IO.File]::Create("$path.tmp")
try {
    $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
    foreach ($file in $files.GetEnumerator()) {
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, "$root\$($file.Value)", $file.Key)
    }
} finally {
    if ($archive) { $archive.Dispose() }
    $stream.Dispose()
}
Move-Item -LiteralPath "$path.tmp" -Destination $path -Force
Get-FileHash -LiteralPath $path -Algorithm SHA256
