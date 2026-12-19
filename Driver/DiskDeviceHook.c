#include "SharedContract.h"
#include "SharedState.h"

#if defined(_AMD64_)

#include <ntstrsafe.h>

/* ==================== IOCTL DEFINITIONS ==================== */

#ifndef IOCTL_STORAGE_QUERY_PROPERTY
#define IOCTL_STORAGE_QUERY_PROPERTY CTL_CODE(FILE_DEVICE_UNKNOWN, 0x0090, METHOD_BUFFERED, FILE_READ_ACCESS)
#endif

#ifndef IOCTL_STORAGE_PROTOCOL_COMMAND
#define IOCTL_STORAGE_PROTOCOL_COMMAND CTL_CODE(FILE_DEVICE_UNKNOWN, 0x00C0, METHOD_BUFFERED, FILE_READ_ACCESS | FILE_WRITE_ACCESS)
#endif

#ifndef IOCTL_SCSI_MINIPORT
#define IOCTL_SCSI_MINIPORT CTL_CODE(FILE_DEVICE_UNKNOWN, 0x0081, METHOD_BUFFERED, FILE_READ_ACCESS | FILE_WRITE_ACCESS)
#endif

#ifndef IOCTL_SCSI_PASS_THROUGH
#define IOCTL_SCSI_PASS_THROUGH CTL_CODE(FILE_DEVICE_UNKNOWN, 0x0082, METHOD_BUFFERED, FILE_READ_ACCESS | FILE_WRITE_ACCESS)
#endif

#ifndef IOCTL_SCSI_PASS_THROUGH_DIRECT
#define IOCTL_SCSI_PASS_THROUGH_DIRECT CTL_CODE(FILE_DEVICE_UNKNOWN, 0x0083, METHOD_BUFFERED, FILE_READ_ACCESS | FILE_WRITE_ACCESS)
#endif

#ifndef IOCTL_ATA_PASS_THROUGH
#define IOCTL_ATA_PASS_THROUGH CTL_CODE(FILE_DEVICE_UNKNOWN, 0x0095, METHOD_BUFFERED, FILE_READ_ACCESS | FILE_WRITE_ACCESS)
#endif

#ifndef IOCTL_ATA_PASS_THROUGH_DIRECT
#define IOCTL_ATA_PASS_THROUGH_DIRECT CTL_CODE(FILE_DEVICE_UNKNOWN, 0x0096, METHOD_BUFFERED, FILE_READ_ACCESS | FILE_WRITE_ACCESS)
#endif

#ifndef StorageDeviceProperty
#define StorageDeviceProperty 0
#endif

#ifndef StorageAdapterProperty
#define StorageAdapterProperty 1
#endif

#ifndef STATUS_DEVICE_NOT_FOUND
#define STATUS_DEVICE_NOT_FOUND ((NTSTATUS)0xC00000ABL)
#endif

/* ==================== STRUCTURE DEFINITIONS ==================== */

#pragma warning(push)
#pragma warning(disable: 4201)

typedef struct _STORAGE_PROPERTY_QUERY {
    union {
        struct {
            ULONG PropertyId;
            ULONG QueryType;
        } Generic;
        struct {
            ULONG PropertyId;
            ULONG AccessMode;
        } Device;
        struct {
            ULONG PropertyId;
            ULONG VendorId;
        } VendorSpecific;
    };
} STORAGE_PROPERTY_QUERY, *PSTORAGE_PROPERTY_QUERY;

typedef struct _STORAGE_DEVICE_DESCRIPTOR {
    ULONG Version;
    ULONG Size;
    UCHAR DeviceType;
    UCHAR DeviceTypeModifier;
    BOOLEAN RemovableMedia;
    BOOLEAN CommandQueueing;
    ULONG VendorIdOffset;
    ULONG ProductIdOffset;
    ULONG ProductRevisionOffset;
    ULONG SerialNumberOffset;
    ULONG BusType;
    ULONG RawPropertiesLength;
    UCHAR RawProperties[1];
} STORAGE_DEVICE_DESCRIPTOR, *PSTORAGE_DEVICE_DESCRIPTOR;

typedef struct _STORAGE_ADAPTER_DESCRIPTOR {
    ULONG Version;
    ULONG Size;
    ULONG MaximumTransferLength;
    ULONG MaximumPhysicalPages;
    ULONG AlignmentMask;
    BOOLEAN AdapterUsesPio;
    BOOLEAN AdapterScansDown;
    BOOLEAN CommandQueueing;
    BOOLEAN AcceleratedTransfer;
    UCHAR BusType;
    USHORT BusMajorVersion;
    USHORT BusMinorVersion;
} STORAGE_ADAPTER_DESCRIPTOR, *PSTORAGE_ADAPTER_DESCRIPTOR;

#pragma warning(pop)

/* NVMe Structures */
typedef struct _NVME_IDENTIFY_CONTROLLER {
    UCHAR Reserved0[4];
    UCHAR SN[20];          // Serial Number (bytes 4-23)
    UCHAR MN[40];          // Model Number (bytes 24-63)
    UCHAR FR[8];           // Firmware Revision (bytes 64-71)
    UCHAR Reserved1[4096 - 72];
} NVME_IDENTIFY_CONTROLLER, *PNVME_IDENTIFY_CONTROLLER;

typedef struct _STORAGE_PROTOCOL_COMMAND {
    ULONG Version;
    ULONG Length;
    ULONG ProtocolType;
    ULONG Flags;
    ULONG ReturnStatus;
    ULONG ErrorCode;
    ULONG Reserved[2];
    ULONG DataLength;
    ULONG DataOffset;
    ULONG Reserved2[4];
} STORAGE_PROTOCOL_COMMAND, *PSTORAGE_PROTOCOL_COMMAND;

#define STORAGE_PROTOCOL_TYPE_NVME 3
#define NVME_DATA_TYPE_IDENTIFY 2
#define NVME_IDENTIFY_CNS_CONTROLLER 1

/* SCSI Structures */
typedef struct _SCSI_PASS_THROUGH {
    USHORT Length;
    UCHAR ScsiStatus;
    UCHAR PathId;
    UCHAR TargetId;
    UCHAR Lun;
    UCHAR CdbLength;
    UCHAR SenseInfoLength;
    UCHAR DataIn;
    ULONG DataTransferLength;
    ULONG TimeOutValue;
    PVOID DataBuffer;
    ULONG SenseInfoOffset;
    UCHAR Cdb[16];
} SCSI_PASS_THROUGH, *PSCSI_PASS_THROUGH;

typedef struct _SCSI_PASS_THROUGH_DIRECT {
    USHORT Length;
    UCHAR ScsiStatus;
    UCHAR PathId;
    UCHAR TargetId;
    UCHAR Lun;
    UCHAR CdbLength;
    UCHAR SenseInfoLength;
    UCHAR DataIn;
    ULONG DataTransferLength;
    ULONG TimeOutValue;
    PVOID DataBuffer;
    ULONG SenseInfoOffset;
    UCHAR Cdb[16];
} SCSI_PASS_THROUGH_DIRECT, *PSCSI_PASS_THROUGH_DIRECT;

/* SMART */
#define SMART_RCV_DRIVE_DATA 0x7C088

