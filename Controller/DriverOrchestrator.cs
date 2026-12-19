using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32.SafeHandles;

namespace FullHWIDTempEngine
{
    public sealed class OrchestratedRunResult
    {
        public SessionExecutionMode Mode { get; set; }
        public bool KernelDriverLoaded { get; set; }
        public bool KernelConfigApplied { get; set; }
        public int LastWin32Error { get; set; }
        public TempEngineStatus KernelStatus { get; set; }
        public TempEngineConfig? ActiveConfig { get; set; }
        public List<string> Logs { get; } = new();
    }

    /// <summary>
    /// Transparent WDM control-device IOCTL client.
    /// Communicates only with an already-loaded control device via documented
    /// non-sensitive configuration and status IOCTLs. Does not install, load,
    /// start, stop, or delete services, and performs no registry, disk, or
    /// firmware modifications.
    /// </summary>
    public sealed class DriverOrchestrator : IDisposable
    {
        public const string ServiceName = "HWIDTempEngine";

        private readonly string _driversDirectory;
        private readonly Action<string> _logCallback;

        public string DriversDirectory => _driversDirectory;
        public string SysPath => Path.Combine(_driversDirectory, "HWIDTempEngine.sys");

        public DriverOrchestrator(
            string driversDirectory = null,
            BackupStore backupStore = null,
            Action<string> logCallback = null)
        {
            _ = backupStore;
            _driversDirectory = string.IsNullOrWhiteSpace(driversDirectory)
                ? Path.Combine(BackupStore.ResolveOutDirectory(), "drivers")
                : Path.GetFullPath(driversDirectory);
            _logCallback = logCallback;
        }

        public string GetDriverCertificateStatus()
        {
            if (!File.Exists(SysPath)) return "Driver binary missing";
            try
            {
                using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(SysPath));
                return $"Signed ({cert.Subject}, Thumbprint={cert.Thumbprint})";
            }
            catch
            {
                return "Unsigned or signature unreadable";
            }
        }

        public TempEngineStatus GetKernelStatus()
        {
            TryGetKernelStatus(out TempEngineStatus status, out _);
            return status;
        }

