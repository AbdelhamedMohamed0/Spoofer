#pragma once

#include <ntddk.h>

/*
 * Transparent WDM Driver Shared Contract
 * --------------------------------------
 * Packing & Layout Rules:
 *   - All IOCTL payload structures use 1-byte packing (#pragma pack(push, 1))
 *     with fixed-width fields (UINT32 = 4 bytes, INT32 = 4 bytes, WCHAR = 2 bytes)
 *     and explicit reserved fields so C (MSVC x64) and C# (.NET x64) layouts
 *     are byte-for-byte identical with zero implicit compiler padding.
 *   - All strings are fixed-size UTF-16LE (WCHAR) buffers that MUST be
 *     NUL-terminated within DRIVER_LABEL_CHARS code units.
 *   - No pointers, caller-owned addresses, or variable-length trailing buffers
 *     are permitted in any IOCTL payload.
 */

#define HWID_DEVICE_NAME    L"\\Device\\HWIDTempEngine"
#define HWID_SYMLINK_NAME   L"\\DosDevices\\HWIDTempEngine"

/*
 * Documented METHOD_BUFFERED IOCTLs (FILE_DEVICE_UNKNOWN = 0x22):
 *   IOCTL_HWID_SET_CONFIG          (0x0022A004): Input = TEMP_ENGINE_CONFIG,        Output = 0 B
 *   IOCTL_HWID_CLEAR_CONFIG        (0x0022A008): Input = 0 B,                         Output = 0 B
 *   IOCTL_HWID_GET_STATUS          (0x0022600C): Input = 0 B,                         Output = TEMP_ENGINE_STATUS
 *   IOCTL_HWID_GET_CONFIG          (0x00226010): Input = 0 B,                         Output = TEMP_ENGINE_CONFIG
 *   IOCTL_HWID_SET_BIOS_VER        (0x0022A014): Input = CHAR[32],                    Output = 0 B
 *   IOCTL_HWID_SET_DISK_MODELS     (0x0022A016): Input = DISK_MODEL_LIST,             Output = 0 B
 *   IOCTL_HWID_SET_NSI_MACS        (0x0022A018): Input = NSI_MAC_LIST,                Output = 0 B
 *   IOCTL_HWID_SET_SMBIOS          (0x0022A01A): Input = SMBIOS_OVERRIDE_LIST,        Output = 0 B
 *   IOCTL_HWID_SET_SYSTEM_IDS      (0x0022A01C): Input = SYSTEM_ID_OVERRIDE_LIST,     Output = 0 B
 *   IOCTL_HWID_SET_VOLUME_SERIALS  (0x0022A01E): Input = VOLUME_SERIAL_LIST,          Output = 0 B
 *   IOCTL_HWID_SET_NETWORK_MACS    (0x0022A020): Input = NETWORK_MAC_LIST,            Output = 0 B
 *   IOCTL_HWID_SET_MONITOR_EDID    (0x0022A022): Input = MONITOR_EDID_LIST,           Output = 0 B
 *   IOCTL_HWID_DRY_RUN             (0x00226024): Input = TEMP_ENGINE_CONFIG,          Output = DRY_RUN_RESULT
 *   IOCTL_HWID_SELF_CHECK          (0x00226028): Input = 0 B,                         Output = SELF_CHECK_RESULT
 */
#define IOCTL_HWID_SET_CONFIG           CTL_CODE(FILE_DEVICE_UNKNOWN, 0x801, METHOD_BUFFERED, FILE_WRITE_ACCESS)
#define IOCTL_HWID_CLEAR_CONFIG         CTL_CODE(FILE_DEVICE_UNKNOWN, 0x802, METHOD_BUFFERED, FILE_WRITE_ACCESS)
#define IOCTL_HWID_GET_STATUS           CTL_CODE(FILE_DEVICE_UNKNOWN, 0x803, METHOD_BUFFERED, FILE_READ_ACCESS)
#define IOCTL_HWID_GET_CONFIG           CTL_CODE(FILE_DEVICE_UNKNOWN, 0x804, METHOD_BUFFERED, FILE_READ_ACCESS)
#define IOCTL_HWID_SET_BIOS_VER         CTL_CODE(FILE_DEVICE_UNKNOWN, 0x805, METHOD_BUFFERED, FILE_WRITE_ACCESS)
#define IOCTL_HWID_SET_DISK_MODELS      CTL_CODE(FILE_DEVICE_UNKNOWN, 0x806, METHOD_BUFFERED, FILE_WRITE_ACCESS)
#define IOCTL_HWID_SET_NSI_MACS         CTL_CODE(FILE_DEVICE_UNKNOWN, 0x807, METHOD_BUFFERED, FILE_WRITE_ACCESS)
#define IOCTL_HWID_SET_SMBIOS           CTL_CODE(FILE_DEVICE_UNKNOWN, 0x808, METHOD_BUFFERED, FILE_WRITE_ACCESS)
#define IOCTL_HWID_SET_SYSTEM_IDS       CTL_CODE(FILE_DEVICE_UNKNOWN, 0x809, METHOD_BUFFERED, FILE_WRITE_ACCESS)
#define IOCTL_HWID_SET_VOLUME_SERIALS   CTL_CODE(FILE_DEVICE_UNKNOWN, 0x80A, METHOD_BUFFERED, FILE_WRITE_ACCESS)
#define IOCTL_HWID_SET_NETWORK_MACS     CTL_CODE(FILE_DEVICE_UNKNOWN, 0x80B, METHOD_BUFFERED, FILE_WRITE_ACCESS)
#define IOCTL_HWID_SET_MONITOR_EDID     CTL_CODE(FILE_DEVICE_UNKNOWN, 0x80C, METHOD_BUFFERED, FILE_WRITE_ACCESS)
#define IOCTL_HWID_DRY_RUN              CTL_CODE(FILE_DEVICE_UNKNOWN, 0x80D, METHOD_BUFFERED, FILE_READ_ACCESS)
#define IOCTL_HWID_SELF_CHECK           CTL_CODE(FILE_DEVICE_UNKNOWN, 0x80E, METHOD_BUFFERED, FILE_READ_ACCESS)

