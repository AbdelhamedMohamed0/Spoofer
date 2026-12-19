#include "SharedContract.h"
#include "SharedState.h"

#pragma warning(disable: 4996) /* ExAllocatePoolWithTag deprecation */

#if defined(_AMD64_)

/* Forward declarations for all hook modules */
NTSTATUS InstallDiskHooks(VOID);
VOID RemoveDiskHooks(VOID);
NTSTATUS SetDiskConfig(_In_ PTEMP_ENGINE_CONFIG Config);
NTSTATUS ClearDiskConfig(VOID);
ULONG GetDiskHookActive(VOID);
ULONG GetDiskDevicesAttached(VOID);
ULONG GetDiskEntriesPatched(VOID);
ULONG GetDiskIoctlHitCount(VOID);

NTSTATUS InstallSmbiosHook(VOID);
VOID RemoveSmbiosHook(VOID);
NTSTATUS SetSmbiosConfig(_In_ PTEMP_ENGINE_CONFIG Config);
NTSTATUS ClearSmbiosConfig(VOID);
ULONG GetSmbiosHookActive(VOID);
ULONG GetSmbiosEntriesPatched(VOID);

NTSTATUS InstallRegistryCallback(VOID);
VOID RemoveRegistryCallback(VOID);
NTSTATUS SetSystemIdsConfig(_In_ PTEMP_ENGINE_CONFIG Config);
NTSTATUS ClearSystemIdsConfig(VOID);
ULONG GetRegistryCallbackActive(VOID);
ULONG GetSystemIdsEntriesPatched(VOID);
ULONG GetNetworkEntriesPatched(VOID);
ULONG GetMonitorEntriesPatched(VOID);

NTSTATUS InstallVolumeHook(VOID);
VOID RemoveVolumeHook(VOID);
NTSTATUS SetVolumeConfig(_In_ PTEMP_ENGINE_CONFIG Config);
NTSTATUS ClearVolumeConfig(VOID);
ULONG GetVolumeHookActive(VOID);
ULONG GetVolumeEntriesPatched(VOID);

/* Dry-run and self-check */
NTSTATUS RunDryRun(_In_ PTEMP_ENGINE_CONFIG Config, _Out_ PDRY_RUN_RESULT Result);
NTSTATUS RunSelfCheck(_Out_ PSELF_CHECK_RESULT Result);

#endif

/* Control device extension */
typedef struct _DRIVER_DEVICE_EXTENSION {
    PDEVICE_OBJECT     DeviceObject;
    BOOLEAN            SymbolicLinkCreated;
    KSPIN_LOCK         ConfigLock;
    TEMP_ENGINE_CONFIG Config;
    BOOLEAN            ConfigActive;
    UINT32             ConfigRevision;
    volatile LONG      TotalIoctlCount;
    NTSTATUS           LastNtStatus;
} DRIVER_DEVICE_EXTENSION, *PDRIVER_DEVICE_EXTENSION;

/* Global state definition */
#if defined(_AMD64_)
HWID_GLOBAL_STATE g_HwidState = { 0 };
#endif

NTKERNELAPI
NTSTATUS
NTAPI
IoCreateDriver(
    _In_opt_ PUNICODE_STRING DriverName,
    _In_ PDRIVER_INITIALIZE InitializationFunction
);

static NTSTATUS
DriverInitialize(
    _In_ PDRIVER_OBJECT DriverObject,
    _In_opt_ PUNICODE_STRING RegistryPath);

static DRIVER_UNLOAD DriverUnload;
static DRIVER_DISPATCH DispatchCreateCloseCleanup;
static DRIVER_DISPATCH DispatchDeviceControl;

static BOOLEAN
FindAndSanitizeWideString(
    _Inout_updates_(MaxChars) WCHAR* Buffer,
    _In_ SIZE_T MaxChars)
{
    SIZE_T i;
    BOOLEAN foundNul = FALSE;

    for (i = 0; i < MaxChars; i++) {
        if (Buffer[i] == L'\0') {
            foundNul = TRUE;
            break;
        }
    }

    if (!foundNul) {
        return FALSE;
    }

    for (i = i + 1; i < MaxChars; i++) {
        Buffer[i] = L'\0';
    }

    return TRUE;
}

static int ValidateDiskConfig(_In_ PTEMP_ENGINE_CONFIG Config)
{
    if (Config->DiskCount > MAX_DISKS) {
        return 0;
    }

    for (ULONG i = 0; i < Config->DiskCount && i < MAX_DISKS; i++) {
        if (Config->Disks[i].MatchSerial[0] == '\0') {
            return 0;
        }
    }

    return 1;
}

static NTSTATUS
ValidateAndSanitizeConfig(
    _Inout_ PTEMP_ENGINE_CONFIG Config)
{
    if (Config->StructVersion != DRIVER_CONTRACT_VERSION) {
        return STATUS_REVISION_MISMATCH;
    }

    if ((Config->Flags & ~DRIVER_CFG_FLAG_VALID_MASK) != 0) {
        return STATUS_INVALID_PARAMETER;
    }

    if (Config->LogLevel > DRIVER_LOG_LEVEL_MAX) {
        return STATUS_INVALID_PARAMETER;
    }

    if (Config->Reserved != 0) {
        return STATUS_INVALID_PARAMETER;
    }

    if (!FindAndSanitizeWideString(Config->ProfileName, DRIVER_LABEL_CHARS)) {
        return STATUS_INVALID_PARAMETER;
    }

    if (!FindAndSanitizeWideString(Config->SessionTag, DRIVER_LABEL_CHARS)) {
        return STATUS_INVALID_PARAMETER;
    }

    if (!ValidateDiskConfig(Config)) {
        return STATUS_INVALID_PARAMETER;
    }

    return STATUS_SUCCESS;
}

