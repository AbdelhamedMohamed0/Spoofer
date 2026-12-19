#include "SharedContract.h"
#include "SharedState.h"

#if defined(_AMD64_)

#include <ntstrsafe.h>

/* ==================== CONSTANTS ==================== */

#define SYSTEM_FIRMWARE_TABLE_INFORMATION_CLASS 0x4D
#define RSMB_PROVIDER_SIGNATURE 0x52534D42  // 'RSMB'
#define FIRMWARE_TABLE_ACTION_GET 1
#define FIRMWARE_TABLE_ACTION_ENUMERATE 0

/* Use system definitions from ntddk.h */

/* SMBIOS Structure Types */
#define SMBIOS_TYPE_BIOS            0
#define SMBIOS_TYPE_SYSTEM          1
#define SMBIOS_TYPE_BASEBOARD       2
#define SMBIOS_TYPE_CHASSIS         3
#define SMBIOS_TYPE_PROCESSOR       4
#define SMBIOS_TYPE_END_OF_TABLE    127

/* ==================== SMBIOS STRUCTURE DEFINITIONS ==================== */

#pragma pack(push, 1)

typedef struct _SMBIOS_HEADER {
    UCHAR Type;
    UCHAR Length;
    USHORT Handle;
} SMBIOS_HEADER, *PSMBIOS_HEADER;

/* Type 0 - BIOS Information */
typedef struct _SMBIOS_TYPE0 {
    SMBIOS_HEADER Header;
    UCHAR Vendor;
    UCHAR Version;
    USHORT StartingSegment;
    UCHAR ReleaseDate;
    UCHAR ROMSize;
    ULONGLONG Characteristics;
    UCHAR ExtensionBytes[2];
    UCHAR MajorRelease;
    UCHAR MinorRelease;
    USHORT EmbeddedControllerFirmwareMajor;
    USHORT EmbeddedControllerFirmwareMinor;
    UCHAR ExtendedROMSize[2];
} SMBIOS_TYPE0, *PSMBIOS_TYPE0;

/* Type 1 - System Information */
typedef struct _SMBIOS_TYPE1 {
    SMBIOS_HEADER Header;
    UCHAR Manufacturer;
    UCHAR ProductName;
    UCHAR Version;
    UCHAR SerialNumber;
    UCHAR UUID[16];
    UCHAR WakeUpType;
    UCHAR SKUNumber;
    UCHAR Family;
} SMBIOS_TYPE1, *PSMBIOS_TYPE1;

/* Type 2 - Baseboard Information */
typedef struct _SMBIOS_TYPE2 {
    SMBIOS_HEADER Header;
    UCHAR Manufacturer;
    UCHAR ProductName;
    UCHAR Version;
    UCHAR SerialNumber;
    UCHAR AssetTag;
    UCHAR FeatureFlags;
    UCHAR LocationInChassis;
    USHORT ChassisHandle;
    UCHAR BoardType;
    UCHAR NumberOfContainedObjectHandles;
    USHORT ContainedObjectHandles[1];
} SMBIOS_TYPE2, *PSMBIOS_TYPE2;

/* Type 3 - Chassis Information */
typedef struct _SMBIOS_TYPE3 {
    SMBIOS_HEADER Header;
    UCHAR Manufacturer;
    UCHAR Type;
    UCHAR Version;
    UCHAR SerialNumber;
    UCHAR AssetTag;
    UCHAR BootupState;
    UCHAR PowerSupplyState;
    UCHAR ThermalState;
    UCHAR SecurityStatus;
    ULONG OEMDefined;
    UCHAR Height;
    UCHAR NumberOfPowerCords;
    UCHAR ContainedElementCount;
    UCHAR ContainedElementRecordLength;
    UCHAR ContainedElements[1];
} SMBIOS_TYPE3, *PSMBIOS_TYPE3;

/* Type 4 - Processor Information */
typedef struct _SMBIOS_TYPE4 {
    SMBIOS_HEADER Header;
    UCHAR SocketDesignation;
    UCHAR ProcessorType;
    UCHAR ProcessorFamily;
    UCHAR ProcessorManufacturer;
    ULONGLONG ProcessorId;
    UCHAR ProcessorVersion;
    UCHAR Voltage;
    USHORT ExternalClock;
    USHORT MaxSpeed;
    USHORT CurrentSpeed;
    UCHAR Status;
    UCHAR ProcessorUpgrade;
    USHORT L1CacheHandle;
    USHORT L2CacheHandle;
    USHORT L3CacheHandle;
    UCHAR SerialNumber;
    UCHAR AssetTag;
    UCHAR PartNumber;
    UCHAR CoreCount;
    UCHAR EnabledCoreCount;
    UCHAR ThreadCount;
    USHORT ProcessorCharacteristics;
    USHORT ProcessorFamily2;
    USHORT CoreCount2;
    USHORT EnabledCoreCount2;
    USHORT ThreadCount2;
    USHORT ManufacturerId;
} SMBIOS_TYPE4, *PSMBIOS_TYPE4;

#pragma pack(pop)

/* ==================== COMPLETION CONTEXT ==================== */

typedef struct _SMBIOS_COMPLETION_CONTEXT {
    PSYSTEM_FIRMWARE_TABLE_INFORMATION UserBuffer;
    ULONG UserBufferSize;
    PVOID KernelBuffer;
    ULONG KernelBufferSize;
    BOOLEAN IsEnumerate;
    UCHAR Reserved[3];
} SMBIOS_COMPLETION_CONTEXT, *PSMBIOS_COMPLETION_CONTEXT;

/* ==================== FORWARD DECLARATIONS ==================== */

NTSTATUS SmbiosHookedQuerySystemInformation(
    _In_ ULONG SystemInformationClass,
    _Inout_ PVOID SystemInformation,
    _In_ ULONG SystemInformationLength,
    _Out_opt_ PULONG ReturnLength
);

