# HWIDTempEngineDriver

Windows kernel-mode WDM driver (`HWIDTempEngine`) and .NET 8 WinForms/CLI controller (`FullHWIDTempEngine`).

## Project Structure

```text
HWIDTempEngineDriver/
├── Controller/                  # C# (.NET 8) WinForms & CLI controller
│   ├── FullHWIDTempEngine.csproj
│   ├── app.manifest
│   └── *.cs
├── Driver/                      # Windows Kernel-Mode WDM driver (C)
│   ├── HWIDTempEngine.vcxproj
│   ├── HWIDTempEngine.inf
│   ├── build-driver.ps1
│   ├── *.c
│   └── *.h
├── IMPLEMENTATION_PLAN.md       # Architecture & implementation notes
├── README.md
└── .gitignore
```

## Prerequisites

- **Driver (`Driver/`)**:
  - Visual Studio / Build Tools with **MSVC C++ x64 build tools** and **Spectre-mitigated libraries**
  - **Windows 11 SDK** (`10.0.26100.0`)
  - **Windows Driver Kit (WDK)** (`10.0.26100`)
- **Controller (`Controller/`)**:
  - **.NET 8 SDK** (`net8.0-windows`, `win-x64`)

## Build From Scratch

Run the following commands from the repository root (`HWIDTempEngineDriver\`).

### 1. Build the Kernel Driver

Run from an **elevated PowerShell** prompt (required to create/install the local test-signing certificate and sign `HWIDTempEngine.sys`):

```powershell
powershell -ExecutionPolicy Bypass -File .\Driver\build-driver.ps1
```

To compile without signing:

```powershell
powershell -ExecutionPolicy Bypass -File .\Driver\build-driver.ps1 -SkipSign
```

Outputs are staged to `Out\drivers\HWIDTempEngine.sys` and `Out\drivers\HWIDTempEngine.inf`.

### 2. Publish the Controller

```powershell
dotnet publish .\Controller\FullHWIDTempEngine.csproj -c Release -r win-x64
```

`FullHWIDTempEngine.csproj` publishes directly into `Out\` (`<PublishDir>..\Out</PublishDir>`) as a single-file `win-x64` executable. Pass `-p:SelfContained=true` if you want a self-contained bundle without requiring the .NET 8 Desktop Runtime installed on the target machine.

## Usage

Run `Out\FullHWIDTempEngine.exe` (elevated) with no arguments for the WinForms UI, or with CLI switches:

- `--status` — Check driver files, shared contract layout, and live IOCTL status
- `--preview` — Verify contract layout and capture a read-only system snapshot
- `--dry-run` — Run kernel dry-run validation without applying overrides
- `--self-check` — Verify active overrides across all read paths
- `--deep-report` — Export a read-only multi-source hardware/firmware report to `Out\reports\`
- `--verify-layout` — Validate C/C# shared struct sizes and field offsets
- `--set-config` / `--clear-config` — Apply or clear in-memory driver configuration
