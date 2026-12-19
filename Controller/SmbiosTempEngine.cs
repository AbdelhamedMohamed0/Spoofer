using System;
using System.Collections.Generic;

namespace FullHWIDTempEngine
{
    public sealed class SmbiosTempResult
    {
        public bool Succeeded => FailedCount == 0;
        public int AppliedCount { get; set; }
        public int SkippedCount { get; set; }
        public int FailedCount { get; set; }
        public DmiSmbiosResult DmiResult { get; set; }
        public List<AuditEntry> Entries { get; } = new();
        public List<string> Logs { get; } = new();
    }

    /// <summary>
    /// Neutralized SMBIOS module. All BIOS registry hive writes, NVRAM
    /// modifications, and scheduled-task creations have been removed.
    /// Read-only registry path and field constants remain for LiveSystemVerifier.
    /// </summary>
    public sealed class SmbiosTempEngine
    {
        public const string HardwareBiosPath = @"HARDWARE\DESCRIPTION\System\BIOS";
        public const string SystemInfoPath = @"SYSTEM\CurrentControlSet\Control\SystemInformation";

        public static readonly string[] HardwareBiosFields =
        {
            "BaseBoardManufacturer",
            "BaseBoardProduct",
            "BaseBoardVersion",
            "BIOSVendor",
            "BIOSVersion",
            "BIOSReleaseDate",
            "SystemManufacturer",
            "SystemProductName",
            "SystemSKU",
            "SystemFamily",
            "SystemVersion"
        };

        public static readonly string[] SystemInfoFields =
        {
            "SystemManufacturer",
            "SystemProductName",
            "BIOSVersion",
            "BIOSReleaseDate"
        };

        public SmbiosTempEngine(
            BackupStore backupStore = null,
            DmiSmbiosRunner dmiRunner = null,
            Action<string> logCallback = null)
        {
            _ = backupStore;
            _ = dmiRunner;
            _ = logCallback;
        }

        public SmbiosTempResult Apply(TempEngineConfig config, bool kernelDriverActive)
        {
            _ = config;
            _ = kernelDriverActive;
            var result = new SmbiosTempResult { SkippedCount = 1 };
            result.Logs.Add("[SmbiosTempEngine] SMBIOS registry/firmware modifications are disabled.");
            return result;
        }

        public SmbiosTempResult Revert()
        {
            var result = new SmbiosTempResult { SkippedCount = 1 };
            result.Logs.Add("[SmbiosTempEngine] SMBIOS registry/firmware modifications are disabled.");
            return result;
        }
    }
}