typedef struct _SENDCMDOUTPARAMS {
    ULONG cBufferSize;
    UCHAR DriverStatus;
    UCHAR bBuffer[1];
} SENDCMDOUTPARAMS, *PSENDCMDOUTPARAMS;

/* ATA Pass Through */
typedef struct _ATA_PASS_THROUGH_EX {
    USHORT Length;
    USHORT AtaFlags;
    UCHAR PathId;
    UCHAR TargetId;
    UCHAR Lun;
    UCHAR ReservedAsUchar;
    ULONG DataTransferLength;
    ULONG TimeOutValue;
    PVOID DataBuffer;
    PVOID Reserved;
    UCHAR CurrentTaskFile[8];
    UCHAR PreviousTaskFile[8];
} ATA_PASS_THROUGH_EX, *PATA_PASS_THROUGH_EX;

/* ==================== COMPLETION ROUTINE CONTEXT ==================== */

typedef struct _DISK_COMPLETION_CONTEXT {
    PDISK_DEVICE_CONTEXT DeviceContext;
    ULONG IoctlCode;
    PVOID SystemBuffer;
    PMDL MdlAddress;
    PVOID UserBuffer;
    ULONG OutputBufferLength;
    BOOLEAN IsMdl;
    UCHAR Reserved[3];
} DISK_COMPLETION_CONTEXT, *PDISK_COMPLETION_CONTEXT;

/* ==================== FORWARD DECLARATIONS ==================== */

NTSTATUS DiskAttachToDevice(_In_ PUNICODE_STRING DeviceName, _In_ PDISK_DEVICE_CONTEXT Context);
VOID DiskDetachFromDevice(_In_ PDISK_DEVICE_CONTEXT Context);
NTSTATUS DiskBuildFakeStrings(_In_ PDISK_DEVICE_CONTEXT Context, _In_ PDISK_OVERRIDE_ENTRY ConfigEntry);
VOID DiskFreeFakeStrings(_In_ PDISK_DEVICE_CONTEXT Context);

NTSTATUS DiskDeviceControlCompletion(_In_ PDEVICE_OBJECT DeviceObject, _In_ PIRP Irp, _In_ PVOID Context);
NTSTATUS DiskReadCompletion(_In_ PDEVICE_OBJECT DeviceObject, _In_ PIRP Irp, _In_ PVOID Context);
NTSTATUS DiskInternalDeviceControlCompletion(_In_ PDEVICE_OBJECT DeviceObject, _In_ PIRP Irp, _In_ PVOID Context);

VOID DiskPatchStorageDeviceDescriptor(_In_ PDISK_DEVICE_CONTEXT Context, _Inout_ PVOID Buffer, _In_ ULONG BufferSize);
VOID DiskPatchStorageAdapterDescriptor(_In_ PDISK_DEVICE_CONTEXT Context, _Inout_ PVOID Buffer, _In_ ULONG BufferSize);
VOID DiskPatchNvmeIdentifyController(_In_ PDISK_DEVICE_CONTEXT Context, _Inout_ PVOID Buffer, _In_ ULONG BufferSize);
VOID DiskPatchSmartData(_In_ PDISK_DEVICE_CONTEXT Context, _Inout_ PVOID Buffer, _In_ ULONG BufferSize);
VOID DiskPatchScsiPassThrough(_In_ PDISK_DEVICE_CONTEXT Context, _Inout_ PVOID Buffer, _In_ ULONG BufferSize, _In_ BOOLEAN IsDirect);
VOID DiskPatchAtaPassThrough(_In_ PDISK_DEVICE_CONTEXT Context, _Inout_ PVOID Buffer, _In_ ULONG BufferSize, _In_ BOOLEAN IsDirect);
VOID DiskPatchMbrSignature(_In_ PDISK_DEVICE_CONTEXT Context, _Inout_ PVOID Buffer, _In_ ULONG BufferSize, _In_ PLARGE_INTEGER ByteOffset, _In_ ULONG Length);

ULONG DiskComputeAtaChecksum(_In_ PUCHAR IdentifyData);
ULONG DiskComputeNvmeChecksum(_In_ PUCHAR IdentifyData, _In_ ULONG Length);
VOID DiskSpacePadSerial(_Inout_ PCHAR Serial, _In_ ULONG MaxLen);
VOID DiskSpacePadModel(_Inout_ PCHAR Model, _In_ ULONG MaxLen);

/* ==================== DISPATCH ROUTINES ==================== */

NTSTATUS
DiskHookedDeviceControl(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PIRP Irp
)
{
    NONPAGED_CODE();

    PDISK_DEVICE_CONTEXT ctx = (PDISK_DEVICE_CONTEXT)DeviceObject->DeviceExtension;
    PIO_STACK_LOCATION irpSp = IoGetCurrentIrpStackLocation(Irp);
    ULONG ioctlCode = irpSp->Parameters.DeviceIoControl.IoControlCode;

    /* Only hook specific IOCTLs, forward rest */
    BOOLEAN shouldHook = FALSE;
    
    switch (ioctlCode) {
        case IOCTL_STORAGE_QUERY_PROPERTY:
        case IOCTL_STORAGE_PROTOCOL_COMMAND:
        case IOCTL_SCSI_MINIPORT:
        case IOCTL_SCSI_PASS_THROUGH:
        case IOCTL_SCSI_PASS_THROUGH_DIRECT:
        case IOCTL_ATA_PASS_THROUGH:
        case IOCTL_ATA_PASS_THROUGH_DIRECT:
            shouldHook = TRUE;
            break;
        default:
            shouldHook = FALSE;
            break;
    }

    if (!shouldHook || ctx == NULL || !ctx->Attached) {
        if (ctx && ctx->OriginalDeviceControl) {
            return ctx->OriginalDeviceControl(DeviceObject, Irp);
        }
        IoSkipCurrentIrpStackLocation(Irp);
        return IoCallDriver(ctx ? ctx->LowerDeviceObject : DeviceObject, Irp);
    }

    /* Allocate completion context */
    PDISK_COMPLETION_CONTEXT compCtx = ALLOC_NONPAGED(sizeof(DISK_COMPLETION_CONTEXT));
    if (!compCtx) {
        if (ctx->OriginalDeviceControl) {
            return ctx->OriginalDeviceControl(DeviceObject, Irp);
        }
        IoSkipCurrentIrpStackLocation(Irp);
        return IoCallDriver(ctx->LowerDeviceObject, Irp);
    }

    compCtx->DeviceContext = ctx;
    compCtx->IoctlCode = ioctlCode;
    compCtx->SystemBuffer = Irp->AssociatedIrp.SystemBuffer;
    compCtx->MdlAddress = Irp->MdlAddress;
    compCtx->UserBuffer = Irp->UserBuffer;
    compCtx->OutputBufferLength = irpSp->Parameters.DeviceIoControl.OutputBufferLength;
    compCtx->IsMdl = (Irp->MdlAddress != NULL);

    /* Set completion routine */
    IoCopyCurrentIrpStackLocationToNext(Irp);
    IoSetCompletionRoutine(Irp, DiskDeviceControlCompletion, compCtx, TRUE, TRUE, TRUE);

    HwidIncrementActiveIrps();
    return ctx->OriginalDeviceControl ? ctx->OriginalDeviceControl(DeviceObject, Irp) : 
           IoCallDriver(ctx->LowerDeviceObject, Irp);
}

