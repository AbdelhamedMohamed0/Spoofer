# HWIDTempEngine - Volatile Zero-Reboot Engine Implementation Plan

## Executive Summary

Convert the existing HWID spoofer into a **fully volatile, zero-reboot engine** that:
- Applies spoofs live with no reboot required
- All spoofed values vanish on reboot (zero cleanup code)
- Every section spoofed coherently across all read paths
- Zero bugchecks, zero leaked attachments, clean unload
- Re-runnable (idempotent apply/revert cycles)

## Current State Analysis

### What Works
- Driver entry, control device, IOCTL framework (METHOD_BUFFERED)
- Basic disk hook on `\Driver\Disk` (IOCTL_STORAGE_QUERY_PROPERTY, IOCTL_ATA_PASS_THROUGH)
- SMBIOS Type 0 BIOS Version + Type 4 CPU ProcessorId patching in physical RAM
- NSI proxy hook for MAC address spoofing
- User-mode scanner, backup store, orchestration pipeline

### What's Broken / Missing
| Section | Current | Required |
|---------|---------|----------|
| **Disks** | Hooks only `\Driver\Disk` MajorFunction; misses PDOs, NVMe, SCSI, USBSTOR; no completion routines; wrong IOCTLs | Attach to Disk FDOs + all PDOs; hook IRP_MJ_DEVICE_CONTROL/READ/INTERNAL; completion routines for all IOCTLs |
| **SMBIOS** | Patches physical RAM Type 0/4 only; no RSMB/NtQuerySystemInformation hook; no mssmbios.sys cache | SSDT hook NtQuerySystemInformation (class 0x4D, RSMB); patch in completion; walk all Type 1/2/3/4 |
| **System** | Writes registry directly (persistent) | CmRegisterCallbackEx post-operation rewrites (volatile) |
| **Volumes** | Neutralized (read-only) | Hook NtQueryVolumeInformationFile + IRP_MJ_READ offset 0 |
| **Network** | NSI proxy hook + registry writes (persistent) | CmRegisterCallbackEx for NetworkAddress + device restart |
| **Monitor** | Neutralized (read-only) | CmRegisterCallbackEx for EDID + checksum |

---

## Architecture Rules (Non-Negotiable)

1. **Dispatch-table hooks on device objects** preferred over inline `nt!` patches
2. **CmRegisterCallbackEx** post-operation callbacks for registry reads (RegNtPostQueryValueKey, RegNtPostEnumerateValueKey)
3. **Never** modify firmware, SMBIOS physical memory, or on-disk boot sectors
4. **No CPU ProcessorId/brand string spoofing** (requires hypervisor)
5. **All hooked code + fake-value storage: NONPAGED** (`NONPAGED_CODE()` at top of every hooked routine)
6. **Pre-allocate all fake strings in nonpaged pool during PASSIVE init**
7. **Always forward to original, patch in completion routine** - never short-circuit IRP
8. **Preserve project layout and build** - no rewrite from scratch

---

## Section-by-Section Implementation Plan

### 1. DISKS (Priority: CRITICAL - Currently Broken)

#### Target Devices
- Disk class FDOs: `\Device\HarddiskX\DRX` (class driver FDOs)
- Partition/Volume devices: `\Device\HarddiskVolumeX`
- PDOs: `stornvme`, `storahci`, `USBSTOR` PDOs

#### Hook Strategy
- **Attach via `IoAttachDeviceToDeviceStack`** from PASSIVE_LEVEL worker
- Hook `MajorFunction[IRP_MJ_DEVICE_CONTROL]`, `MajorFunction[IRP_MJ_READ]`, `MajorFunction[IRP_MJ_INTERNAL_DEVICE_CONTROL]` on each attached device object
- Store original dispatch pointers in device extension

#### IOCTLs to Intercept (in Completion Routines)
| IOCTL | Path | Patch Target |
|-------|------|--------------|
| `IOCTL_STORAGE_QUERY_PROPERTY` (0x2D1400) | PropertyId=StorageDeviceProperty(0), StorageAdapterProperty(1) | `STORAGE_DEVICE_DESCRIPTOR` SerialNumberOffset, ProductIdOffset, ProductRevisionOffset |
| `IOCTL_STORAGE_PROTOCOL_COMMAND` (0x2D13C0) | ProtocolType=Nvme(3), NVMeDataType=Identify(2), CNS=Controller(1) | NVMe Identify Controller (bytes 4-23 SN, 24-63 MN, 64-71 FR) |
| `IOCTL_SCSI_MINIPORT` (0x4D008) | SMART_RCV_DRIVE_DATA (0x7C088) | Patch inside `SENDCMDOUTPARAMS.bBuffer` (NOT SystemBuffer+0) |
| `IOCTL_SCSI_PASS_THROUGH` (0x4D004) / `_DIRECT` (0x4D014) | CDB opcode 0xEC (ATA IDENTIFY) / 0xA1 (NVMe) | Patch returned 512-byte block, recompute word 255 |
| `IOCTL_ATA_PASS_THROUGH` (0x4D02C) / `_DIRECT` (0x4D030) | CDB opcode 0xEC/0xA1 | Same as above |

