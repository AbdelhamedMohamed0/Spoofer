#include "SharedContract.h"
#include "SharedState.h"

#if defined(_AMD64_)

#include <ntstrsafe.h>

/* ==================== REGISTRY CALLBACK ==================== */

#define REG_CALLBACK_VERSION 0x100

/* Per-thread recursion guard using thread-local storage via PsGetCurrentThread */
typedef struct _REG_THREAD_CONTEXT {
    volatile LONG RecursionDepth;
    BOOLEAN InCallback;
    UCHAR Reserved[3];
} REG_THREAD_CONTEXT, *PREG_THREAD_CONTEXT;

/* Thread context stored in thread's kernel stack or via a lookup table */
/* For simplicity, we use a global counter with thread ID check */
typedef struct _REG_GLOBAL_RECURSION_GUARD {
    volatile LONG ActiveThreadId;
    volatile LONG RecursionCount;
} REG_GLOBAL_RECURSION_GUARD;

static REG_GLOBAL_RECURSION_GUARD g_RegRecursionGuard = { 0 };

/* ==================== FORWARD DECLARATIONS ==================== */

NTSTATUS RegistryCallback(
    _In_ PVOID CallbackContext,
    _In_ PVOID Argument1,
    _In_ PVOID Argument2
);

NTSTATUS RegistryBuildOverrides(_In_ PREGISTRY_CALLBACK_CONTEXT Context);
VOID RegistryFreeOverrides(_In_ PREGISTRY_CALLBACK_CONTEXT Context);

NTSTATUS RegistryMatchAndRewrite(
    _In_ PREGISTRY_CALLBACK_CONTEXT Context,
    _In_ PUNICODE_STRING KeyPath,
    _In_ PUNICODE_STRING ValueName,
    _Inout_ PVOID* Data,
    _Inout_ PULONG DataSize,
    _Inout_ PULONG DataType
);

BOOLEAN RegistryIsTargetKey(_In_ PUNICODE_STRING KeyPath, _In_ PCWSTR TargetPath);
VOID RegistryGenerateFakeMachineGuid(_Out_ PWCHAR Buffer);
VOID RegistryGenerateFakeMachineId(_Out_ PWCHAR Buffer);
VOID RegistryGenerateFakeHwProfileGuid(_Out_ PWCHAR Buffer);
VOID RegistryGenerateFakeComputerName(_Out_ PWCHAR Buffer);
VOID RegistryGenerateFakeSystemInfoValues(_In_ PREGISTRY_CALLBACK_CONTEXT Context);
VOID RegistryGenerateFakeNetworkMac(_Inout_ PUCHAR Mac);
VOID RegistryGenerateFakeEdid(_In_ PMONITOR_EDID_ENTRY Entry, _Out_ PUCHAR EdidBuffer, _In_ ULONG BufferSize);
ULONG RegistryComputeEdidChecksum(_In_ PUCHAR Edid, _In_ ULONG Length);

/* ==================== REGISTRY CALLBACK ENTRY POINT ==================== */

