#include "SharedContract.h"
#include "SharedState.h"

#if defined(_AMD64_)

#include <ntstrsafe.h>

/* ==================== EXTERNAL DECLARATIONS ==================== */

typedef struct _KSERVICE_TABLE_DESCRIPTOR {
    PULONG_PTR Base;
    PULONG Count;
    ULONG Limit;
    PUCHAR ArgumentTable;
} KSERVICE_TABLE_DESCRIPTOR, *PKSERVICE_TABLE_DESCRIPTOR;

extern KSERVICE_TABLE_DESCRIPTOR KeServiceDescriptorTable;

/* FS_INFORMATION_CLASS values */
#ifndef FILE_FS_VOLUME_INFORMATION
#define FILE_FS_VOLUME_INFORMATION 1
#endif

/* ==================== FORWARD DECLARATIONS ==================== */

NTSTATUS VolumeHookedQueryVolumeInformationFile(
    _In_ HANDLE FileHandle,
    _Out_ PIO_STATUS_BLOCK IoStatusBlock,
    _Out_ PVOID FsInformation,
    _In_ ULONG Length,
    _In_ FS_INFORMATION_CLASS FsInformationClass
);

NTSTATUS VolumeReadCompletion(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PIRP Irp,
    _In_ PVOID Context
);

VOID VolumePatchBootSector(
    _In_ PVOLUME_HOOK_CONTEXT Context,
    _Inout_ PUCHAR Buffer,
    _In_ ULONG BufferSize,
    _In_ PLARGE_INTEGER ByteOffset
);

BOOLEAN VolumeIsNtfs(_In_ PUCHAR BootSector);

/* ==================== VOLUME READ COMPLETION CONTEXT ==================== */

typedef struct _VOLUME_READ_CONTEXT {
    PVOLUME_HOOK_CONTEXT VolumeContext;
    PLARGE_INTEGER ByteOffset;
    ULONG Length;
} VOLUME_READ_CONTEXT, *PVOLUME_READ_CONTEXT;

/* ==================== SSDT HOOK FOR NTQUERYVOLUMEINFORMATIONFILE ==================== */

NTSTATUS
InstallVolumeHook(VOID)
{
    PHWID_GLOBAL_STATE state = &g_HwidState;
    PVOLUME_HOOK_CONTEXT ctx = state->VolumeContext;

    if (!ctx) {
        return STATUS_UNSUCCESSFUL;
    }

    if (InterlockedCompareExchange(&state->VolumeHookActive, 1, 0) != 0) {
        return STATUS_ALREADY_COMMITTED;
    }

    UNICODE_STRING funcName;
    RtlInitUnicodeString(&funcName, L"NtQueryVolumeInformationFile");
    
    PVOID originalFunc = MmGetSystemRoutineAddress(&funcName);
    if (!originalFunc) {
        InterlockedExchange(&state->VolumeHookActive, 0);
        return STATUS_NOT_FOUND;
    }

    PULONG_PTR serviceTable = NULL;
    ULONG serviceLimit = 0;
    NTSTATUS ssdtStatus = HwidLocateSsdt(&serviceTable, &serviceLimit);
    if (!NT_SUCCESS(ssdtStatus)) {
        InterlockedExchange(&state->VolumeHookActive, 0);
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
        InterlockedExchange(&state->VolumeHookActive, 0);
        return STATUS_NOT_FOUND;
    }

    ctx->OriginalNtQueryVolumeInformationFile = originalFunc;
    ctx->SsdtIndex = ssdtIndex;
    
    KIRQL oldIrql = KeRaiseIrqlToDpcLevel();
    __writecr0(__readcr0() & ~0x10000);
    
    serviceTable[ssdtIndex] = (ULONG_PTR)VolumeHookedQueryVolumeInformationFile;
    
    __writecr0(__readcr0() | 0x10000);
    KeLowerIrql(oldIrql);

    ctx->SsdtHooked = TRUE;

    DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL,
        "[HWIDTempEngine] Volume SSDT hook installed at index %lu\n", ssdtIndex);

    return STATUS_SUCCESS;
}

