#pragma once

#include "SharedContract.h"

#if defined(_AMD64_)

/*
 * Shared Nonpaged State
 * ---------------------
 * All fake-value storage and hook state MUST reside in nonpaged pool.
 * Pre-allocated during PASSIVE_LEVEL initialization.
 * Nothing pageable may be touched in completion routines (DISPATCH_LEVEL).
 */

#define HWID_POOL_TAG 'mTWH'  // 'HWID' reversed

/* Forward declarations */
typedef struct _DISK_DEVICE_CONTEXT DISK_DEVICE_CONTEXT, *PDISK_DEVICE_CONTEXT;
typedef struct _SMBIOS_CONTEXT SMBIOS_CONTEXT, *PSMBIOS_CONTEXT;
typedef struct _REGISTRY_CALLBACK_CONTEXT REGISTRY_CALLBACK_CONTEXT, *PREGISTRY_CALLBACK_CONTEXT;
typedef struct _VOLUME_HOOK_CONTEXT VOLUME_HOOK_CONTEXT, *PVOLUME_HOOK_CONTEXT;

/* ==================== GLOBAL DRIVER STATE ==================== */

typedef struct _HWID_GLOBAL_STATE {
    /* Driver object */
    PDRIVER_OBJECT DriverObject;
    PDEVICE_OBJECT ControlDeviceObject;
    
    /* Synchronization */
    KSPIN_LOCK ConfigLock;
    FAST_MUTEX InitMutex;
    
    /* Active configuration (copied from user-mode) */
    TEMP_ENGINE_CONFIG ActiveConfig;
    BOOLEAN ConfigActive;
    ULONG ConfigRevision;
    
    /* Hook activation flags (interlocked) */
    volatile LONG DiskHooksActive;
    volatile LONG SmbiosHookActive;
    volatile LONG VolumeHookActive;
    volatile LONG RegistryCallbackActive;
    volatile LONG NetworkHookActive;
    volatile LONG MonitorHookActive;
    
    /* Statistics (interlocked) */
    volatile LONG TotalIoctlCount;
    volatile LONG DiskIoctlHits;
    volatile LONG DiskEntriesPatched;
    volatile LONG SmbiosEntriesPatched;
    volatile LONG SystemIdsEntriesPatched;
    volatile LONG VolumeEntriesPatched;
    volatile LONG NetworkEntriesPatched;
    volatile LONG MonitorEntriesPatched;
    
    /* Device attachment tracking */
    PDISK_DEVICE_CONTEXT DiskDevices;
    ULONG DiskDeviceCount;
    ULONG MaxDiskDevices;
    
    /* Sub-context pointers */
    PSMBIOS_CONTEXT SmbiosContext;
    PREGISTRY_CALLBACK_CONTEXT RegistryContext;
    PVOLUME_HOOK_CONTEXT VolumeContext;
    
    /* Unload synchronization */
    volatile LONG ActiveIrpCount;
    KEVENT UnloadEvent;
    BOOLEAN UnloadInitiated;
    
    /* Dry-run / self-check mode */
    BOOLEAN DryRunMode;
    BOOLEAN SelfCheckMode;
    
} HWID_GLOBAL_STATE, *PHWID_GLOBAL_STATE;

extern HWID_GLOBAL_STATE g_HwidState;

/* ==================== DISK DEVICE CONTEXT ==================== */

#define MAX_DISK_DEVICES 32

typedef struct _DISK_DEVICE_CONTEXT {
    PDEVICE_OBJECT DeviceObject;           // Our attached device object
    PDEVICE_OBJECT TargetDeviceObject;     // Device we attached to (Disk FDO/PDO or Volume)
    PDEVICE_OBJECT LowerDeviceObject;      // Next device in stack (returned by IoAttachDeviceToDeviceStack)
    
    /* Original dispatch pointers */
    PDRIVER_DISPATCH OriginalDeviceControl;
    PDRIVER_DISPATCH OriginalRead;
    PDRIVER_DISPATCH OriginalInternalDeviceControl;
    
    /* Device identification */
    UCHAR BusType;                         // STORAGE_BUS_TYPE
    CHAR DeviceName[64];                   // e.g. "Harddisk0", "HarddiskVolume1", "NVMe0"
    CHAR SerialNumber[48];                 // Original serial for matching
    CHAR ModelNumber[48];                  // Original model
    BOOLEAN IsVolume;                      // TRUE if HarddiskVolumeX
    BOOLEAN IsPhysicalDrive;               // TRUE if PhysicalDriveX
    BOOLEAN Attached;
    UCHAR Reserved;
    
    /* Per-device fake strings (pre-allocated nonpaged) */
    PCHAR FakeSerial;
    PCHAR FakeModel;
    PCHAR FakeRevision;
    USHORT FakeSerialLen;
    USHORT FakeModelLen;
    USHORT FakeRevisionLen;
    
    /* NVMe Identify Controller fake data */
    PUCHAR FakeNvmeIdentify;               // 4096 bytes
    BOOLEAN HasNvmeIdentify;
    UCHAR Reserved2[3];
    
    /* ATA IDENTIFY fake data */
    PUCHAR FakeAtaIdentify;                // 512 bytes
    BOOLEAN HasAtaIdentify;
    UCHAR Reserved3[3];
    
    /* Statistics */
    volatile LONG IoctlHitCount;
    volatile LONG EntriesPatched;
    
} DISK_DEVICE_CONTEXT, *PDISK_DEVICE_CONTEXT;

