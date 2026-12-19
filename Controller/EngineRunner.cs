using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace FullHWIDTempEngine
{
    public enum SessionExecutionMode
    {
        Inactive = 0,
        KernelDriver = 1
    }

    public sealed class ApplyOutcome
    {
        public SessionExecutionMode Mode { get; init; }
        public bool Succeeded { get; init; }
        public string DiagnosticNote { get; init; }
        public OrchestratedRunResult RunResult { get; init; }
    }

    public sealed class DriverFileStatus
    {
        public string DriversDirectory { get; init; }
        public string SysPath { get; init; }
        public string InfPath { get; init; }
        public bool SysPresent { get; init; }
        public bool InfPresent { get; init; }
        public bool AllPresent => SysPresent && InfPresent;
    }

    public sealed class EngineStatusResult
    {
        public DriverFileStatus Files { get; init; }
        public TempEngineStatus DriverStatus { get; init; }
        public TempEngineConfig? ActiveConfig { get; init; }
        public string CertificateStatus { get; init; }
        public bool IsKernelReachable => DriverStatus.DriverLoaded != 0;
        public bool IsKernelConfigActive => DriverStatus.DriverLoaded != 0 && DriverStatus.ConfigActive != 0;
        public SessionExecutionMode ActiveMode =>
            IsKernelConfigActive ? SessionExecutionMode.KernelDriver : SessionExecutionMode.Inactive;
    }

    public static class EngineRunner
    {
        public static string ResolveOutDir()
        {
            return Path.Combine(BackupStore.ResolveOutDirectory(), "drivers");
        }

        public static DriverFileStatus CheckDriverFiles()
        {
            string outDir = ResolveOutDir();
            string sysPath = Path.Combine(outDir, "HWIDTempEngine.sys");
            string infPath = Path.Combine(outDir, "HWIDTempEngine.inf");

            return new DriverFileStatus
            {
                DriversDirectory = outDir,
                SysPath = sysPath,
                InfPath = infPath,
                SysPresent = File.Exists(sysPath),
                InfPresent = File.Exists(infPath)
            };
        }

        public static int RunDeepReport()
        {
            LiveSystemSnapshot liveSnap = LiveSystemVerifier.Capture();
            DeepReportBundle bundle = DeepReportFormatter.CaptureAndSave("DeepReport");
            Console.WriteLine(bundle.ReportText);
            Console.WriteLine($"[DeepReport] LiveSystemVerifier captured fields: {liveSnap.Fields.Count}");
            Console.WriteLine($"[DeepReport] Saved to: {bundle.SavedPath}");
            return 0;
        }

        public static int RunDeepClean(CleanTier tier, string gameDir, bool quarantine)
        {
            string outDir = BackupStore.ResolveOutDirectory();
            string logPath = Path.Combine(outDir, "deepclean.log");
            Directory.CreateDirectory(outDir);

            bool elevated = IsAdministrator();
            Console.WriteLine($"[DeepClean] === Tier={tier} GameDir={gameDir} Quarantine={quarantine} Elevation={(elevated ? "Administrator" : "Standard user")} ===");

            void Log(string msg)
            {
                Console.WriteLine(msg.StartsWith("[DeepClean]", StringComparison.Ordinal)
                    ? msg
                    : $"[DeepClean] {msg}");
                try { File.AppendAllText(logPath, (msg.StartsWith("[DeepClean]", StringComparison.Ordinal) ? msg : $"[DeepClean] {msg}") + Environment.NewLine, new UTF8Encoding(false)); } catch { }
            }

            if (!elevated)
            {
                Console.Error.WriteLine("[DeepClean] WARNING: Not elevated; protected operations may fail and will be reported.");
            }

            var deepClean = new DeepCleanEngine(gameDir, outDir, quarantine, Log);
            CleanReport report = deepClean.Run(tier, stopProcesses: true);
            Console.WriteLine(DeepCleanEngine.FormatReport(report));
            return report.Succeeded ? 0 : 1;
        }

        public static int RunPreview()
        {
            Console.WriteLine("=== [4] DRY-RUN LAYOUT & READ-ONLY SYSTEM VERIFICATION ===");
            SharedContract.AssertLayout(verbose: true);

            TempEngineConfig sampleConfig = SharedContract.CreateConfig(
                profileName: "TransparentWdmProfile",
                sessionTag: "DryRunValidation",
                flags: SharedContract.FlagDiagLogging | SharedContract.FlagStrictValidate | SharedContract.FlagDryRun,
                logLevel: SharedContract.LogLevelInfo);

            Console.WriteLine($"[Preview] sizeof(TempEngineConfig) = {Marshal.SizeOf<TempEngineConfig>()} bytes (expected {SharedContract.ExpectedConfigSize})");
            Console.WriteLine($"[Preview] sizeof(TempEngineStatus) = {Marshal.SizeOf<TempEngineStatus>()} bytes (expected {SharedContract.ExpectedStatusSize})");
            Console.WriteLine("[Preview] Managed layout size & field-offset assertions passed.");
            PrintConfigSummary(sampleConfig);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var hwSnap = HardwareIdentityScanner.Capture();
            sw.Stop();
            Console.WriteLine($"[Preview] Read-only HardwareIdentityScanner captured {hwSnap.TotalValueCount} values across {hwSnap.Sections.Count} sections in {sw.ElapsedMilliseconds} ms (diagnostics={hwSnap.Diagnostics.Count}).");
            foreach (var sec in hwSnap.Sections)
            {
                Console.WriteLine($"[Preview]   Section {sec.Name}: {sec.Rows.Count} rows");
            }

            var topo = TopologyScanner.Scan();
            PrintTopology(topo);

            var liveSnap = LiveSystemVerifier.Capture();
            Console.WriteLine($"[Preview] Read-only LiveSystemVerifier captured {liveSnap.Fields.Count} fields.");
            var noBaselineDiff = LiveSystemVerifier.Diff(null, liveSnap);
            Console.WriteLine($"[Preview] Diff without baseline : {noBaselineDiff.SummaryLine}");
            var selfDiff = LiveSystemVerifier.Diff(liveSnap, liveSnap);
            Console.WriteLine($"[Preview] Diff against baseline : {selfDiff.SummaryLine}");

            using var orch = new DriverOrchestrator(ResolveOutDir(), logCallback: Console.WriteLine);
            if (orch.TryGetKernelStatus(out _, out _))
            {
                Console.WriteLine("\n[Preview] Kernel driver reachable - running kernel dry-run...");
                var dryRunResult = DryRunEngine.Run(orch, sampleConfig);
                DryRunEngine.PrintReport(dryRunResult);
            }
            else
            {
                Console.WriteLine("\n[Preview] Kernel driver not reachable - skipping kernel dry-run.");
            }

            return 0;
        }

        public static int RunDryRun()
        {
            Console.WriteLine("=== [5] KERNEL DRY-RUN ===");
            if (!IsAdministrator())
            {
                Console.Error.WriteLine("[ERROR] Administrator elevation is required for DRY-RUN. Run FullHWIDTempEngine.exe as Administrator.");
                return 1;
            }

            TempEngineConfig config = SharedContract.CreateConfig(
                profileName: "DryRunProfile",
                sessionTag: "DryRunSession",
                flags: SharedContract.FlagDiagLogging | SharedContract.FlagStrictValidate | SharedContract.FlagDryRun,
                logLevel: SharedContract.LogLevelInfo);

            using var orch = new DriverOrchestrator(ResolveOutDir(), logCallback: Console.WriteLine);
            if (!orch.TryGetKernelStatus(out _, out _))
            {
                Console.Error.WriteLine("[ERROR] Kernel driver not loaded. Load driver first.");
                return 1;
            }

            var result = DryRunEngine.Run(orch, config);
            DryRunEngine.PrintReport(result);
            return result.Succeeded ? 0 : 1;
        }

        public static int RunSelfCheck()
        {
            Console.WriteLine("=== [6] SELF-CHECK VERIFICATION ===");
            if (!IsAdministrator())
            {
                Console.Error.WriteLine("[ERROR] Administrator elevation is required for SELF-CHECK. Run FullHWIDTempEngine.exe as Administrator.");
                return 1;
            }

            using var orch = new DriverOrchestrator(ResolveOutDir(), logCallback: Console.WriteLine);
            if (!orch.TryGetKernelStatus(out _, out _))
            {
                Console.Error.WriteLine("[ERROR] Kernel driver not loaded. Load driver first.");
                return 1;
            }

            var result = SelfCheckHarness.Run(orch);
            SelfCheckHarness.PrintReport(result);
            return result.OverallPass ? 0 : 1;
        }

        /// <summary>
        /// Returns true if the current process token holds the built-in Administrator role.
        /// </summary>
        public static bool IsAdministrator()
        {
            try
            {
                using WindowsIdentity identity = WindowsIdentity.GetCurrent();
                if (identity == null)
                {
                    return false;
                }

                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        public static ApplyOutcome RunSetConfig(
            string profileName = "TransparentWdmProfile",
            string sessionTag = "ManagedSession",
            uint flags = SharedContract.FlagDiagLogging | SharedContract.FlagStrictValidate,
            uint logLevel = SharedContract.LogLevelInfo)
        {
            Console.WriteLine("=== [1] SEND NON-SENSITIVE WDM DRIVER CONFIGURATION ===");
            if (!IsAdministrator())
            {
                const string elevationNote = "Administrator elevation is required for APPLY. Run FullHWIDTempEngine.exe as Administrator.";
                Console.Error.WriteLine($"[ERROR] {elevationNote}");
                return new ApplyOutcome
                {
                    Mode = SessionExecutionMode.Inactive,
                    Succeeded = false,
                    DiagnosticNote = elevationNote,
                    RunResult = new OrchestratedRunResult
                    {
                        Mode = SessionExecutionMode.Inactive,
                        LastWin32Error = 5
                    }
                };
            }

            TempEngineConfig config = SharedContract.CreateConfig(profileName, sessionTag, flags, logLevel);

            using var orch = new DriverOrchestrator(ResolveOutDir(), logCallback: Console.WriteLine);
            OrchestratedRunResult run = orch.SetConfig(config);

            PrintConfigSummary(config);
            string note = run.KernelConfigApplied
                ? $"Configuration active (revision={run.KernelStatus.ConfigRevision}, ioctls={run.KernelStatus.TotalIoctlCount})."
                : $"Control device not reachable or rejected request (win32={run.LastWin32Error}). No system state modified.";

            return new ApplyOutcome
            {
                Mode = run.Mode,
                Succeeded = run.KernelConfigApplied,
                DiagnosticNote = note,
                RunResult = run
            };
        }

        public static int RunClearConfig()
        {
            Console.WriteLine("=== [2] CLEAR IN-MEMORY WDM DRIVER CONFIGURATION ===");
            if (!IsAdministrator())
            {
                Console.Error.WriteLine("[ERROR] Administrator elevation is required for REVERT. Run FullHWIDTempEngine.exe as Administrator.");
                return 1;
            }

            using var orch = new DriverOrchestrator(ResolveOutDir(), logCallback: Console.WriteLine);
            OrchestratedRunResult run = orch.ClearConfig();
            Console.WriteLine($"ConfigClear: DriverReachable={run.KernelDriverLoaded}, LastWin32Error={run.LastWin32Error}, DiskHookActive={run.KernelStatus.DiskHookActive}");
            return run.LastWin32Error == 0 ? 0 : 1;
        }

        public static EngineStatusResult RunStatus()
        {
            Console.WriteLine("=== [3] CHECK WDM DRIVER STATUS & CONTRACT READINESS ===");
            SharedContract.AssertLayout(verbose: true);

            var result = QueryStatusQuiet();
            var files = result.Files;

            Console.WriteLine($"Drivers directory  : {files.DriversDirectory}");
            Console.WriteLine($"HWIDTempEngine.sys : {(files.SysPresent ? "Present" : "Missing")}");
            Console.WriteLine($"HWIDTempEngine.inf : {(files.InfPresent ? "Present" : "Missing")}");
            Console.WriteLine($"Certificate status : {result.CertificateStatus}");
            Console.WriteLine($"DriverReachable    : {result.IsKernelReachable}");
            Console.WriteLine($"ConfigActive       : {result.DriverStatus.ConfigActive != 0}");
            Console.WriteLine($"ActiveFlags        : 0x{result.DriverStatus.ActiveFlags:X8}");
            Console.WriteLine($"ActiveLogLevel     : {result.DriverStatus.ActiveLogLevel}");
            Console.WriteLine($"ConfigRevision     : {result.DriverStatus.ConfigRevision}");
            Console.WriteLine($"TotalIoctlCount    : {result.DriverStatus.TotalIoctlCount}");
            Console.WriteLine($"LastNtStatus       : 0x{result.DriverStatus.LastNtStatus:X8}");
            Console.WriteLine($"CpuIdPatched       : {result.DriverStatus.CpuIdPatched}");
            Console.WriteLine($"CpuIdDiagnosticCode: {result.DriverStatus.CpuIdDiagnosticCode}");
            Console.WriteLine($"DiskHookActive     : {result.DriverStatus.DiskHookActive}");
            Console.WriteLine($"DiskEntriesPatched : {result.DriverStatus.DiskEntriesPatched}");

            if (result.ActiveConfig.HasValue)
            {
                PrintConfigSummary(result.ActiveConfig.Value);
            }

            return result;
        }

        public static EngineStatusResult QueryStatusQuiet()
        {
            var files = CheckDriverFiles();
            using var orch = new DriverOrchestrator(files.DriversDirectory);
            TempEngineStatus kernelStatus = orch.GetKernelStatus();
            TempEngineConfig? activeConfig = null;
            if (kernelStatus.DriverLoaded != 0 &&
                kernelStatus.ConfigActive != 0 &&
                orch.TryGetKernelConfig(out TempEngineConfig cfg, out _))
            {
                activeConfig = cfg;
            }

            return new EngineStatusResult
            {
                Files = files,
                DriverStatus = kernelStatus,
                ActiveConfig = activeConfig,
                CertificateStatus = orch.GetDriverCertificateStatus()
            };
        }

        public static void PrintBanner()
        {
            Console.WriteLine("========================================================");
            Console.WriteLine("  HWIDTempEngine - Transparent WDM Status & Config Tool");
            Console.WriteLine("  Read-Only Inspection | Non-Sensitive WDM IOCTL Client");
            Console.WriteLine("========================================================");
        }

        public static void PrintUsage()
        {
            Console.WriteLine("\nUsage: FullHWIDTempEngine.exe [--set-config|--clear-config|--status|--preview|--dry-run|--self-check|--deep-report|--deep-clean|--verify-layout]");
            Console.WriteLine("  (no args)        Launch transparent WinForms status console");
            Console.WriteLine("  --set-config     Send non-sensitive configuration to an already-loaded WDM driver");
            Console.WriteLine("  --clear-config   Clear in-memory configuration on an already-loaded WDM driver");
            Console.WriteLine("  --status         Check driver file presence, contract layout, and live IOCTL status");
            Console.WriteLine("  --preview        Validate managed struct sizes/offsets and capture read-only snapshot");
            Console.WriteLine("  --dry-run        Compute and log all spoof values without applying (kernel dry-run)");
            Console.WriteLine("  --self-check     Verify all spoofed values match across all read paths (kernel self-check)");
            Console.WriteLine("  --deep-report    Generate read-only multi-source hardware/firmware report and export to Out\\reports\\");
            Console.WriteLine("  --deep-clean     Remove anti-cheat residue (--tier standard|aggressive|nuclear --game \"<dir>\" [--quarantine])");
            Console.WriteLine("  --verify-layout  Verify C/C# shared contract sizes and field offsets only");
        }

        public static void PrintTopology(MachineTopology topo)
        {
            Console.WriteLine("\n--- Read-Only Topology Snapshot ---");
            Console.WriteLine($"Disks   : {topo.Disks.Count}");
            Console.WriteLine($"Volumes : {topo.Volumes.Count}");
            Console.WriteLine($"NICs    : {topo.Nics.Count}");
            Console.WriteLine($"Monitors: {topo.Monitors.Count}");
        }

        public static void PrintConfigSummary(TempEngineConfig c)
        {
            Console.WriteLine("\n--- WDM Driver Configuration ---");
            Console.WriteLine($"StructVersion : {c.StructVersion}");
            Console.WriteLine($"Flags         : 0x{c.Flags:X8}");
            Console.WriteLine($"LogLevel      : {c.LogLevel}");
            Console.WriteLine($"Reserved      : {c.Reserved}");
            Console.WriteLine($"ProfileName   : {SharedContract.ReadFixedWideString(c.ProfileName)}");
            Console.WriteLine($"SessionTag    : {SharedContract.ReadFixedWideString(c.SessionTag)}");
            Console.WriteLine($"DiskCount     : {c.DiskCount}");
            if (c.Disks != null)
            {
                for (int i = 0; i < Math.Min((int)c.DiskCount, HardwareConstants.MaxDisks); i++)
                {
                    if (c.Disks[i].RegSubPath[0] != 0)
                    {
                        string regSubPath = System.Text.Encoding.ASCII.GetString(c.Disks[i].RegSubPath).TrimEnd('\0', ' ');
                        string fakeModel = System.Text.Encoding.ASCII.GetString(c.Disks[i].FakeModel).TrimEnd('\0', ' ');
                        string fakeSerial = System.Text.Encoding.ASCII.GetString(c.Disks[i].FakeSerial).TrimEnd('\0', ' ');
                        Console.WriteLine($"  Disk[{i}] RegSubPath: {regSubPath}, FakeModel: {fakeModel}, FakeSerial: {fakeSerial}");
                    }
                }
            }
        }
    }
}
