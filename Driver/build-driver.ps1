#requires -Version 5.1
param(
    [string]$Configuration = "Release",
    [string]$Platform = "x64",
    [switch]$SkipSign
)

$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Definition
$RootDir = Split-Path -Parent $ScriptDir
$DriverDir = $ScriptDir
$OutDriversDir = Join-Path $RootDir "Out\drivers"
$VcxProj = Join-Path $DriverDir "HWIDTempEngine.vcxproj"
$Inf = Join-Path $DriverDir "HWIDTempEngine.inf"
$CertSubject = "CN=HWIDTempEngineLocalCert"

Write-Host "=== FullHWIDTempEngine Driver Build Script ===" -ForegroundColor Cyan
Write-Host "DriverDir : $DriverDir"
Write-Host "OutDrivers: $OutDriversDir"

# Resolve x64 MSBuild explicitly, falling back to Bin\MSBuild.exe only if amd64\MSBuild.exe is absent
$PreferredMsBuildAmd64 = "C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\amd64\MSBuild.exe"
$PreferredMsBuildX86 = "C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
$VsWhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"

$MsBuildPath = $null
if (Test-Path $PreferredMsBuildAmd64) {
    $MsBuildPath = $PreferredMsBuildAmd64
}
elseif (Test-Path $VsWhere) {
    $FoundAmd64 = & $VsWhere -products * -latest -requires Microsoft.Component.MSBuild -find MSBuild\**\Bin\amd64\MSBuild.exe 2>$null | Select-Object -First 1
    if ($FoundAmd64 -and (Test-Path $FoundAmd64)) {
        $MsBuildPath = $FoundAmd64
    }
}

if (-not $MsBuildPath) {
    if (Test-Path $PreferredMsBuildX86) {
        $MsBuildPath = $PreferredMsBuildX86
    }
    elseif (Test-Path $VsWhere) {
        $FoundX86 = & $VsWhere -products * -latest -requires Microsoft.Component.MSBuild -find MSBuild\**\Bin\MSBuild.exe 2>$null | Select-Object -First 1
        if ($FoundX86 -and (Test-Path $FoundX86)) {
            $MsBuildPath = $FoundX86
        }
    }
}

# Locate WDK ntddk.h
$WdkIncludeRoot = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\Include"
$NtddkH = $null
if (Test-Path $WdkIncludeRoot) {
    $NtddkH = Get-ChildItem -Path $WdkIncludeRoot -Filter ntddk.h -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -like "*\km\*" } | Select-Object -First 1
}

if (-not $MsBuildPath -or -not $NtddkH) {
    Write-Host "`n[ERROR] WDK or MSBuild not detected. Cannot compile the kernel driver." -ForegroundColor Red
    Write-Host "Prerequisites:" -ForegroundColor Cyan
    Write-Host "  1. Visual Studio Build Tools / IDE with MSVC C++ x64 build tools & Spectre-mitigated libs"
    Write-Host "  2. Windows 11 SDK (10.0.26100.0)"
    Write-Host "  3. Windows Driver Kit (WDK) 10.0.26100"
    exit 1
}

Write-Host "`n[OK] MSBuild found : $MsBuildPath" -ForegroundColor Green
Write-Host "[OK] WDK ntddk.h   : $($NtddkH.FullName)" -ForegroundColor Green