/* ==================== SMBIOS CONTEXT ==================== */

typedef struct _SMBIOS_CONTEXT {
    /* SSDT hook */
    PVOID OriginalNtQuerySystemInformation;
    ULONG SsdtIndex;
    BOOLEAN SsdtHooked;
    UCHAR Reserved[3];
    
    /* Fake SMBIOS strings (pre-allocated nonpaged) */
    /* Type 1 - System */
    PCHAR FakeSystemSerial;
    PCHAR FakeSystemUuid;          // 36 chars with dashes
    PCHAR FakeSystemProduct;
    PCHAR FakeSystemVendor;
    PCHAR FakeSystemVersion;
    PCHAR FakeSystemSku;
    PCHAR FakeSystemFamily;
    
    /* Type 2 - Baseboard */
    PCHAR FakeBaseboardSerial;
    PCHAR FakeBaseboardProduct;
    PCHAR FakeBaseboardManufacturer;
    
    /* Type 3 - Chassis */
    PCHAR FakeChassisSerial;
    PCHAR FakeChassisAssetTag;
    
    /* Type 0 - BIOS (reference only, not spoofed per spec) */
    PCHAR FakeBiosVendor;
    PCHAR FakeBiosVersion;
    PCHAR FakeBiosReleaseDate;
    
    /* Type 4 - Processor (CPU ProcessorId) - keep consistent with Win32_Processor */
    PUCHAR FakeCpuProcessorId;     // 8 bytes
    
    /* Lengths for bounds checking */
    USHORT FakeSystemSerialLen;
    USHORT FakeSystemUuidLen;
    USHORT FakeSystemProductLen;
    USHORT FakeSystemVendorLen;
    USHORT FakeSystemVersionLen;
    USHORT FakeSystemSkuLen;
    USHORT FakeSystemFamilyLen;
    USHORT FakeBaseboardSerialLen;
    USHORT FakeBaseboardProductLen;
    USHORT FakeBaseboardManufacturerLen;
    USHORT FakeChassisSerialLen;
    USHORT FakeChassisAssetTagLen;
    
    /* Pre-built fake SMBIOS table for dry-run */
    PUCHAR DryRunTable;
    ULONG DryRunTableSize;
    
} SMBIOS_CONTEXT, *PSMBIOS_CONTEXT;

/* ==================== REGISTRY CALLBACK CONTEXT ==================== */

#define MAX_REG_OVERRIDES 64

typedef struct _REG_OVERRIDE_ENTRY {
    /* Key identification */
    UNICODE_STRING KeyPath;          // Full key path
    UNICODE_STRING ValueName;        // Value name to rewrite
    
    /* Fake data */
    PVOID FakeData;
    ULONG FakeDataSize;
    ULONG FakeDataType;              // REG_SZ, REG_DWORD, REG_BINARY, etc.
    
    /* Matching */
    BOOLEAN Active;
    BOOLEAN IsVolumeSerial;          // Special handling for volume serials
    UCHAR Reserved[2];
    
} REG_OVERRIDE_ENTRY, *PREG_OVERRIDE_ENTRY;

typedef struct _REGISTRY_CALLBACK_CONTEXT {
    LARGE_INTEGER Cookie;            // From CmRegisterCallbackEx
    BOOLEAN Registered;
    UCHAR Reserved[3];
    
    /* Override entries (pre-allocated nonpaged) */
    REG_OVERRIDE_ENTRY Overrides[MAX_REG_OVERRIDES];
    ULONG OverrideCount;
    
    /* Per-thread recursion guard */
    volatile LONG RecursionGuard;    // Interlocked increment/decrement
    
    /* Pre-built fake values for common keys */
    PWCHAR FakeMachineGuid;
    PWCHAR FakeMachineId;
    PWCHAR FakeHwProfileGuid;
    PWCHAR FakeComputerName;
    PVOID FakeSystemInfoValues[5];   // Control\SystemInformation values
    ULONG FakeSystemInfoSizes[5];
    
    /* NetworkAddress overrides */
    struct {
        UNICODE_STRING KeyPath;
        UCHAR FakeMac[6];
        BOOLEAN Active;
    } NetworkOverrides[MAX_NETWORK_ADAPTERS];
    ULONG NetworkOverrideCount;
    
    /* Monitor EDID overrides */
    struct {
        UNICODE_STRING KeyPath;
        PUCHAR FakeEdid;
        ULONG FakeEdidSize;
        BOOLEAN Active;
    } MonitorOverrides[MAX_MONITORS];
    ULONG MonitorOverrideCount;
    
} REGISTRY_CALLBACK_CONTEXT, *PREGISTRY_CALLBACK_CONTEXT;

