using System;
using System.Collections.Generic;
using System.Text;

namespace FullHWIDTempEngine
{
    public sealed class DryRunReport
    {
        public bool Succeeded => ErrorCount == 0;
        public uint TotalEntries { get; set; }
        public uint SuccessCount { get; set; }
        public uint SkipCount { get; set; }
        public uint ErrorCount { get; set; }
        public List<DryRunReportEntry> Entries { get; } = new();
        public List<string> Logs { get; } = new();
    }

    public sealed class DryRunReportEntry
    {
        public string SectionName { get; set; }
        public string FieldName { get; set; }
        public string OriginalValue { get; set; }
        public string FakeValue { get; set; }
        public string Status { get; set; }
    }

    public static class DryRunEngine
    {
        public static DryRunReport Run(DriverOrchestrator orchestrator, TempEngineConfig config)
        {
            var result = new DryRunReport();
            result.Logs.Add($"[DryRunEngine] Starting dry-run with config: {config.DiskCount} disks, {config.SmbiosCount} SMBIOS, {config.SystemIdCount} System IDs, {config.VolumeSerialCount} Volumes, {config.NetworkMacCount} Network, {config.MonitorEdidCount} Monitors");

            try
            {
                var kernelResult = orchestrator.RunDryRun(config);
                
                result.TotalEntries = kernelResult.TotalEntries;
                result.SuccessCount = kernelResult.SuccessCount;
                result.SkipCount = kernelResult.SkipCount;
                result.ErrorCount = kernelResult.ErrorCount;

                for (int i = 0; i < kernelResult.Entries.Length && i < (int)kernelResult.TotalEntries; i++)
                {
                    var e = kernelResult.Entries[i];
                    var section = ReadBytes(e.SectionName);
                    var field = ReadBytes(e.FieldName);
                    var original = ReadBytes(e.OriginalValue);
                    var fake = ReadBytes(e.FakeValue);
                    var status = ReadBytes(e.Status);

                    if (!string.IsNullOrEmpty(section))
                    {
                        result.Entries.Add(new DryRunReportEntry
                        {
                            SectionName = section,
                            FieldName = field,
                            OriginalValue = original,
                            FakeValue = fake,
                            Status = status
                        });
                    }
                }

                result.Logs.Add($"[DryRunEngine] Completed: {result.SuccessCount} OK, {result.SkipCount} skipped, {result.ErrorCount} errors");
            }
            catch (Exception ex)
            {
                result.ErrorCount = 1;
                result.Logs.Add($"[DryRunEngine] ERROR: {ex.Message}");
            }

            return result;
        }

        public static void PrintReport(DryRunReport result)
        {
            Console.WriteLine("\n=== DRY-RUN REPORT ===");
            Console.WriteLine($"Total Entries: {result.TotalEntries}");
            Console.WriteLine($"Success: {result.SuccessCount}");
            Console.WriteLine($"Skipped: {result.SkipCount}");
            Console.WriteLine($"Errors: {result.ErrorCount}");
            Console.WriteLine();

            string currentSection = null;
            foreach (var entry in result.Entries)
            {
                if (entry.SectionName != currentSection)
                {
                    currentSection = entry.SectionName;
                    Console.WriteLine($"[{currentSection}]");
                }
                Console.WriteLine($"  {entry.FieldName,-30} Original: {entry.OriginalValue,-40} Fake: {entry.FakeValue,-40} [{entry.Status}]");
            }
        }

        private static string ReadBytes(byte[] bytes)
        {
            if (bytes == null) return string.Empty;
            int nul = Array.IndexOf(bytes, (byte)0);
            if (nul >= 0)
                return System.Text.Encoding.ASCII.GetString(bytes, 0, nul);
            return System.Text.Encoding.ASCII.GetString(bytes);
        }
    }
}