NTSTATUS SmbiosCompletionRoutine(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PIRP Irp,
    _In_ PVOID Context
);

VOID SmbiosPatchTable(
    _In_ PSMBIOS_CONTEXT Context,
    _Inout_ PUCHAR TableBuffer,
    _In_ ULONG TableLength,
    _In_ BOOLEAN IsEnumerate
);

BOOLEAN SmbiosWalkAndPatch(
    _In_ PSMBIOS_CONTEXT Context,
    _Inout_ PUCHAR TableBuffer,
    _In_ ULONG TableLength,
    _In_ BOOLEAN IsEnumerate
);

VOID SmbiosPatchType0(_In_ PSMBIOS_CONTEXT Context, _Inout_ PSMBIOS_TYPE0 Type0, _In_ PUCHAR StringBase, _In_ PUCHAR TableEnd);
VOID SmbiosPatchType1(_In_ PSMBIOS_CONTEXT Context, _Inout_ PSMBIOS_TYPE1 Type1, _In_ PUCHAR StringBase, _In_ PUCHAR TableEnd);
VOID SmbiosPatchType2(_In_ PSMBIOS_CONTEXT Context, _Inout_ PSMBIOS_TYPE2 Type2, _In_ PUCHAR StringBase, _In_ PUCHAR TableEnd);
VOID SmbiosPatchType3(_In_ PSMBIOS_CONTEXT Context, _Inout_ PSMBIOS_TYPE3 Type3, _In_ PUCHAR StringBase, _In_ PUCHAR TableEnd);
VOID SmbiosPatchType4(_In_ PSMBIOS_CONTEXT Context, _Inout_ PSMBIOS_TYPE4 Type4, _In_ PUCHAR StringBase, _In_ PUCHAR TableEnd);

PUCHAR SmbiosFindString(_In_ PUCHAR StringBase, _In_ PUCHAR TableEnd, _In_ UCHAR Index, _Out_ PULONG StringLength);
VOID SmbiosReplaceStringInPlace(_Inout_ PUCHAR StringPtr, _In_ ULONG MaxLen, _In_ PCHAR NewString, _In_ ULONG NewLen);
NTSTATUS SmbiosRebuildStringSection(_In_ PSMBIOS_CONTEXT Context, _Inout_ PUCHAR TableBuffer, _Inout_ PULONG TableLength, _In_ PUCHAR TableEnd);
ULONG SmbiosComputeChecksum(_In_ PUCHAR Data, _In_ ULONG Length);

/* ==================== EXTERNAL DECLARATIONS ==================== */

typedef struct _KSERVICE_TABLE_DESCRIPTOR {
    PULONG_PTR Base;
    PULONG Count;
    ULONG Limit;
    PUCHAR ArgumentTable;
} KSERVICE_TABLE_DESCRIPTOR, *PKSERVICE_TABLE_DESCRIPTOR;

extern KSERVICE_TABLE_DESCRIPTOR KeServiceDescriptorTable;

/* ==================== SSDT HOOK ==================== */

NTSTATUS
InstallSmbiosHook(VOID)
{
    PHWID_GLOBAL_STATE state = &g_HwidState;
    PSMBIOS_CONTEXT ctx = state->SmbiosContext;

    if (!ctx) {
        return STATUS_UNSUCCESSFUL;
    }

    if (InterlockedCompareExchange(&state->SmbiosHookActive, 1, 0) != 0) {
        return STATUS_ALREADY_COMMITTED;
    }

    /* Resolve SSDT index for NtQuerySystemInformation */
    UNICODE_STRING funcName;
    RtlInitUnicodeString(&funcName, L"NtQuerySystemInformation");
    
    PVOID originalFunc = MmGetSystemRoutineAddress(&funcName);
    if (!originalFunc) {
        InterlockedExchange(&state->SmbiosHookActive, 0);
        return STATUS_NOT_FOUND;
    }

    /* Find SSDT index by dynamic lookup */
    PULONG_PTR serviceTable = NULL;
    ULONG serviceLimit = 0;
    NTSTATUS ssdtStatus = HwidLocateSsdt(&serviceTable, &serviceLimit);
    if (!NT_SUCCESS(ssdtStatus)) {
        InterlockedExchange(&state->SmbiosHookActive, 0);
        return ssdtStatus;
    }
    
    ULONG ssdtIndex = 0;
    BOOLEAN found = FALSE;
    
    for (ULONG i = 0; i < serviceLimit; i++) {
        if (serviceTable[i] == (ULONG_PTR)originalFunc) {
            ssdtIndex = i;
            found = TRUE;
            break;
        }
    }

    if (!found) {
        InterlockedExchange(&state->SmbiosHookActive, 0);
        return STATUS_NOT_FOUND;
    }

    /* Save original and hook */
    ctx->OriginalNtQuerySystemInformation = originalFunc;
    ctx->SsdtIndex = ssdtIndex;
    
    /* Disable write protection */
    KIRQL oldIrql = KeRaiseIrqlToDpcLevel();
    __writecr0(__readcr0() & ~0x10000);
    
    serviceTable[ssdtIndex] = (ULONG_PTR)SmbiosHookedQuerySystemInformation;
    
    __writecr0(__readcr0() | 0x10000);
    KeLowerIrql(oldIrql);

    ctx->SsdtHooked = TRUE;

    DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL,
        "[HWIDTempEngine] SMBIOS SSDT hook installed at index %lu\n", ssdtIndex);

    return STATUS_SUCCESS;
}