NTSTATUS
DiskHookedRead(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PIRP Irp
)
{
    NONPAGED_CODE();

    PDISK_DEVICE_CONTEXT ctx = (PDISK_DEVICE_CONTEXT)DeviceObject->DeviceExtension;
    PIO_STACK_LOCATION irpSp = IoGetCurrentIrpStackLocation(Irp);

    /* Only patch PhysicalDrive reads at offset 0 */
    if (!ctx || !ctx->Attached || !ctx->IsPhysicalDrive) {
        if (ctx && ctx->OriginalRead) {
            return ctx->OriginalRead(DeviceObject, Irp);
        }
        IoSkipCurrentIrpStackLocation(Irp);
        return IoCallDriver(ctx ? ctx->LowerDeviceObject : DeviceObject, Irp);
    }

    PLARGE_INTEGER byteOffset = &irpSp->Parameters.Read.ByteOffset;
    ULONG length = irpSp->Parameters.Read.Length;

    if (byteOffset->QuadPart != 0 || length < 512) {
        if (ctx->OriginalRead) {
            return ctx->OriginalRead(DeviceObject, Irp);
        }
        IoSkipCurrentIrpStackLocation(Irp);
        return IoCallDriver(ctx->LowerDeviceObject, Irp);
    }

    /* Allocate completion context */
    PDISK_COMPLETION_CONTEXT compCtx = ALLOC_NONPAGED(sizeof(DISK_COMPLETION_CONTEXT));
    if (!compCtx) {
        if (ctx->OriginalRead) {
            return ctx->OriginalRead(DeviceObject, Irp);
        }
        IoSkipCurrentIrpStackLocation(Irp);
        return IoCallDriver(ctx->LowerDeviceObject, Irp);
    }

    compCtx->DeviceContext = ctx;
    compCtx->IoctlCode = 0;  // Not an IOCTL
    compCtx->SystemBuffer = Irp->AssociatedIrp.SystemBuffer;
    compCtx->MdlAddress = Irp->MdlAddress;
    compCtx->UserBuffer = Irp->UserBuffer;
    compCtx->OutputBufferLength = length;
    compCtx->IsMdl = (Irp->MdlAddress != NULL);

    IoCopyCurrentIrpStackLocationToNext(Irp);
    IoSetCompletionRoutine(Irp, DiskReadCompletion, compCtx, TRUE, TRUE, TRUE);

    HwidIncrementActiveIrps();
    return ctx->OriginalRead ? ctx->OriginalRead(DeviceObject, Irp) : 
           IoCallDriver(ctx->LowerDeviceObject, Irp);
}

NTSTATUS
DiskHookedInternalDeviceControl(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PIRP Irp
)
{
    NONPAGED_CODE();

    PDISK_DEVICE_CONTEXT ctx = (PDISK_DEVICE_CONTEXT)DeviceObject->DeviceExtension;
    PIO_STACK_LOCATION irpSp = IoGetCurrentIrpStackLocation(Irp);
    ULONG ioctlCode = irpSp->Parameters.DeviceIoControl.IoControlCode;

    /* Forward all internal device controls, but patch in completion if needed */
    if (!ctx || !ctx->Attached) {
        if (ctx && ctx->OriginalInternalDeviceControl) {
            return ctx->OriginalInternalDeviceControl(DeviceObject, Irp);
        }
        IoSkipCurrentIrpStackLocation(Irp);
        return IoCallDriver(ctx ? ctx->LowerDeviceObject : DeviceObject, Irp);
    }

    /* Check if this is an IOCTL we care about */
    BOOLEAN shouldHook = FALSE;
    switch (ioctlCode) {
        case IOCTL_SCSI_PASS_THROUGH:
        case IOCTL_SCSI_PASS_THROUGH_DIRECT:
        case IOCTL_ATA_PASS_THROUGH:
        case IOCTL_ATA_PASS_THROUGH_DIRECT:
            shouldHook = TRUE;
            break;
    }

    if (!shouldHook) {
        if (ctx->OriginalInternalDeviceControl) {
            return ctx->OriginalInternalDeviceControl(DeviceObject, Irp);
        }
        IoSkipCurrentIrpStackLocation(Irp);
        return IoCallDriver(ctx->LowerDeviceObject, Irp);
    }

    PDISK_COMPLETION_CONTEXT compCtx = ALLOC_NONPAGED(sizeof(DISK_COMPLETION_CONTEXT));
    if (!compCtx) {
        if (ctx->OriginalInternalDeviceControl) {
            return ctx->OriginalInternalDeviceControl(DeviceObject, Irp);
        }
        IoSkipCurrentIrpStackLocation(Irp);
        return IoCallDriver(ctx->LowerDeviceObject, Irp);
    }

    compCtx->DeviceContext = ctx;
    compCtx->IoctlCode = ioctlCode;
    compCtx->SystemBuffer = Irp->AssociatedIrp.SystemBuffer;
    compCtx->MdlAddress = Irp->MdlAddress;
    compCtx->UserBuffer = Irp->UserBuffer;
    compCtx->OutputBufferLength = irpSp->Parameters.DeviceIoControl.OutputBufferLength;
    compCtx->IsMdl = (Irp->MdlAddress != NULL);

    IoCopyCurrentIrpStackLocationToNext(Irp);
    IoSetCompletionRoutine(Irp, DiskInternalDeviceControlCompletion, compCtx, TRUE, TRUE, TRUE);

    HwidIncrementActiveIrps();
    return ctx->OriginalInternalDeviceControl ? ctx->OriginalInternalDeviceControl(DeviceObject, Irp) : 
           IoCallDriver(ctx->LowerDeviceObject, Irp);
}

/* ==================== COMPLETION ROUTINES ==================== */