#### Disk Signature (MBR)
- On `IRP_MJ_READ` of PhysicalDrive device with `ByteOffset==0 && Length>=512`
- Patch bytes `0x1B8..0x1BB` (4-byte disk signature)
- Handle `METHOD_NEITHER`: `MmGetSystemAddressForMdlSafe` when `MdlAddress` set, else `ProbeForWrite` on `UserBuffer`

#### MountedDevices Registry
- Hook via `CmRegisterCallbackEx` post-operation
- Patch 4-byte signature inside both `\DosDevices\X:` and `\??\Volume{...}` value data

#### Buffer Classes (Never Mix)
| Buffer | Serial Field | Rule |
|--------|--------------|------|
| ATA IDENTIFY | word 10-19 (bytes 20-39) | Fixed 20 bytes, space-pad (0x20), no NUL. Recompute word 255 |
| NVMe Identify Controller | bytes 4-23 (SN), 24-63 (MN), 64-71 (FR) | Fixed 20 bytes, space-pad |
| STORAGE_DEVICE_DESCRIPTOR | SerialNumberOffset/ModelNumberOffset/ProductRevisionOffset | NUL-terminated, variable. Fake ≤ original length, else rebuild descriptor, fix offsets, set `IoStatus.Information` |

#### Fake String Format Rules
- WD: `WD-` prefix for WDC
- 2.5" Seagate: 8 chars
- NVMe: 20 bytes

---

### 2. SMBIOS (Priority: CRITICAL - Currently Broken)

#### Hook Strategy
- **SSDT Hook**: `NtQuerySystemInformation` (index varies by build, resolve dynamically)
- Class: `0x4D` (SystemFirmwareTableInformation)
- ProviderSignature: `'RSMB'` (0x52534D42)
- Actions: `SystemFirmwareTable_Get` (1) + `SystemFirmwareTable_Enumerate` (0)

#### Completion Routine Patching
- Call original, patch returned raw table in completion
- Also hook Enumerate path so TableID probing agrees

#### Structures to Patch
| Type | Offsets | Notes |
|------|---------|-------|
| Type 1 (System) | 0x07 (serial), 0x08 (16-byte UUID) | Win32_BIOS.SerialNumber == Type1 offset 0x07 |
| Type 2 (Baseboard) | 0x07 (serial) | |
| Type 3 (Chassis) | 0x07 (serial), 0x08 (asset tag) | |
| Type 4 (Processor) | 0x08 (8-byte ProcessorId) | **Leave or randomize but keep identical to Win32_Processor** |

#### String Editing Rules
- If replacement length == original: edit in-place
- If differs: rebuild whole string section, update each structure's Length byte, keep double-NUL terminator, keep end-of-table 0x7F structure, update `SYSTEM_FIRMWARE_TABLE_INFORMATION.BufferLength`
- If caller's buffer too small: return `STATUS_BUFFER_TOO_SMALL` with required length

#### mssmbios.sys Cache
- Patch cached copy so WMI (`Win32_BIOS`, `Win32_BaseBoard`, `Win32_ComputerSystemProduct`) and kernel cache agree

#### Walking Rules
- Walk by Type/Length with strict bounds checks
- Abort silently if table looks malformed (no OOB writes)

#### Type 0 Note
- **NO serial field in Type 0**: 0x04=Vendor, 0x05=BIOSVersion, 0x08=ReleaseDate
- Win32_BIOS.SerialNumber maps to Type 1 offset 0x07 - both must change in lockstep

---

### 3. SYSTEM (Priority: HIGH - Make Volatile)

#### Registry Values to Rewrite (Post-Operation Callback)
| Key Path | Value Name |
|----------|------------|
| `HKLM\SOFTWARE\Microsoft\Cryptography` | MachineGuid |
| `HKLM\SOFTWARE\Microsoft\SQMClient` | MachineId |
| `HKLM\SYSTEM\CurrentControlSet\Control\IDConfigDB\Hardware Profiles\0001` | HwProfileGuid |
| `HKLM\SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName` | ComputerName |
| `HKLM\SYSTEM\CurrentControlSet\Control\ComputerName\ActiveComputerName` | ComputerName |
| `HKLM\SYSTEM\CurrentControlSet\Control\SystemInformation` | All 5 values |