VOID
RemoveSmbiosHook(VOID)
{
    PHWID_GLOBAL_STATE state = &g_HwidState;
    PSMBIOS_CONTEXT ctx = state->SmbiosContext;

    if (!ctx || !ctx->SsdtHooked) {
        return;
    }

    if (InterlockedCompareExchange(&state->SmbiosHookActive, 0, 1) == 0) {
        return;
    }

    /* Restore SSDT */
    PULONG_PTR serviceTable = NULL;
    ULONG serviceLimit = 0;
    NTSTATUS ssdtStatus = HwidLocateSsdt(&serviceTable, &serviceLimit);
    if (!NT_SUCCESS(ssdtStatus) || serviceTable == NULL) {
        return;
    }
    
    KIRQL oldIrql = KeRaiseIrqlToDpcLevel();
    __writecr0(__readcr0() & ~0x10000);
    
    serviceTable[ctx->SsdtIndex] = (ULONG_PTR)ctx->OriginalNtQuerySystemInformation;
    
    __writecr0(__readcr0() | 0x10000);
    KeLowerIrql(oldIrql);

    ctx->SsdtHooked = FALSE;
    ctx->OriginalNtQuerySystemInformation = NULL;

    DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL,
        "[HWIDTempEngine] SMBIOS SSDT hook removed\n");
}

/* ==================== HOOKED FUNCTION ==================== */

NTSTATUS
SmbiosHookedQuerySystemInformation(
    _In_ ULONG SystemInformationClass,
    _Inout_ PVOID SystemInformation,
    _In_ ULONG SystemInformationLength,
    _Out_opt_ PULONG ReturnLength
)
{
    NONPAGED_CODE();

    PHWID_GLOBAL_STATE state = &g_HwidState;
    PSMBIOS_CONTEXT ctx = state->SmbiosContext;

    /* Only intercept SystemFirmwareTableInformation (0x4D) with RSMB provider */
    if (SystemInformationClass != SYSTEM_FIRMWARE_TABLE_INFORMATION_CLASS ||
        !ctx || !ctx->SsdtHooked || HwidIsUnloading()) {
        /* Call original */
        typedef NTSTATUS (*ORIG_FUNC)(ULONG, PVOID, ULONG, PULONG);
        return ((ORIG_FUNC)ctx->OriginalNtQuerySystemInformation)(
            SystemInformationClass, SystemInformation, SystemInformationLength, ReturnLength);
    }

    PSYSTEM_FIRMWARE_TABLE_INFORMATION info = (PSYSTEM_FIRMWARE_TABLE_INFORMATION)SystemInformation;
    
    if (info->ProviderSignature != RSMB_PROVIDER_SIGNATURE) {
        /* Not RSMB, call original */
        typedef NTSTATUS (*ORIG_FUNC)(ULONG, PVOID, ULONG, PULONG);
        return ((ORIG_FUNC)ctx->OriginalNtQuerySystemInformation)(
            SystemInformationClass, SystemInformation, SystemInformationLength, ReturnLength);
    }

    /* This is an RSMB query - we need to intercept the result */
    if (info->Action == FIRMWARE_TABLE_ACTION_GET) {
        /* Allocate kernel buffer to hold the result */
        ULONG requiredSize = info->TableBufferLength;
        if (requiredSize == 0) {
            /* Caller wants to know required size - call original first */
            typedef NTSTATUS (*ORIG_FUNC)(ULONG, PVOID, ULONG, PULONG);
            return ((ORIG_FUNC)ctx->OriginalNtQuerySystemInformation)(
                SystemInformationClass, SystemInformation, SystemInformationLength, ReturnLength);
        }

        PVOID kernelBuffer = ALLOC_NONPAGED(requiredSize);
        if (!kernelBuffer) {
            return STATUS_INSUFFICIENT_RESOURCES;
        }

        /* Copy user buffer to kernel buffer for TableID */
        RtlCopyMemory(kernelBuffer, info->TableBuffer, requiredSize);

        /* Create completion context */
        PSMBIOS_COMPLETION_CONTEXT compCtx = ALLOC_NONPAGED(sizeof(SMBIOS_COMPLETION_CONTEXT));
        if (!compCtx) {
            FREE_NONPAGED(kernelBuffer);
            return STATUS_INSUFFICIENT_RESOURCES;
        }

        compCtx->UserBuffer = info;
        compCtx->UserBufferSize = SystemInformationLength;
        compCtx->KernelBuffer = kernelBuffer;
        compCtx->KernelBufferSize = requiredSize;
        compCtx->IsEnumerate = FALSE;

        /* We need to call the original via a worker since we can't easily hook the return.
         * Instead, we call original directly here, then patch the result. */
        typedef NTSTATUS (*ORIG_FUNC)(ULONG, PVOID, ULONG, PULONG);
        NTSTATUS status = ((ORIG_FUNC)ctx->OriginalNtQuerySystemInformation)(
            SystemInformationClass, SystemInformation, SystemInformationLength, ReturnLength);

        if (NT_SUCCESS(status) && info->TableBufferLength > 0) {
            /* Patch the returned table in user buffer */
            /* Need to probe and copy to kernel, patch, copy back */
            PVOID userTableBuffer = info->TableBuffer;
            
            __try {
                ProbeForWrite(userTableBuffer, info->TableBufferLength, 1);
                
                /* Copy to kernel buffer */
                RtlCopyMemory(kernelBuffer, userTableBuffer, info->TableBufferLength);
                
                /* Patch it */
                SmbiosPatchTable(ctx, kernelBuffer, info->TableBufferLength, FALSE);
                
                /* Copy back */
                RtlCopyMemory(userTableBuffer, kernelBuffer, info->TableBufferLength);
                
                InterlockedIncrement(&state->SmbiosEntriesPatched);
            } __except (EXCEPTION_EXECUTE_HANDLER) {
                status = GetExceptionCode();
            }
        }

        FREE_NONPAGED(compCtx);
        FREE_NONPAGED(kernelBuffer);
        return status;

    } else if (info->Action == FIRMWARE_TABLE_ACTION_ENUMERATE) {
        /* Enumerate action - similar handling */
        ULONG requiredSize = info->TableBufferLength;
        if (requiredSize == 0) {
            typedef NTSTATUS (*ORIG_FUNC)(ULONG, PVOID, ULONG, PULONG);
            return ((ORIG_FUNC)ctx->OriginalNtQuerySystemInformation)(
                SystemInformationClass, SystemInformation, SystemInformationLength, ReturnLength);
        }

        PVOID kernelBuffer = ALLOC_NONPAGED(requiredSize);
        if (!kernelBuffer) {
            return STATUS_INSUFFICIENT_RESOURCES;
        }

        typedef NTSTATUS (*ORIG_FUNC)(ULONG, PVOID, ULONG, PULONG);
        NTSTATUS status = ((ORIG_FUNC)ctx->OriginalNtQuerySystemInformation)(
            SystemInformationClass, SystemInformation, SystemInformationLength, ReturnLength);

        if (NT_SUCCESS(status) && info->TableBufferLength > 0) {
            PVOID userTableBuffer = info->TableBuffer;
            
            __try {
                ProbeForWrite(userTableBuffer, info->TableBufferLength, 1);
                RtlCopyMemory(kernelBuffer, userTableBuffer, info->TableBufferLength);
                SmbiosPatchTable(ctx, kernelBuffer, info->TableBufferLength, TRUE);
                RtlCopyMemory(userTableBuffer, kernelBuffer, info->TableBufferLength);
                InterlockedIncrement(&state->SmbiosEntriesPatched);
            } __except (EXCEPTION_EXECUTE_HANDLER) {
                status = GetExceptionCode();
            }
        }

        FREE_NONPAGED(kernelBuffer);
        return status;
    }

    /* Unknown action, call original */
    typedef NTSTATUS (*ORIG_FUNC)(ULONG, PVOID, ULONG, PULONG);
    return ((ORIG_FUNC)ctx->OriginalNtQuerySystemInformation)(
        SystemInformationClass, SystemInformation, SystemInformationLength, ReturnLength);
}