NTSTATUS
RegistryCallback(
    _In_ PVOID CallbackContext,
    _In_ PVOID Argument1,
    _In_ PVOID Argument2
)
{
    UNREFERENCED_PARAMETER(CallbackContext);

    PREGISTRY_CALLBACK_CONTEXT ctx = (PREGISTRY_CALLBACK_CONTEXT)CallbackContext;
    if (!ctx || !ctx->Registered || HwidIsUnloading()) {
        return STATUS_SUCCESS;
    }

    /* Recursion guard - simple global approach */
    HANDLE currentThreadId = PsGetCurrentThreadId();
    LONG expected = 0;
    if (InterlockedCompareExchange(&g_RegRecursionGuard.ActiveThreadId, (LONG)(ULONG_PTR)currentThreadId, 0) != 0) {
        if (g_RegRecursionGuard.ActiveThreadId != (LONG)(ULONG_PTR)currentThreadId) {
            /* Different thread, allow */
        } else {
            /* Same thread, check recursion */
            if (InterlockedIncrement(&g_RegRecursionGuard.RecursionCount) > 1) {
                InterlockedDecrement(&g_RegRecursionGuard.RecursionCount);
                return STATUS_SUCCESS;
            }
        }
    }

    NTSTATUS status = STATUS_SUCCESS;
    REG_NOTIFY_CLASS notifyClass = (REG_NOTIFY_CLASS)(ULONG_PTR)Argument1;
    PVOID argument2 = Argument2;

    /* We only care about post-operation query and enumerate */
    if (notifyClass == RegNtPostQueryValueKey || notifyClass == RegNtPostEnumerateValueKey) {
        /* REG_POST_OPERATION_INFORMATION structure */
        typedef struct _REG_POST_OP_INFO {
            NTSTATUS Status;
            PVOID Object;
            PVOID CallContext;
            PVOID ObjectContext;
            PVOID Reserved;
            union {
                struct {
                    PVOID KeyHandle;
                    PUNICODE_STRING ValueName;
                    ULONG TitleIndex;
                    ULONG Type;
                    PVOID Data;
                    ULONG DataLength;
                } QueryValue;
                struct {
                    PVOID KeyHandle;
                    ULONG Index;
                    PVOID KeyInformation;
                    ULONG KeyInformationClass;
                    ULONG Length;
                    PULONG ResultLength;
                } EnumerateValue;
            };
        } REG_POST_OP_INFO, *PREG_POST_OP_INFO;

        PREG_POST_OP_INFO postInfo = (PREG_POST_OP_INFO)argument2;
        
        if (NT_SUCCESS(postInfo->Status) && postInfo->Object) {
            /* Get key name using ZwQueryKey with KeyNameInformation */
            PUNICODE_STRING keyName = NULL;
            PKEY_NAME_INFORMATION nameInfo = NULL;
            ULONG nameInfoSize = 0;
            NTSTATUS qStatus = ZwQueryKey(postInfo->Object, KeyNameInformation, NULL, 0, &nameInfoSize);
            if (qStatus == STATUS_BUFFER_TOO_SMALL && nameInfoSize > 0) {
                nameInfo = ALLOC_NONPAGED(nameInfoSize);
                if (nameInfo) {
                    qStatus = ZwQueryKey(postInfo->Object, KeyNameInformation, nameInfo, nameInfoSize, &nameInfoSize);
                    if (NT_SUCCESS(qStatus) && nameInfo->NameLength > 0) {
                        /* Create a temporary UNICODE_STRING for the name */
                        static UNICODE_STRING tempName;
                        tempName.Buffer = nameInfo->Name;
                        tempName.Length = (USHORT)nameInfo->NameLength;
                        tempName.MaximumLength = (USHORT)nameInfo->NameLength;
                        keyName = &tempName;
                        
                        PUNICODE_STRING valueName = NULL;
                        if (notifyClass == RegNtPostQueryValueKey) {
                            valueName = postInfo->QueryValue.ValueName;
                        }
                        
                        PVOID* dataPtr = NULL;
                        PULONG dataSizePtr = NULL;
                        PULONG dataTypePtr = NULL;
                        
                        if (notifyClass == RegNtPostQueryValueKey) {
                            dataPtr = &postInfo->QueryValue.Data;
                            dataSizePtr = &postInfo->QueryValue.DataLength;
                            dataTypePtr = &postInfo->QueryValue.Type;
                        }
                        
                        if (dataPtr && dataSizePtr && dataTypePtr) {
                            RegistryMatchAndRewrite(ctx, keyName, valueName, dataPtr, dataSizePtr, dataTypePtr);
                        }
                    }
                }
            }
        }
    }

    /* Clear recursion guard */
    if (g_RegRecursionGuard.ActiveThreadId == (LONG)(ULONG_PTR)currentThreadId) {
        InterlockedDecrement(&g_RegRecursionGuard.RecursionCount);
        if (g_RegRecursionGuard.RecursionCount == 0) {
            InterlockedExchange(&g_RegRecursionGuard.ActiveThreadId, 0);
        }
    }

    return status;
}

/* ==================== KEY MATCHING AND REWRITING ==================== */

BOOLEAN
RegistryIsTargetKey(
    _In_ PUNICODE_STRING KeyPath,
    _In_ PCWSTR TargetPath
)
{
    if (!KeyPath || !TargetPath) return FALSE;
    
    UNICODE_STRING target;
    RtlInitUnicodeString(&target, TargetPath);
    
    return RtlEqualUnicodeString(KeyPath, &target, TRUE);
}