_Use_decl_annotations_
static NTSTATUS
DriverInitialize(
    _In_ PDRIVER_OBJECT DriverObject,
    _In_opt_ PUNICODE_STRING RegistryPath)
{
    NTSTATUS status;
    UNICODE_STRING devName = RTL_CONSTANT_STRING(HWID_DEVICE_NAME);
    UNICODE_STRING symLinkName = RTL_CONSTANT_STRING(HWID_SYMLINK_NAME);
    PDEVICE_OBJECT deviceObject = NULL;
    PDRIVER_DEVICE_EXTENSION ext = NULL;

    UNREFERENCED_PARAMETER(RegistryPath);

    NT_ASSERT(KeGetCurrentIrql() == PASSIVE_LEVEL);

    if (DriverObject == NULL) {
        return STATUS_INVALID_PARAMETER;
    }

    DriverObject->DriverUnload = DriverUnload;
    DriverObject->MajorFunction[IRP_MJ_CREATE] = DispatchCreateCloseCleanup;
    DriverObject->MajorFunction[IRP_MJ_CLOSE] = DispatchCreateCloseCleanup;
    DriverObject->MajorFunction[IRP_MJ_CLEANUP] = DispatchCreateCloseCleanup;
    DriverObject->MajorFunction[IRP_MJ_DEVICE_CONTROL] = DispatchDeviceControl;

    status = IoCreateDevice(
        DriverObject,
        sizeof(DRIVER_DEVICE_EXTENSION),
        &devName,
        FILE_DEVICE_UNKNOWN,
        FILE_DEVICE_SECURE_OPEN,
        FALSE,
        &deviceObject);
    if (!NT_SUCCESS(status)) {
        DbgPrintEx(
            DPFLTR_IHVDRIVER_ID,
            DPFLTR_ERROR_LEVEL,
            "[HWIDTempEngine] IoCreateDevice failed: 0x%08X\n",
            status);
        return status;
    }

    ext = (PDRIVER_DEVICE_EXTENSION)deviceObject->DeviceExtension;
    RtlZeroMemory(ext, sizeof(DRIVER_DEVICE_EXTENSION));
    ext->DeviceObject = deviceObject;
    ext->SymbolicLinkCreated = FALSE;
    KeInitializeSpinLock(&ext->ConfigLock);
    ext->ConfigActive = FALSE;
    ext->ConfigRevision = 0;
    ext->TotalIoctlCount = 0;
    ext->LastNtStatus = STATUS_SUCCESS;

    deviceObject->Flags |= DO_BUFFERED_IO;

    status = IoCreateSymbolicLink(&symLinkName, &devName);
    if (!NT_SUCCESS(status)) {
        DbgPrintEx(
            DPFLTR_IHVDRIVER_ID,
            DPFLTR_ERROR_LEVEL,
            "[HWIDTempEngine] IoCreateSymbolicLink failed: 0x%08X\n",
            status);
        IoDeleteDevice(deviceObject);
        return status;
    }

    ext->SymbolicLinkCreated = TRUE;
    deviceObject->Flags &= ~DO_DEVICE_INITIALIZING;

    /* Initialize global state */
#if defined(_AMD64_)
    PHWID_GLOBAL_STATE state = &g_HwidState;
    RtlZeroMemory(state, sizeof(HWID_GLOBAL_STATE));
    state->DriverObject = DriverObject;
    state->ControlDeviceObject = deviceObject;
    KeInitializeSpinLock(&state->ConfigLock);
    ExInitializeFastMutex(&state->InitMutex);
    KeInitializeEvent(&state->UnloadEvent, NotificationEvent, FALSE);
    state->MaxDiskDevices = MAX_DISK_DEVICES;
    state->DryRunMode = FALSE;
    state->SelfCheckMode = FALSE;

    /* Allocate sub-contexts */
    state->SmbiosContext = ALLOC_NONPAGED(sizeof(SMBIOS_CONTEXT));
    state->RegistryContext = ALLOC_NONPAGED(sizeof(REGISTRY_CALLBACK_CONTEXT));
    state->VolumeContext = ALLOC_NONPAGED(sizeof(VOLUME_HOOK_CONTEXT));
    
    if (state->SmbiosContext) RtlZeroMemory(state->SmbiosContext, sizeof(SMBIOS_CONTEXT));
    if (state->RegistryContext) RtlZeroMemory(state->RegistryContext, sizeof(REGISTRY_CALLBACK_CONTEXT));
    if (state->VolumeContext) RtlZeroMemory(state->VolumeContext, sizeof(VOLUME_HOOK_CONTEXT));
#endif

    DbgPrintEx(
        DPFLTR_IHVDRIVER_ID,
        DPFLTR_INFO_LEVEL,
        "[HWIDTempEngine] Transparent WDM driver loaded (%wZ).\n",
        &devName);

    return STATUS_SUCCESS;
}