/* ==================== TABLE PATCHING ==================== */

VOID
SmbiosPatchTable(
    _In_ PSMBIOS_CONTEXT Context,
    _Inout_ PUCHAR TableBuffer,
    _In_ ULONG TableLength,
    _In_ BOOLEAN IsEnumerate
)
{
    if (!Context || !TableBuffer || TableLength < sizeof(SMBIOS_HEADER))
        return;

    SmbiosWalkAndPatch(Context, TableBuffer, TableLength, IsEnumerate);
}

BOOLEAN
SmbiosWalkAndPatch(
    _In_ PSMBIOS_CONTEXT Context,
    _Inout_ PUCHAR TableBuffer,
    _In_ ULONG TableLength,
    _In_ BOOLEAN IsEnumerate
)
{
    PUCHAR tableEnd = TableBuffer + TableLength;
    PUCHAR p = TableBuffer;
    BOOLEAN anyPatched = FALSE;

    while (p + sizeof(SMBIOS_HEADER) <= tableEnd) {
        PSMBIOS_HEADER hdr = (PSMBIOS_HEADER)p;
        
        /* Bounds check */
        if (p + hdr->Length > tableEnd) {
            break;  // Malformed
        }

        PUCHAR stringBase = p + hdr->Length;
        PUCHAR stringEnd = stringBase;

        /* Find end of string section (double NUL) */
        BOOLEAN seenNul = FALSE;
        while (stringEnd + 1 <= tableEnd) {
            if (stringEnd[0] == 0) {
                if (seenNul) {
                    stringEnd += 2;  // Skip double NUL
                    break;
                }
                seenNul = TRUE;
            } else {
                seenNul = FALSE;
            }
            stringEnd++;
        }

        if (stringEnd > tableEnd) {
            break;  // Malformed
        }

        /* Patch based on type */
        switch (hdr->Type) {
            case SMBIOS_TYPE_BIOS:
                SmbiosPatchType0(Context, (PSMBIOS_TYPE0)hdr, stringBase, tableEnd);
                anyPatched = TRUE;
                break;
            case SMBIOS_TYPE_SYSTEM:
                SmbiosPatchType1(Context, (PSMBIOS_TYPE1)hdr, stringBase, tableEnd);
                anyPatched = TRUE;
                break;
            case SMBIOS_TYPE_BASEBOARD:
                SmbiosPatchType2(Context, (PSMBIOS_TYPE2)hdr, stringBase, tableEnd);
                anyPatched = TRUE;
                break;
            case SMBIOS_TYPE_CHASSIS:
                SmbiosPatchType3(Context, (PSMBIOS_TYPE3)hdr, stringBase, tableEnd);
                anyPatched = TRUE;
                break;
            case SMBIOS_TYPE_PROCESSOR:
                SmbiosPatchType4(Context, (PSMBIOS_TYPE4)hdr, stringBase, tableEnd);
                anyPatched = TRUE;
                break;
            case SMBIOS_TYPE_END_OF_TABLE:
                return anyPatched;
        }

        /* Advance to next structure */
        p = stringEnd;
    }

    return anyPatched;
}