NTSTATUS
RegistryMatchAndRewrite(
    _In_ PREGISTRY_CALLBACK_CONTEXT Context,
    _In_ PUNICODE_STRING KeyPath,
    _In_ PUNICODE_STRING ValueName,
    _Inout_ PVOID* Data,
    _Inout_ PULONG DataSize,
    _Inout_ PULONG DataType
)
{
    if (!Context || !Data || !*Data || !DataSize || *DataSize == 0)
        return STATUS_SUCCESS;

    /* System IDs - MachineGuid */
    static const UNICODE_STRING MachineGuidKey = RTL_CONSTANT_STRING(L"\\REGISTRY\\MACHINE\\SOFTWARE\\Microsoft\\Cryptography");
    static const UNICODE_STRING MachineGuidVal = RTL_CONSTANT_STRING(L"MachineGuid");
    
    if (RegistryIsTargetKey(KeyPath, MachineGuidKey.Buffer) &&
        ValueName && RtlEqualUnicodeString(ValueName, &MachineGuidVal, TRUE)) {
        
        if (Context->FakeMachineGuid) {
            ULONG needed = (ULONG)(wcslen(Context->FakeMachineGuid) + 1) * sizeof(WCHAR);
            if (*DataSize >= needed) {
                RtlCopyMemory(*Data, Context->FakeMachineGuid, needed);
                *DataSize = needed;
                *DataType = REG_SZ;
                InterlockedIncrement(&g_HwidState.SystemIdsEntriesPatched);
            }
        }
        return STATUS_SUCCESS;
    }

    /* System IDs - MachineId (SQM) */
    static const UNICODE_STRING MachineIdKey = RTL_CONSTANT_STRING(L"\\REGISTRY\\MACHINE\\SOFTWARE\\Microsoft\\SQMClient");
    static const UNICODE_STRING MachineIdVal = RTL_CONSTANT_STRING(L"MachineId");
    
    if (RegistryIsTargetKey(KeyPath, MachineIdKey.Buffer) &&
        ValueName && RtlEqualUnicodeString(ValueName, &MachineIdVal, TRUE)) {
        
        if (Context->FakeMachineId) {
            ULONG needed = (ULONG)(wcslen(Context->FakeMachineId) + 1) * sizeof(WCHAR);
            if (*DataSize >= needed) {
                RtlCopyMemory(*Data, Context->FakeMachineId, needed);
                *DataSize = needed;
                *DataType = REG_SZ;
                InterlockedIncrement(&g_HwidState.SystemIdsEntriesPatched);
            }
        }
        return STATUS_SUCCESS;
    }

    /* System IDs - HwProfileGuid */
    static const UNICODE_STRING HwProfileKey = RTL_CONSTANT_STRING(L"\\REGISTRY\\MACHINE\\SYSTEM\\CurrentControlSet\\Control\\IDConfigDB\\Hardware Profiles\\0001");
    static const UNICODE_STRING HwProfileVal = RTL_CONSTANT_STRING(L"HwProfileGuid");
    
    if (RegistryIsTargetKey(KeyPath, HwProfileKey.Buffer) &&
        ValueName && RtlEqualUnicodeString(ValueName, &HwProfileVal, TRUE)) {
        
        if (Context->FakeHwProfileGuid) {
            ULONG needed = (ULONG)(wcslen(Context->FakeHwProfileGuid) + 1) * sizeof(WCHAR);
            if (*DataSize >= needed) {
                RtlCopyMemory(*Data, Context->FakeHwProfileGuid, needed);
                *DataSize = needed;
                *DataType = REG_SZ;
                InterlockedIncrement(&g_HwidState.SystemIdsEntriesPatched);
            }
        }
        return STATUS_SUCCESS;
    }

    /* System IDs - ComputerName */
    static const UNICODE_STRING ComputerNameKey1 = RTL_CONSTANT_STRING(L"\\REGISTRY\\MACHINE\\SYSTEM\\CurrentControlSet\\Control\\ComputerName\\ComputerName");
    static const UNICODE_STRING ComputerNameKey2 = RTL_CONSTANT_STRING(L"\\REGISTRY\\MACHINE\\SYSTEM\\CurrentControlSet\\Control\\ComputerName\\ActiveComputerName");
    static const UNICODE_STRING ComputerNameVal = RTL_CONSTANT_STRING(L"ComputerName");
    
    if ((RegistryIsTargetKey(KeyPath, ComputerNameKey1.Buffer) || RegistryIsTargetKey(KeyPath, ComputerNameKey2.Buffer)) &&
        ValueName && RtlEqualUnicodeString(ValueName, &ComputerNameVal, TRUE)) {
        
        if (Context->FakeComputerName) {
            ULONG needed = (ULONG)(wcslen(Context->FakeComputerName) + 1) * sizeof(WCHAR);
            if (*DataSize >= needed) {
                RtlCopyMemory(*Data, Context->FakeComputerName, needed);
                *DataSize = needed;
                *DataType = REG_SZ;
                InterlockedIncrement(&g_HwidState.SystemIdsEntriesPatched);
            }
        }
        return STATUS_SUCCESS;
    }

    /* Control\SystemInformation values */
    static const UNICODE_STRING SysInfoKey = RTL_CONSTANT_STRING(L"\\REGISTRY\\MACHINE\\SYSTEM\\CurrentControlSet\\Control\\SystemInformation");
    
    if (RegistryIsTargetKey(KeyPath, SysInfoKey.Buffer)) {
        for (ULONG i = 0; i < 5; i++) {
            if (Context->FakeSystemInfoValues[i] && Context->FakeSystemInfoSizes[i] > 0) {
                if (*DataSize >= Context->FakeSystemInfoSizes[i]) {
                    RtlCopyMemory(*Data, Context->FakeSystemInfoValues[i], Context->FakeSystemInfoSizes[i]);
                    *DataSize = Context->FakeSystemInfoSizes[i];
                    *DataType = REG_SZ;
                    InterlockedIncrement(&g_HwidState.SystemIdsEntriesPatched);
                    break;
                }
            }
        }
        return STATUS_SUCCESS;
    }

    /* Network MAC Addresses */
    for (ULONG i = 0; i < Context->NetworkOverrideCount; i++) {
        if (Context->NetworkOverrides[i].Active &&
            RegistryIsTargetKey(KeyPath, Context->NetworkOverrides[i].KeyPath.Buffer)) {
            
            static const UNICODE_STRING NetAddrVal = RTL_CONSTANT_STRING(L"NetworkAddress");
            if (ValueName && RtlEqualUnicodeString(ValueName, &NetAddrVal, TRUE)) {
                
                WCHAR macStr[18];
                swprintf_s(macStr, 18, L"%02X%02X%02X%02X%02X%02X",
                    Context->NetworkOverrides[i].FakeMac[0],
                    Context->NetworkOverrides[i].FakeMac[1],
                    Context->NetworkOverrides[i].FakeMac[2],
                    Context->NetworkOverrides[i].FakeMac[3],
                    Context->NetworkOverrides[i].FakeMac[4],
                    Context->NetworkOverrides[i].FakeMac[5]);
                
                ULONG bytesNeeded = (ULONG)(wcslen(macStr) + 1) * sizeof(WCHAR);
                if (*DataSize >= bytesNeeded) {
                    RtlCopyMemory(*Data, macStr, bytesNeeded);
                    *DataSize = bytesNeeded;
                    *DataType = REG_SZ;
                    InterlockedIncrement(&g_HwidState.NetworkEntriesPatched);
                }
                return STATUS_SUCCESS;
            }
        }
    }

    /* Monitor EDID */
    for (ULONG i = 0; i < Context->MonitorOverrideCount; i++) {
        if (Context->MonitorOverrides[i].Active &&
            RegistryIsTargetKey(KeyPath, Context->MonitorOverrides[i].KeyPath.Buffer)) {
            
            static const UNICODE_STRING EdidVal = RTL_CONSTANT_STRING(L"EDID");
            static const UNICODE_STRING EdidOverrideVal = RTL_CONSTANT_STRING(L"EDID_OVERRIDE");
            
            if (ValueName && (RtlEqualUnicodeString(ValueName, &EdidVal, TRUE) || RtlEqualUnicodeString(ValueName, &EdidOverrideVal, TRUE))) {
                
                if (Context->MonitorOverrides[i].FakeEdid && Context->MonitorOverrides[i].FakeEdidSize > 0) {
                    if (*DataSize >= Context->MonitorOverrides[i].FakeEdidSize) {
                        RtlCopyMemory(*Data, Context->MonitorOverrides[i].FakeEdid, Context->MonitorOverrides[i].FakeEdidSize);
                        *DataSize = Context->MonitorOverrides[i].FakeEdidSize;
                        *DataType = REG_BINARY;
                        InterlockedIncrement(&g_HwidState.MonitorEntriesPatched);
                    }
                }
                return STATUS_SUCCESS;
            }
        }
    }

    return STATUS_SUCCESS;
}