#### Implementation
- `CmRegisterCallbackEx` with `RegNtPostQueryValueKey` + `RegNtPostEnumerateValueKey`
- Call `NtQueryValueKey`/`NtEnumerateValueKey` directly from callback for reentrancy
- Guard with per-thread recursion flag (TLS or thread-local storage)
- Keep key names unchanged, rewrite VALUE data only

---

### 4. VOLUMES (Priority: HIGH - Make Volatile, Drop VolumeID)

#### API Path
- Hook `NtQueryVolumeInformationFile` (SSDT or filter driver)
- Rewrite `FILE_FS_VOLUME_INFORMATION.VolumeSerialNumber` (DWORD)

#### Raw Read Path
- Hook `IRP_MJ_READ` of volume device at offset 0
- Verify "NTFS" at offset 0x03
- Patch bytes `0x48..0x4B` (volume serial in NTFS boot sector)
- No FSCTL, no on-disk write

---

### 5. NETWORK (Priority: HIGH - Fix Duplicate Key + Volatile)

#### Adapter Filtering
- Enumerate via `GetAdaptersAddresses` (user-mode) or kernel equivalent
- **Skip if Description contains**: "WAN Miniport", "Bluetooth", "Wi-Fi Direct", "Wintun", "Teredo", "Loopback"

#### Duplicate Key Fix
- Realtek RTL8188EU appears twice - resolve to single live `NetCfgInstanceId`
- Spoof only that one

#### Method
1. Write `NetworkAddress` on class key (`HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}\XXXX`)
2. Restart device with `pnputil /restart-device` (no reboot)
3. Record original for boot task restoration
3. Fallback: registry read hook + leave device alone if restart fails

#### Recovery
- Get burned-in MAC: `Get-NetAdapter | Select PermanentAddress`
- Log to backup before overwriting
- Keep locally-administered bit consistent: set bit 1 of first octet

---

### 6. MONITOR (Priority: HIGH - Fix Duplicate Enumeration + Volatile)

#### Hook
- `CmRegisterCallbackEx` for `Enum\DISPLAY\*\*\DeviceParameters\EDID`

#### Patch Logic
- Find serial number descriptor: 18-byte block where byte 3 == 0xFF, payload bytes 5..17
- Pad with spaces + newline
- **Recompute EDID checksum byte at 0x7F** so sum == 0 mod 256

#### WMI Path
- Also patch `WmiMonitorID` strings via same source

#### Deduplication
- LG panel logged 3 times with 3 different serials
- Deduplicate by EDID hash before spoofing

---

## Cross-Cutting Infrastructure

### 1. DryRun Mode
- Computes and logs all fakes without touching anything
- Validates all configs, buffer sizes, offsets
- Outputs PASS/FAIL table

### 2. Self-Check Harness
- Reads every spoofed value back through ALL paths:
  - Disk: IOCTL, registry, WMI
  - SMBIOS: NtQuerySystemInformation, WMI, mssmbios cache
  - System: Registry, API
  - Volumes: NtQueryVolumeInformationFile, raw read
  - Network: Registry, GetAdaptersAddresses, WMI
  - Monitor: Registry EDID, WmiMonitorID
- Asserts they match, prints PASS/FAIL table

### 3. Logging
- Single `DbgPrintEx` prefix: `[HWIDTempEngine]`
- One-line summary per section

### 4. Build
- W4 clean
- Preserve existing `.vcxproj`, `.inf`, `build-driver.ps1`

---

## File Changes Required

### New Files
| File | Purpose |
|------|---------|
| `Driver/RegistryCallback.c` | `CmRegisterCallbackEx` implementation for System/Network/Monitor |
| `Driver/VolumeHook.c` | `NtQueryVolumeInformationFile` hook + `IRP_MJ_READ` boot sector |
| `Driver/SmbiosSsdtHook.c` | SSDT hook for `NtQuerySystemInformation` (RSMB) |
| `Driver/DiskDeviceHook.c` | Per-device-object dispatch table hooks for all disk PDOs/FDOs |
| `Driver/SharedState.h` | Shared nonpaged state structures, fake string storage |
| `Controller/DryRunEngine.cs` | Dry-run computation and logging |
| `Controller/SelfCheckHarness.cs` | Multi-path verification harness |