NTSTATUS
DiskDeviceControlCompletion(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PIRP Irp,
    _In_ PVOID Context
)
{
    UNREFERENCED_PARAMETER(DeviceObject);

    PDISK_COMPLETION_CONTEXT compCtx = (PDISK_COMPLETION_CONTEXT)Context;
    PDISK_DEVICE_CONTEXT ctx = compCtx->DeviceContext;

    if (NT_SUCCESS(Irp->IoStatus.Status) && Irp->IoStatus.Information > 0 && ctx && ctx->Attached) {
        PVOID buffer = NULL;
        ULONG bufferSize = (ULONG)Irp->IoStatus.Information;

        /* Get the output buffer */
        if (compCtx->IsMdl && compCtx->MdlAddress) {
            buffer = MmGetSystemAddressForMdlSafe(compCtx->MdlAddress, NormalPagePriority | MdlMappingNoExecute);
        } else if (compCtx->SystemBuffer) {
            buffer = compCtx->SystemBuffer;
        } else if (compCtx->UserBuffer && Irp->RequestorMode == UserMode) {
            /* METHOD_NEITHER - probe and lock */
            __try {
                ProbeForWrite(compCtx->UserBuffer, compCtx->OutputBufferLength, 1);
                buffer = compCtx->UserBuffer;
            } __except (EXCEPTION_EXECUTE_HANDLER) {
                buffer = NULL;
            }
        }

        if (buffer) {
            switch (compCtx->IoctlCode) {
                case IOCTL_STORAGE_QUERY_PROPERTY: {
                    PSTORAGE_PROPERTY_QUERY query = (PSTORAGE_PROPERTY_QUERY)buffer;
                    if (query->Generic.PropertyId == StorageDeviceProperty) {
                        DiskPatchStorageDeviceDescriptor(ctx, buffer, bufferSize);
                    } else if (query->Generic.PropertyId == StorageAdapterProperty) {
                        DiskPatchStorageAdapterDescriptor(ctx, buffer, bufferSize);
                    }
                    InterlockedIncrement(&g_HwidState.DiskIoctlHits);
                    InterlockedIncrement(&ctx->IoctlHitCount);
                    break;
                }
                case IOCTL_STORAGE_PROTOCOL_COMMAND: {
                    PSTORAGE_PROTOCOL_COMMAND cmd = (PSTORAGE_PROTOCOL_COMMAND)buffer;
                    if (cmd->ProtocolType == STORAGE_PROTOCOL_TYPE_NVME &&
                        cmd->DataLength >= sizeof(NVME_IDENTIFY_CONTROLLER)) {
                        PUCHAR dataPtr = (PUCHAR)buffer + cmd->DataOffset;
                        DiskPatchNvmeIdentifyController(ctx, dataPtr, cmd->DataLength);
                    }
                    InterlockedIncrement(&g_HwidState.DiskIoctlHits);
                    InterlockedIncrement(&ctx->IoctlHitCount);
                    break;
                }
                case IOCTL_SCSI_MINIPORT: {
                    /* SMART_RCV_DRIVE_DATA - patch inside bBuffer */
                    PSENDCMDOUTPARAMS smartOut = (PSENDCMDOUTPARAMS)buffer;
                    if (smartOut->cBufferSize >= 512) {
                        DiskPatchSmartData(ctx, smartOut->bBuffer, smartOut->cBufferSize);
                    }
                    InterlockedIncrement(&g_HwidState.DiskIoctlHits);
                    InterlockedIncrement(&ctx->IoctlHitCount);
                    break;
                }
            }
        }
    }

    HwidDecrementActiveIrps();
    FREE_NONPAGED(compCtx);

    if (Irp->PendingReturned) {
        IoMarkIrpPending(Irp);
    }
    return STATUS_SUCCESS;
}

NTSTATUS
DiskReadCompletion(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PIRP Irp,
    _In_ PVOID Context
)
{
    UNREFERENCED_PARAMETER(DeviceObject);

    PDISK_COMPLETION_CONTEXT compCtx = (PDISK_COMPLETION_CONTEXT)Context;
    PDISK_DEVICE_CONTEXT ctx = compCtx->DeviceContext;

    if (NT_SUCCESS(Irp->IoStatus.Status) && Irp->IoStatus.Information >= 512 && ctx && ctx->Attached) {
        PVOID buffer = NULL;

        if (compCtx->IsMdl && compCtx->MdlAddress) {
            buffer = MmGetSystemAddressForMdlSafe(compCtx->MdlAddress, NormalPagePriority | MdlMappingNoExecute);
        } else if (compCtx->SystemBuffer) {
            buffer = compCtx->SystemBuffer;
        } else if (compCtx->UserBuffer && Irp->RequestorMode == UserMode) {
            __try {
                ProbeForWrite(compCtx->UserBuffer, compCtx->OutputBufferLength, 1);
                buffer = compCtx->UserBuffer;
            } __except (EXCEPTION_EXECUTE_HANDLER) {
                buffer = NULL;
            }
        }

        if (buffer) {
            PIO_STACK_LOCATION irpSp = IoGetCurrentIrpStackLocation(Irp);
            DiskPatchMbrSignature(ctx, buffer, (ULONG)Irp->IoStatus.Information, 
                                  &irpSp->Parameters.Read.ByteOffset, irpSp->Parameters.Read.Length);
            InterlockedIncrement(&g_HwidState.DiskIoctlHits);
            InterlockedIncrement(&ctx->IoctlHitCount);
        }
    }

    HwidDecrementActiveIrps();
    FREE_NONPAGED(compCtx);

    if (Irp->PendingReturned) {
        IoMarkIrpPending(Irp);
    }
    return STATUS_SUCCESS;
}

NTSTATUS
DiskInternalDeviceControlCompletion(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PIRP Irp,
    _In_ PVOID Context
)
{
    UNREFERENCED_PARAMETER(DeviceObject);

    PDISK_COMPLETION_CONTEXT compCtx = (PDISK_COMPLETION_CONTEXT)Context;
    PDISK_DEVICE_CONTEXT ctx = compCtx->DeviceContext;

    if (NT_SUCCESS(Irp->IoStatus.Status) && Irp->IoStatus.Information > 0 && ctx && ctx->Attached) {
        PVOID buffer = NULL;
        ULONG bufferSize = (ULONG)Irp->IoStatus.Information;

        if (compCtx->IsMdl && compCtx->MdlAddress) {
            buffer = MmGetSystemAddressForMdlSafe(compCtx->MdlAddress, NormalPagePriority | MdlMappingNoExecute);
        } else if (compCtx->SystemBuffer) {
            buffer = compCtx->SystemBuffer;
        } else if (compCtx->UserBuffer && Irp->RequestorMode == UserMode) {
            __try {
                ProbeForWrite(compCtx->UserBuffer, compCtx->OutputBufferLength, 1);
                buffer = compCtx->UserBuffer;
            } __except (EXCEPTION_EXECUTE_HANDLER) {
                buffer = NULL;
            }
        }

        if (buffer) {
            switch (compCtx->IoctlCode) {
                case IOCTL_SCSI_PASS_THROUGH:
                    DiskPatchScsiPassThrough(ctx, buffer, bufferSize, FALSE);
                    break;
                case IOCTL_SCSI_PASS_THROUGH_DIRECT:
                    DiskPatchScsiPassThrough(ctx, buffer, bufferSize, TRUE);
                    break;
                case IOCTL_ATA_PASS_THROUGH:
                    DiskPatchAtaPassThrough(ctx, buffer, bufferSize, FALSE);
                    break;
                case IOCTL_ATA_PASS_THROUGH_DIRECT:
                    DiskPatchAtaPassThrough(ctx, buffer, bufferSize, TRUE);
                    break;
            }
            InterlockedIncrement(&g_HwidState.DiskIoctlHits);
            InterlockedIncrement(&ctx->IoctlHitCount);
        }
    }

    HwidDecrementActiveIrps();
    FREE_NONPAGED(compCtx);

    if (Irp->PendingReturned) {
        IoMarkIrpPending(Irp);
    }
    return STATUS_SUCCESS;
}

/* ==================== PATCHING ROUTINES ==================== */