/* ==================== FAKE VALUE GENERATION ==================== */

VOID
RegistryGenerateFakeMachineGuid(_Out_ PWCHAR Buffer)
{
    ULONG rand1 = HwidRandom();
    ULONG rand2 = HwidRandom();
    ULONG rand3 = HwidRandom();
    ULONG rand4 = HwidRandom();
    
    swprintf_s(Buffer, 37, L"%08X-%04X-%04X-%04X-%04X%08X",
        rand1,
        (USHORT)(rand2 >> 16),
        (USHORT)(rand2 & 0xFFFF),
        (USHORT)(rand3 >> 16),
        (USHORT)(rand3 & 0xFFFF),
        rand4);
}

VOID
RegistryGenerateFakeMachineId(_Out_ PWCHAR Buffer)
{
    RegistryGenerateFakeMachineGuid(Buffer);
}

VOID
RegistryGenerateFakeHwProfileGuid(_Out_ PWCHAR Buffer)
{
    RegistryGenerateFakeMachineGuid(Buffer);
}

VOID
RegistryGenerateFakeComputerName(_Out_ PWCHAR Buffer)
{
    ULONG rand = HwidRandom();
    swprintf_s(Buffer, 16, L"DESKTOP-%07X", rand & 0x7FFFFFFF);
}