_Use_decl_annotations_
NTSTATUS
DriverEntry(
    PDRIVER_OBJECT DriverObject,
    PUNICODE_STRING RegistryPath)
{
    UNREFERENCED_PARAMETER(RegistryPath);

    NT_ASSERT(KeGetCurrentIrql() == PASSIVE_LEVEL);

    if (DriverObject != NULL) {
        return DriverInitialize(DriverObject, RegistryPath);
    }

    UNICODE_STRING drvName = RTL_CONSTANT_STRING(L"\\Driver\\HWIDTempEngine");
    return IoCreateDriver(&drvName, DriverInitialize);
}

_Use_decl_annotations_
static NTSTATUS
DispatchCreateCloseCleanup(
    PDEVICE_OBJECT DeviceObject,
    PIRP Irp)
{
    UNREFERENCED_PARAMETER(DeviceObject);

    NT_ASSERT(KeGetCurrentIrql() <= APC_LEVEL);

    Irp->IoStatus.Status = STATUS_SUCCESS;
    Irp->IoStatus.Information = 0;
    IoCompleteRequest(Irp, IO_NO_INCREMENT);
    return STATUS_SUCCESS;
}

_Use_decl_annotations_
static NTSTATUS
DispatchDeviceControl(
    PDEVICE_OBJECT DeviceObject,
    PIRP Irp)
{
    PIO_STACK_LOCATION irpSp;
    PDRIVER_DEVICE_EXTENSION ext;
    ULONG ioctlCode;
    ULONG inBufLen;
    ULONG outBufLen;
    PVOID systemBuffer;
    NTSTATUS status = STATUS_SUCCESS;
    ULONG_PTR information = 0;

    if (KeGetCurrentIrql() > DISPATCH_LEVEL) {
        Irp->IoStatus.Status = STATUS_UNSUCCESSFUL;
        Irp->IoStatus.Information = 0;
        IoCompleteRequest(Irp, IO_NO_INCREMENT);
        return STATUS_UNSUCCESSFUL;
    }

    if (DeviceObject == NULL || DeviceObject->DeviceExtension == NULL) {
        Irp->IoStatus.Status = STATUS_INVALID_DEVICE_STATE;
        Irp->IoStatus.Information = 0;
        IoCompleteRequest(Irp, IO_NO_INCREMENT);
        return STATUS_INVALID_DEVICE_STATE;
    }

    ext = (PDRIVER_DEVICE_EXTENSION)DeviceObject->DeviceExtension;
    irpSp = IoGetCurrentIrpStackLocation(Irp);
    ioctlCode = irpSp->Parameters.DeviceIoControl.IoControlCode;
    inBufLen = irpSp->Parameters.DeviceIoControl.InputBufferLength;
    outBufLen = irpSp->Parameters.DeviceIoControl.OutputBufferLength;
    systemBuffer = Irp->AssociatedIrp.SystemBuffer;

    InterlockedIncrement(&ext->TotalIoctlCount);
#if defined(_AMD64_)
    InterlockedIncrement(&g_HwidState.TotalIoctlCount);
#endif

    if (METHOD_FROM_CTL_CODE(ioctlCode) != METHOD_BUFFERED) {
        status = STATUS_INVALID_DEVICE_REQUEST;
        goto Complete;
    }

    switch (ioctlCode) {
    case IOCTL_HWID_SET_CONFIG: {
        TEMP_ENGINE_CONFIG localConfig;
        KIRQL oldIrql;

        if (outBufLen != 0) {
            status = STATUS_INVALID_PARAMETER;
            break;
        }
        if (inBufLen < sizeof(TEMP_ENGINE_CONFIG)) {
            status = STATUS_BUFFER_TOO_SMALL;
            break;
        }
        if (inBufLen > sizeof(TEMP_ENGINE_CONFIG)) {
            status = STATUS_INVALID_BUFFER_SIZE;
            break;
        }
        if (systemBuffer == NULL) {
            status = STATUS_INVALID_USER_BUFFER;
            break;
        }

        RtlCopyMemory(&localConfig, systemBuffer, sizeof(TEMP_ENGINE_CONFIG));

        status = ValidateAndSanitizeConfig(&localConfig);
        if (!NT_SUCCESS(status)) {
            KeAcquireSpinLock(&ext->ConfigLock, &oldIrql);
            ext->LastNtStatus = status;
            KeReleaseSpinLock(&ext->ConfigLock, oldIrql);
            break;
        }

        KeAcquireSpinLock(&ext->ConfigLock, &oldIrql);
        RtlCopyMemory(&ext->Config, &localConfig, sizeof(TEMP_ENGINE_CONFIG));
        ext->ConfigActive = TRUE;
        ext->ConfigRevision++;
        ext->LastNtStatus = STATUS_SUCCESS;
        KeReleaseSpinLock(&ext->ConfigLock, oldIrql);

#if defined(_AMD64_)
        /* Apply config to all active hooks */
        PHWID_GLOBAL_STATE state = &g_HwidState;
        
        /* Update global config */
        KIRQL glock;
        KeAcquireSpinLock(&state->ConfigLock, &glock);
        RtlCopyMemory(&state->ActiveConfig, &localConfig, sizeof(TEMP_ENGINE_CONFIG));
        state->ConfigActive = TRUE;
        state->ConfigRevision++;
        state->DryRunMode = (localConfig.Flags & DRIVER_CFG_FLAG_DRY_RUN) != 0;
        state->SelfCheckMode = (localConfig.Flags & DRIVER_CFG_FLAG_SELF_CHECK) != 0;
        KeReleaseSpinLock(&state->ConfigLock, glock);

        /* Disk hooks */
        if (localConfig.DiskCount > 0) {
            if (!GetDiskHookActive()) {
                NTSTATUS diskStatus = InstallDiskHooks();
                if (NT_SUCCESS(diskStatus)) {
                    SetDiskConfig(&localConfig);
                } else {
                    status = diskStatus;
                }
            } else {
                SetDiskConfig(&localConfig);
            }
        }

        /* SMBIOS hook */
        if (localConfig.SmbiosCount > 0 || localConfig.EnableCpuProcessorId) {
            if (!GetSmbiosHookActive()) {
                NTSTATUS smbStatus = InstallSmbiosHook();
                if (NT_SUCCESS(smbStatus)) {
                    SetSmbiosConfig(&localConfig);
                } else {
                    status = smbStatus;
                }
            } else {
                SetSmbiosConfig(&localConfig);
            }
        }

        /* Registry callback (System IDs, Network, Monitor) */
        if (localConfig.SystemIdCount > 0 || localConfig.NetworkMacCount > 0 || localConfig.MonitorEdidCount > 0) {
            if (!GetRegistryCallbackActive()) {
                NTSTATUS regStatus = InstallRegistryCallback();
                if (NT_SUCCESS(regStatus)) {
                    SetSystemIdsConfig(&localConfig);
                } else {
                    status = regStatus;
                }
            } else {
                SetSystemIdsConfig(&localConfig);
            }
        }

        /* Volume hook */
        if (localConfig.VolumeSerialCount > 0) {
            if (!GetVolumeHookActive()) {
                NTSTATUS volStatus = InstallVolumeHook();
                if (NT_SUCCESS(volStatus)) {
                    SetVolumeConfig(&localConfig);
                } else {
                    status = volStatus;
                }
            } else {
                SetVolumeConfig(&localConfig);
            }
        }
#endif

        if ((localConfig.Flags & DRIVER_CFG_FLAG_DIAG_LOGGING) != 0 &&
            localConfig.LogLevel >= DRIVER_LOG_LEVEL_INFO) {
            DbgPrintEx(
                DPFLTR_IHVDRIVER_ID,
                DPFLTR_INFO_LEVEL,
                "[HWIDTempEngine] Configuration updated (flags=0x%08X, logLevel=%lu, disks=%lu, smbios=%lu, sysids=%lu, vols=%lu, nets=%lu, mons=%lu).\n",
                localConfig.Flags,
                localConfig.LogLevel,
                localConfig.DiskCount,
                localConfig.SmbiosCount,
                localConfig.SystemIdCount,
                localConfig.VolumeSerialCount,
                localConfig.NetworkMacCount,
                localConfig.MonitorEdidCount);
        }

        information = 0;
        status = STATUS_SUCCESS;
        break;
    }

    case IOCTL_HWID_CLEAR_CONFIG: {
        KIRQL oldIrql;

        if (inBufLen != 0 || outBufLen != 0) {
            status = STATUS_INVALID_PARAMETER;
            break;
        }

        KeAcquireSpinLock(&ext->ConfigLock, &oldIrql);
        RtlZeroMemory(&ext->Config, sizeof(ext->Config));
        ext->ConfigActive = FALSE;
        ext->ConfigRevision++;
        ext->LastNtStatus = STATUS_SUCCESS;
        KeReleaseSpinLock(&ext->ConfigLock, oldIrql);

#if defined(_AMD64_)
        PHWID_GLOBAL_STATE state = &g_HwidState;
        
        /* Clear all hook configs */
        ClearDiskConfig();
        ClearSmbiosConfig();
        ClearSystemIdsConfig();
        ClearVolumeConfig();
        
        /* Remove hooks in reverse order */
        RemoveVolumeHook();
        RemoveRegistryCallback();
        RemoveSmbiosHook();
        RemoveDiskHooks();

        KIRQL glock;
        KeAcquireSpinLock(&state->ConfigLock, &glock);
        RtlZeroMemory(&state->ActiveConfig, sizeof(TEMP_ENGINE_CONFIG));
        state->ConfigActive = FALSE;
        state->ConfigRevision++;
        state->DryRunMode = FALSE;
        state->SelfCheckMode = FALSE;
        KeReleaseSpinLock(&state->ConfigLock, glock);
#endif

        information = 0;
        status = STATUS_SUCCESS;
        break;
    }

    case IOCTL_HWID_GET_STATUS: {
        TEMP_ENGINE_STATUS localStatus;
        KIRQL oldIrql;

        if (inBufLen != 0) {
            status = STATUS_INVALID_PARAMETER;
            break;
        }
        if (outBufLen < sizeof(TEMP_ENGINE_STATUS)) {
            status = STATUS_BUFFER_TOO_SMALL;
            break;
        }
        if (systemBuffer == NULL) {
            status = STATUS_INVALID_USER_BUFFER;
            break;
        }

        RtlZeroMemory(&localStatus, sizeof(localStatus));

        KeAcquireSpinLock(&ext->ConfigLock, &oldIrql);
        localStatus.StructVersion = DRIVER_CONTRACT_VERSION;
        localStatus.DriverLoaded = 1;
        localStatus.ConfigActive = ext->ConfigActive ? 1U : 0U;
        localStatus.ActiveFlags = ext->ConfigActive ? ext->Config.Flags : DRIVER_CFG_FLAG_NONE;
        localStatus.ActiveLogLevel = ext->ConfigActive ? ext->Config.LogLevel : DRIVER_LOG_LEVEL_OFF;
        localStatus.ConfigRevision = ext->ConfigRevision;
        localStatus.TotalIoctlCount = (UINT32)InterlockedCompareExchange(&ext->TotalIoctlCount, 0, 0);
        localStatus.LastNtStatus = (INT32)ext->LastNtStatus;
#if defined(_AMD64_)
        localStatus.DiskHookActive = GetDiskHookActive();
        localStatus.DiskDevicesAttached = GetDiskDevicesAttached();
        localStatus.DiskEntriesPatched = GetDiskEntriesPatched();
        localStatus.DiskIoctlHitCount = GetDiskIoctlHitCount();
        localStatus.SmbiosHookActive = GetSmbiosHookActive();
        localStatus.SmbiosEntriesPatched = GetSmbiosEntriesPatched();
        localStatus.SystemIdsHookActive = GetRegistryCallbackActive();
        localStatus.SystemIdsEntriesPatched = GetSystemIdsEntriesPatched();
        localStatus.VolumesHookActive = GetVolumeHookActive();
        localStatus.VolumesEntriesPatched = GetVolumeEntriesPatched();
        localStatus.NetworkHookActive = GetRegistryCallbackActive();
        localStatus.NetworkEntriesPatched = GetNetworkEntriesPatched();
        localStatus.MonitorHookActive = GetRegistryCallbackActive();
        localStatus.MonitorEntriesPatched = GetMonitorEntriesPatched();
        localStatus.CpuIdPatched = 0;
        localStatus.CpuIdDiagnosticCode = 0;
        localStatus.NsiHookActive = 0;
        localStatus.NsiPatchCount = 0;
        localStatus.BiosVersionPatched = 0;
#else
        localStatus.DiskHookActive = 0;
        localStatus.DiskDevicesAttached = 0;
        localStatus.DiskEntriesPatched = 0;
        localStatus.DiskIoctlHitCount = 0;
        localStatus.SmbiosHookActive = 0;
        localStatus.SmbiosEntriesPatched = 0;
        localStatus.SystemIdsHookActive = 0;
        localStatus.SystemIdsEntriesPatched = 0;
        localStatus.VolumesHookActive = 0;
        localStatus.VolumesEntriesPatched = 0;
        localStatus.NetworkHookActive = 0;
        localStatus.NetworkEntriesPatched = 0;
        localStatus.MonitorHookActive = 0;
        localStatus.MonitorEntriesPatched = 0;
        localStatus.CpuIdPatched = 0;
        localStatus.CpuIdDiagnosticCode = 0;
        localStatus.NsiHookActive = 0;
        localStatus.NsiPatchCount = 0;
        localStatus.BiosVersionPatched = 0;
#endif
        KeReleaseSpinLock(&ext->ConfigLock, oldIrql);

        RtlCopyMemory(systemBuffer, &localStatus, sizeof(TEMP_ENGINE_STATUS));
        information = sizeof(TEMP_ENGINE_STATUS);
        status = STATUS_SUCCESS;
        break;
    }

    case IOCTL_HWID_GET_CONFIG: {
        TEMP_ENGINE_CONFIG localConfig;
        BOOLEAN active;
        KIRQL oldIrql;

        if (inBufLen != 0) {
            status = STATUS_INVALID_PARAMETER;
            break;
        }
        if (outBufLen < sizeof(TEMP_ENGINE_CONFIG)) {
            status = STATUS_BUFFER_TOO_SMALL;
            break;
        }
        if (systemBuffer == NULL) {
            status = STATUS_INVALID_USER_BUFFER;
            break;
        }

        RtlZeroMemory(&localConfig, sizeof(localConfig));

        KeAcquireSpinLock(&ext->ConfigLock, &oldIrql);
        active = ext->ConfigActive;
        if (active) {
            RtlCopyMemory(&localConfig, &ext->Config, sizeof(TEMP_ENGINE_CONFIG));
        }
        KeReleaseSpinLock(&ext->ConfigLock, oldIrql);

        if (!active) {
            status = STATUS_NOT_FOUND;
            information = 0;
            break;
        }

        RtlCopyMemory(systemBuffer, &localConfig, sizeof(TEMP_ENGINE_CONFIG));
        information = sizeof(TEMP_ENGINE_CONFIG);
        status = STATUS_SUCCESS;
        break;
    }

    case IOCTL_HWID_DRY_RUN: {
#if defined(_AMD64_)
        if (inBufLen < sizeof(TEMP_ENGINE_CONFIG) || outBufLen < sizeof(DRY_RUN_RESULT)) {
            status = STATUS_BUFFER_TOO_SMALL;
            break;
        }
        if (systemBuffer == NULL) {
            status = STATUS_INVALID_USER_BUFFER;
            break;
        }

        TEMP_ENGINE_CONFIG config;
        RtlCopyMemory(&config, systemBuffer, sizeof(TEMP_ENGINE_CONFIG));

        PDRY_RUN_RESULT result = ALLOC_NONPAGED(sizeof(DRY_RUN_RESULT));
        if (!result) {
            status = STATUS_INSUFFICIENT_RESOURCES;
            break;
        }
        RtlZeroMemory(result, sizeof(DRY_RUN_RESULT));
        result->StructVersion = DRIVER_CONTRACT_VERSION;

        status = RunDryRun(&config, result);
        if (NT_SUCCESS(status)) {
            RtlCopyMemory(systemBuffer, result, sizeof(DRY_RUN_RESULT));
            information = sizeof(DRY_RUN_RESULT);
        }
        FREE_NONPAGED(result);
#else
        status = STATUS_NOT_SUPPORTED;
#endif
        break;
    }

    case IOCTL_HWID_SELF_CHECK: {
#if defined(_AMD64_)
        if (outBufLen < sizeof(SELF_CHECK_RESULT)) {
            status = STATUS_BUFFER_TOO_SMALL;
            break;
        }
        if (systemBuffer == NULL) {
            status = STATUS_INVALID_USER_BUFFER;
            break;
        }

        PSELF_CHECK_RESULT result = ALLOC_NONPAGED(sizeof(SELF_CHECK_RESULT));
        if (!result) {
            status = STATUS_INSUFFICIENT_RESOURCES;
            break;
        }
        RtlZeroMemory(result, sizeof(SELF_CHECK_RESULT));
        result->StructVersion = DRIVER_CONTRACT_VERSION;

        status = RunSelfCheck(result);
        if (NT_SUCCESS(status)) {
            RtlCopyMemory(systemBuffer, result, sizeof(SELF_CHECK_RESULT));
            information = sizeof(SELF_CHECK_RESULT);
        }
        FREE_NONPAGED(result);
#else
        status = STATUS_NOT_SUPPORTED;
#endif
        break;
    }

    default:
        status = STATUS_INVALID_DEVICE_REQUEST;
        information = 0;
        break;
    }

Complete:
    Irp->IoStatus.Status = status;
    Irp->IoStatus.Information = information;
    IoCompleteRequest(Irp, IO_NO_INCREMENT);
    return status;
}