VOID
RemoveVolumeHook(VOID)
{
    PHWID_GLOBAL_STATE state = &g_HwidState;
    PVOLUME_HOOK_CONTEXT ctx = state->VolumeContext;

    if (!ctx || !ctx->SsdtHooked) {
        return;
    }

    if (InterlockedCompareExchange(&state->VolumeHookActive, 0, 1) == 0) {
        return;
    }

    PULONG_PTR serviceTable = NULL;
    ULONG serviceLimit = 0;
    NTSTATUS ssdtStatus = HwidLocateSsdt(&serviceTable, &serviceLimit);
    if (!NT_SUCCESS(ssdtStatus) || serviceTable == NULL) {
        return;
    }
    
    KIRQL oldIrql = KeRaiseIrqlToDpcLevel();
    __writecr0(__readcr0() & ~0x10000);
    
    serviceTable[ctx->SsdtIndex] = (ULONG_PTR)ctx->OriginalNtQueryVolumeInformationFile;
    
    __writecr0(__readcr0() | 0x10000);
    KeLowerIrql(oldIrql);

    ctx->SsdtHooked = FALSE;
    ctx->OriginalNtQueryVolumeInformationFile = NULL;

    DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL,
        "[HWIDTempEngine] Volume SSDT hook removed\n");
}

/* ==================== HOOKED FUNCTION ==================== */

NTSTATUS
VolumeHookedQueryVolumeInformationFile(
    _In_ HANDLE FileHandle,
    _Out_ PIO_STATUS_BLOCK IoStatusBlock,
    _Out_ PVOID FsInformation,
    _In_ ULONG Length,
    _In_ FS_INFORMATION_CLASS FsInformationClass
)
{
    NONPAGED_CODE();

    PHWID_GLOBAL_STATE state = &g_HwidState;
    PVOLUME_HOOK_CONTEXT ctx = state->VolumeContext;

    if (FsInformationClass != FILE_FS_VOLUME_INFORMATION ||
        !ctx || !ctx->SsdtHooked || HwidIsUnloading()) {
        typedef NTSTATUS (*ORIG_FUNC)(HANDLE, PIO_STATUS_BLOCK, PVOID, ULONG, FS_INFORMATION_CLASS);
        return ((ORIG_FUNC)ctx->OriginalNtQueryVolumeInformationFile)(
            FileHandle, IoStatusBlock, FsInformation, Length, FsInformationClass);
    }

    typedef NTSTATUS (*ORIG_FUNC)(HANDLE, PIO_STATUS_BLOCK, PVOID, ULONG, FS_INFORMATION_CLASS);
    NTSTATUS status = ((ORIG_FUNC)ctx->OriginalNtQueryVolumeInformationFile)(
        FileHandle, IoStatusBlock, FsInformation, Length, FsInformationClass);

    if (NT_SUCCESS(status) && FsInformation && Length >= sizeof(FILE_FS_VOLUME_INFORMATION)) {
        PFILE_FS_VOLUME_INFORMATION volInfo = (PFILE_FS_VOLUME_INFORMATION)FsInformation;
        
        for (ULONG i = 0; i < ctx->VolumeOverrideCount; i++) {
            if (ctx->VolumeOverrides[i].Active) {
                if (volInfo->VolumeSerialNumber == ctx->VolumeOverrides[i].FakeSerial32) {
                    break;
                }
                
                if (i == 0) {
                    volInfo->VolumeSerialNumber = ctx->VolumeOverrides[i].FakeSerial32;
                    InterlockedIncrement(&g_HwidState.VolumeEntriesPatched);
                    break;
                }
            }
        }
    }

    return status;
}

/* ==================== VOLUME DEVICE READ HOOK ==================== */