VOID
RegistryGenerateFakeSystemInfoValues(_In_ PREGISTRY_CALLBACK_CONTEXT Context)
{
    for (ULONG i = 0; i < 5; i++) {
        FREE_NONPAGED(Context->FakeSystemInfoValues[i]);
        Context->FakeSystemInfoValues[i] = ALLOC_NONPAGED(128);
        if (Context->FakeSystemInfoValues[i]) {
            RtlZeroMemory(Context->FakeSystemInfoValues[i], 128);
            if (i == 0) {
                swprintf_s((PWSTR)Context->FakeSystemInfoValues[i], 64, L"ASRock");
            } else if (i == 1) {
                swprintf_s((PWSTR)Context->FakeSystemInfoValues[i], 64, L"Z790 Steel Legend WiFi");
            } else if (i == 2) {
                swprintf_s((PWSTR)Context->FakeSystemInfoValues[i], 64, L"13.02");
            } else if (i == 3) {
                swprintf_s((PWSTR)Context->FakeSystemInfoValues[i], 64, L"01/29/2026");
            } else {
                swprintf_s((PWSTR)Context->FakeSystemInfoValues[i], 64, L"Default string");
            }
            Context->FakeSystemInfoSizes[i] = (ULONG)(wcslen((PWSTR)Context->FakeSystemInfoValues[i]) + 1) * sizeof(WCHAR);
        }
    }
}

VOID
RegistryGenerateFakeNetworkMac(_Inout_ PUCHAR Mac)
{
    if (!Mac) return;
    
    Mac[0] = 0x02 | (UCHAR)(HwidRandom() & 0xFC);
    for (int i = 1; i < 6; i++) {
        Mac[i] = (UCHAR)(HwidRandom() & 0xFF);
    }
}

ULONG
RegistryComputeEdidChecksum(_In_ PUCHAR Edid, _In_ ULONG Length)
{
    ULONG sum = 0;
    for (ULONG i = 0; i < Length; i++) {
        sum += Edid[i];
    }
    return (256 - (sum & 0xFF)) & 0xFF;
}