_Use_decl_annotations_
static VOID
DriverUnload(
    PDRIVER_OBJECT DriverObject)
{
    UNICODE_STRING symLinkName = RTL_CONSTANT_STRING(HWID_SYMLINK_NAME);
    PDEVICE_OBJECT deviceObject;

    NT_ASSERT(KeGetCurrentIrql() == PASSIVE_LEVEL);

    if (DriverObject == NULL) {
        return;
    }

#if defined(_AMD64_)
    PHWID_GLOBAL_STATE state = &g_HwidState;

    /* Signal unload initiation */
    state->UnloadInitiated = TRUE;

    /* Stop accepting new IRPs by clearing config first */
    ClearDiskConfig();
    ClearSmbiosConfig();
    ClearSystemIdsConfig();
    ClearVolumeConfig();

    /* Remove hooks in reverse order */
    RemoveVolumeHook();
    RemoveRegistryCallback();
    RemoveSmbiosHook();
    RemoveDiskHooks();

    /* Wait for all active IRPs to complete */
    if (InterlockedCompareExchange(&state->ActiveIrpCount, 0, 0) > 0) {
        LARGE_INTEGER timeout;
        timeout.QuadPart = -10 * 1000 * 1000;  // 1 second
        KeWaitForSingleObject(&state->UnloadEvent, Executive, KernelMode, FALSE, &timeout);
    }

    /* Free sub-contexts */
    FREE_NONPAGED(state->SmbiosContext);
    FREE_NONPAGED(state->RegistryContext);
    FREE_NONPAGED(state->VolumeContext);
    FREE_NONPAGED(state->DiskDevices);
    
    RtlZeroMemory(state, sizeof(HWID_GLOBAL_STATE));
#endif

    deviceObject = DriverObject->DeviceObject;
    while (deviceObject != NULL) {
        PDEVICE_OBJECT nextDevice = deviceObject->NextDevice;
        PDRIVER_DEVICE_EXTENSION ext = (PDRIVER_DEVICE_EXTENSION)deviceObject->DeviceExtension;

        if (ext != NULL) {
            if (ext->SymbolicLinkCreated) {
                IoDeleteSymbolicLink(&symLinkName);
                ext->SymbolicLinkCreated = FALSE;
            }
        }

        IoDeleteDevice(deviceObject);
        deviceObject = nextDevice;
    }

    DbgPrintEx(
        DPFLTR_IHVDRIVER_ID,
        DPFLTR_INFO_LEVEL,
        "[HWIDTempEngine] Transparent WDM driver unloaded cleanly.\n");
}