NTSTATUS
VolumeHookReadDispatch(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PIRP Irp
)
{
    NONPAGED_CODE();

    PDISK_DEVICE_CONTEXT diskCtx = (PDISK_DEVICE_CONTEXT)DeviceObject->DeviceExtension;
    PIO_STACK_LOCATION irpSp = IoGetCurrentIrpStackLocation(Irp);

    if (!diskCtx || !diskCtx->Attached || !diskCtx->IsVolume) {
        if (diskCtx && diskCtx->OriginalRead) {
            return diskCtx->OriginalRead(DeviceObject, Irp);
        }
        IoSkipCurrentIrpStackLocation(Irp);
        return IoCallDriver(diskCtx ? diskCtx->LowerDeviceObject : DeviceObject, Irp);
    }

    PLARGE_INTEGER byteOffset = &irpSp->Parameters.Read.ByteOffset;
    ULONG length = irpSp->Parameters.Read.Length;

    if (byteOffset->QuadPart != 0 || length < 512) {
        if (diskCtx->OriginalRead) {
            return diskCtx->OriginalRead(DeviceObject, Irp);
        }
        IoSkipCurrentIrpStackLocation(Irp);
        return IoCallDriver(diskCtx->LowerDeviceObject, Irp);
    }

    PVOLUME_READ_CONTEXT volCtx = ALLOC_NONPAGED(sizeof(VOLUME_READ_CONTEXT));
    if (!volCtx) {
        if (diskCtx->OriginalRead) {
            return diskCtx->OriginalRead(DeviceObject, Irp);
        }
        IoSkipCurrentIrpStackLocation(Irp);
        return IoCallDriver(diskCtx->LowerDeviceObject, Irp);
    }

    volCtx->VolumeContext = g_HwidState.VolumeContext;
    volCtx->ByteOffset = byteOffset;
    volCtx->Length = length;

    IoCopyCurrentIrpStackLocationToNext(Irp);
    IoSetCompletionRoutine(Irp, VolumeReadCompletion, volCtx, TRUE, TRUE, TRUE);

    HwidIncrementActiveIrps();
    return diskCtx->OriginalRead ? diskCtx->OriginalRead(DeviceObject, Irp) : 
           IoCallDriver(diskCtx->LowerDeviceObject, Irp);
}

NTSTATUS
VolumeReadCompletion(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PIRP Irp,
    _In_ PVOID Context
)
{
    UNREFERENCED_PARAMETER(DeviceObject);

    PVOLUME_READ_CONTEXT volCtx = (PVOLUME_READ_CONTEXT)Context;
    PVOLUME_HOOK_CONTEXT ctx = volCtx->VolumeContext;

    if (NT_SUCCESS(Irp->IoStatus.Status) && Irp->IoStatus.Information >= 512 && ctx) {
        PVOID buffer = NULL;

        if (Irp->MdlAddress) {
            buffer = MmGetSystemAddressForMdlSafe(Irp->MdlAddress, NormalPagePriority | MdlMappingNoExecute);
        } else if (Irp->AssociatedIrp.SystemBuffer) {
            buffer = Irp->AssociatedIrp.SystemBuffer;
        } else if (Irp->UserBuffer && Irp->RequestorMode == UserMode) {
            __try {
                ProbeForWrite(Irp->UserBuffer, volCtx->Length, 1);
                buffer = Irp->UserBuffer;
            } __except (EXCEPTION_EXECUTE_HANDLER) {
                buffer = NULL;
            }
        }

        if (buffer) {
            VolumePatchBootSector(ctx, buffer, (ULONG)Irp->IoStatus.Information, volCtx->ByteOffset);
            InterlockedIncrement(&g_HwidState.VolumeEntriesPatched);
        }
    }

    HwidDecrementActiveIrps();
    FREE_NONPAGED(volCtx);

    if (Irp->PendingReturned) {
        IoMarkIrpPending(Irp);
    }
    return STATUS_SUCCESS;
}

/* ==================== BOOT SECTOR PATCHING ==================== */

VOID
VolumePatchBootSector(
    _In_ PVOLUME_HOOK_CONTEXT Context,
    _Inout_ PUCHAR Buffer,
    _In_ ULONG BufferSize,
    _In_ PLARGE_INTEGER ByteOffset
)
{
    UNREFERENCED_PARAMETER(ByteOffset);

    if (!Context || BufferSize < 512)
        return;

    if (!VolumeIsNtfs(Buffer))
        return;

    for (ULONG i = 0; i < Context->VolumeOverrideCount; i++) {
        if (Context->VolumeOverrides[i].Active) {
            *(PULONG)(Buffer + 0x48) = Context->VolumeOverrides[i].FakeSerial32;
            InterlockedIncrement(&g_HwidState.VolumeEntriesPatched);
            break;
        }
    }
}

