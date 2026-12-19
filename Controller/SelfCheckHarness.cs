using System;
using System.Collections.Generic;
using System.Text;

namespace FullHWIDTempEngine
{
    public sealed class SelfCheckReport
    {
        public bool OverallPass { get; set; }
        public uint TotalPaths { get; set; }
        public uint TotalPass { get; set; }
        public uint TotalFail { get; set; }
        public List<SelfCheckReportSection> Sections { get; } = new();
        public List<string> Logs { get; } = new();
    }

    public sealed class SelfCheckReportSection
    {
        public string SectionName { get; set; }
        public uint PathCount { get; set; }
        public List<SelfCheckReportPath> Paths { get; } = new();
        public uint PassCount { get; set; }
        public uint FailCount { get; set; }
    }

    public sealed class SelfCheckReportPath
    {
        public string SectionName { get; set; }
        public string PathName { get; set; }
        public string ExpectedValue { get; set; }
        public string ActualValue { get; set; }
        public bool Match { get; set; }
    }

    public static class SelfCheckHarness
    {
        public static SelfCheckReport Run(DriverOrchestrator orchestrator)
        {
            var result = new SelfCheckReport();
            result.Logs.Add("[SelfCheckHarness] Starting self-check verification");

            try
            {
                var kernelResult = orchestrator.RunSelfCheck();
                
                result.OverallPass = kernelResult.OverallPass;
                result.TotalPaths = kernelResult.TotalPaths;
                result.TotalPass = kernelResult.TotalPass;
                result.TotalFail = kernelResult.TotalFail;

                for (int i = 0; i < kernelResult.Sections.Length && i < kernelResult.SectionCount; i++)
                {
                    var sec = kernelResult.Sections[i];
                    var sectionName = ReadBytes(sec.SectionName);
                    if (string.IsNullOrEmpty(sectionName)) continue;

                    var section = new SelfCheckReportSection
                    {
                        SectionName = sectionName,
                        PathCount = sec.PathCount,
                        PassCount = sec.PassCount,
                        FailCount = sec.FailCount
                    };

                    for (int j = 0; j < sec.Paths.Length && j < sec.PathCount; j++)
                    {
                        var p = sec.Paths[j];
                        section.Paths.Add(new SelfCheckReportPath
                        {
                            SectionName = ReadBytes(p.SectionName),
                            PathName = ReadBytes(p.PathName),
                            ExpectedValue = ReadBytes(p.ExpectedValue),
                            ActualValue = ReadBytes(p.ActualValue),
                            Match = p.Match
                        });
                    }

                    result.Sections.Add(section);
                }

                result.Logs.Add($"[SelfCheckHarness] Completed: {result.TotalPass}/{result.TotalPaths} paths match, OverallPass={result.OverallPass}");
            }
            catch (Exception ex)
            {
                result.OverallPass = false;
                result.Logs.Add($"[SelfCheckHarness] ERROR: {ex.Message}");
            }

            return result;
        }

        public static void PrintReport(SelfCheckReport result)
        {
            Console.WriteLine("\n=== SELF-CHECK REPORT ===");
            Console.WriteLine($"Overall: {(result.OverallPass ? "PASS" : "FAIL")}");
            Console.WriteLine($"Total Paths: {result.TotalPaths}");
            Console.WriteLine($"Passed: {result.TotalPass}");
            Console.WriteLine($"Failed: {result.TotalFail}");
            Console.WriteLine();

            foreach (var section in result.Sections)
            {
                Console.WriteLine($"[{section.SectionName}] Paths: {section.PathCount}, Pass: {section.PassCount}, Fail: {section.FailCount}");
                foreach (var path in section.Paths)
                {
                    string status = path.Match ? "PASS" : "FAIL";
                    Console.WriteLine($"  {path.PathName,-40} Expected: {path.ExpectedValue,-40} Actual: {path.ActualValue,-40} [{status}]");
                }
                Console.WriteLine();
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