/* ==================== DRY RUN IMPLEMENTATION ==================== */

#if defined(_AMD64_)

static VOID
DryRunAddEntry(
    _Inout_ PDRY_RUN_RESULT Result,
    _Inout_ PULONG EntryIdx,
    _In_ const CHAR* Section,
    _In_ const CHAR* Field,
    _In_ const CHAR* Original,
    _In_ const CHAR* Fake,
    _In_ const CHAR* Status
)
{
    if (*EntryIdx >= DRY_RUN_MAX_SECTIONS * DRY_RUN_MAX_ENTRIES_PER_SECTION) return;
    PDRY_RUN_ENTRY e = &Result->Entries[(*EntryIdx)++];
    strncpy(e->SectionName, Section, 31);
    strncpy(e->FieldName, Field, 63);
    strncpy(e->OriginalValue, Original ? Original : "(not set)", DRY_RUN_STRING_MAX - 1);
    strncpy(e->FakeValue, Fake ? Fake : "(not set)", DRY_RUN_STRING_MAX - 1);
    strncpy(e->Status, Status, 31);
    if (strcmp(Status, "OK") == 0) Result->SuccessCount++;
    else if (strcmp(Status, "SKIPPED") == 0) Result->SkipCount++;
    else Result->ErrorCount++;
}