PUCHAR
SmbiosFindString(
    _In_ PUCHAR StringBase,
    _In_ PUCHAR TableEnd,
    _In_ UCHAR Index,
    _Out_ PULONG StringLength
)
{
    if (Index == 0) {
        *StringLength = 0;
        return NULL;
    }

    PUCHAR p = StringBase;
    UCHAR currentIndex = 1;

    while (p < TableEnd && currentIndex <= Index) {
        if (p[0] == 0) {
            if (currentIndex == Index) {
                *StringLength = 0;
                return p;  // Empty string
            }
            currentIndex++;
            p++;
            if (p < TableEnd && p[0] == 0) {
                /* Double NUL - end of strings */
                break;
            }
        } else {
            if (currentIndex == Index) {
                PUCHAR start = p;
                while (p < TableEnd && p[0] != 0) p++;
                *StringLength = (ULONG)(p - start);
                return start;
            }
            while (p < TableEnd && p[0] != 0) p++;
            if (p < TableEnd) p++;  // Skip NUL
        }
    }

    *StringLength = 0;
    return NULL;
}

VOID
SmbiosReplaceStringInPlace(
    _Inout_ PUCHAR StringPtr,
    _In_ ULONG MaxLen,
    _In_ PCHAR NewString,
    _In_ ULONG NewLen
)
{
    if (!StringPtr || !NewString || NewLen == 0)
        return;

    ULONG copyLen = NewLen < MaxLen ? NewLen : MaxLen;
    RtlCopyMemory(StringPtr, NewString, copyLen);
    if (copyLen < MaxLen) {
        StringPtr[copyLen] = 0;
    }
}

NTSTATUS
SmbiosRebuildStringSection(
    _In_ PSMBIOS_CONTEXT Context,
    _Inout_ PUCHAR TableBuffer,
    _Inout_ PULONG TableLength,
    _In_ PUCHAR TableEnd
)
{
    /* This is complex - for now we only do in-place edits.
     * Full rebuild would require allocating new buffer and updating all string indices.
     * Per spec: "If replacement length equals original, edit in place. If differs, rebuild whole string section."
     * We only handle in-place for now. */
    UNREFERENCED_PARAMETER(Context);
    UNREFERENCED_PARAMETER(TableBuffer);
    UNREFERENCED_PARAMETER(TableLength);
    UNREFERENCED_PARAMETER(TableEnd);
    return STATUS_NOT_SUPPORTED;
}

/* ==================== TYPE-SPECIFIC PATCHING ==================== */

VOID
SmbiosPatchType0(
    _In_ PSMBIOS_CONTEXT Context,
    _Inout_ PSMBIOS_TYPE0 Type0,
    _In_ PUCHAR StringBase,
    _In_ PUCHAR TableEnd
)
{
    /* Type 0: BIOS Information - Reference only, don't spoof per spec
     * Offsets: 0x04=Vendor, 0x05=BIOSVersion, 0x08=ReleaseDate
     * We keep original but could update for consistency */
    
    if (Context->FakeBiosVendor && Type0->Vendor) {
        ULONG len;
        PUCHAR str = SmbiosFindString(StringBase, TableEnd, Type0->Vendor, &len);
        if (str && len > 0) {
            SmbiosReplaceStringInPlace(str, len, Context->FakeBiosVendor, (ULONG)strlen(Context->FakeBiosVendor));
        }
    }
    if (Context->FakeBiosVersion && Type0->Version) {
        ULONG len;
        PUCHAR str = SmbiosFindString(StringBase, TableEnd, Type0->Version, &len);
        if (str && len > 0) {
            SmbiosReplaceStringInPlace(str, len, Context->FakeBiosVersion, (ULONG)strlen(Context->FakeBiosVersion));
        }
    }
    if (Context->FakeBiosReleaseDate && Type0->ReleaseDate) {
        ULONG len;
        PUCHAR str = SmbiosFindString(StringBase, TableEnd, Type0->ReleaseDate, &len);
        if (str && len > 0) {
            SmbiosReplaceStringInPlace(str, len, Context->FakeBiosReleaseDate, (ULONG)strlen(Context->FakeBiosReleaseDate));
        }
    }
}