BOOLEAN
VolumeIsNtfs(_In_ PUCHAR BootSector)
{
    if (!BootSector) return FALSE;
    
    return (BootSector[0x03] == 'N' &&
            BootSector[0x04] == 'T' &&
            BootSector[0x05] == 'F' &&
            BootSector[0x06] == 'S' &&
            BootSector[0x07] == ' ' &&
            BootSector[0x08] == ' ' &&
            BootSector[0x09] == ' ' &&
            BootSector[0x0A] == ' ');
}

/* ==================== OVERRIDE BUILDING ==================== */

NTSTATUS
VolumeBuildOverrides(_In_ PVOLUME_HOOK_CONTEXT Context)
{
    PTEMP_ENGINE_CONFIG config = &g_HwidState.ActiveConfig;
    
    for (ULONG i = 0; i < config->VolumeSerialCount && i < MAX_VOLUMES; i++) {
        if (config->VolumeSerials[i].VolumeRoot[0]) {
            Context->VolumeOverrides[i].VolumeRoot.Buffer = ALLOC_NONPAGED(128);
            if (Context->VolumeOverrides[i].VolumeRoot.Buffer) {
                RtlInitUnicodeString(&Context->VolumeOverrides[i].VolumeRoot, config->VolumeSerials[i].VolumeRoot);
            }
            Context->VolumeOverrides[i].FakeSerial32 = config->VolumeSerials[i].Serial32;
            Context->VolumeOverrides[i].Active = TRUE;
            Context->VolumeOverrideCount++;
        }
    }
    
    return STATUS_SUCCESS;
}

VOID
VolumeFreeOverrides(_In_ PVOLUME_HOOK_CONTEXT Context)
{
    for (ULONG i = 0; i < Context->VolumeOverrideCount; i++) {
        FREE_NONPAGED(Context->VolumeOverrides[i].VolumeRoot.Buffer);
        RtlZeroMemory(&Context->VolumeOverrides[i], sizeof(Context->VolumeOverrides[0]));
    }
    Context->VolumeOverrideCount = 0;
}

/* ==================== PUBLIC API ==================== */

NTSTATUS
InstallVolumeHook(VOID);

VOID
RemoveVolumeHook(VOID);

NTSTATUS
SetVolumeConfig(_In_ PTEMP_ENGINE_CONFIG Config)
{
    PHWID_GLOBAL_STATE state = &g_HwidState;
    KIRQL oldIrql;

    KeAcquireSpinLock(&state->ConfigLock, &oldIrql);
    RtlCopyMemory(&state->ActiveConfig, Config, sizeof(TEMP_ENGINE_CONFIG));
    state->ConfigActive = TRUE;
    state->ConfigRevision++;
    KeReleaseSpinLock(&state->ConfigLock, oldIrql);

    if (state->VolumeHookActive && state->VolumeContext) {
        VolumeFreeOverrides(state->VolumeContext);
        VolumeBuildOverrides(state->VolumeContext);
    }

    return STATUS_SUCCESS;
}

NTSTATUS
ClearVolumeConfig(VOID)
{
    PHWID_GLOBAL_STATE state = &g_HwidState;
    KIRQL oldIrql;

    KeAcquireSpinLock(&state->ConfigLock, &oldIrql);
    RtlZeroMemory(&state->ActiveConfig, sizeof(TEMP_ENGINE_CONFIG));
    state->ConfigActive = FALSE;
    state->ConfigRevision++;
    KeReleaseSpinLock(&state->ConfigLock, oldIrql);

    if (state->VolumeContext) {
        VolumeFreeOverrides(state->VolumeContext);
    }

    return STATUS_SUCCESS;
}

ULONG GetVolumeHookActive(VOID) { return (ULONG)InterlockedCompareExchange(&g_HwidState.VolumeHookActive, 0, 0); }
ULONG GetVolumeEntriesPatched(VOID) { return (ULONG)InterlockedCompareExchange(&g_HwidState.VolumeEntriesPatched, 0, 0); }

#endif /* _AMD64_ */