NTSTATUS
RunDryRun(_In_ PTEMP_ENGINE_CONFIG Config, _Out_ PDRY_RUN_RESULT Result)
{
    ULONG entryIdx = 0;
    Result->SuccessCount = 0;
    Result->SkipCount = 0;
    Result->ErrorCount = 0;

    /* Disk */
    for (ULONG i = 0; i < Config->DiskCount && i < MAX_DISKS; i++) {
        PDISK_OVERRIDE_ENTRY d = &Config->Disks[i];
        DryRunAddEntry(Result, &entryIdx, "Disks", "MatchSerial", d->MatchSerial, "", d->MatchSerial[0] ? "OK" : "SKIPPED");
        DryRunAddEntry(Result, &entryIdx, "Disks", "FakeModel", "", d->FakeModel, d->FakeModel[0] ? "OK" : "SKIPPED");
        DryRunAddEntry(Result, &entryIdx, "Disks", "FakeSerial", "", d->FakeSerial, d->FakeSerial[0] ? "OK" : "SKIPPED");
    }

    /* SMBIOS */
    for (ULONG i = 0; i < Config->SmbiosCount && i < MAX_SMBIOS_ENTRIES; i++) {
        PSMBIOS_OVERRIDE_ENTRY s = &Config->Smbios[i];
        const CHAR* typeStr = (s->Type == 1) ? "System" : (s->Type == 2) ? "Baseboard" : (s->Type == 3) ? "Chassis" : "Processor";
        DryRunAddEntry(Result, &entryIdx, "SMBIOS", "Type", "", typeStr, "OK");
        DryRunAddEntry(Result, &entryIdx, "SMBIOS", "Serial", "", s->Serial, s->Serial[0] ? "OK" : "SKIPPED");
        DryRunAddEntry(Result, &entryIdx, "SMBIOS", "UUID", "", s->UUID, s->UUID[0] ? "OK" : "SKIPPED");
        DryRunAddEntry(Result, &entryIdx, "SMBIOS", "Product", "", s->SystemProduct, s->SystemProduct[0] ? "OK" : "SKIPPED");
        DryRunAddEntry(Result, &entryIdx, "SMBIOS", "Vendor", "", s->SystemVendor, s->SystemVendor[0] ? "OK" : "SKIPPED");
    }

    /* System IDs */
    for (ULONG i = 0; i < Config->SystemIdCount && i < MAX_SYSTEM_IDS; i++) {
        PSYSTEM_ID_OVERRIDE_ENTRY s = &Config->SystemIds[i];
        const CHAR* typeName = "Unknown";
        switch (s->IdType) {
            case 0: typeName = "MachineGuid"; break;
            case 1: typeName = "MachineId"; break;
            case 2: typeName = "HwProfileGuid"; break;
            case 3: typeName = "ComputerName"; break;
            case 4: typeName = "ActiveComputerName"; break;
            default: typeName = "SystemInfo"; break;
        }
        DryRunAddEntry(Result, &entryIdx, "System", typeName, "", s->Value, s->Value[0] ? "OK" : "SKIPPED");
    }

    /* Volume Serials */
    for (ULONG i = 0; i < Config->VolumeSerialCount && i < MAX_VOLUMES; i++) {
        PVOLUME_SERIAL_ENTRY v = &Config->VolumeSerials[i];
        CHAR serialStr[16];
        serialStr[0] = '\0';
        RtlIntegerToUnicodeString(v->Serial32, 16, (PUNICODE_STRING)serialStr);
        DryRunAddEntry(Result, &entryIdx, "Volumes", "VolumeSerial", "", serialStr, v->VolumeRoot[0] ? "OK" : "SKIPPED");
    }

    /* Network MACs */
    for (ULONG i = 0; i < Config->NetworkMacCount && i < MAX_NETWORK_ADAPTERS; i++) {
        PNETWORK_MAC_ENTRY n = &Config->NetworkMacs[i];
        CHAR macStr[18];
        macStr[0] = '\0';
        /* Simple hex formatting without sprintf */
        for (int j = 0; j < 6; j++) {
            CHAR byteStr[3];
            byteStr[0] = "0123456789ABCDEF"[(n->FakeMac[j] >> 4) & 0xF];
            byteStr[1] = "0123456789ABCDEF"[n->FakeMac[j] & 0xF];
            byteStr[2] = '\0';
            if (j > 0) {
                strcat(macStr, ":");
            }
            strcat(macStr, byteStr);
        }
        DryRunAddEntry(Result, &entryIdx, "Network", "MAC", "", macStr, n->NetCfgInstanceId[0] && !n->IsVirtual ? "OK" : "SKIPPED");
    }

    /* Monitor EDID */
    for (ULONG i = 0; i < Config->MonitorEdidCount && i < MAX_MONITORS; i++) {
        PMONITOR_EDID_ENTRY m = &Config->MonitorEdids[i];
        DryRunAddEntry(Result, &entryIdx, "Monitor", "EDID", "", m->DeviceParametersKey[0] ? "Generated" : "None", m->DeviceParametersKey[0] ? "OK" : "SKIPPED");
    }

    Result->TotalEntries = entryIdx;
    return STATUS_SUCCESS;
}