#define DRIVER_CONTRACT_VERSION     2UL
#define DRIVER_LABEL_CHARS          64U

/* Non-sensitive diagnostic/validation flags */
#define DRIVER_CFG_FLAG_NONE                0x00000000UL
#define DRIVER_CFG_FLAG_DIAG_LOGGING        0x00000001UL
#define DRIVER_CFG_FLAG_STRICT_VALIDATE     0x00000002UL
#define DRIVER_CFG_FLAG_DRY_RUN             0x00000004UL
#define DRIVER_CFG_FLAG_SELF_CHECK          0x00000008UL
#define DRIVER_CFG_FLAG_VALID_MASK          (DRIVER_CFG_FLAG_DIAG_LOGGING | DRIVER_CFG_FLAG_STRICT_VALIDATE | DRIVER_CFG_FLAG_DRY_RUN | DRIVER_CFG_FLAG_SELF_CHECK)

#define MAX_DISKS               8
#define MAX_SMBIOS_ENTRIES      16
#define MAX_SYSTEM_IDS          8
#define MAX_VOLUMES             16
#define MAX_NETWORK_ADAPTERS    8
#define MAX_MONITORS            8

typedef struct _DISK_OVERRIDE_ENTRY {
    CHAR MatchSerial[48];
    CHAR FakeModel[48];
    CHAR FakeSerial[48];
    UCHAR BusType;
    UCHAR Reserved[3];
} DISK_OVERRIDE_ENTRY, *PDISK_OVERRIDE_ENTRY;

/* Non-sensitive diagnostic verbosity levels */
#define DRIVER_LOG_LEVEL_OFF      0UL
#define DRIVER_LOG_LEVEL_ERROR    1UL
#define DRIVER_LOG_LEVEL_INFO     2UL
#define DRIVER_LOG_LEVEL_DEBUG    3UL
#define DRIVER_LOG_LEVEL_MAX      DRIVER_LOG_LEVEL_DEBUG

#pragma pack(push, 1)

/* ==================== DISK ==================== */
typedef struct _DISK_MODEL_ENTRY {
    CHAR RegSubPath[160];
    CHAR FakeModel[64];
} DISK_MODEL_ENTRY, *PDISK_MODEL_ENTRY;

#define MAX_DISK_MODELS 8

typedef struct _DISK_MODEL_LIST {
    ULONG Count;
    DISK_MODEL_ENTRY Entries[MAX_DISK_MODELS];
} DISK_MODEL_LIST, *PDISK_MODEL_LIST;

/* ==================== SMBIOS ==================== */
#define SMBIOS_STRING_MAX_LEN 64

typedef struct _SMBIOS_OVERRIDE_ENTRY {
    UCHAR Type;
    UCHAR Reserved[3];
    CHAR Serial[SMBIOS_STRING_MAX_LEN];
    CHAR AssetTag[SMBIOS_STRING_MAX_LEN];
    CHAR UUID[36];
    CHAR BaseboardProduct[SMBIOS_STRING_MAX_LEN];
    CHAR BaseboardManufacturer[SMBIOS_STRING_MAX_LEN];
    CHAR ChassisSerial[SMBIOS_STRING_MAX_LEN];
    CHAR SystemProduct[SMBIOS_STRING_MAX_LEN];
    CHAR SystemVendor[SMBIOS_STRING_MAX_LEN];
    CHAR SystemVersion[SMBIOS_STRING_MAX_LEN];
    CHAR SystemSKU[SMBIOS_STRING_MAX_LEN];
    CHAR SystemFamily[SMBIOS_STRING_MAX_LEN];
    CHAR BiosVendor[SMBIOS_STRING_MAX_LEN];
    CHAR BiosVersion[SMBIOS_STRING_MAX_LEN];
    CHAR BiosReleaseDate[SMBIOS_STRING_MAX_LEN];
    BOOLEAN EnableCpuProcessorId;
    UCHAR Reserved2[3];
} SMBIOS_OVERRIDE_ENTRY, *PSMBIOS_OVERRIDE_ENTRY;