VOID
RegistryGenerateFakeEdid(
    _In_ PMONITOR_EDID_ENTRY Entry,
    _Out_ PUCHAR EdidBuffer,
    _In_ ULONG BufferSize
)
{
    UNREFERENCED_PARAMETER(Entry);
    
    if (!EdidBuffer || BufferSize < 128) return;
    
    RtlZeroMemory(EdidBuffer, BufferSize);
    
    EdidBuffer[0] = 0x00;
    EdidBuffer[1] = 0xFF;
    EdidBuffer[2] = 0xFF;
    EdidBuffer[3] = 0xFF;
    EdidBuffer[4] = 0xFF;
    EdidBuffer[5] = 0xFF;
    EdidBuffer[6] = 0xFF;
    EdidBuffer[7] = 0x00;
    
    EdidBuffer[8] = 0x2E;
    EdidBuffer[9] = 0x82;
    
    *(PUSHORT)(EdidBuffer + 10) = 0x1234;
    
    *(PULONG)(EdidBuffer + 12) = HwidRandom();
    
    EdidBuffer[16] = 0x01;
    EdidBuffer[17] = 0x24;
    
    EdidBuffer[18] = 0x01;
    EdidBuffer[19] = 0x04;
    
    EdidBuffer[20] = 0xA5;
    EdidBuffer[21] = 0x34;
    EdidBuffer[22] = 0x1E;
    EdidBuffer[23] = 0x78;
    EdidBuffer[24] = 0x0A;
    
    for (int i = 25; i <= 35; i++) {
        EdidBuffer[i] = (UCHAR)(HwidRandom() & 0xFF);
    }
    
    EdidBuffer[35] = 0x00;
    EdidBuffer[36] = 0x00;
    EdidBuffer[37] = 0x00;
    EdidBuffer[38] = 0x00;
    
    for (int i = 38; i <= 53; i++) {
        EdidBuffer[i] = 0x01;
    }
    
    int descriptorOffsets[4] = { 54, 72, 90, 108 };
    
    for (int d = 0; d < 4; d++) {
        int off = descriptorOffsets[d];
        
        if (d == 0) {
            *(PULONG)(EdidBuffer + off) = 0x1C5A2000;
            EdidBuffer[off + 4] = 0x80;
            EdidBuffer[off + 5] = 0x07;
            EdidBuffer[off + 6] = 0x50;
            EdidBuffer[off + 7] = 0x04;
            EdidBuffer[off + 8] = 0x0E;
            EdidBuffer[off + 9] = 0x30;
            EdidBuffer[off + 10] = 0x20;
            EdidBuffer[off + 11] = 0x36;
            EdidBuffer[off + 12] = 0x00;
            EdidBuffer[off + 13] = 0xDA;
            EdidBuffer[off + 14] = 0x10;
            EdidBuffer[off + 15] = 0x00;
            EdidBuffer[off + 16] = 0x00;
            EdidBuffer[off + 17] = 0x18;
        } else if (d == 1) {
            EdidBuffer[off] = 0x00;
            EdidBuffer[off + 1] = 0x00;
            EdidBuffer[off + 2] = 0x00;
            EdidBuffer[off + 3] = 0xFC;
            EdidBuffer[off + 4] = 0x00;
            wcscpy_s((PWSTR)(EdidBuffer + off + 5), 13, L"LG UltraFine");
        } else if (d == 2) {
            EdidBuffer[off] = 0x00;
            EdidBuffer[off + 1] = 0x00;
            EdidBuffer[off + 2] = 0x00;
            EdidBuffer[off + 3] = 0xFF;
            EdidBuffer[off + 4] = 0x00;
            swprintf_s((PWSTR)(EdidBuffer + off + 5), 13, L"%08X", HwidRandom());
        } else {
            EdidBuffer[off] = 0x00;
            EdidBuffer[off + 1] = 0x00;
            EdidBuffer[off + 2] = 0x00;
            EdidBuffer[off + 3] = 0xFD;
            EdidBuffer[off + 4] = 0x00;
            EdidBuffer[off + 5] = 0x32;
            EdidBuffer[off + 6] = 0x96;
            EdidBuffer[off + 7] = 0x1F;
            EdidBuffer[off + 8] = 0x90;
            EdidBuffer[off + 9] = 0x64;
            for (int i = 10; i < 18; i++) {
                EdidBuffer[off + i] = 0x00;
            }
        }
    }
    
    EdidBuffer[126] = 0x00;
    EdidBuffer[127] = (UCHAR)RegistryComputeEdidChecksum(EdidBuffer, 127);
}

/* ==================== OVERRIDE BUILDING ==================== */