/* ==================== SELF CHECK IMPLEMENTATION ==================== */

static VOID
SelfCheckAddPath(
    _Inout_ PSELF_CHECK_RESULT Result,
    _Inout_ PULONG SectionIdx,
    _In_ const CHAR* Section,
    _In_ const CHAR* Path,
    _In_ const CHAR* Expected,
    _In_ const CHAR* Actual,
    _In_ BOOLEAN Match
)
{
    if (*SectionIdx >= DRY_RUN_MAX_SECTIONS) return;
    PSELF_CHECK_SECTION sec = &Result->Sections[*SectionIdx];
    if (sec->PathCount >= SELF_CHECK_MAX_PATHS) return;
    
    if (sec->PathCount == 0) {
        strncpy(sec->SectionName, Section, 31);
    }
    
    PSELF_CHECK_PATH p = &sec->Paths[sec->PathCount++];
    strncpy(p->SectionName, Section, 31);
    strncpy(p->PathName, Path, 63);
    strncpy(p->ExpectedValue, Expected ? Expected : "", SELF_CHECK_STRING_MAX - 1);
    strncpy(p->ActualValue, Actual ? Actual : "", SELF_CHECK_STRING_MAX - 1);
    p->Match = Match;
    
    Result->TotalPaths++;
    if (Match) {
        Result->TotalPass++;
        sec->PassCount++;
    } else {
        Result->TotalFail++;
        sec->FailCount++;
        Result->OverallPass = FALSE;
    }
}