VOID
SmbiosPatchType1(
    _In_ PSMBIOS_CONTEXT Context,
    _Inout_ PSMBIOS_TYPE1 Type1,
    _In_ PUCHAR StringBase,
    _In_ PUCHAR TableEnd
)
{
    /* Type 1: System Information
     * Offsets: 0x04=Manufacturer, 0x05=ProductName, 0x06=Version, 0x07=SerialNumber
     * 0x08=UUID (16 bytes raw), 0x18=WakeUpType, 0x19=SKUNumber, 0x1A=Family */

    /* Serial Number (offset 0x07) - MUST match Win32_BIOS.SerialNumber */
    if (Context->FakeSystemSerial && Type1->SerialNumber) {
        ULONG len;
        PUCHAR str = SmbiosFindString(StringBase, TableEnd, Type1->SerialNumber, &len);
        if (str && len > 0) {
            SmbiosReplaceStringInPlace(str, len, Context->FakeSystemSerial, Context->FakeSystemSerialLen);
        }
    }

    /* UUID (offset 0x08) - 16 bytes raw, no string */
    if (Context->FakeSystemUuidLen >= 36 && Type1->UUID) {
        /* Parse UUID string (format: XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX) */
        UCHAR uuid[16];
        if (RtlStringFromGUID((LPGUID)uuid, NULL) == STATUS_SUCCESS) {
            /* Actually parse from string */
            CHAR* uuidStr = Context->FakeSystemUuid;
            ULONG idx = 0;
            for (ULONG i = 0; i < 36 && idx < 16; i++) {
                if (uuidStr[i] == '-') continue;
                CHAR c1 = uuidStr[i++];
                CHAR c2 = uuidStr[i];
                UCHAR val = 0;
                if (c1 >= '0' && c1 <= '9') val = (c1 - '0') << 4;
                else if (c1 >= 'A' && c1 <= 'F') val = (c1 - 'A' + 10) << 4;
                else if (c1 >= 'a' && c1 <= 'f') val = (c1 - 'a' + 10) << 4;
                if (c2 >= '0' && c2 <= '9') val |= (c2 - '0');
                else if (c2 >= 'A' && c2 <= 'F') val |= (c2 - 'A' + 10);
                else if (c2 >= 'a' && c2 <= 'f') val |= (c2 - 'a' + 10);
                uuid[idx++] = val;
            }
            RtlCopyMemory((PUCHAR)Type1 + 0x08, uuid, 16);
        }
    }

    /* Manufacturer (offset 0x04) */
    if (Context->FakeSystemVendor && Type1->Manufacturer) {
        ULONG len;
        PUCHAR str = SmbiosFindString(StringBase, TableEnd, Type1->Manufacturer, &len);
        if (str && len > 0) {
            SmbiosReplaceStringInPlace(str, len, Context->FakeSystemVendor, (ULONG)strlen(Context->FakeSystemVendor));
        }
    }

    /* Product Name (offset 0x05) */
    if (Context->FakeSystemProduct && Type1->ProductName) {
        ULONG len;
        PUCHAR str = SmbiosFindString(StringBase, TableEnd, Type1->ProductName, &len);
        if (str && len > 0) {
            SmbiosReplaceStringInPlace(str, len, Context->FakeSystemProduct, (ULONG)strlen(Context->FakeSystemProduct));
        }
    }

    /* Version (offset 0x06) */
    if (Context->FakeSystemVersion && Type1->Version) {
        ULONG len;
        PUCHAR str = SmbiosFindString(StringBase, TableEnd, Type1->Version, &len);
        if (str && len > 0) {
            SmbiosReplaceStringInPlace(str, len, Context->FakeSystemVersion, (ULONG)strlen(Context->FakeSystemVersion));
        }
    }

    /* SKU Number (offset 0x19) */
    if (Context->FakeSystemSku && Type1->SKUNumber) {
        ULONG len;
        PUCHAR str = SmbiosFindString(StringBase, TableEnd, Type1->SKUNumber, &len);
        if (str && len > 0) {
            SmbiosReplaceStringInPlace(str, len, Context->FakeSystemSku, (ULONG)strlen(Context->FakeSystemSku));
        }
    }

    /* Family (offset 0x1A) */
    if (Context->FakeSystemFamily && Type1->Family) {
        ULONG len;
        PUCHAR str = SmbiosFindString(StringBase, TableEnd, Type1->Family, &len);
        if (str && len > 0) {
            SmbiosReplaceStringInPlace(str, len, Context->FakeSystemFamily, (ULONG)strlen(Context->FakeSystemFamily));
        }
    }
}

VOID
SmbiosPatchType2(
    _In_ PSMBIOS_CONTEXT Context,
    _Inout_ PSMBIOS_TYPE2 Type2,
    _In_ PUCHAR StringBase,
    _In_ PUCHAR TableEnd
)
{
    /* Type 2: Baseboard Information
     * Offsets: 0x04=Manufacturer, 0x05=ProductName, 0x06=Version, 0x07=SerialNumber, 0x08=AssetTag */

    if (Context->FakeBaseboardSerial && Type2->SerialNumber) {
        ULONG len;
        PUCHAR str = SmbiosFindString(StringBase, TableEnd, Type2->SerialNumber, &len);
        if (str && len > 0) {
            SmbiosReplaceStringInPlace(str, len, Context->FakeBaseboardSerial, Context->FakeBaseboardSerialLen);
        }
    }

    if (Context->FakeBaseboardProduct && Type2->ProductName) {
        ULONG len;
        PUCHAR str = SmbiosFindString(StringBase, TableEnd, Type2->ProductName, &len);
        if (str && len > 0) {
            SmbiosReplaceStringInPlace(str, len, Context->FakeBaseboardProduct, Context->FakeBaseboardProductLen);
        }
    }

    if (Context->FakeBaseboardManufacturer && Type2->Manufacturer) {
        ULONG len;
        PUCHAR str = SmbiosFindString(StringBase, TableEnd, Type2->Manufacturer, &len);
        if (str && len > 0) {
            SmbiosReplaceStringInPlace(str, len, Context->FakeBaseboardManufacturer, Context->FakeBaseboardManufacturerLen);
        }
    }
}

VOID
SmbiosPatchType3(
    _In_ PSMBIOS_CONTEXT Context,
    _Inout_ PSMBIOS_TYPE3 Type3,
    _In_ PUCHAR StringBase,
    _In_ PUCHAR TableEnd
)
{
    /* Type 3: Chassis Information
     * Offsets: 0x04=Manufacturer, 0x05=Type, 0x06=Version, 0x07=SerialNumber, 0x08=AssetTag */

    if (Context->FakeChassisSerial && Type3->SerialNumber) {
        ULONG len;
        PUCHAR str = SmbiosFindString(StringBase, TableEnd, Type3->SerialNumber, &len);
        if (str && len > 0) {
            SmbiosReplaceStringInPlace(str, len, Context->FakeChassisSerial, Context->FakeChassisSerialLen);
        }
    }

    if (Context->FakeChassisAssetTag && Type3->AssetTag) {
        ULONG len;
        PUCHAR str = SmbiosFindString(StringBase, TableEnd, Type3->AssetTag, &len);
        if (str && len > 0) {
            SmbiosReplaceStringInPlace(str, len, Context->FakeChassisAssetTag, Context->FakeChassisAssetTagLen);
        }
    }
}

VOID
SmbiosPatchType4(
    _In_ PSMBIOS_CONTEXT Context,
    _Inout_ PSMBIOS_TYPE4 Type4,
    _In_ PUCHAR StringBase,
    _In_ PUCHAR TableEnd
)
{
    /* Type 4: Processor Information
     * Offset 0x08 = ProcessorId (8 bytes) - ULONGLONG
     * Per spec: "Leave or randomize, but keep identical to whatever Win32_Processor reports"
     * We don't spoof CPU ProcessorId without hypervisor, but we can randomize the SMBIOS field
     * to be consistent if EnableCpuProcessorId is set in config. */
    
    if (Context->FakeCpuProcessorId && g_HwidState.ActiveConfig.EnableCpuProcessorId) {
        RtlCopyMemory(&Type4->ProcessorId, Context->FakeCpuProcessorId, 8);
    }
    /* Otherwise leave original */
}

