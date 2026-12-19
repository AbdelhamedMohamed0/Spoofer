using System;
using System.Collections.Generic;

namespace FullHWIDTempEngine
{
    public sealed class DmiSmbiosResult
    {
        public bool ToolAvailable { get; set; }
        public string ToolPath { get; set; }
        public bool Succeeded => FailedCount == 0;
        public int AppliedCount { get; set; }
        public int SkippedCount { get; set; }
        public int FailedCount { get; set; }
        public List<AuditEntry> Entries { get; } = new();
        public List<string> Logs { get; } = new();
    }

    /// <summary>
    /// Neutralized firmware DMI/SMBIOS runner. External firmware tool
    /// execution has been disabled to prevent NVRAM/firmware modification.
    /// </summary>
    public sealed class DmiSmbiosRunner
    {
        public bool IsAvailable => false;

        public DmiSmbiosRunner(BackupStore backupStore = null, string toolsDirectory = null, Action<string> logCallback = null)
        {
            _ = backupStore;
            _ = toolsDirectory;
            _ = logCallback;
        }

        public Dictionary<string, string> ReadLiveNvramValues()
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        public DmiSmbiosResult CaptureOriginals()
        {
            var result = new DmiSmbiosResult { ToolAvailable = false, SkippedCount = 1 };
            result.Logs.Add("[DmiSmbiosRunner] Firmware DMI/SMBIOS operations are disabled.");
            return result;
        }

        public DmiSmbiosResult Apply(TempEngineConfig config)
        {
            _ = config;
            var result = new DmiSmbiosResult { ToolAvailable = false, SkippedCount = 1 };
            result.Logs.Add("[DmiSmbiosRunner] Firmware DMI/SMBIOS writes are disabled.");
            return result;
        }

        public DmiSmbiosResult Revert()
        {
            var result = new DmiSmbiosResult { ToolAvailable = false, SkippedCount = 1 };
            result.Logs.Add("[DmiSmbiosRunner] Firmware DMI/SMBIOS writes are disabled.");
            return result;
        }
    }
}