# Build the driver with VisualStudioVersion=17.0 for WDK build tasks
New-Item -ItemType Directory -Path $OutDriversDir -Force | Out-Null
$OutDirProp = $OutDriversDir.TrimEnd('\') + '\'
if ($OutDirProp -match '\s') {
    $OutDirProp = $OutDriversDir.TrimEnd('\') + '\\'
}

Write-Host "`nBuilding HWIDTempEngine.vcxproj ($Configuration|$Platform)..." -ForegroundColor Cyan
$BuildArgs = @(
    $VcxProj,
    "/t:Rebuild",
    "/p:Configuration=$Configuration",
    "/p:Platform=$Platform",
    "/p:VisualStudioVersion=17.0",
    "/p:OutDir=$OutDirProp",
    "/p:SignMode=Off",
    "/m",
    "/v:m"
)

& $MsBuildPath @BuildArgs
$MsBuildExit = $LASTEXITCODE
if ($MsBuildExit -ne 0) {
    Write-Host "`n[ERROR] MSBuild failed with exit code $MsBuildExit." -ForegroundColor Red
    exit $MsBuildExit
}

# Ensure HWIDTempEngine.sys is placed directly at Out\drivers\HWIDTempEngine.sys
$SysDest = Join-Path $OutDriversDir "HWIDTempEngine.sys"
$SubSysFile = Join-Path $OutDriversDir "HWIDTempEngine\HWIDTempEngine.sys"
$InfDest = Join-Path $OutDriversDir "HWIDTempEngine.inf"

if ((-not (Test-Path $SysDest)) -and (Test-Path $SubSysFile)) {
    Copy-Item -Path $SubSysFile -Destination $SysDest -Force
}
elseif ((Test-Path $SubSysFile) -and (Test-Path $SysDest)) {
    if ((Get-Item $SubSysFile).LastWriteTimeUtc -gt (Get-Item $SysDest).LastWriteTimeUtc) {
        Copy-Item -Path $SubSysFile -Destination $SysDest -Force
    }
}

if (-not (Test-Path $SysDest)) {
    Write-Host "`n[ERROR] Expected driver binary not found at: $SysDest" -ForegroundColor Red
    exit 1
}

# Deploy INF alongside HWIDTempEngine.sys
Copy-Item -Path $Inf -Destination $InfDest -Force

# Create/install local code-signing certificate and sign Out\drivers\HWIDTempEngine.sys
if (-not $SkipSign) {
    Write-Host "`nEnsuring local code-signing certificate '$CertSubject'..." -ForegroundColor Cyan
    $Existing = Get-ChildItem -Path Cert:\LocalMachine\My -ErrorAction SilentlyContinue |
        Where-Object { $_.Subject -eq $CertSubject } |
        Where-Object {
            try {
                $k = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($_)
                $null -ne $k
            } catch {
                $false
            }
        } |
        Select-Object -First 1

    if (-not $Existing) {
        $CertParams = @{
            Type              = "CodeSigningCert"
            Subject           = $CertSubject
            CertStoreLocation = "Cert:\LocalMachine\My"
            KeyExportPolicy   = "Exportable"
            KeyLength         = 2048
            HashAlgorithm     = "SHA256"
            NotBefore         = (Get-Date).AddDays(-1)
            NotAfter          = (Get-Date).AddYears(5)
        }
        $LocalCert = New-SelfSignedCertificate @CertParams
        Write-Host "  Certificate created : $($LocalCert.Thumbprint)" -ForegroundColor Green
    }
    else {
        $LocalCert = $Existing
        Write-Host "  Certificate present : $($LocalCert.Thumbprint)" -ForegroundColor Green
    }

    # Install certificate into LocalMachine\Root and LocalMachine\TrustedPublisher if missing
    foreach ($storeName in @("Root", "TrustedPublisher")) {
        $x509Store = New-Object System.Security.Cryptography.X509Certificates.X509Store($storeName, "LocalMachine")
        $x509Store.Open("ReadWrite")
        try {
            $found = $x509Store.Certificates.Find("FindByThumbprint", $LocalCert.Thumbprint, $false)
            if ($found.Count -eq 0) {
                $x509Store.Add($LocalCert)
                Write-Host "  Installed in LocalMachine\$storeName" -ForegroundColor Green
            }
            else {
                Write-Host "  Already in LocalMachine\$storeName" -ForegroundColor Green
            }
        }
        finally {
            $x509Store.Close()
        }
    }

    # Resolve x64 signtool.exe
    $PreferredSignTool = "C:\Program Files (x86)\Windows Kits\10\bin\10.0.26100.0\x64\signtool.exe"
    $SignTool = $null
    if (Test-Path $PreferredSignTool) {
        $SignTool = $PreferredSignTool
    }
    else {
        $Resolved = Get-ChildItem -Path (Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin") -Filter signtool.exe -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -like "*\x64\signtool.exe" } |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($Resolved) { $SignTool = $Resolved.FullName }
    }

    if (-not $SignTool) {
        Write-Host "`n[ERROR] signtool.exe not found under Windows Kits 10." -ForegroundColor Red
        exit 1
    }

    Write-Host "`nSigning $SysDest using $SignTool..." -ForegroundColor Cyan
    & $SignTool sign /fd SHA256 /s My /sm /sha1 $LocalCert.Thumbprint $SysDest
    $SignExit = $LASTEXITCODE
    if ($SignExit -ne 0) {
        Write-Host "`n[ERROR] signtool.exe failed with exit code $SignExit." -ForegroundColor Red
        exit $SignExit
    }

    # Keep subfolder package copy signed identically if present
    if (Test-Path $SubSysFile) {
        Copy-Item -Path $SysDest -Destination $SubSysFile -Force
    }

    Write-Host "`nVerifying signature on $SysDest..." -ForegroundColor Cyan
    & $SignTool verify /pa /v $SysDest
    $VerifyExit = $LASTEXITCODE
    if ($VerifyExit -ne 0) {
        Write-Host "`n[ERROR] signtool verify failed with exit code $VerifyExit." -ForegroundColor Red
        exit $VerifyExit
    }
}

Write-Host "`nDeployed:" -ForegroundColor Cyan
Write-Host "  $SysDest"
Write-Host "  $InfDest"
Write-Host "`n=== Driver build complete ===" -ForegroundColor Green
exit 0