        public bool TryGetKernelStatus(out TempEngineStatus status, out int win32Error)
        {
            status = new TempEngineStatus();
            win32Error = 0;

            try
            {
                SharedContract.AssertLayout(verbose: false);
                using SafeFileHandle handle = OpenDeviceHandle(NativeMethods.GENERIC_READ);
                if (handle == null || handle.IsInvalid)
                {
                    win32Error = Marshal.GetLastWin32Error();
                    return false;
                }

                int size = Marshal.SizeOf<TempEngineStatus>();
                IntPtr outBuf = Marshal.AllocHGlobal(size);
                try
                {
                    bool ok = NativeMethods.DeviceIoControl(
                        handle,
                        SharedContract.IoctlGetStatus,
                        IntPtr.Zero,
                        0,
                        outBuf,
                        (uint)size,
                        out uint bytesReturned,
                        IntPtr.Zero);

                    if (!ok)
                    {
                        win32Error = Marshal.GetLastWin32Error();
                        return false;
                    }

                    if (bytesReturned < (uint)size)
                    {
                        win32Error = 24; // ERROR_BAD_LENGTH
                        return false;
                    }

                    status = Marshal.PtrToStructure<TempEngineStatus>(outBuf);
                    return true;
                }
                finally
                {
                    Marshal.FreeHGlobal(outBuf);
                }
            }
            catch
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }
        }

        public bool TryGetKernelConfig(out TempEngineConfig config, out int win32Error)
        {
            config = default;
            win32Error = 0;

            try
            {
                SharedContract.AssertLayout(verbose: false);
                using SafeFileHandle handle = OpenDeviceHandle(NativeMethods.GENERIC_READ);
                if (handle == null || handle.IsInvalid)
                {
                    win32Error = Marshal.GetLastWin32Error();
                    return false;
                }

                int size = Marshal.SizeOf<TempEngineConfig>();
                IntPtr outBuf = Marshal.AllocHGlobal(size);
                try
                {
                    bool ok = NativeMethods.DeviceIoControl(
                        handle,
                        SharedContract.IoctlGetConfig,
                        IntPtr.Zero,
                        0,
                        outBuf,
                        (uint)size,
                        out uint bytesReturned,
                        IntPtr.Zero);

                    if (!ok)
                    {
                        win32Error = Marshal.GetLastWin32Error();
                        return false;
                    }

                    if (bytesReturned < (uint)size)
                    {
                        win32Error = 24; // ERROR_BAD_LENGTH
                        return false;
                    }

                    config = Marshal.PtrToStructure<TempEngineConfig>(outBuf);
                    return true;
                }
                finally
                {
                    Marshal.FreeHGlobal(outBuf);
                }
            }
            catch
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }
        }

        public OrchestratedRunResult SetConfig(TempEngineConfig config)
        {
            var result = new OrchestratedRunResult();
            SharedContract.AssertLayout(verbose: false);

            Log(result, "[WDM-Client] Opening control device for IOCTL_HWID_SET_CONFIG...");
            using SafeFileHandle handle = OpenDeviceHandle(NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE);
            if (handle == null || handle.IsInvalid)
            {
                result.LastWin32Error = Marshal.GetLastWin32Error();
                result.Mode = SessionExecutionMode.Inactive;
                Log(result, $"[WDM-Client] Control device unavailable (win32={result.LastWin32Error}). Driver is not loaded.");
                return result;
            }

            int size = Marshal.SizeOf<TempEngineConfig>();
            IntPtr inBuf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(config, inBuf, fDeleteOld: false);
                bool ok = NativeMethods.DeviceIoControl(
                    handle,
                    SharedContract.IoctlSetConfig,
                    inBuf,
                    (uint)size,
                    IntPtr.Zero,
                    0,
                    out _,
                    IntPtr.Zero);

                if (!ok)
                {
                    result.LastWin32Error = Marshal.GetLastWin32Error();
                    Log(result, $"[WDM-Client] IOCTL_HWID_SET_CONFIG failed (win32={result.LastWin32Error}).");
                }
                else
                {
                    result.KernelDriverLoaded = true;
                    result.KernelConfigApplied = true;
                    result.Mode = SessionExecutionMode.KernelDriver;
                    Log(result, "[WDM-Client] IOCTL_HWID_SET_CONFIG succeeded.");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(inBuf);
            }

            if (TryGetKernelStatus(out TempEngineStatus status, out _))
            {
                result.KernelStatus = status;
                result.KernelDriverLoaded = status.DriverLoaded != 0;
            }

            if (TryGetKernelConfig(out TempEngineConfig activeCfg, out _))
            {
                result.ActiveConfig = activeCfg;
            }

            return result;
        }

        public OrchestratedRunResult ClearConfig()
        {
            var result = new OrchestratedRunResult();
            SharedContract.AssertLayout(verbose: false);

            Log(result, "[WDM-Client] Opening control device for IOCTL_HWID_CLEAR_CONFIG...");
            using SafeFileHandle handle = OpenDeviceHandle(NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE);
            if (handle == null || handle.IsInvalid)
            {
                result.LastWin32Error = Marshal.GetLastWin32Error();
                result.Mode = SessionExecutionMode.Inactive;
                Log(result, $"[WDM-Client] Control device unavailable (win32={result.LastWin32Error}). Driver is not loaded.");
                return result;
            }

            bool ok = NativeMethods.DeviceIoControl(
                handle,
                SharedContract.IoctlClearConfig,
                IntPtr.Zero,
                0,
                IntPtr.Zero,
                0,
                out _,
                IntPtr.Zero);

            if (!ok)
            {
                result.LastWin32Error = Marshal.GetLastWin32Error();
                Log(result, $"[WDM-Client] IOCTL_HWID_CLEAR_CONFIG failed (win32={result.LastWin32Error}).");
            }
            else
            {
                result.KernelDriverLoaded = true;
                result.KernelConfigApplied = false;
                result.Mode = SessionExecutionMode.Inactive;
                Log(result, "[WDM-Client] IOCTL_HWID_CLEAR_CONFIG succeeded.");
            }

            if (TryGetKernelStatus(out TempEngineStatus status, out _))
            {
                result.KernelStatus = status;
                result.KernelDriverLoaded = status.DriverLoaded != 0;
            }

            return result;
        }

        public OrchestratedRunResult SetBiosVersion(byte[] biosVersionBuffer)
        {
            var result = new OrchestratedRunResult();
            SharedContract.AssertLayout(verbose: false);

            Log(result, "[WDM-Client] Opening control device for IOCTL_HWID_SET_BIOS_VER...");
            using SafeFileHandle handle = OpenDeviceHandle(NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE);
            if (handle == null || handle.IsInvalid)
            {
                result.LastWin32Error = Marshal.GetLastWin32Error();
                result.Mode = SessionExecutionMode.Inactive;
                Log(result, $"[WDM-Client] Control device unavailable (win32={result.LastWin32Error}). Driver is not loaded.");
                return result;
            }

            if (biosVersionBuffer == null || biosVersionBuffer.Length != 32)
            {
                result.LastWin32Error = 87;
                Log(result, "[WDM-Client] BIOS version buffer must be exactly 32 bytes.");
                return result;
            }

            IntPtr inBuf = Marshal.AllocHGlobal(32);
            try
            {
                Marshal.Copy(biosVersionBuffer, 0, inBuf, 32);
                bool ok = NativeMethods.DeviceIoControl(
                    handle,
                    SharedContract.IoctlSetBiosVer,
                    inBuf,
                    32,
                    IntPtr.Zero,
                    0,
                    out _,
                    IntPtr.Zero);

                if (!ok)
                {
                    result.LastWin32Error = Marshal.GetLastWin32Error();
                    Log(result, $"[WDM-Client] IOCTL_HWID_SET_BIOS_VER failed (win32={result.LastWin32Error}).");
                }
                else
                {
                    result.KernelDriverLoaded = true;
                    result.KernelConfigApplied = true;
                    result.Mode = SessionExecutionMode.KernelDriver;
                    Log(result, "[WDM-Client] IOCTL_HWID_SET_BIOS_VER succeeded.");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(inBuf);
            }

            if (TryGetKernelStatus(out TempEngineStatus status, out _))
            {
                result.KernelStatus = status;
                result.KernelDriverLoaded = status.DriverLoaded != 0;
            }

            return result;
        }

        public OrchestratedRunResult SetDiskModels(DiskModelList diskModels)
        {
            var result = new OrchestratedRunResult();
            SharedContract.AssertLayout(verbose: false);

            Log(result, "[WDM-Client] Opening control device for IOCTL_HWID_SET_DISK_MODELS...");
            using SafeFileHandle handle = OpenDeviceHandle(NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE);
            if (handle == null || handle.IsInvalid)
            {
                result.LastWin32Error = Marshal.GetLastWin32Error();
                result.Mode = SessionExecutionMode.Inactive;
                Log(result, $"[WDM-Client] Control device unavailable (win32={result.LastWin32Error}). Driver is not loaded.");
                return result;
            }

            int size = Marshal.SizeOf<DiskModelList>();
            IntPtr inBuf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(diskModels, inBuf, fDeleteOld: false);
                bool ok = NativeMethods.DeviceIoControl(
                    handle,
                    SharedContract.IoctlSetDiskModels,
                    inBuf,
                    (uint)size,
                    IntPtr.Zero,
                    0,
                    out _,
                    IntPtr.Zero);

                if (!ok)
                {
                    result.LastWin32Error = Marshal.GetLastWin32Error();
                    Log(result, $"[WDM-Client] IOCTL_HWID_SET_DISK_MODELS failed (win32={result.LastWin32Error}).");
                }
                else
                {
                    result.KernelDriverLoaded = true;
                    result.KernelConfigApplied = true;
                    result.Mode = SessionExecutionMode.KernelDriver;
                    Log(result, "[WDM-Client] IOCTL_HWID_SET_DISK_MODELS succeeded.");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(inBuf);
            }

            if (TryGetKernelStatus(out TempEngineStatus status, out _))
            {
                result.KernelStatus = status;
                result.KernelDriverLoaded = status.DriverLoaded != 0;
            }

            return result;
        }

        public OrchestratedRunResult SetNsiMacs(NsiMacList nsiMacs)
        {
            var result = new OrchestratedRunResult();
            SharedContract.AssertLayout(verbose: false);

            Log(result, "[WDM-Client] Opening control device for IOCTL_HWID_SET_NSI_MACS...");
            using SafeFileHandle handle = OpenDeviceHandle(NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE);
            if (handle == null || handle.IsInvalid)
            {
                result.LastWin32Error = Marshal.GetLastWin32Error();
                result.Mode = SessionExecutionMode.Inactive;
                Log(result, $"[WDM-Client] Control device unavailable (win32={result.LastWin32Error}). Driver is not loaded.");
                return result;
            }

            int size = Marshal.SizeOf<NsiMacList>();
            IntPtr inBuf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(nsiMacs, inBuf, fDeleteOld: false);
                bool ok = NativeMethods.DeviceIoControl(
                    handle,
                    SharedContract.IoctlSetNsiMacs,
                    inBuf,
                    (uint)size,
                    IntPtr.Zero,
                    0,
                    out _,
                    IntPtr.Zero);

                if (!ok)
                {
                    result.LastWin32Error = Marshal.GetLastWin32Error();
                    Log(result, $"[WDM-Client] IOCTL_HWID_SET_NSI_MACS failed (win32={result.LastWin32Error}).");
                }
                else
                {
                    result.KernelDriverLoaded = true;
                    result.KernelConfigApplied = true;
                    result.Mode = SessionExecutionMode.KernelDriver;
                    Log(result, "[WDM-Client] IOCTL_HWID_SET_NSI_MACS succeeded.");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(inBuf);
            }

            if (TryGetKernelStatus(out TempEngineStatus status, out _))
            {
                result.KernelStatus = status;
                result.KernelDriverLoaded = status.DriverLoaded != 0;
            }

            return result;
        }

        public OrchestratedRunResult SetSmbios(SmbiosOverrideList smbios)
        {
            var result = new OrchestratedRunResult();
            SharedContract.AssertLayout(verbose: false);

            Log(result, "[WDM-Client] Opening control device for IOCTL_HWID_SET_SMBIOS...");
            using SafeFileHandle handle = OpenDeviceHandle(NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE);
            if (handle == null || handle.IsInvalid)
            {
                result.LastWin32Error = Marshal.GetLastWin32Error();
                result.Mode = SessionExecutionMode.Inactive;
                Log(result, $"[WDM-Client] Control device unavailable (win32={result.LastWin32Error}). Driver is not loaded.");
                return result;
            }

            int size = Marshal.SizeOf<SmbiosOverrideList>();
            IntPtr inBuf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(smbios, inBuf, fDeleteOld: false);
                bool ok = NativeMethods.DeviceIoControl(
                    handle,
                    SharedContract.IoctlSetSmbios,
                    inBuf,
                    (uint)size,
                    IntPtr.Zero,
                    0,
                    out _,
                    IntPtr.Zero);

                if (!ok)
                {
                    result.LastWin32Error = Marshal.GetLastWin32Error();
                    Log(result, $"[WDM-Client] IOCTL_HWID_SET_SMBIOS failed (win32={result.LastWin32Error}).");
                }
                else
                {
                    result.KernelDriverLoaded = true;
                    result.KernelConfigApplied = true;
                    result.Mode = SessionExecutionMode.KernelDriver;
                    Log(result, "[WDM-Client] IOCTL_HWID_SET_SMBIOS succeeded.");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(inBuf);
            }

            if (TryGetKernelStatus(out TempEngineStatus status, out _))
            {
                result.KernelStatus = status;
                result.KernelDriverLoaded = status.DriverLoaded != 0;
            }

            return result;
        }

        public OrchestratedRunResult SetSystemIds(SystemIdOverrideList systemIds)
        {
            var result = new OrchestratedRunResult();
            SharedContract.AssertLayout(verbose: false);

            Log(result, "[WDM-Client] Opening control device for IOCTL_HWID_SET_SYSTEM_IDS...");
            using SafeFileHandle handle = OpenDeviceHandle(NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE);
            if (handle == null || handle.IsInvalid)
            {
                result.LastWin32Error = Marshal.GetLastWin32Error();
                result.Mode = SessionExecutionMode.Inactive;
                Log(result, $"[WDM-Client] Control device unavailable (win32={result.LastWin32Error}). Driver is not loaded.");
                return result;
            }

            int size = Marshal.SizeOf<SystemIdOverrideList>();
            IntPtr inBuf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(systemIds, inBuf, fDeleteOld: false);
                bool ok = NativeMethods.DeviceIoControl(
                    handle,
                    SharedContract.IoctlSetSystemIds,
                    inBuf,
                    (uint)size,
                    IntPtr.Zero,
                    0,
                    out _,
                    IntPtr.Zero);

                if (!ok)
                {
                    result.LastWin32Error = Marshal.GetLastWin32Error();
                    Log(result, $"[WDM-Client] IOCTL_HWID_SET_SYSTEM_IDS failed (win32={result.LastWin32Error}).");
                }
                else
                {
                    result.KernelDriverLoaded = true;
                    result.KernelConfigApplied = true;
                    result.Mode = SessionExecutionMode.KernelDriver;
                    Log(result, "[WDM-Client] IOCTL_HWID_SET_SYSTEM_IDS succeeded.");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(inBuf);
            }

            if (TryGetKernelStatus(out TempEngineStatus status, out _))
            {
                result.KernelStatus = status;
                result.KernelDriverLoaded = status.DriverLoaded != 0;
            }

            return result;
        }

        public OrchestratedRunResult SetVolumeSerials(VolumeSerialList volumeSerials)
        {
            var result = new OrchestratedRunResult();
            SharedContract.AssertLayout(verbose: false);

            Log(result, "[WDM-Client] Opening control device for IOCTL_HWID_SET_VOLUME_SERIALS...");
            using SafeFileHandle handle = OpenDeviceHandle(NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE);
            if (handle == null || handle.IsInvalid)
            {
                result.LastWin32Error = Marshal.GetLastWin32Error();
                result.Mode = SessionExecutionMode.Inactive;
                Log(result, $"[WDM-Client] Control device unavailable (win32={result.LastWin32Error}). Driver is not loaded.");
                return result;
            }

            int size = Marshal.SizeOf<VolumeSerialList>();
            IntPtr inBuf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(volumeSerials, inBuf, fDeleteOld: false);
                bool ok = NativeMethods.DeviceIoControl(
                    handle,
                    SharedContract.IoctlSetVolumeSerials,
                    inBuf,
                    (uint)size,
                    IntPtr.Zero,
                    0,
                    out _,
                    IntPtr.Zero);

                if (!ok)
                {
                    result.LastWin32Error = Marshal.GetLastWin32Error();
                    Log(result, $"[WDM-Client] IOCTL_HWID_SET_VOLUME_SERIALS failed (win32={result.LastWin32Error}).");
                }
                else
                {
                    result.KernelDriverLoaded = true;
                    result.KernelConfigApplied = true;
                    result.Mode = SessionExecutionMode.KernelDriver;
                    Log(result, "[WDM-Client] IOCTL_HWID_SET_VOLUME_SERIALS succeeded.");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(inBuf);
            }

            if (TryGetKernelStatus(out TempEngineStatus status, out _))
            {
                result.KernelStatus = status;
                result.KernelDriverLoaded = status.DriverLoaded != 0;
            }

            return result;
        }

        public OrchestratedRunResult SetNetworkMacs(NetworkMacList networkMacs)
        {
            var result = new OrchestratedRunResult();
            SharedContract.AssertLayout(verbose: false);

            Log(result, "[WDM-Client] Opening control device for IOCTL_HWID_SET_NETWORK_MACS...");
            using SafeFileHandle handle = OpenDeviceHandle(NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE);
            if (handle == null || handle.IsInvalid)
            {
                result.LastWin32Error = Marshal.GetLastWin32Error();
                result.Mode = SessionExecutionMode.Inactive;
                Log(result, $"[WDM-Client] Control device unavailable (win32={result.LastWin32Error}). Driver is not loaded.");
                return result;
            }

            int size = Marshal.SizeOf<NetworkMacList>();
            IntPtr inBuf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(networkMacs, inBuf, fDeleteOld: false);
                bool ok = NativeMethods.DeviceIoControl(
                    handle,
                    SharedContract.IoctlSetNetworkMacs,
                    inBuf,
                    (uint)size,
                    IntPtr.Zero,
                    0,
                    out _,
                    IntPtr.Zero);

                if (!ok)
                {
                    result.LastWin32Error = Marshal.GetLastWin32Error();
                    Log(result, $"[WDM-Client] IOCTL_HWID_SET_NETWORK_MACS failed (win32={result.LastWin32Error}).");
                }
                else
                {
                    result.KernelDriverLoaded = true;
                    result.KernelConfigApplied = true;
                    result.Mode = SessionExecutionMode.KernelDriver;
                    Log(result, "[WDM-Client] IOCTL_HWID_SET_NETWORK_MACS succeeded.");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(inBuf);
            }

            if (TryGetKernelStatus(out TempEngineStatus status, out _))
            {
                result.KernelStatus = status;
                result.KernelDriverLoaded = status.DriverLoaded != 0;
            }

            return result;
        }

        public OrchestratedRunResult SetMonitorEdid(MonitorEdidList monitorEdids)
        {
            var result = new OrchestratedRunResult();
            SharedContract.AssertLayout(verbose: false);

            Log(result, "[WDM-Client] Opening control device for IOCTL_HWID_SET_MONITOR_EDID...");
            using SafeFileHandle handle = OpenDeviceHandle(NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE);
            if (handle == null || handle.IsInvalid)
            {
                result.LastWin32Error = Marshal.GetLastWin32Error();
                result.Mode = SessionExecutionMode.Inactive;
                Log(result, $"[WDM-Client] Control device unavailable (win32={result.LastWin32Error}). Driver is not loaded.");
                return result;
            }

            int size = Marshal.SizeOf<MonitorEdidList>();
            IntPtr inBuf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(monitorEdids, inBuf, fDeleteOld: false);
                bool ok = NativeMethods.DeviceIoControl(
                    handle,
                    SharedContract.IoctlSetMonitorEdid,
                    inBuf,
                    (uint)size,
                    IntPtr.Zero,
                    0,
                    out _,
                    IntPtr.Zero);

                if (!ok)
                {
                    result.LastWin32Error = Marshal.GetLastWin32Error();
                    Log(result, $"[WDM-Client] IOCTL_HWID_SET_MONITOR_EDID failed (win32={result.LastWin32Error}).");
                }
                else
                {
                    result.KernelDriverLoaded = true;
                    result.KernelConfigApplied = true;
                    result.Mode = SessionExecutionMode.KernelDriver;
                    Log(result, "[WDM-Client] IOCTL_HWID_SET_MONITOR_EDID succeeded.");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(inBuf);
            }

            if (TryGetKernelStatus(out TempEngineStatus status, out _))
            {
                result.KernelStatus = status;
                result.KernelDriverLoaded = status.DriverLoaded != 0;
            }

            return result;
        }

        public DryRunResult RunDryRun(TempEngineConfig config)
        {
            var result = new DryRunResult();
            SharedContract.AssertLayout(verbose: false);

            Log(result, "[WDM-Client] Opening control device for IOCTL_HWID_DRY_RUN...");
            using SafeFileHandle handle = OpenDeviceHandle(NativeMethods.GENERIC_READ);
            if (handle == null || handle.IsInvalid)
            {
                Log(result, $"[WDM-Client] Control device unavailable (win32={Marshal.GetLastWin32Error()}). Driver is not loaded.");
                return result;
            }

            int inSize = Marshal.SizeOf<TempEngineConfig>();
            int outSize = Marshal.SizeOf<DryRunResult>();
            IntPtr inBuf = Marshal.AllocHGlobal(inSize);
            IntPtr outBuf = Marshal.AllocHGlobal(outSize);
            try
            {
                Marshal.StructureToPtr(config, inBuf, fDeleteOld: false);
                bool ok = NativeMethods.DeviceIoControl(
                    handle,
                    SharedContract.IoctlDryRun,
                    inBuf,
                    (uint)inSize,
                    outBuf,
                    (uint)outSize,
                    out uint bytesReturned,
                    IntPtr.Zero);

                if (!ok)
                {
                    Log(result, $"[WDM-Client] IOCTL_HWID_DRY_RUN failed (win32={Marshal.GetLastWin32Error()}).");
                }
                else if (bytesReturned >= (uint)outSize)
                {
                    result = Marshal.PtrToStructure<DryRunResult>(outBuf);
                    Log(result, $"[WDM-Client] IOCTL_HWID_DRY_RUN succeeded: {result.SuccessCount} OK, {result.SkipCount} skipped, {result.ErrorCount} errors.");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(inBuf);
                Marshal.FreeHGlobal(outBuf);
            }

            return result;
        }

        public SelfCheckResult RunSelfCheck()
        {
            var result = new SelfCheckResult();
            SharedContract.AssertLayout(verbose: false);

            Log(result, "[WDM-Client] Opening control device for IOCTL_HWID_SELF_CHECK...");
            using SafeFileHandle handle = OpenDeviceHandle(NativeMethods.GENERIC_READ);
            if (handle == null || handle.IsInvalid)
            {
                Log(result, $"[WDM-Client] Control device unavailable (win32={Marshal.GetLastWin32Error()}). Driver is not loaded.");
                return result;
            }

            int outSize = Marshal.SizeOf<SelfCheckResult>();
            IntPtr outBuf = Marshal.AllocHGlobal(outSize);
            try
            {
                bool ok = NativeMethods.DeviceIoControl(
                    handle,
                    SharedContract.IoctlSelfCheck,
                    IntPtr.Zero,
                    0,
                    outBuf,
                    (uint)outSize,
                    out uint bytesReturned,
                    IntPtr.Zero);

                if (!ok)
                {
                    Log(result, $"[WDM-Client] IOCTL_HWID_SELF_CHECK failed (win32={Marshal.GetLastWin32Error()}).");
                }
                else if (bytesReturned >= (uint)outSize)
                {
                    result = Marshal.PtrToStructure<SelfCheckResult>(outBuf);
                    Log(result, $"[WDM-Client] IOCTL_HWID_SELF_CHECK: {result.TotalPass}/{result.TotalPaths} paths match, OverallPass={result.OverallPass}.");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(outBuf);
            }

            return result;
        }

        private static SafeFileHandle OpenDeviceHandle(uint desiredAccess)
        {
            return NativeMethods.CreateFile(
                SharedContract.DeviceName,
                desiredAccess,
                NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
                IntPtr.Zero,
                NativeMethods.OPEN_EXISTING,
                0,
                IntPtr.Zero);
        }

        private void Log(OrchestratedRunResult result, string message)
        {
            string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
            result.Logs.Add(line);
            _logCallback?.Invoke(line);
        }

        private void Log(DryRunResult result, string message)
        {
            string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
            _logCallback?.Invoke(line);
        }

        private void Log(SelfCheckResult result, string message)
        {
            string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
            _logCallback?.Invoke(line);
        }

        public void Dispose()
        {
            // No persistent unmanaged handles held across calls.
        }
    }
}