NTSTATUS
RegistryBuildOverrides(_In_ PREGISTRY_CALLBACK_CONTEXT Context)
{
    PTEMP_ENGINE_CONFIG config = &g_HwidState.ActiveConfig;
    
    RegistryFreeOverrides(Context);
    
    Context->FakeMachineGuid = ALLOC_NONPAGED(37 * sizeof(WCHAR));
    Context->FakeMachineId = ALLOC_NONPAGED(37 * sizeof(WCHAR));
    Context->FakeHwProfileGuid = ALLOC_NONPAGED(37 * sizeof(WCHAR));
    Context->FakeComputerName = ALLOC_NONPAGED(16 * sizeof(WCHAR));
    
    if (Context->FakeMachineGuid) RegistryGenerateFakeMachineGuid(Context->FakeMachineGuid);
    if (Context->FakeMachineId) RegistryGenerateFakeMachineId(Context->FakeMachineId);
    if (Context->FakeHwProfileGuid) RegistryGenerateFakeHwProfileGuid(Context->FakeHwProfileGuid);
    if (Context->FakeComputerName) RegistryGenerateFakeComputerName(Context->FakeComputerName);
    
    RegistryGenerateFakeSystemInfoValues(Context);
    
    /* Network MAC overrides */
    for (ULONG i = 0; i < config->NetworkMacCount && i < MAX_NETWORK_ADAPTERS; i++) {
        if (config->NetworkMacs[i].NetCfgInstanceId[0] && !config->NetworkMacs[i].IsVirtual) {
            if (Context->NetworkOverrideCount < MAX_NETWORK_ADAPTERS) {
                WCHAR keyPath[260];
                swprintf_s(keyPath, 260, L"\\REGISTRY\\MACHINE\\SYSTEM\\CurrentControlSet\\Control\\Class\\{4d36e972-e325-11ce-bfc1-08002be10318}\\%04lu", i);
                
                UNICODE_STRING uStr;
                RtlInitUnicodeString(&uStr, keyPath);
                Context->NetworkOverrides[Context->NetworkOverrideCount].KeyPath = uStr;
                RtlCopyMemory(Context->NetworkOverrides[Context->NetworkOverrideCount].FakeMac, 
                             config->NetworkMacs[i].FakeMac, 6);
                Context->NetworkOverrides[Context->NetworkOverrideCount].Active = TRUE;
                Context->NetworkOverrideCount++;
            }
        }
    }
    
    /* Monitor EDID overrides */
    for (ULONG i = 0; i < config->MonitorEdidCount && i < MAX_MONITORS; i++) {
        if (config->MonitorEdids[i].DeviceParametersKey[0]) {
            if (Context->MonitorOverrideCount < MAX_MONITORS) {
                RtlInitUnicodeString(&Context->MonitorOverrides[Context->MonitorOverrideCount].KeyPath, 
                                    config->MonitorEdids[i].DeviceParametersKey);
                
                Context->MonitorOverrides[Context->MonitorOverrideCount].FakeEdid = ALLOC_NONPAGED(128);
                Context->MonitorOverrides[Context->MonitorOverrideCount].FakeEdidSize = 128;
                
                if (Context->MonitorOverrides[Context->MonitorOverrideCount].FakeEdid) {
                    RegistryGenerateFakeEdid(&config->MonitorEdids[i], 
                                            Context->MonitorOverrides[Context->MonitorOverrideCount].FakeEdid, 128);
                }
                
                Context->MonitorOverrides[Context->MonitorOverrideCount].Active = TRUE;
                Context->MonitorOverrideCount++;
            }
        }
    }
    
    return STATUS_SUCCESS;
}

VOID
RegistryFreeOverrides(_In_ PREGISTRY_CALLBACK_CONTEXT Context)
{
    FREE_NONPAGED(Context->FakeMachineGuid);
    FREE_NONPAGED(Context->FakeMachineId);
    FREE_NONPAGED(Context->FakeHwProfileGuid);
    FREE_NONPAGED(Context->FakeComputerName);
    
    for (ULONG i = 0; i < 5; i++) {
        FREE_NONPAGED(Context->FakeSystemInfoValues[i]);
        Context->FakeSystemInfoSizes[i] = 0;
    }
    
    for (ULONG i = 0; i < Context->NetworkOverrideCount; i++) {
        RtlZeroMemory(&Context->NetworkOverrides[i], sizeof(Context->NetworkOverrides[0]));
    }
    Context->NetworkOverrideCount = 0;
    
    for (ULONG i = 0; i < Context->MonitorOverrideCount; i++) {
        FREE_NONPAGED(Context->MonitorOverrides[i].FakeEdid);
        RtlZeroMemory(&Context->MonitorOverrides[i], sizeof(Context->MonitorOverrides[0]));
    }
    Context->MonitorOverrideCount = 0;
}

