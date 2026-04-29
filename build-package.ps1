# build-package.ps1
# Builds the Operator Panel Extended .TapPackage and repairs the DLL that
# tap package create corrupts via Mono.Cecil assembly-version patching.

$wt      = $PSScriptRoot
$tapRoot = "C:\Program Files\OpenTAP"
$tap     = "$tapRoot\tap.exe"
$cleanDll  = "$wt\bin\Debug\Keysight.OperatorPanel.Extended.dll"
$project   = "$wt\OpenTap.OperatorPanel\OpenTap.OperatorPanel.csproj"
$pkgXml    = "$wt\package.xml"
$output    = "$wt\Operator Panel Extended.TapPackage"

$dllZipPath = "Packages/Operator Panel Extended/Keysight.OperatorPanel.Extended.dll"
$xmlZipPath = "Packages/Operator Panel Extended/package.xml"

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

# --- 1. Build ---
Write-Host "`n=== Building ===" -ForegroundColor Cyan
dotnet build $project -c Debug -t:Rebuild
if ($LASTEXITCODE -ne 0) { Write-Error "Build failed."; exit 1 }

# --- 2. Create package ---
Write-Host "`n=== Creating TapPackage ===" -ForegroundColor Cyan
Push-Location $tapRoot
& $tap package create $pkgXml --project-directory $wt -o $output
Pop-Location
if ($LASTEXITCODE -ne 0) { Write-Error "tap package create failed."; exit 1 }

# --- 3. Compute SHA1 of the clean (pre-patch) DLL ---
$sha1     = [System.Security.Cryptography.SHA1]::Create()
$dllBytes = [System.IO.File]::ReadAllBytes($cleanDll)
$newHash  = ($sha1.ComputeHash($dllBytes) | ForEach-Object { $_.ToString("X2") }) -join ""
Write-Host "`n=== Repairing TapPackage ===" -ForegroundColor Cyan
Write-Host "  Clean DLL SHA1: $newHash"

# --- 4. Open ZIP for update ---
$zip = [System.IO.Compression.ZipFile]::Open($output, [System.IO.Compression.ZipArchiveMode]::Update)

# --- 5. Update the embedded package.xml: replace the DLL hash ---
$xmlEntry = $zip.Entries | Where-Object { $_.FullName -eq $xmlZipPath }
$sr       = New-Object System.IO.StreamReader($xmlEntry.Open())
$xmlText  = $sr.ReadToEnd(); $sr.Close()

$oldHash = [regex]::Match($xmlText, '(?s)(?<=Keysight\.OperatorPanel\.Extended\.dll[^<]*>).*?<Hash>([A-F0-9]{40})</Hash>').Groups[1].Value
Write-Host "  Patched DLL SHA1 (removing): $oldHash"
$newXmlText = $xmlText.Replace("<Hash>$oldHash</Hash>", "<Hash>$newHash</Hash>")

$xmlEntry.Delete()
$newXmlEntry = $zip.CreateEntry($xmlZipPath)
$sw = New-Object System.IO.StreamWriter($newXmlEntry.Open())
$sw.Write($newXmlText); $sw.Close()

# --- 6. Replace the corrupted DLL with the clean original ---
$dllEntry = $zip.Entries | Where-Object { $_.FullName -eq $dllZipPath }
$dllEntry.Delete()
$newDllEntry  = $zip.CreateEntry($dllZipPath)
$dllOutStream = $newDllEntry.Open()
$ms = New-Object System.IO.MemoryStream(,$dllBytes)
$ms.CopyTo($dllOutStream)
$dllOutStream.Close(); $ms.Close()

$zip.Dispose()
Write-Host "  Replacement complete." -ForegroundColor Green
Write-Host "`nPackage ready: $output" -ForegroundColor Green
