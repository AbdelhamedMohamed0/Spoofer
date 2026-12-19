using System.Collections.Generic;

namespace FullHWIDTempEngine
{
    /// <summary>
    /// Neutralized firmware SMBIOS module. External firmware tool execution
    /// has been removed.
    /// </summary>
    public sealed class SmbiosFirmwareModule
    {
        public bool IsAvailable => false;

        public SmbiosFirmwareModule(string toolsDir)
        {
            _ = toolsDir;
        }

        public List<AuditEntry> CaptureBefore(List<AuditEntry> audit)
        {
            audit ??= new List<AuditEntry>();
            audit.Add(new AuditEntry
            {
                Category = "Firmware",
                Field = "SMBIOS",
                Before = "(disabled)",
                After = "(disabled)",
                Status = "SKIPPED",
                Detail = "Firmware SMBIOS tool invocation is disabled."
            });
            return audit;
        }

        public List<AuditEntry> ApplyPersona(TempEngineConfig config, BackupStore store, List<AuditEntry> audit)
        {
            _ = config;
            _ = store;
            return CaptureBefore(audit);
        }

        public List<AuditEntry> RevertAll(BackupStore store, List<AuditEntry> audit)
        {
            _ = store;
            return CaptureBefore(audit);
        }
    }
}