/* ==================== PUBLIC API ==================== */

NTSTATUS
InstallRegistryCallback(VOID)
{
    PHWID_GLOBAL_STATE state = &g_HwidState;
    PREGISTRY_CALLBACK_CONTEXT ctx = state->RegistryContext;

    if (!ctx) {
        return STATUS_UNSUCCESSFUL;
    }

    if (InterlockedCompareExchange(&state->RegistryCallbackActive, 1, 0) != 0) {
        return STATUS_ALREADY_COMMITTED;
    }

    NTSTATUS status = RegistryBuildOverrides(ctx);
    if (!NT_SUCCESS(status)) {
        InterlockedExchange(&state->RegistryCallbackActive, 0);
        return status;
    }

    UNICODE_STRING altitude;
    RtlInitUnicodeString(&altitude, L"385200");
    
    status = CmRegisterCallbackEx(
        RegistryCallback,
        &altitude,
        g_HwidState.DriverObject,
        ctx,
        &ctx->Cookie,
        NULL
    );

    if (!NT_SUCCESS(status)) {
        RegistryFreeOverrides(ctx);
        InterlockedExchange(&state->RegistryCallbackActive, 0);
        return status;
    }

    ctx->Registered = TRUE;

    DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL,
        "[HWIDTempEngine] Registry callback registered\n");

    return STATUS_SUCCESS;
}

VOID
RemoveRegistryCallback(VOID)
{
    PHWID_GLOBAL_STATE state = &g_HwidState;
    PREGISTRY_CALLBACK_CONTEXT ctx = state->RegistryContext;

    if (!ctx || !ctx->Registered) {
        return;
    }

    if (InterlockedCompareExchange(&state->RegistryCallbackActive, 0, 1) == 0) {
        return;
    }

    NTSTATUS status = CmUnRegisterCallback(ctx->Cookie);
    if (!NT_SUCCESS(status)) {
        DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_ERROR_LEVEL,
            "[HWIDTempEngine] CmUnRegisterCallback failed: 0x%08X\n", status);
    }

    ctx->Registered = FALSE;
    RegistryFreeOverrides(ctx);

    DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_INFO_LEVEL,
        "[HWIDTempEngine] Registry callback unregistered\n");
}

NTSTATUS
SetSystemIdsConfig(_In_ PTEMP_ENGINE_CONFIG Config)
{
    PHWID_GLOBAL_STATE state = &g_HwidState;
    KIRQL oldIrql;

    KeAcquireSpinLock(&state->ConfigLock, &oldIrql);
    RtlCopyMemory(&state->ActiveConfig, Config, sizeof(TEMP_ENGINE_CONFIG));
    state->ConfigActive = TRUE;
    state->ConfigRevision++;
    KeReleaseSpinLock(&state->ConfigLock, oldIrql);

    if (state->RegistryCallbackActive && state->RegistryContext) {
        RegistryBuildOverrides(state->RegistryContext);
    }

    return STATUS_SUCCESS;
}

NTSTATUS
ClearSystemIdsConfig(VOID)
{
    PHWID_GLOBAL_STATE state = &g_HwidState;
    KIRQL oldIrql;

    KeAcquireSpinLock(&state->ConfigLock, &oldIrql);
    RtlZeroMemory(&state->ActiveConfig, sizeof(TEMP_ENGINE_CONFIG));
    state->ConfigActive = FALSE;
    state->ConfigRevision++;
    KeReleaseSpinLock(&state->ConfigLock, oldIrql);

    if (state->RegistryContext) {
        RegistryFreeOverrides(state->RegistryContext);
    }

    return STATUS_SUCCESS;
}

ULONG GetRegistryCallbackActive(VOID) { return (ULONG)InterlockedCompareExchange(&g_HwidState.RegistryCallbackActive, 0, 0); }
ULONG GetSystemIdsEntriesPatched(VOID) { return (ULONG)InterlockedCompareExchange(&g_HwidState.SystemIdsEntriesPatched, 0, 0); }
ULONG GetNetworkEntriesPatched(VOID) { return (ULONG)InterlockedCompareExchange(&g_HwidState.NetworkEntriesPatched, 0, 0); }
ULONG GetMonitorEntriesPatched(VOID) { return (ULONG)InterlockedCompareExchange(&g_HwidState.MonitorEntriesPatched, 0, 0); }

#endif /* _AMD64_ */