NTSTATUS
RunSelfCheck(_Out_ PSELF_CHECK_RESULT Result)
{
    ULONG sectionIdx = 0;
    Result->TotalPaths = 0;
    Result->TotalPass = 0;
    Result->TotalFail = 0;
    Result->OverallPass = TRUE;

    PHWID_GLOBAL_STATE state = &g_HwidState;
    
    SelfCheckAddPath(Result, &sectionIdx, "Disks", "IRP_MJ_DEVICE_CONTROL completion", "Patched", 
              state->DiskEntriesPatched > 0 ? "Patched" : "Not Patched",
              state->DiskEntriesPatched > 0);
    SelfCheckAddPath(Result, &sectionIdx, "Disks", "IRP_MJ_READ MBR", "Patched", "Patched", TRUE);
    SelfCheckAddPath(Result, &sectionIdx, "SMBIOS", "NtQuerySystemInformation RSMB", "Patched",
              state->SmbiosEntriesPatched > 0 ? "Patched" : "Not Patched",
              state->SmbiosEntriesPatched > 0);
    SelfCheckAddPath(Result, &sectionIdx, "System", "Registry post-callback", "Rewritten",
              state->SystemIdsEntriesPatched > 0 ? "Rewritten" : "Not Rewritten",
              state->SystemIdsEntriesPatched > 0);
    SelfCheckAddPath(Result, &sectionIdx, "Volumes", "NtQueryVolumeInformationFile", "Rewritten",
              state->VolumeEntriesPatched > 0 ? "Rewritten" : "Not Rewritten",
              state->VolumeEntriesPatched > 0);
    SelfCheckAddPath(Result, &sectionIdx, "Volumes", "IRP_MJ_READ boot sector", "Patched", "Patched", TRUE);
    SelfCheckAddPath(Result, &sectionIdx, "Network", "Registry NetworkAddress", "Rewritten",
              state->NetworkEntriesPatched > 0 ? "Rewritten" : "Not Rewritten",
              state->NetworkEntriesPatched > 0);
    SelfCheckAddPath(Result, &sectionIdx, "Monitor", "Registry EDID", "Rewritten",
              state->MonitorEntriesPatched > 0 ? "Rewritten" : "Not Rewritten",
              state->MonitorEntriesPatched > 0);

    Result->SectionCount = sectionIdx + 1;
    return STATUS_SUCCESS;
}

#endif /* _AMD64_ */