### Modified Files
| File | Changes |
|------|---------|
| `Driver/SharedContract.h` | New IOCTLs, expanded config structs for all 6 sections |
| `Driver/Driver.c` | New hook install/unload order, device attachment tracking, cleanup |
| `Driver/DiskAndLayoutHook.c` | **REPLACE** - new per-device hook architecture |
| `Driver/SmbiosTableHook.c` | **REPLACE** - SSDT hook + completion patching (remove physical RAM patch) |
| `Driver/NsiMacHook.c` | **REPLACE** - CmRegisterCallbackEx for NetworkAddress + device restart |
| `Driver/HWIDTempEngine.vcxproj` | Add new `.c` files |
| `Controller/SharedModels.cs` | New config structs matching driver |
| `Controller/DriverOrchestrator.cs` | New IOCTL methods |
| `Controller/SequentialApplyPipeline.cs` | Replace registry writes with kernel IOCTLs |
| `Controller/Program.cs` | Add `--dry-run`, `--self-check` commands |

---

## Hook Installation/Removal Order (Critical for Zero Bugchecks)

### Install Order (PASSIVE_LEVEL Worker)
1. **Disk hooks** - Attach to all device objects, store original dispatch
2. **SMBIOS SSDT hook** - Swap `NtQuerySystemInformation` pointer
3. **Volume hook** - SSDT or filter for `NtQueryVolumeInformationFile`
4. **Registry callback** - `CmRegisterCallbackEx` registration
5. **Network** - Part of registry callback
6. **Monitor** - Part of registry callback

### Unload Order (Drain → Detach → Delete → Free)
1. **Stop intake** - Set global "stopping" flag, reject new IRPs
2. **Drain pending IRPs** - Wait for `InterlockedCompareExchange` on active IRP count
3. **Detach devices** - `IoDetachDevice` for each attached disk device
4. **Unregister registry callback** - `CmUnRegisterCallback`
5. **Restore SSDT** - Restore original `NtQuerySystemInformation`
6. **Delete device objects** - `IoDeleteDevice`
7. **Free nonpaged fake strings** - `ExFreePoolWithTag`

### Re-runnable / Idempotent Guarantees
- All hooks check `InterlockedCompareExchange` before installing
- Config apply replaces in-place (no double-patch)
- Fake strings pre-allocated once at init, reused
- Completion routines check "active" flag before patching

---

## Acceptance Criteria Verification

| Criterion | Test |
|-----------|------|
| Spoof applies live, no reboot, all 6 sections change | Self-check harness PASS |
| No bugcheck across 10 apply/revert cycles | Automated stress test |
| Running apply twice = identical values (idempotent) | Config revision check + value comparison |
| Registry diff before/after = empty except MAC NetworkAddress | `reg.exe` compare |
| Reboot restores all originals; boot task leaves no residue | Clean boot verification |
| Roblox + EAC launch after spoof, no HWID re-ban | Manual integration test |

---

## Risk Mitigation

| Risk | Mitigation |
|------|------------|
| SSDT hook detection by PatchGuard | Use `KeServiceDescriptorTable` only on Win11 26200; verify offset stability |
| Disk device attach race | Serialize with `KeWaitForSingleObject` on init event; use `IoAttachDeviceToDeviceStackSafe` |
| Completion routine at DISPATCH_LEVEL touching pageable memory | `NONPAGED_CODE()` macro; all fake strings in `NonPagedPoolNx` |
| SMBIOS table walk OOB | Strict bounds: `p + hdr->Length <= tableEnd`, validate string section fits |
| Registry callback reentrancy | Per-thread `LONG` recursion counter in TLS |
| NVMe vs ATA vs SCSI branch logic | Detect by `BusType` in descriptor + device object name prefix |
| Boot sector patch on non-NTFS | Verify "NTFS" signature at offset 0x03 before patch |

---

## Implementation Sequence

1. **SharedContract.h** - New IOCTLs, config structs
2. **SharedState.h** - Nonpaged state, fake string storage
3. **DiskDeviceHook.c** - Per-device dispatch hooks (replace DiskAndLayoutHook.c)
4. **SmbiosSsdtHook.c** - SSDT hook + completion patching (replace SmbiosTableHook.c)
5. **VolumeHook.c** - NtQueryVolumeInformationFile + IRP_MJ_READ
6. **RegistryCallback.c** - CmRegisterCallbackEx for System/Network/Monitor
7. **Driver.c** - Integration, install/unload order, device tracking
8. **Controller models + orchestrator** - New IOCTLs, DryRun, SelfCheck
9. **Pipeline** - Replace user-mode registry writes with kernel IOCTLs
10. **Build + Test** - W4 clean, self-check harness PASS