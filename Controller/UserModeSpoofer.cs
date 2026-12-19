using System;
using System.Collections.Generic;

namespace FullHWIDTempEngine
{
    public class AuditEntry
    {
        public string Category { get; set; }
        public string Field { get; set; }
        public string Before { get; set; }
        public string After { get; set; }
        public string Status { get; set; }
        public string Detail { get; set; }
    }

    /// <summary>
    /// Neutralized facade. User-mode hardware/OS identifier spoofing has been removed.
    /// </summary>
    public static class UserModeSpoofer
    {
        public static List<AuditEntry> ApplyPersona(TempEngineConfig config, BackupStore store, List<AuditEntry> audit)
        {
            _ = config;
            _ = store;
            _ = audit;
            throw new NotSupportedException("Hardware and OS identifier modification is disabled.");
        }

        public static List<AuditEntry> RevertAll(BackupStore store, List<AuditEntry> audit)
        {
            _ = store;
            _ = audit;
            throw new NotSupportedException("Hardware and OS identifier modification is disabled.");
        }
    }
}