VOID
DiskPatchStorageDeviceDescriptor(
    _In_ PDISK_DEVICE_CONTEXT Context,
    _Inout_ PVOID Buffer,
    _In_ ULONG BufferSize
)
{
    if (!Context || !Context->FakeSerial || !Context->FakeModel || BufferSize < sizeof(STORAGE_PROPERTY_QUERY) + sizeof(STORAGE_DEVICE_DESCRIPTOR))
        return;

    PSTORAGE_PROPERTY_QUERY query = (PSTORAGE_PROPERTY_QUERY)Buffer;
    if (query->Generic.PropertyId != StorageDeviceProperty)
        return;

    PSTORAGE_DEVICE_DESCRIPTOR desc = (PSTORAGE_DEVICE_DESCRIPTOR)((PUCHAR)Buffer + sizeof(STORAGE_PROPERTY_QUERY));
    
    if (desc->SerialNumberOffset == 0 || desc->ProductIdOffset == 0)
        return;

    PCHAR serialPtr = (PCHAR)Buffer + desc->SerialNumberOffset;
    PCHAR modelPtr = (PCHAR)Buffer + desc->ProductIdOffset;
    PCHAR revPtr = (desc->ProductRevisionOffset > 0) ? (PCHAR)Buffer + desc->ProductRevisionOffset : NULL;

    /* Check bounds */
    if ((ULONG_PTR)serialPtr >= (ULONG_PTR)Buffer + BufferSize ||
        (ULONG_PTR)modelPtr >= (ULONG_PTR)Buffer + BufferSize)
        return;

    /* Calculate available space for each string */
    ULONG serialAvail = BufferSize - desc->SerialNumberOffset;
    ULONG modelAvail = (desc->SerialNumberOffset > desc->ProductIdOffset) ? 
                       desc->SerialNumberOffset - desc->ProductIdOffset : 
                       BufferSize - desc->ProductIdOffset;
    ULONG revAvail = revPtr ? (BufferSize - desc->ProductRevisionOffset) : 0;

    /* Fake strings must be <= original length for in-place edit */
    if (Context->FakeSerialLen < serialAvail && Context->FakeModelLen < modelAvail) {
        /* In-place edit with NUL termination */
        RtlZeroMemory(serialPtr, serialAvail);
        RtlCopyMemory(serialPtr, Context->FakeSerial, Context->FakeSerialLen);
        
        RtlZeroMemory(modelPtr, modelAvail);
        RtlCopyMemory(modelPtr, Context->FakeModel, Context->FakeModelLen);
        
        if (revPtr && Context->FakeRevisionLen < revAvail) {
            RtlZeroMemory(revPtr, revAvail);
            RtlCopyMemory(revPtr, Context->FakeRevision, Context->FakeRevisionLen);
        }

        InterlockedIncrement(&g_HwidState.DiskEntriesPatched);
        InterlockedIncrement(&Context->EntriesPatched);
    }
    /* If fake is longer, we'd need to rebuild descriptor - skip for now (spec says fake <= original) */
}

VOID
DiskPatchStorageAdapterDescriptor(
    _In_ PDISK_DEVICE_CONTEXT Context,
    _Inout_ PVOID Buffer,
    _In_ ULONG BufferSize
)
{
    /* Adapter descriptor doesn't typically contain serial/model info we spoof */
    UNREFERENCED_PARAMETER(Context);
    UNREFERENCED_PARAMETER(Buffer);
    UNREFERENCED_PARAMETER(BufferSize);
}

VOID
DiskPatchNvmeIdentifyController(
    _In_ PDISK_DEVICE_CONTEXT Context,
    _Inout_ PVOID Buffer,
    _In_ ULONG BufferSize
)
{
    if (!Context || !Context->FakeSerial || !Context->FakeModel || BufferSize < sizeof(NVME_IDENTIFY_CONTROLLER))
        return;

    PNVME_IDENTIFY_CONTROLLER idCtrl = (PNVME_IDENTIFY_CONTROLLER)Buffer;

    /* SN: bytes 4-23 (20 bytes), space-padded */
    RtlZeroMemory(idCtrl->SN, 20);
    ULONG snCopy = Context->FakeSerialLen < 20 ? Context->FakeSerialLen : 20;
    RtlCopyMemory(idCtrl->SN, Context->FakeSerial, snCopy);
    if (snCopy < 20) {
        RtlFillMemory(idCtrl->SN + snCopy, 20 - snCopy, 0x20);
    }

    /* MN: bytes 24-63 (40 bytes), space-padded */
    RtlZeroMemory(idCtrl->MN, 40);
    ULONG mnCopy = Context->FakeModelLen < 40 ? Context->FakeModelLen : 40;
    RtlCopyMemory(idCtrl->MN, Context->FakeModel, mnCopy);
    if (mnCopy < 40) {
        RtlFillMemory(idCtrl->MN + mnCopy, 40 - mnCopy, 0x20);
    }

    /* FR: bytes 64-71 (8 bytes), space-padded */
    if (Context->FakeRevisionLen > 0) {
        RtlZeroMemory(idCtrl->FR, 8);
        ULONG frCopy = Context->FakeRevisionLen < 8 ? Context->FakeRevisionLen : 8;
        RtlCopyMemory(idCtrl->FR, Context->FakeRevision, frCopy);
        if (frCopy < 8) {
            RtlFillMemory(idCtrl->FR + frCopy, 8 - frCopy, 0x20);
        }
    }

    InterlockedIncrement(&g_HwidState.DiskEntriesPatched);
    InterlockedIncrement(&Context->EntriesPatched);
}

VOID
DiskPatchSmartData(
    _In_ PDISK_DEVICE_CONTEXT Context,
    _Inout_ PVOID Buffer,
    _In_ ULONG BufferSize
)
{
    if (!Context || !Context->FakeAtaIdentify || BufferSize < 512)
        return;

    /* SMART data returns ATA IDENTIFY in bBuffer */
    PUCHAR smartData = (PUCHAR)Buffer;
    
    /* Verify it looks like an ATA IDENTIFY (word 0 = 0x0040 or similar) */
    if (smartData[0] == 0x40 && smartData[1] == 0x00) {
        RtlCopyMemory(smartData, Context->FakeAtaIdentify, 512);
        InterlockedIncrement(&g_HwidState.DiskEntriesPatched);
        InterlockedIncrement(&Context->EntriesPatched);
    }
}

VOID
DiskPatchScsiPassThrough(
    _In_ PDISK_DEVICE_CONTEXT Context,
    _Inout_ PVOID Buffer,
    _In_ ULONG BufferSize,
    _In_ BOOLEAN IsDirect
)
{
    if (!Context || BufferSize < sizeof(SCSI_PASS_THROUGH))
        return;

    if (IsDirect) {
        PSCSI_PASS_THROUGH_DIRECT sptd = (PSCSI_PASS_THROUGH_DIRECT)Buffer;
        if (sptd->CdbLength >= 1 && sptd->DataTransferLength >= 512) {
            UCHAR opcode = sptd->Cdb[0];
            if (opcode == 0xEC || opcode == 0xA1) {  // ATA IDENTIFY or NVMe IDENTIFY
                PUCHAR dataBuf = (PUCHAR)sptd->DataBuffer;
                if (dataBuf) {
                    if (opcode == 0xEC && Context->FakeAtaIdentify) {
                        RtlCopyMemory(dataBuf, Context->FakeAtaIdentify, 512);
                    } else if (opcode == 0xA1 && Context->FakeNvmeIdentify) {
                        RtlCopyMemory(dataBuf, Context->FakeNvmeIdentify, 512);
                    }
                    InterlockedIncrement(&g_HwidState.DiskEntriesPatched);
                    InterlockedIncrement(&Context->EntriesPatched);
                }
            }
        }
    } else {
        PSCSI_PASS_THROUGH spt = (PSCSI_PASS_THROUGH)Buffer;
        if (spt->CdbLength >= 1 && spt->DataTransferLength >= 512) {
            UCHAR opcode = spt->Cdb[0];
            if (opcode == 0xEC || opcode == 0xA1) {
                PUCHAR dataBuf = (PUCHAR)spt->DataBuffer;
                if (dataBuf) {
                    if (opcode == 0xEC && Context->FakeAtaIdentify) {
                        RtlCopyMemory(dataBuf, Context->FakeAtaIdentify, 512);
                    } else if (opcode == 0xA1 && Context->FakeNvmeIdentify) {
                        RtlCopyMemory(dataBuf, Context->FakeNvmeIdentify, 512);
                    }
                    InterlockedIncrement(&g_HwidState.DiskEntriesPatched);
                    InterlockedIncrement(&Context->EntriesPatched);
                }
            }
        }
    }
}