typedef struct _SMBIOS_OVERRIDE_LIST {
    ULONG Count;
    SMBIOS_OVERRIDE_ENTRY Entries[MAX_SMBIOS_ENTRIES];
} SMBIOS_OVERRIDE_LIST, *PSMBIOS_OVERRIDE_LIST;

/* ==================== SYSTEM IDs ==================== */
#define SYSTEM_ID_STRING_MAX_LEN 80

typedef struct _SYSTEM_ID_OVERRIDE_ENTRY {
    ULONG IdType;
    CHAR Value[SYSTEM_ID_STRING_MAX_LEN];
} SYSTEM_ID_OVERRIDE_ENTRY, *PSYSTEM_ID_OVERRIDE_ENTRY;

typedef struct _SYSTEM_ID_OVERRIDE_LIST {
    ULONG Count;
    SYSTEM_ID_OVERRIDE_ENTRY Entries[MAX_SYSTEM_IDS];
} SYSTEM_ID_OVERRIDE_LIST, *PSYSTEM_ID_OVERRIDE_LIST;

/* ==================== VOLUME SERIALS ==================== */
typedef struct _VOLUME_SERIAL_ENTRY {
    WCHAR VolumeRoot[64];
    ULONG Serial32;
    BOOLEAN IsSystemVolume;
    UCHAR Reserved[3];
} VOLUME_SERIAL_ENTRY, *PVOLUME_SERIAL_ENTRY;

typedef struct _VOLUME_SERIAL_LIST {
    ULONG Count;
    VOLUME_SERIAL_ENTRY Entries[MAX_VOLUMES];
} VOLUME_SERIAL_LIST, *PVOLUME_SERIAL_LIST;

/* ==================== NETWORK MACs ==================== */
#define NETWORK_ADAPTER_DESC_MAX_LEN 128
#define NETWORK_MAC_STRING_LEN 17

typedef struct _NETWORK_MAC_ENTRY {
    CHAR NetCfgInstanceId[80];
    CHAR Description[NETWORK_ADAPTER_DESC_MAX_LEN];
    UCHAR OriginalMac[6];
    UCHAR FakeMac[6];
    BOOLEAN IsVirtual;
    BOOLEAN IsPresent;
    UCHAR Reserved[2];
} NETWORK_MAC_ENTRY, *PNETWORK_MAC_ENTRY;

typedef struct _NETWORK_MAC_LIST {
    ULONG Count;
    NETWORK_MAC_ENTRY Entries[MAX_NETWORK_ADAPTERS];
} NETWORK_MAC_LIST, *PNETWORK_MAC_LIST;

/* ==================== MONITOR EDID ==================== */
#define EDID_SIZE 128
#define MONITOR_DEVICE_ID_MAX_LEN 160

typedef struct _MONITOR_EDID_ENTRY {
    CHAR DeviceParametersKey[MONITOR_DEVICE_ID_MAX_LEN];
    UCHAR OriginalEdid[EDID_SIZE];
    UCHAR FakeEdid[EDID_SIZE];
    BOOLEAN HasEdidOverride;
    UCHAR Reserved[3];
} MONITOR_EDID_ENTRY, *PMONITOR_EDID_ENTRY;

typedef struct _MONITOR_EDID_LIST {
    ULONG Count;
    MONITOR_EDID_ENTRY Entries[MAX_MONITORS];
} MONITOR_EDID_LIST, *PMONITOR_EDID_LIST;