/* ==================== VOLUME HOOK CONTEXT ==================== */

typedef struct _VOLUME_HOOK_CONTEXT {
    /* SSDT hook for NtQueryVolumeInformationFile */
    PVOID OriginalNtQueryVolumeInformationFile;
    ULONG SsdtIndex;
    BOOLEAN SsdtHooked;
    UCHAR Reserved[3];
    
    /* Volume serial overrides */
    struct {
        UNICODE_STRING VolumeRoot;   // e.g. "C:", "\??\Volume{...}"
        ULONG FakeSerial32;
        BOOLEAN Active;
        UCHAR Reserved[3];
    } VolumeOverrides[MAX_VOLUMES];
    ULONG VolumeOverrideCount;
    
} VOLUME_HOOK_CONTEXT, *PVOLUME_HOOK_CONTEXT;

/* ==================== HELPER MACROS ==================== */

#define NONPAGED_CODE() \
    NT_ASSERT(KeGetCurrentIrql() <= DISPATCH_LEVEL); \
    NT_ASSERT(MmIsAddressValid(_ReturnAddress()))

#define ALLOC_NONPAGED(_size) \
    ExAllocatePoolWithTag(NonPagedPoolNx, (_size), HWID_POOL_TAG)

#define FREE_NONPAGED(_ptr) \
    do { if ((_ptr)) { ExFreePoolWithTag((_ptr), HWID_POOL_TAG); (_ptr) = NULL; } } while (0)

#define SAFE_STRCPY(_dst, _src, _max) \
    do { \
        SIZE_T _len = strlen(_src); \
        if (_len >= (_max)) _len = (_max) - 1; \
        RtlCopyMemory((_dst), (_src), _len); \
        ((CHAR*)(_dst))[_len] = '\0'; \
    } while (0)

#define SAFE_WCSNCPY(_dst, _src, _max) \
    do { \
        SIZE_T _len = wcslen(_src); \
        if (_len >= (_max)) _len = (_max) - 1; \
        RtlCopyMemory((_dst), (_src), _len * sizeof(WCHAR)); \
        ((WCHAR*)(_dst))[_len] = L'\0'; \
    } while (0)

/* Simple LCG random number generator for kernel mode */
static ULONG g_HwidRandomSeed = 0x12345678;

FORCEINLINE ULONG HwidRandom(VOID)
{
    g_HwidRandomSeed = g_HwidRandomSeed * 1664525 + 1013904223;
    return g_HwidRandomSeed;
}

/* ==================== GLOBAL ACCESSORS ==================== */

FORCEINLINE PHWID_GLOBAL_STATE HwidGetGlobalState(VOID)
{
    return &g_HwidState;
}

FORCEINLINE VOID HwidIncrementActiveIrps(VOID)
{
    InterlockedIncrement(&g_HwidState.ActiveIrpCount);
}

FORCEINLINE VOID HwidDecrementActiveIrps(VOID)
{
    if (InterlockedDecrement(&g_HwidState.ActiveIrpCount) == 0 && g_HwidState.UnloadInitiated) {
        KeSetEvent(&g_HwidState.UnloadEvent, IO_NO_INCREMENT, FALSE);
    }
}

FORCEINLINE BOOLEAN HwidIsUnloading(VOID)
{
    return g_HwidState.UnloadInitiated;
}

FORCEINLINE BOOLEAN HwidIsConfigActive(VOID)
{
    return g_HwidState.ConfigActive;
}

FORCEINLINE PTEMP_ENGINE_CONFIG HwidGetActiveConfig(VOID)
{
    return &g_HwidState.ActiveConfig;
}

/* ==================== INIT/CLEANUP ==================== */

NTSTATUS HwidInitializeGlobalState(_In_ PDRIVER_OBJECT DriverObject, _In_ PDEVICE_OBJECT ControlDevice);
VOID HwidCleanupGlobalState(VOID);

NTSTATUS HwidAllocateFakeStrings(VOID);
VOID HwidFreeFakeStrings(VOID);

NTSTATUS HwidBuildDiskDeviceList(VOID);
VOID HwidCleanupDiskDeviceList(VOID);

NTSTATUS HwidBuildSmbiosFakeStrings(VOID);
NTSTATUS HwidBuildRegistryOverrides(VOID);
NTSTATUS HwidBuildVolumeOverrides(VOID);
NTSTATUS HwidBuildNetworkOverrides(VOID);
NTSTATUS HwidBuildMonitorOverrides(VOID);

/* SSDT location */
NTSTATUS HwidLocateSsdt(_Out_ PULONG_PTR* ServiceTable, _Out_ PULONG ServiceLimit);

#endif /* _AMD64_ */