VOID
DiskPatchAtaPassThrough(
    _In_ PDISK_DEVICE_CONTEXT Context,
    _Inout_ PVOID Buffer,
    _In_ ULONG BufferSize,
    _In_ BOOLEAN IsDirect
)
{
    if (!Context || !Context->FakeAtaIdentify || BufferSize < sizeof(ATA_PASS_THROUGH_EX))
        return;

    PATA_PASS_THROUGH_EX apt = (PATA_PASS_THROUGH_EX)Buffer;
    
    if (apt->CurrentTaskFile[0] == 0xEC && apt->DataTransferLength >= 512) {  // IDENTIFY DEVICE
        PUCHAR dataBuf = (PUCHAR)apt->DataBuffer;
        if (dataBuf) {
            RtlCopyMemory(dataBuf, Context->FakeAtaIdentify, 512);
            InterlockedIncrement(&g_HwidState.DiskEntriesPatched);
            InterlockedIncrement(&Context->EntriesPatched);
        }
    }
}

VOID
DiskPatchMbrSignature(
    _In_ PDISK_DEVICE_CONTEXT Context,
    _Inout_ PVOID Buffer,
    _In_ ULONG BufferSize,
    _In_ PLARGE_INTEGER ByteOffset,
    _In_ ULONG Length
)
{
    UNREFERENCED_PARAMETER(Length);

    if (!Context || BufferSize < 512 || ByteOffset->QuadPart != 0)
        return;

    /* Check for valid MBR signature (0x55AA at offset 0x1FE) */
    PUCHAR mbr = (PUCHAR)Buffer;
    if (mbr[0x1FE] != 0x55 || mbr[0x1FF] != 0xAA)
        return;

    /* Patch disk signature at offset 0x1B8 (4 bytes) */
    if (Context->FakeSerialLen >= 4) {
        /* Use first 4 bytes of fake serial as disk signature */
        ULONG newSig = 0;
        RtlCopyMemory(&newSig, Context->FakeSerial, 4);
        *(PULONG)(mbr + 0x1B8) = newSig;
        InterlockedIncrement(&g_HwidState.DiskEntriesPatched);
        InterlockedIncrement(&Context->EntriesPatched);
    }
}

/* ==================== UTILITY ROUTINES ==================== */

ULONG
DiskComputeAtaChecksum(
    _In_ PUCHAR IdentifyData
)
{
    ULONG sum = 0;
    for (ULONG i = 0; i < 255; i++) {
        sum += *(PUSHORT)(IdentifyData + i * 2);
    }
    return (0x10000 - (sum & 0xFFFF)) & 0xFFFF;
}

ULONG
DiskComputeNvmeChecksum(
    _In_ PUCHAR IdentifyData,
    _In_ ULONG Length
)
{
    ULONG sum = 0;
    for (ULONG i = 0; i < Length; i++) {
        sum += IdentifyData[i];
    }
    return (256 - (sum & 0xFF)) & 0xFF;
}

VOID
DiskSpacePadSerial(
    _Inout_ PCHAR Serial,
    _In_ ULONG MaxLen
)
{
    SIZE_T len = strlen(Serial);
    if (len < MaxLen) {
        RtlFillMemory(Serial + len, MaxLen - len, 0x20);
    }
}

VOID
DiskSpacePadModel(
    _Inout_ PCHAR Model,
    _In_ ULONG MaxLen
)
{
    SIZE_T len = strlen(Model);
    if (len < MaxLen) {
        RtlFillMemory(Model + len, MaxLen - len, 0x20);
    }
}

/* ==================== DEVICE ATTACHMENT ==================== */

NTSTATUS
DiskAttachToDevice(
    _In_ PUNICODE_STRING DeviceName,
    _In_ PDISK_DEVICE_CONTEXT Context
)
{
    NTSTATUS status;
    PDEVICE_OBJECT targetDevice = NULL;

    status = IoGetDeviceObjectPointer(DeviceName, FILE_READ_ATTRIBUTES, 
                                       (PFILE_OBJECT*)&targetDevice, NULL);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    /* Get the actual device object to attach to */
    PDEVICE_OBJECT realTarget = IoGetAttachedDeviceReference(targetDevice);
    ObDereferenceObject(targetDevice);

    if (!realTarget) {
        return STATUS_DEVICE_NOT_FOUND;
    }

    /* Create our device object */
    status = IoCreateDevice(g_HwidState.DriverObject,
                            sizeof(DISK_DEVICE_CONTEXT),
                            NULL,
                            realTarget->DeviceType,
                            0,
                            FALSE,
                            &Context->DeviceObject);
    if (!NT_SUCCESS(status)) {
        ObDereferenceObject(realTarget);
        return status;
    }

    Context->DeviceObject->Flags |= DO_BUFFERED_IO;
    Context->DeviceObject->Flags &= ~DO_DEVICE_INITIALIZING;

    /* Attach to the device stack */
    status = IoAttachDeviceToDeviceStackSafe(Context->DeviceObject, realTarget, &Context->LowerDeviceObject);
    if (!NT_SUCCESS(status)) {
        IoDeleteDevice(Context->DeviceObject);
        Context->DeviceObject = NULL;
        ObDereferenceObject(realTarget);
        return status;
    }

    Context->TargetDeviceObject = realTarget;
    Context->Attached = TRUE;

    /* Save original dispatch pointers */
    PDRIVER_OBJECT targetDriver = realTarget->DriverObject;
    Context->OriginalDeviceControl = targetDriver->MajorFunction[IRP_MJ_DEVICE_CONTROL];
    Context->OriginalRead = targetDriver->MajorFunction[IRP_MJ_READ];
    Context->OriginalInternalDeviceControl = targetDriver->MajorFunction[IRP_MJ_INTERNAL_DEVICE_CONTROL];

    /* Set our dispatch routines */
    Context->DeviceObject->DriverObject->MajorFunction[IRP_MJ_DEVICE_CONTROL] = DiskHookedDeviceControl;
    Context->DeviceObject->DriverObject->MajorFunction[IRP_MJ_READ] = DiskHookedRead;
    Context->DeviceObject->DriverObject->MajorFunction[IRP_MJ_INTERNAL_DEVICE_CONTROL] = DiskHookedInternalDeviceControl;

    ObDereferenceObject(realTarget);
    return STATUS_SUCCESS;
}