/* ==================== MAIN CONFIG ==================== */
typedef struct _TEMP_ENGINE_CONFIG {
    UINT32 StructVersion;
    UINT32 Flags;
    UINT32 LogLevel;
    UINT32 Reserved;
    WCHAR  ProfileName[DRIVER_LABEL_CHARS];
    WCHAR  SessionTag[DRIVER_LABEL_CHARS];

    ULONG  DiskCount;
    DISK_OVERRIDE_ENTRY Disks[MAX_DISKS];

    ULONG  SmbiosCount;
    SMBIOS_OVERRIDE_ENTRY Smbios[MAX_SMBIOS_ENTRIES];

    ULONG  SystemIdCount;
    SYSTEM_ID_OVERRIDE_ENTRY SystemIds[MAX_SYSTEM_IDS];

    ULONG  VolumeSerialCount;
    VOLUME_SERIAL_ENTRY VolumeSerials[MAX_VOLUMES];

    ULONG  NetworkMacCount;
    NETWORK_MAC_ENTRY NetworkMacs[MAX_NETWORK_ADAPTERS];

    ULONG  MonitorEdidCount;
    MONITOR_EDID_ENTRY MonitorEdids[MAX_MONITORS];

    UCHAR  EnableCpuProcessorId;
    UCHAR  CpuProcessorIdReserved[7];
    UCHAR  CpuProcessorId[8];
    ULONG  ExpectedSmbiosLength;
    UCHAR  ExpectedSmbiosHeader[32];
} TEMP_ENGINE_CONFIG, *PTEMP_ENGINE_CONFIG;

/* ==================== STATUS ==================== */
typedef struct _TEMP_ENGINE_STATUS {
    UINT32 StructVersion;
    UINT32 DriverLoaded;
    UINT32 ConfigActive;
    UINT32 ActiveFlags;
    UINT32 ActiveLogLevel;
    UINT32 ConfigRevision;
    UINT32 TotalIoctlCount;
    INT32  LastNtStatus;

    ULONG  DiskHookActive;
    ULONG  DiskDevicesAttached;
    ULONG  DiskEntriesPatched;
    ULONG  DiskIoctlHitCount;

    ULONG  SmbiosHookActive;
    ULONG  SmbiosEntriesPatched;

    ULONG  SystemIdsHookActive;
    ULONG  SystemIdsEntriesPatched;

    ULONG  VolumesHookActive;
    ULONG  VolumesEntriesPatched;

    ULONG  NetworkHookActive;
    ULONG  NetworkEntriesPatched;

    ULONG  MonitorHookActive;
    ULONG  MonitorEntriesPatched;

    ULONG  CpuIdPatched;
    ULONG  CpuIdDiagnosticCode;
    ULONG  NsiHookActive;
    ULONG  NsiPatchCount;
    ULONG  BiosVersionPatched;
} TEMP_ENGINE_STATUS, *PTEMP_ENGINE_STATUS;

/* ==================== DRY RUN RESULT ==================== */
#define DRY_RUN_MAX_SECTIONS 6
#define DRY_RUN_MAX_ENTRIES_PER_SECTION 16
#define DRY_RUN_STRING_MAX 128

typedef struct _DRY_RUN_ENTRY {
    CHAR SectionName[32];
    CHAR FieldName[64];
    CHAR OriginalValue[DRY_RUN_STRING_MAX];
    CHAR FakeValue[DRY_RUN_STRING_MAX];
    CHAR Status[32];
} DRY_RUN_ENTRY, *PDRY_RUN_ENTRY;

typedef struct _DRY_RUN_RESULT {
    ULONG StructVersion;
    ULONG TotalEntries;
    ULONG SuccessCount;
    ULONG SkipCount;
    ULONG ErrorCount;
    DRY_RUN_ENTRY Entries[DRY_RUN_MAX_SECTIONS * DRY_RUN_MAX_ENTRIES_PER_SECTION];
} DRY_RUN_RESULT, *PDRY_RUN_RESULT;

/* ==================== SELF CHECK RESULT ==================== */
#define SELF_CHECK_MAX_PATHS 24
#define SELF_CHECK_STRING_MAX 128

typedef struct _SELF_CHECK_PATH {
    CHAR SectionName[32];
    CHAR PathName[64];
    CHAR ExpectedValue[SELF_CHECK_STRING_MAX];
    CHAR ActualValue[SELF_CHECK_STRING_MAX];
    BOOLEAN Match;
    UCHAR Reserved[3];
} SELF_CHECK_PATH, *PSELF_CHECK_PATH;

typedef struct _SELF_CHECK_SECTION {
    CHAR SectionName[32];
    ULONG PathCount;
    SELF_CHECK_PATH Paths[SELF_CHECK_MAX_PATHS];
    ULONG PassCount;
    ULONG FailCount;
} SELF_CHECK_SECTION, *PSELF_CHECK_SECTION;

typedef struct _SELF_CHECK_RESULT {
    ULONG StructVersion;
    ULONG SectionCount;
    SELF_CHECK_SECTION Sections[DRY_RUN_MAX_SECTIONS];
    ULONG TotalPaths;
    ULONG TotalPass;
    ULONG TotalFail;
    BOOLEAN OverallPass;
    UCHAR Reserved[3];
} SELF_CHECK_RESULT, *PSELF_CHECK_RESULT;

#pragma pack(pop)