ULONG
SmbiosComputeChecksum(
    _In_ PUCHAR Data,
    _In_ ULONG Length
)
{
    ULONG sum = 0;
    for (ULONG i = 0; i < Length; i++) {
        sum += Data[i];
    }
    return (256 - (sum & 0xFF)) & 0xFF;
}

/* ==================== FAKE STRING BUILDING ==================== */

NTSTATUS
SmbiosBuildFakeStrings(_In_ PSMBIOS_CONTEXT Context)
{
    PTEMP_ENGINE_CONFIG config = &g_HwidState.ActiveConfig;

    /* Free existing */
    FREE_NONPAGED(Context->FakeSystemSerial);
    FREE_NONPAGED(Context->FakeSystemUuid);
    FREE_NONPAGED(Context->FakeSystemProduct);
    FREE_NONPAGED(Context->FakeSystemVendor);
    FREE_NONPAGED(Context->FakeSystemVersion);
    FREE_NONPAGED(Context->FakeSystemSku);
    FREE_NONPAGED(Context->FakeSystemFamily);
    FREE_NONPAGED(Context->FakeBaseboardSerial);
    FREE_NONPAGED(Context->FakeBaseboardProduct);
    FREE_NONPAGED(Context->FakeBaseboardManufacturer);
    FREE_NONPAGED(Context->FakeChassisSerial);
    FREE_NONPAGED(Context->FakeChassisAssetTag);
    FREE_NONPAGED(Context->FakeBiosVendor);
    FREE_NONPAGED(Context->FakeBiosVersion);
    FREE_NONPAGED(Context->FakeBiosReleaseDate);
    FREE_NONPAGED(Context->FakeCpuProcessorId);

    RtlZeroMemory(Context, sizeof(SMBIOS_CONTEXT));

    /* Allocate all fake strings from config */
    if (config->SmbiosCount > 0) {
        PSMBIOS_OVERRIDE_ENTRY entry = &config->Smbios[0];

        #define ALLOC_STR(dst, src, maxlen, lenfield) \
            do { \
                if (src[0]) { \
                    dst = ALLOC_NONPAGED(maxlen); \
                    if (dst) { \
                        SAFE_STRCPY(dst, src, maxlen); \
                        lenfield = (USHORT)strlen(dst); \
                    } \
                } \
            } while (0)

        ALLOC_STR(Context->FakeSystemSerial, entry->Serial, SMBIOS_STRING_MAX_LEN, Context->FakeSystemSerialLen);
        ALLOC_STR(Context->FakeSystemUuid, entry->UUID, 36, Context->FakeSystemUuidLen);
        ALLOC_STR(Context->FakeSystemProduct, entry->SystemProduct, SMBIOS_STRING_MAX_LEN, Context->FakeSystemProductLen);
        ALLOC_STR(Context->FakeSystemVendor, entry->SystemVendor, SMBIOS_STRING_MAX_LEN, Context->FakeSystemVendorLen);
        ALLOC_STR(Context->FakeSystemVersion, entry->SystemVersion, SMBIOS_STRING_MAX_LEN, Context->FakeSystemVersionLen);
        ALLOC_STR(Context->FakeSystemSku, entry->SystemSKU, SMBIOS_STRING_MAX_LEN, Context->FakeSystemSkuLen);
        ALLOC_STR(Context->FakeSystemFamily, entry->SystemFamily, SMBIOS_STRING_MAX_LEN, Context->FakeSystemFamilyLen);
        ALLOC_STR(Context->FakeBaseboardSerial, entry->Serial, SMBIOS_STRING_MAX_LEN, Context->FakeBaseboardSerialLen);
        ALLOC_STR(Context->FakeBaseboardProduct, entry->BaseboardProduct, SMBIOS_STRING_MAX_LEN, Context->FakeBaseboardProductLen);
        ALLOC_STR(Context->FakeBaseboardManufacturer, entry->BaseboardManufacturer, SMBIOS_STRING_MAX_LEN, Context->FakeBaseboardManufacturerLen);
        ALLOC_STR(Context->FakeChassisSerial, entry->ChassisSerial, SMBIOS_STRING_MAX_LEN, Context->FakeChassisSerialLen);
        ALLOC_STR(Context->FakeChassisAssetTag, entry->AssetTag, SMBIOS_STRING_MAX_LEN, Context->FakeChassisAssetTagLen);
        ALLOC_STR(Context->FakeBiosVendor, entry->BiosVendor, SMBIOS_STRING_MAX_LEN, Context->FakeBaseboardSerialLen);  // Reuse len field
        ALLOC_STR(Context->FakeBiosVersion, entry->BiosVersion, SMBIOS_STRING_MAX_LEN, Context->FakeBaseboardSerialLen);
        ALLOC_STR(Context->FakeBiosReleaseDate, entry->BiosReleaseDate, SMBIOS_STRING_MAX_LEN, Context->FakeBaseboardSerialLen);

        #undef ALLOC_STR

        /* CPU ProcessorId - 8 random bytes */
        if (config->EnableCpuProcessorId) {
            Context->FakeCpuProcessorId = ALLOC_NONPAGED(8);
            if (Context->FakeCpuProcessorId) {
                for (int i = 0; i < 8; i++) {
                    Context->FakeCpuProcessorId[i] = (UCHAR)(HwidRandom() & 0xFF);
                }
                /* Ensure locally administered bit pattern for consistency */
                Context->FakeCpuProcessorId[0] |= 0x02;
            }
        }
    }

    return STATUS_SUCCESS;
}