VOID
DiskDetachFromDevice(
    _In_ PDISK_DEVICE_CONTEXT Context
)
{
    if (!Context || !Context->Attached)
        return;

    /* Restore original dispatch */
    if (Context->TargetDeviceObject && Context->TargetDeviceObject->DriverObject) {
        PDRIVER_OBJECT targetDriver = Context->TargetDeviceObject->DriverObject;
        targetDriver->MajorFunction[IRP_MJ_DEVICE_CONTROL] = Context->OriginalDeviceControl;
        targetDriver->MajorFunction[IRP_MJ_READ] = Context->OriginalRead;
        targetDriver->MajorFunction[IRP_MJ_INTERNAL_DEVICE_CONTROL] = Context->OriginalInternalDeviceControl;
    }

    /* Detach and delete */
    if (Context->LowerDeviceObject) {
        IoDetachDevice(Context->LowerDeviceObject);
        Context->LowerDeviceObject = NULL;
    }

    if (Context->TargetDeviceObject) {
        ObDereferenceObject(Context->TargetDeviceObject);
        Context->TargetDeviceObject = NULL;
    }

    if (Context->DeviceObject) {
        IoDeleteDevice(Context->DeviceObject);
        Context->DeviceObject = NULL;
    }

    Context->Attached = FALSE;
    Context->OriginalDeviceControl = NULL;
    Context->OriginalRead = NULL;
    Context->OriginalInternalDeviceControl = NULL;
}

/* ==================== FAKE STRING BUILDING ==================== */

NTSTATUS
DiskBuildFakeStrings(
    _In_ PDISK_DEVICE_CONTEXT Context,
    _In_ PDISK_OVERRIDE_ENTRY ConfigEntry
)
{
    /* Free existing */
    DiskFreeFakeStrings(Context);

    /* Allocate fake strings in nonpaged pool */
    Context->FakeSerial = ALLOC_NONPAGED(48);
    Context->FakeModel = ALLOC_NONPAGED(48);
    Context->FakeRevision = ALLOC_NONPAGED(48);

    if (!Context->FakeSerial || !Context->FakeModel || !Context->FakeRevision) {
        DiskFreeFakeStrings(Context);
        return STATUS_INSUFFICIENT_RESOURCES;
    }

    RtlZeroMemory(Context->FakeSerial, 48);
    RtlZeroMemory(Context->FakeModel, 48);
    RtlZeroMemory(Context->FakeRevision, 48);

    /* Copy fake strings from config */
    if (ConfigEntry->FakeSerial[0]) {
        SAFE_STRCPY(Context->FakeSerial, ConfigEntry->FakeSerial, 48);
        Context->FakeSerialLen = (USHORT)strlen(Context->FakeSerial);
    }

    if (ConfigEntry->FakeModel[0]) {
        SAFE_STRCPY(Context->FakeModel, ConfigEntry->FakeModel, 48);
        Context->FakeModelLen = (USHORT)strlen(Context->FakeModel);
    }

    /* Generate revision if not provided */
    if (ConfigEntry->FakeSerial[0] && !ConfigEntry->FakeModel[0]) {
        /* Use part of serial as revision */
        SAFE_STRCPY(Context->FakeRevision, Context->FakeSerial, 48);
    }
    Context->FakeRevisionLen = (USHORT)strlen(Context->FakeRevision);

    /* Pre-build ATA IDENTIFY (512 bytes) */
    Context->FakeAtaIdentify = ALLOC_NONPAGED(512);
    if (Context->FakeAtaIdentify) {
        RtlZeroMemory(Context->FakeAtaIdentify, 512);
        
        /* Word 0: General configuration */
        *(PUSHORT)(Context->FakeAtaIdentify + 0) = 0x0040;
        
        /* Word 10-19: Serial Number (20 bytes, space-padded) */
        PCHAR ataSerial = (PCHAR)(Context->FakeAtaIdentify + 20);
        RtlFillMemory(ataSerial, 20, 0x20);
        if (Context->FakeSerialLen > 0) {
            ULONG copyLen = Context->FakeSerialLen < 20 ? Context->FakeSerialLen : 20;
            RtlCopyMemory(ataSerial, Context->FakeSerial, copyLen);
        }
        
        /* Word 23-26: Firmware Revision (8 bytes) */
        PCHAR ataRev = (PCHAR)(Context->FakeAtaIdentify + 46);
        RtlFillMemory(ataRev, 8, 0x20);
        if (Context->FakeRevisionLen > 0) {
            ULONG copyLen = Context->FakeRevisionLen < 8 ? Context->FakeRevisionLen : 8;
            RtlCopyMemory(ataRev, Context->FakeRevision, copyLen);
        }
        
        /* Word 27-46: Model Number (40 bytes, space-padded) */
        PCHAR ataModel = (PCHAR)(Context->FakeAtaIdentify + 54);
        RtlFillMemory(ataModel, 40, 0x20);
        if (Context->FakeModelLen > 0) {
            ULONG copyLen = Context->FakeModelLen < 40 ? Context->FakeModelLen : 40;
            RtlCopyMemory(ataModel, Context->FakeModel, copyLen);
        }

        /* Recompute checksum (word 255) */
        *(PUSHORT)(Context->FakeAtaIdentify + 510) = (USHORT)DiskComputeAtaChecksum(Context->FakeAtaIdentify);
        
        Context->HasAtaIdentify = TRUE;
    }

    /* Pre-build NVMe Identify Controller (4096 bytes) */
    Context->FakeNvmeIdentify = ALLOC_NONPAGED(4096);
    if (Context->FakeNvmeIdentify) {
        RtlZeroMemory(Context->FakeNvmeIdentify, 4096);
        
        PNVME_IDENTIFY_CONTROLLER nvme = (PNVME_IDENTIFY_CONTROLLER)Context->FakeNvmeIdentify;
        
        /* SN: bytes 4-23 */
        RtlFillMemory(nvme->SN, 20, 0x20);
        if (Context->FakeSerialLen > 0) {
            ULONG copyLen = Context->FakeSerialLen < 20 ? Context->FakeSerialLen : 20;
            RtlCopyMemory(nvme->SN, Context->FakeSerial, copyLen);
        }
        
        /* MN: bytes 24-63 */
        RtlFillMemory(nvme->MN, 40, 0x20);
        if (Context->FakeModelLen > 0) {
            ULONG copyLen = Context->FakeModelLen < 40 ? Context->FakeModelLen : 40;
            RtlCopyMemory(nvme->MN, Context->FakeModel, copyLen);
        }
        
        /* FR: bytes 64-71 */
        RtlFillMemory(nvme->FR, 8, 0x20);
        if (Context->FakeRevisionLen > 0) {
            ULONG copyLen = Context->FakeRevisionLen < 8 ? Context->FakeRevisionLen : 8;
            RtlCopyMemory(nvme->FR, Context->FakeRevision, copyLen);
        }
        
        Context->HasNvmeIdentify = TRUE;
    }

    return STATUS_SUCCESS;
}

VOID
DiskFreeFakeStrings(
    _In_ PDISK_DEVICE_CONTEXT Context
)
{
    FREE_NONPAGED(Context->FakeSerial);
    FREE_NONPAGED(Context->FakeModel);
    FREE_NONPAGED(Context->FakeRevision);
    FREE_NONPAGED(Context->FakeAtaIdentify);
    FREE_NONPAGED(Context->FakeNvmeIdentify);
    
    Context->FakeSerialLen = 0;
    Context->FakeModelLen = 0;
    Context->FakeRevisionLen = 0;
    Context->HasAtaIdentify = FALSE;
    Context->HasNvmeIdentify = FALSE;
}

/* ==================== PUBLIC API ==================== */

NTSTATUS
InstallDiskHooks(VOID)
{
    NTSTATUS status;
    PHWID_GLOBAL_STATE state = &g_HwidState;
    PTEMP_ENGINE_CONFIG config = &state->ActiveConfig;

    if (InterlockedCompareExchange(&state->DiskHooksActive, 1, 0) != 0) {
        return STATUS_ALREADY_COMMITTED;
    }

    /* Allocate device context array */
    state->MaxDiskDevices = MAX_DISK_DEVICES;
    state->DiskDevices = ALLOC_NONPAGED(sizeof(DISK_DEVICE_CONTEXT) * state->MaxDiskDevices);
    if (!state->DiskDevices) {
        InterlockedExchange(&state->DiskHooksActive, 0);
        return STATUS_INSUFFICIENT_RESOURCES;
    }
    RtlZeroMemory(state->DiskDevices, sizeof(DISK_DEVICE_CONTEXT) * state->MaxDiskDevices);

    /* Build list of device names to attach to */
    UNICODE_STRING deviceNames[] = {
        RTL_CONSTANT_STRING(L"\\Device\\Harddisk0\\DR0"),
        RTL_CONSTANT_STRING(L"\\Device\\Harddisk1\\DR1"),
        RTL_CONSTANT_STRING(L"\\Device\\Harddisk2\\DR2"),
        RTL_CONSTANT_STRING(L"\\Device\\Harddisk3\\DR3"),
        RTL_CONSTANT_STRING(L"\\Device\\Harddisk4\\DR4"),
        RTL_CONSTANT_STRING(L"\\Device\\Harddisk5\\DR5"),
        RTL_CONSTANT_STRING(L"\\Device\\Harddisk6\\DR6"),
        RTL_CONSTANT_STRING(L"\\Device\\Harddisk7\\DR7"),
        RTL_CONSTANT_STRING(L"\\Device\\HarddiskVolume1"),
        RTL_CONSTANT_STRING(L"\\Device\\HarddiskVolume2"),
        RTL_CONSTANT_STRING(L"\\Device\\HarddiskVolume3"),
        RTL_CONSTANT_STRING(L"\\Device\\HarddiskVolume4"),
        RTL_CONSTANT_STRING(L"\\Device\\HarddiskVolume5"),
        RTL_CONSTANT_STRING(L"\\Device\\HarddiskVolume6"),
        RTL_CONSTANT_STRING(L"\\Device\\HarddiskVolume7"),
        RTL_CONSTANT_STRING(L"\\Device\\HarddiskVolume8"),
        RTL_CONSTANT_STRING(L"\\Device\\HarddiskVolume9"),
        RTL_CONSTANT_STRING(L"\\Device\\HarddiskVolume10"),
    };

    ULONG attachedCount = 0;

    for (ULONG i = 0; i < ARRAYSIZE(deviceNames) && attachedCount < state->MaxDiskDevices; i++) {
        PDISK_DEVICE_CONTEXT ctx = &state->DiskDevices[attachedCount];
        
        status = DiskAttachToDevice(&deviceNames[i], ctx);
        if (NT_SUCCESS(status)) {
            /* Determine device type and match config */
            ctx->IsPhysicalDrive = (wcsstr(deviceNames[i].Buffer, L"Harddisk") && wcsstr(deviceNames[i].Buffer, L"DR")) != NULL;
            ctx->IsVolume = (wcsstr(deviceNames[i].Buffer, L"HarddiskVolume")) != NULL;
            
            /* Try to match with config entry by serial */
            for (ULONG j = 0; j < config->DiskCount && j < MAX_DISKS; j++) {
                if (config->Disks[j].MatchSerial[0]) {
                    /* In a real implementation, we'd query the actual serial here.
                     * For now, assign sequentially. */
                    if (j == attachedCount) {
                        DiskBuildFakeStrings(ctx, &config->Disks[j]);
                        break;
                    }
                }
            }
            
            /* If no specific config, use first entry */
            if (!ctx->FakeSerial && config->DiskCount > 0) {
                DiskBuildFakeStrings(ctx, &config->Disks[0]);
            }
            
            attachedCount++;
        }
    }

    state->DiskDeviceCount = attachedCount;

    DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL,
        "[HWIDTempEngine] Disk hooks installed: %lu devices attached\n", attachedCount);

    return STATUS_SUCCESS;
}

VOID
RemoveDiskHooks(VOID)
{
    PHWID_GLOBAL_STATE state = &g_HwidState;

    if (InterlockedCompareExchange(&state->DiskHooksActive, 0, 1) == 0) {
        return;  // Not active
    }

    /* Detach all devices */
    for (ULONG i = 0; i < state->DiskDeviceCount; i++) {
        DiskDetachFromDevice(&state->DiskDevices[i]);
        DiskFreeFakeStrings(&state->DiskDevices[i]);
    }

    FREE_NONPAGED(state->DiskDevices);
    state->DiskDevices = NULL;
    state->DiskDeviceCount = 0;
    state->MaxDiskDevices = 0;

    DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL,
        "[HWIDTempEngine] Disk hooks removed\n");
}

NTSTATUS
SetDiskConfig(_In_ PTEMP_ENGINE_CONFIG Config)
{
    PHWID_GLOBAL_STATE state = &g_HwidState;
    KIRQL oldIrql;

    KeAcquireSpinLock(&state->ConfigLock, &oldIrql);
    RtlCopyMemory(&state->ActiveConfig, Config, sizeof(TEMP_ENGINE_CONFIG));
    state->ConfigActive = TRUE;
    state->ConfigRevision++;
    KeReleaseSpinLock(&state->ConfigLock, oldIrql);

    /* Rebuild fake strings for attached devices */
    if (state->DiskHooksActive) {
        for (ULONG i = 0; i < state->DiskDeviceCount && i < Config->DiskCount; i++) {
            DiskBuildFakeStrings(&state->DiskDevices[i], &Config->Disks[i]);
        }
    }

    return STATUS_SUCCESS;
}

NTSTATUS
ClearDiskConfig(VOID)
{
    PHWID_GLOBAL_STATE state = &g_HwidState;
    KIRQL oldIrql;

    KeAcquireSpinLock(&state->ConfigLock, &oldIrql);
    RtlZeroMemory(&state->ActiveConfig, sizeof(TEMP_ENGINE_CONFIG));
    state->ConfigActive = FALSE;
    state->ConfigRevision++;
    KeReleaseSpinLock(&state->ConfigLock, oldIrql);

    if (state->DiskHooksActive) {
        for (ULONG i = 0; i < state->DiskDeviceCount; i++) {
            DiskFreeFakeStrings(&state->DiskDevices[i]);
        }
    }

    return STATUS_SUCCESS;
}

ULONG GetDiskHookActive(VOID) { return (ULONG)InterlockedCompareExchange(&g_HwidState.DiskHooksActive, 0, 0); }
ULONG GetDiskDevicesAttached(VOID) { return g_HwidState.DiskDeviceCount; }
ULONG GetDiskEntriesPatched(VOID) { return (ULONG)InterlockedCompareExchange(&g_HwidState.DiskEntriesPatched, 0, 0); }
ULONG GetDiskIoctlHitCount(VOID) { return (ULONG)InterlockedCompareExchange(&g_HwidState.DiskIoctlHits, 0, 0); }

#endif /* _AMD64_ */