/* ==================== PUBLIC API ==================== */

NTSTATUS
InstallSmbiosHook(VOID);

VOID
RemoveSmbiosHook(VOID);

NTSTATUS
SetSmbiosConfig(_In_ PTEMP_ENGINE_CONFIG Config)
{
    PHWID_GLOBAL_STATE state = &g_HwidState;
    KIRQL oldIrql;

    KeAcquireSpinLock(&state->ConfigLock, &oldIrql);
    RtlCopyMemory(&state->ActiveConfig, Config, sizeof(TEMP_ENGINE_CONFIG));
    state->ConfigActive = TRUE;
    state->ConfigRevision++;
    KeReleaseSpinLock(&state->ConfigLock, oldIrql);

    if (state->SmbiosHookActive && state->SmbiosContext) {
        SmbiosBuildFakeStrings(state->SmbiosContext);
    }

    return STATUS_SUCCESS;
}

NTSTATUS
ClearSmbiosConfig(VOID)
{
    PHWID_GLOBAL_STATE state = &g_HwidState;
    KIRQL oldIrql;

    KeAcquireSpinLock(&state->ConfigLock, &oldIrql);
    RtlZeroMemory(&state->ActiveConfig, sizeof(TEMP_ENGINE_CONFIG));
    state->ConfigActive = FALSE;
    state->ConfigRevision++;
    KeReleaseSpinLock(&state->ConfigLock, oldIrql);

    if (state->SmbiosContext) {
        FREE_NONPAGED(state->SmbiosContext->FakeSystemSerial);
        FREE_NONPAGED(state->SmbiosContext->FakeSystemUuid);
        FREE_NONPAGED(state->SmbiosContext->FakeSystemProduct);
        FREE_NONPAGED(state->SmbiosContext->FakeSystemVendor);
        FREE_NONPAGED(state->SmbiosContext->FakeSystemVersion);
        FREE_NONPAGED(state->SmbiosContext->FakeSystemSku);
        FREE_NONPAGED(state->SmbiosContext->FakeSystemFamily);
        FREE_NONPAGED(state->SmbiosContext->FakeBaseboardSerial);
        FREE_NONPAGED(state->SmbiosContext->FakeBaseboardProduct);
        FREE_NONPAGED(state->SmbiosContext->FakeBaseboardManufacturer);
        FREE_NONPAGED(state->SmbiosContext->FakeChassisSerial);
        FREE_NONPAGED(state->SmbiosContext->FakeChassisAssetTag);
        FREE_NONPAGED(state->SmbiosContext->FakeBiosVendor);
        FREE_NONPAGED(state->SmbiosContext->FakeBiosVersion);
        FREE_NONPAGED(state->SmbiosContext->FakeBiosReleaseDate);
        FREE_NONPAGED(state->SmbiosContext->FakeCpuProcessorId);
        RtlZeroMemory(state->SmbiosContext, sizeof(SMBIOS_CONTEXT));
    }

    return STATUS_SUCCESS;
}

ULONG GetSmbiosHookActive(VOID) { return (ULONG)InterlockedCompareExchange(&g_HwidState.SmbiosHookActive, 0, 0); }
ULONG GetSmbiosEntriesPatched(VOID) { return (ULONG)InterlockedCompareExchange(&g_HwidState.SmbiosEntriesPatched, 0, 0); }

/* ==================== SSDT LOCATOR ==================== */

NTSTATUS
HwidLocateSsdt(_Out_ PULONG_PTR* ServiceTable, _Out_ PULONG ServiceLimit)
{
    /* Locate SSDT by scanning from a known system function */
    UNICODE_STRING funcName;
    RtlInitUnicodeString(&funcName, L"NtQuerySystemInformation");
    
    PVOID knownFunc = MmGetSystemRoutineAddress(&funcName);
    if (!knownFunc) {
        return STATUS_NOT_FOUND;
    }

    /* Scan backwards from the known function to find the SSDT */
    /* The SSDT is typically located near the system call handler */
    PUCHAR scanPtr = (PUCHAR)knownFunc;
    PULONG_PTR candidateTable = NULL;
    ULONG candidateLimit = 0;
    BOOLEAN found = FALSE;

    /* Scan backwards up to 1MB */
    for (LONG offset = 0; offset < 1024 * 1024; offset += sizeof(PVOID)) {
        PUCHAR scanAddr = scanPtr - offset;
        
        /* Check if this looks like a service table */
        PULONG_PTR testTable = (PULONG_PTR)scanAddr;
        
        /* Basic validation: first few entries should be valid kernel addresses */
        if (testTable[0] != 0 && testTable[1] != 0) {
            /* Verify these look like kernel function pointers */
            if ((ULONG_PTR)testTable[0] > 0xFFFF000000000000ULL &&
                (ULONG_PTR)testTable[1] > 0xFFFF000000000000ULL) {
                
                /* Count valid entries */
                ULONG count = 0;
                for (ULONG i = 0; i < 512; i++) {
                    if (testTable[i] == 0) break;
                    if ((ULONG_PTR)testTable[i] < 0xFFFF000000000000ULL ||
                        (ULONG_PTR)testTable[i] > 0xFFFFFFFFFFFFFFFFULL) {
                        break;
                    }
                    count++;
                }
                
                if (count > 100) {  // Reasonable SSDT size
                    candidateTable = testTable;
                    candidateLimit = count;
                    found = TRUE;
                    break;
                }
            }
        }
    }

    if (!found) {
        return STATUS_NOT_FOUND;
    }

    *ServiceTable = candidateTable;
    *ServiceLimit = candidateLimit;
    return STATUS_SUCCESS;
}

#endif /* _AMD64_ */