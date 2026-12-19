using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace FullHWIDTempEngine
{
    public enum StageState
    {
        Idle,
        Running,
        Updated,
        PendingReboot,
        NeedsKernel,
        Failed
    }

    public sealed record StageProgressUpdate(
        int StageIndex,
        int TotalStages,
        string SectionName,
        StageState State,
        string BadgeText,
        string DetailMessage);

    public sealed class PipelineRunResult
    {
        public bool Succeeded { get; init; }
        public bool RebootRequired { get; init; }
        public bool NeedsKernel { get; init; }
        public string LogPath { get; init; }
        public string Summary { get; init; }
        public CleanReport PostCleanReport { get; init; }
        public IReadOnlyList<StageProgressUpdate> StageResults { get; init; } = Array.Empty<StageProgressUpdate>();
    }

    /// <summary>
    /// 6-stage sequential hardware/OS identity Apply and reverse-order Revert pipeline.
    /// Reuses PersonaGenerator, BackupStore, DriverOrchestrator, RealUserModeEngine,
    /// SmbiosTempEngine, and VolumeSerialEngine with bounded 8000ms external timeouts
    /// and strict anti-freeze guards.
    /// </summary>
    public static class SequentialApplyPipeline
    {
        public const int TotalStages = 6;
        public const int ProcessTimeoutMs = 8000;
        public const string Stage1ArmRevertTaskName = "FullHWIDTempEngine_Stage1ArmRevert";
        public const string AutoRevertOnBootTaskName = "FullHWIDTempEngine_AutoRevertOnBoot";

        private const string CryptographyPath = @"SOFTWARE\Microsoft\Cryptography";
        private const string SqmClientPath = @"SOFTWARE\Microsoft\SQMClient";
        private const string HwProfilePath = @"SYSTEM\CurrentControlSet\Control\IDConfigDB\Hardware Profiles\0001";
        private const string ActiveComputerNamePath = @"SYSTEM\CurrentControlSet\Control\ComputerName\ActiveComputerName";
        private const string ComputerNamePath = @"SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName";
        private const string TcpipParametersPath = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters";
        private const string Tcpip6ParametersPath = @"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters";
        private const string CurrentVersionPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        private const string WindowsUpdatePath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate";
        private const string CentralProcessorPath = @"HARDWARE\DESCRIPTION\System\CentralProcessor";
        private const string ScsiDeviceMapPath = @"HARDWARE\DEVICEMAP\Scsi";
        private const string SysinternalsVolumeIdKey = @"Software\Sysinternals\VolumeID";

        private static readonly Regex Hex32Regex = new("^[0-9A-F]{32}$", RegexOptions.Compiled);

        private sealed record AmideFieldSpec(
            string BackupField,
            string Switch,
            Func<SpoofPersona, string> PersonaValueSelector);

        private static readonly AmideFieldSpec[] AmideFields =
        {
            new("SystemUUID", "/SU", p => p.Smbios.SystemUuidHex32),
            new("SystemSerial", "/SS", p => p.Smbios.SystemSerial),
            new("SystemProduct", "/SP", p => p.Smbios.SystemProduct),
            new("SystemVendor", "/SM", p => p.Smbios.SystemVendor),
            new("BaseboardSerial", "/BS", p => p.Smbios.BaseboardSerial),
            new("BaseboardProduct", "/BP", p => p.Smbios.BaseboardProduct),
            new("BaseboardManufacturer", "/BM", p => p.Smbios.BaseboardManufacturer),
            new("ChassisSerial", "/CS", p => p.Smbios.ChassisSerial),
            new("ChassisAssetTag", "/CA", p => p.Smbios.ChassisAssetTag)
        };

        private sealed record SmbiosHardwareProfile(
            string Vendor,
            string SystemProduct,
            string SystemVersion,
            string SystemSku,
            string SystemFamily,
            string BaseboardProduct,
            string BaseboardVersion,
            string BiosVendor,
            string BiosVersion,
            string BiosReleaseDate);

        private static readonly SmbiosHardwareProfile[] SmbiosProfiles =
        {
            new("Micro-Star International Co., Ltd.", "MS-7D89", "System Version 2.1", "SKU-Z790MSI", "MPG Series", "MPG Z790 CARBON WIFI (MS-7D89)", "Rev 3.07", "American Megatrends International, LLC.", "1.C0.40", "01/14/2026"),
            new("ASUSTeK COMPUTER INC.", "ROG STRIX Z790-F", "Rev 1.xx", "SKU-ASUSZ790", "ROG STRIX", "ROG STRIX Z790-F GAMING WIFI", "Rev 1.03", "American Megatrends Inc.", "2301", "02/18/2026"),
            new("Gigabyte Technology Co., Ltd.", "Z790 AORUS ELITE AX", "Default string", "SKU-GBZ790", "AORUS", "Z790 AORUS ELITE AX", "x.x", "American Megatrends International, LLC.", "F11", "03/05/2026"),
            new("ASRock", "Z790 Steel Legend WiFi", "To Be Filled By O.E.M.", "SKU-ASR790", "Steel Legend", "Z790 Steel Legend WiFi", "1.02", "American Megatrends International, LLC.", "13.02", "01/29/2026")
        };

        private static readonly (string Name, string Identifier)[] CpuProfiles =
        {
            ("Intel(R) Core(TM) i7-13700K", "Intel64 Family 6 Model 183 Stepping 1"),
            ("Intel(R) Core(TM) i5-13600K", "Intel64 Family 6 Model 183 Stepping 1"),
            ("Intel(R) Core(TM) i9-12900K", "Intel64 Family 6 Model 151 Stepping 2"),
            ("Intel(R) Core(TM) i7-12700K", "Intel64 Family 6 Model 151 Stepping 2"),
            ("Intel(R) Core(TM) i5-12600K", "Intel64 Family 6 Model 151 Stepping 2")
        };

        private sealed class SpoofPersona
        {
            public TempEngineConfig KernelConfig { get; set; }
            public SmbiosPersona Smbios { get; init; }
            public SystemPersona System { get; init; }
            public byte[] Dhcpv6Duid { get; init; }
        }

        private sealed class SmbiosPersona
        {
            public string SystemVendor { get; init; }
            public string SystemProduct { get; init; }
            public string SystemVersion { get; init; }
            public string SystemSku { get; init; }
            public string SystemFamily { get; init; }
            public string SystemSerial { get; init; }
            public string SystemUuidHex32 { get; init; }
            public string BaseboardManufacturer { get; init; }
            public string BaseboardProduct { get; init; }
            public string BaseboardVersion { get; init; }
            public string BaseboardSerial { get; init; }
            public string BiosVendor { get; init; }
            public string BiosVersion { get; init; }
            public string BiosReleaseDate { get; init; }
            public string ChassisSerial { get; init; }
            public string ChassisAssetTag { get; init; }
            public string CpuName { get; init; }
            public string CpuIdentifier { get; init; }
        }

        private sealed class SystemPersona
        {
            public string MachineGuid { get; init; }
            public string MachineId { get; init; }
            public string HwProfileGuid { get; init; }
            public string ComputerName { get; init; }
            public string ProductId { get; init; }
            public uint InstallDateUnix { get; init; }
            public long InstallTimeFileTime { get; init; }
            public string SusClientId { get; init; }
            public string ComputerHardwareId { get; init; }
        }

        private sealed class PipelineLogger
        {
            private readonly object _sync = new();
            public string LogPath { get; }

            public PipelineLogger(string logPath, string headerTitle)
            {
                LogPath = logPath;
                string dir = Path.GetDirectoryName(LogPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string initial = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] === {headerTitle} ==={Environment.NewLine}";
                File.WriteAllText(LogPath, initial, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }

            public void Log(string message)
            {
                if (string.IsNullOrWhiteSpace(message)) return;
                string trimmed = message.TrimEnd();
                string line = trimmed.StartsWith("[", StringComparison.Ordinal)
                    ? trimmed
                    : $"[{DateTime.Now:HH:mm:ss}] {trimmed}";

                lock (_sync)
                {
                    File.AppendAllText(LogPath, line + Environment.NewLine, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                }
            }
        }

        /// <summary>
        /// Executes all 6 sequential Apply stages: Disks -> SMBIOS -> Network -> System -> Volumes -> Monitor.
        /// Never aborts if the kernel driver is unreachable; preserves true baseline and logs every step.
        /// </summary>
        public static Task<PipelineRunResult> ExecuteApplyAsync(
            IProgress<StageProgressUpdate> progress = null,
            CancellationToken ct = default,
            CleanTier postCleanTier = CleanTier.Aggressive)
        {
            return ExecuteApplyAsync(progress, onStageCompletedAsync: null, ct, postCleanTier);
        }

        /// <summary>
        /// Executes all 6 sequential Apply stages, invoking <paramref name="onStageCompletedAsync"/>
        /// immediately after each stage finishes before starting the next stage.
        /// </summary>
        public static Task<PipelineRunResult> ExecuteApplyAsync(
            IProgress<StageProgressUpdate> progress,
            Func<StageProgressUpdate, Task> onStageCompletedAsync,
            CancellationToken ct = default,
            CleanTier postCleanTier = CleanTier.Aggressive)
        {
            return Task.Run(() => ExecuteApplyCoreAsync(progress, onStageCompletedAsync, postCleanTier, ct), ct);
        }

        /// <summary>
        /// Executes all 6 sequential Revert stages in reverse order: Monitor -> Volumes -> System -> Network -> SMBIOS -> Disks.
        /// Restores Out\original_hwid_backup.json, clears kernel config if reachable, and deletes scheduled revert tasks.
        /// </summary>
        public static Task<PipelineRunResult> ExecuteRevertAsync(
            IProgress<StageProgressUpdate> progress = null,
            CancellationToken ct = default)
        {
            return ExecuteRevertAsync(progress, onStageCompletedAsync: null, ct);
        }

        /// <summary>
        /// Executes all 6 sequential Revert stages in reverse order, invoking <paramref name="onStageCompletedAsync"/>
        /// immediately after each stage finishes before starting the next stage.
        /// </summary>
        public static Task<PipelineRunResult> ExecuteRevertAsync(
            IProgress<StageProgressUpdate> progress,
            Func<StageProgressUpdate, Task> onStageCompletedAsync,
            CancellationToken ct = default)
        {
            return Task.Run(() => ExecuteRevertCoreAsync(progress, onStageCompletedAsync, ct), ct);
        }

        /// <summary>
        /// Handles scheduled Stage-1 boot task: restores factory SMBIOS DMI fields to NVRAM for next reboot
        /// and swaps Stage-1 task for one-shot AutoRevertOnBoot.
        /// </summary>
        public static int ExecuteStage1ArmRevert()
        {
            string outDir = BackupStore.ResolveOutDirectory();
            string logPath = Path.Combine(outDir, "stage1_arm_revert.log");
            var log = new PipelineLogger(logPath, "STAGE 1 BOOT ARM-REVERT STARTED");

            try
            {
                var backupStore = new BackupStore();
                if (!backupStore.TryLoadBaseline(out StoredState baseline, out string loadErr))
                {
                    log.Log($"[Stage1-Boot] Baseline unavailable: {loadErr}");
                    return 1;
                }

                string amidewinPath = ResolveToolPath(outDir, "AMIDEWINx64.exe");
                if (!string.IsNullOrEmpty(amidewinPath) && baseline.FirmwareDmi != null && baseline.FirmwareDmi.Count > 0)
                {
                    var (applied, skipped, failed) = RestoreFirmwareDmiValues(amidewinPath, baseline.FirmwareDmi, log, CancellationToken.None);
                    log.Log($"[Stage1-Boot] Factory SMBIOS restored to NVRAM for next reboot (Applied={applied}, Skipped={skipped}, Failed={failed}).");
                }
                else
                {
                    log.Log("[Stage1-Boot] AMIDEWINx64.exe or FirmwareDmi backup unavailable; skipping NVRAM restore.");
                }

                DeleteScheduledTask(Stage1ArmRevertTaskName, log, CancellationToken.None);
                RegisterBootScheduledTask(AutoRevertOnBootTaskName, "--auto-revert-on-boot", log, CancellationToken.None);
                log.Log("=== STAGE 1 BOOT ARM-REVERT FINISHED (exit=0) ===");
                return 0;
            }
            catch (Exception ex)
            {
                log.Log($"[Stage1-Boot] ERROR: {ex.Message}");
                return 1;
            }
        }

        /// <summary>
        /// Handles scheduled boot auto-revert: removes the one-shot boot task and runs the full 6-stage revert.
        /// </summary>
        public static int ExecuteAutoRevertOnBoot()
        {
            string outDir = BackupStore.ResolveOutDirectory();
            string logPath = Path.Combine(outDir, "last_run.log");
            var tempLog = new PipelineLogger(logPath, "AUTO-REVERT ON BOOT");
            DeleteScheduledTask(AutoRevertOnBootTaskName, tempLog, CancellationToken.None);

            PipelineRunResult result = ExecuteRevertCoreAsync(progress: null, onStageCompletedAsync: null, CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            return result.Succeeded ? 0 : 1;
        }

        private static async Task<PipelineRunResult> ExecuteApplyCoreAsync(
            IProgress<StageProgressUpdate> progress,
            Func<StageProgressUpdate, Task> onStageCompletedAsync,
            CleanTier postCleanTier,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            string outDir = BackupStore.ResolveOutDirectory();
            string logPath = Path.Combine(outDir, "last_run.log");
            var log = new PipelineLogger(logPath, "APPLY (6-STAGE SEQUENTIAL PIPELINE)");

            log.Log($"Out directory: {outDir}");
            var backupStore = new BackupStore();
            bool createdFreshBaseline = backupStore.EnsureBaselineSnapshot(() => CaptureFullBaselineState(outDir, log, ct));
            log.Log(createdFreshBaseline
                ? $"[Baseline] Captured fresh original baseline -> {backupStore.BackupPath}"
                : $"[Baseline] Preserved existing original baseline -> {backupStore.BackupPath}");

            string gameDir = BackupStore.LoadGameDirectory();
            var deepClean = new DeepCleanEngine(gameDir, outDir, false, msg => log.Log(msg));
            CleanReport prepClean = deepClean.Run(CleanTier.Standard, stopProcesses: true, ct);
            log.Log(DeepCleanEngine.FormatReport(prepClean));
            if (!prepClean.Succeeded)
            {
                log.Log($"[DeepClean] PREPARE CLEAN FAILED ({prepClean.Failed} failures) — continuing anyway per policy");
            }

            SpoofPersona persona = GenerateCoherentPersona(backupStore.State, log);
            var stageResults = new List<StageProgressUpdate>(TotalStages);
            bool kernelConfigActive = false;

            // Stage 1: Disks
            ct.ThrowIfCancellationRequested();
            stageResults.Add(await RunStageAsync(1, "Disks", progress, onStageCompletedAsync, () =>
                ApplyDisksStage(outDir, backupStore, persona, log, ct, out kernelConfigActive)).ConfigureAwait(false));

            // Stage 2: SMBIOS
            ct.ThrowIfCancellationRequested();
            stageResults.Add(await RunStageAsync(2, "SMBIOS", progress, onStageCompletedAsync, () =>
                ApplySmbiosStage(outDir, backupStore, persona, kernelConfigActive, log, ct)).ConfigureAwait(false));

            // Stage 3: Network
            ct.ThrowIfCancellationRequested();
            stageResults.Add(await RunStageAsync(3, "Network", progress, onStageCompletedAsync, () =>
                ApplyNetworkStage(outDir, backupStore, persona, log, ct)).ConfigureAwait(false));

            // Stage 4: System
            ct.ThrowIfCancellationRequested();
            stageResults.Add(await RunStageAsync(4, "System", progress, onStageCompletedAsync, () =>
                ApplySystemStage(backupStore, persona, log)).ConfigureAwait(false));

            // Stage 5: Volumes
            ct.ThrowIfCancellationRequested();
            stageResults.Add(await RunStageAsync(5, "Volumes", progress, onStageCompletedAsync, () =>
                ApplyVolumesStage(outDir, backupStore, log, ct)).ConfigureAwait(false));

            // Stage 6: Monitor
            ct.ThrowIfCancellationRequested();
            stageResults.Add(await RunStageAsync(6, "Monitor", progress, onStageCompletedAsync, () =>
                ApplyMonitorStage(backupStore, log)).ConfigureAwait(false));

            backupStore.Save();

            bool hasFailure = stageResults.Any(s => s.State == StageState.Failed);

            CleanReport postCleanReport = null;
            if (!hasFailure)
            {
                string postGameDir = BackupStore.LoadGameDirectory();
                try
                {
                    postCleanReport = RunPostApplyDeepClean(postCleanTier, postGameDir, msg => log.Log(msg), ct);
                }
                catch (Exception ex)
                {
                    log.Log($"[DeepClean] POST-APPLY CLEAN THREW: {ex.Message}");
                    postCleanReport = new CleanReport
                    {
                        Tier = postCleanTier,
                        Items = new[]
                        {
                            new CleanItemResult
                            {
                                Category = "DeepClean",
                                Target = "post-apply",
                                Tier = postCleanTier,
                                Outcome = CleanOutcome.Failed,
                                Detail = ex.Message
                            }
                        },
                        Touched = 0,
                        Failed = 1,
                        SummaryLine = $"TIER={postCleanTier} TOUCHED=0 FAILED=1 ITEMS=1"
                    };
                }
            }

            bool cleanOk = postCleanReport == null || postCleanReport.Succeeded;
            bool rebootRequired = stageResults.Any(s => s.State == StageState.PendingReboot);
            bool needsKernel = stageResults.Any(s => s.State == StageState.NeedsKernel);
            string summary = BuildPipelineSummary("APPLY", stageResults);
            log.Log($"=== APPLY FINISHED: {summary} ===");

            return new PipelineRunResult
            {
                Succeeded = !hasFailure && cleanOk,
                RebootRequired = rebootRequired,
                NeedsKernel = needsKernel,
                LogPath = logPath,
                Summary = summary,
                PostCleanReport = postCleanReport,
                StageResults = stageResults
            };
        }

        public static CleanReport RunPostApplyDeepClean(CleanTier tier, string gameDir, Action<string> log, CancellationToken ct = default)
        {
            string outDir = BackupStore.ResolveOutDirectory();
            var deepClean = new DeepCleanEngine(gameDir, outDir, false, msg => log(msg));
            CleanReport report = deepClean.Run(tier, stopProcesses: true, ct);
            log(DeepCleanEngine.FormatReport(report));
            if (!report.Succeeded)
            {
                log($"[DeepClean] POST-APPLY CLEAN FAILED ({report.Failed} failures) — game launch should be blocked");
            }
            return report;
        }

        private static async Task<PipelineRunResult> ExecuteRevertCoreAsync(
            IProgress<StageProgressUpdate> progress,
            Func<StageProgressUpdate, Task> onStageCompletedAsync,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            string outDir = BackupStore.ResolveOutDirectory();
            string logPath = Path.Combine(outDir, "last_run.log");
            var log = new PipelineLogger(logPath, "REVERT (6-STAGE REVERSE SEQUENTIAL PIPELINE)");

            var backupStore = new BackupStore();
            bool hasBaseline = backupStore.TryLoadBaseline(out StoredState baseline, out string loadError);
            if (!hasBaseline)
            {
                log.Log($"[Baseline] WARNING: {loadError}");
            }
            else
            {
                log.Log($"[Baseline] Loaded original baseline from {backupStore.BackupPath} (captured {baseline.CapturedAtUtc:O})");
            }

            var stageResults = new List<StageProgressUpdate>(TotalStages);

            // Reverse order: Monitor -> Volumes -> System -> Network -> SMBIOS -> Disks
            ct.ThrowIfCancellationRequested();
            stageResults.Add(await RunStageAsync(1, "Monitor", progress, onStageCompletedAsync, () =>
                RevertMonitorStage(hasBaseline, baseline, log)).ConfigureAwait(false));

            ct.ThrowIfCancellationRequested();
            stageResults.Add(await RunStageAsync(2, "Volumes", progress, onStageCompletedAsync, () =>
                RevertVolumesStage(outDir, hasBaseline, baseline, log, ct)).ConfigureAwait(false));

            ct.ThrowIfCancellationRequested();
            stageResults.Add(await RunStageAsync(3, "System", progress, onStageCompletedAsync, () =>
                RevertSystemStage(hasBaseline, baseline, log)).ConfigureAwait(false));

            ct.ThrowIfCancellationRequested();
            stageResults.Add(await RunStageAsync(4, "Network", progress, onStageCompletedAsync, () =>
                RevertNetworkStage(hasBaseline, baseline, log, ct)).ConfigureAwait(false));

            ct.ThrowIfCancellationRequested();
            stageResults.Add(await RunStageAsync(5, "SMBIOS", progress, onStageCompletedAsync, () =>
                RevertSmbiosStage(outDir, hasBaseline, baseline, log, ct)).ConfigureAwait(false));

            ct.ThrowIfCancellationRequested();
            stageResults.Add(await RunStageAsync(6, "Disks", progress, onStageCompletedAsync, () =>
                RevertDisksStage(outDir, hasBaseline, baseline, log, ct)).ConfigureAwait(false));

            bool anyFailed = stageResults.Any(s => s.State == StageState.Failed);
            if (hasBaseline && !anyFailed)
            {
                string archived = backupStore.FinalizeAfterSuccessfulRestore(archiveInsteadOfDelete: true);
                log.Log($"[Baseline] Archived restored baseline -> {archived}");
            }
            else if (hasBaseline)
            {
                log.Log($"[Baseline] Preserved '{backupStore.BackupPath}' because one or more revert stages reported failures.");
            }

            bool rebootRequired = stageResults.Any(s => s.State == StageState.PendingReboot);
            string summary = BuildPipelineSummary("REVERT", stageResults);
            log.Log($"=== REVERT FINISHED: {summary} ===");

            return new PipelineRunResult
            {
                Succeeded = !anyFailed,
                RebootRequired = rebootRequired,
                NeedsKernel = false,
                LogPath = logPath,
                Summary = summary,
                StageResults = stageResults
            };
        }

        private static async Task<StageProgressUpdate> RunStageAsync(
            int stageIndex,
            string sectionName,
            IProgress<StageProgressUpdate> progress,
            Func<StageProgressUpdate, Task> onStageCompletedAsync,
            Func<(StageState State, string BadgeText, string DetailMessage)> action)
        {
            progress?.Report(new StageProgressUpdate(
                stageIndex,
                TotalStages,
                sectionName,
                StageState.Running,
                "RUNNING",
                $"Executing {sectionName} stage..."));

            StageProgressUpdate result;
            try
            {
                var (state, badge, detail) = action();
                result = new StageProgressUpdate(stageIndex, TotalStages, sectionName, state, badge, detail);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                result = new StageProgressUpdate(stageIndex, TotalStages, sectionName, StageState.Failed, "FAILED", ex.Message);
            }

            progress?.Report(result);
            if (onStageCompletedAsync != null)
            {
                await onStageCompletedAsync(result).ConfigureAwait(false);
            }
            return result;
        }

        #region Apply Stage 1: Disks

        private static (StageState State, string BadgeText, string DetailMessage) ApplyDisksStage(
            string outDir,
            BackupStore backupStore,
            SpoofPersona persona,
            PipelineLogger log,
            CancellationToken ct,
            out bool kernelConfigActive)
        {
            log.Log("--- Stage 1/6 [Disks] ---");
            kernelConfigActive = false;
            string driversDir = Path.Combine(outDir, "drivers");

            var diskEntries = EnumeratePhysicalDisks(log);
            if (diskEntries.Count > 0)
            {
                int diskCount = Math.Min(diskEntries.Count, HardwareConstants.MaxDisks);
                TempEngineConfig config = SharedContract.CreateConfig();
                config.DiskCount = (uint)diskCount;
                for (int i = 0; i < diskCount; i++)
                {
                    var diskEntry = diskEntries[i];
                    config.Disks[i] = ConvertDiskEntry(diskEntry);
                }
                TempEngineConfig origConfig = persona.KernelConfig;
                origConfig.DiskCount = config.DiskCount;
                origConfig.Disks = config.Disks;
                kernelConfigActive = false;
                log.Log($"[Disks] Generated {diskCount} disk spoof entries for kernel configuration.");
            }

            using var orch = new DriverOrchestrator(driversDir, backupStore, msg => log.Log(msg));
            bool reachable = orch.TryGetKernelStatus(out _, out int statusErr);

            if (!reachable)
            {
                log.Log($"[Disks] Control device unavailable (win32={statusErr}). Checking Out\\tools\\kdmapper.exe...");
                string kdmapperPath = ResolveToolPath(outDir, "kdmapper.exe");
                if (!string.IsNullOrEmpty(kdmapperPath) && File.Exists(orch.SysPath))
                {
                    var (exitCode, stdout, stderr) = RunToolProcess(
                        kdmapperPath,
                        $"\"{orch.SysPath}\"",
                        Path.GetDirectoryName(kdmapperPath),
                        ProcessTimeoutMs,
                        ct);
                    log.Log($"[Disks] kdmapper exited={exitCode}: {TruncateSingleLine(stdout + " " + stderr, 240)}");
                    reachable = orch.TryGetKernelStatus(out _, out statusErr);
                }
                else
                {
                    log.Log("[Disks] kdmapper.exe not present or driver binary missing; continuing without kernel driver.");
                }
            }

            if (reachable)
            {
                OrchestratedRunResult run = orch.SetConfig(persona.KernelConfig);
                kernelConfigActive = run.KernelConfigApplied;
                if (kernelConfigActive)
                {
                    log.Log($"[Disks] IOCTL_HWID_SET_CONFIG succeeded (rev={run.KernelStatus.ConfigRevision}). DiskHookActive={run.KernelStatus.DiskHookActive}, DiskEntriesPatched={run.KernelStatus.DiskEntriesPatched}.");
                    RefreshStorageCache(log, ct);
                }
                else
                {
                    log.Log($"[Disks] IOCTL_HWID_SET_CONFIG failed (win32={run.LastWin32Error}).");
                }
            }

            int scsiUpdated = ApplyVolatileScsiSerials(backupStore, log);

            if (kernelConfigActive && reachable && diskEntries.Count > 0)
            {
                DiskModelList diskModels = BuildDiskModelList(diskEntries, log);
                OrchestratedRunResult modelRun = orch.SetDiskModels(diskModels);
                if (modelRun.KernelConfigApplied)
                {
                    log.Log($"[Disks] SetDiskModels -> ok (count={diskModels.Count}).");
                    var (wExit, wOut, wErr) = RefreshWinmgmtPreservingVmms(log, ct);
                    log.Log($"[Disks] WmiPrvSE refresh exit={wExit}: {TruncateSingleLine(wOut + " " + wErr, 160)}");
                }
                else
                {
                    log.Log($"[Disks] SetDiskModels -> fail (win32={modelRun.LastWin32Error}, count={diskModels.Count}).");
                }
            }

            backupStore.Save();

            if (kernelConfigActive)
            {
                return (StageState.Updated, "UPDATED", $"Kernel config active; {scsiUpdated} volatile SCSI slot(s) updated, {persona.KernelConfig.DiskCount} disk entries patched in RAM, disk model FriendlyName spoofing active.");
            }

            if (scsiUpdated > 0)
            {
                return (StageState.NeedsKernel, "NEEDS KERNEL", $"Updated {scsiUpdated} volatile SCSI slot(s) and {persona.KernelConfig.DiskCount} disk entries; kernel driver unreachable.");
            }

            return (StageState.NeedsKernel, "NEEDS KERNEL", "Kernel driver unreachable; no volatile SCSI SerialNumber slots found.");
        }

        private static DiskModelList BuildDiskModelList(List<DiskEntryWithPath> entries, PipelineLogger log)
        {
            var list = new DiskModelList();
            int idx = 0;
            foreach (var entry in entries)
            {
                if (idx >= HardwareConstants.MaxDiskModels) break;
                if (string.IsNullOrEmpty(entry.FakeModel)) continue;

                if (string.IsNullOrWhiteSpace(entry.RegPath)) continue;

                var diskEntry = new DiskModelEntry();
                DiskModelEntry.SetString(diskEntry.RegSubPath, entry.RegPath);
                DiskModelEntry.SetString(diskEntry.FakeModel, entry.FakeModel);
                list.Entries[idx] = diskEntry;
                idx++;
                log.Log($"[Disks] DiskModelList entry {idx}: RegSubPath={entry.RegPath}, FakeModel={entry.FakeModel}");
            }
            list.Count = (uint)idx;
            return list;
        }

        private static DiskOverrideEntry ConvertDiskEntry(DiskEntryWithPath entry)
        {
            var result = new DiskOverrideEntry();
            DiskOverrideEntry.SetString(result.RegSubPath, entry.RegPath);
            DiskOverrideEntry.SetString(result.FakeModel, entry.FakeModel);
            DiskOverrideEntry.SetString(result.FakeSerial, entry.FakeSerial);
            return result;
        }

        private class DiskEntryWithPath
        {
            public string MatchSerial { get; set; }
            public string FakeModel { get; set; }
            public string FakeSerial { get; set; }
            public string RegPath { get; set; }
        }

        private static string BuildDiskRegistryPath(string model, string pnpDeviceId)
        {
            if (string.IsNullOrWhiteSpace(model)) return null;

            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            try
            {
                using var enumRoot = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum", writable: false);
                if (enumRoot == null) return null;

                string[] busTypes = { "SCSI", "IDE", "USB", "PCI", "ATA", "HPAGES" };
                foreach (string busType in busTypes)
                {
                    using var busKey = enumRoot.OpenSubKey(busType, writable: false);
                    if (busKey == null) continue;

                    foreach (string instance in busKey.GetSubKeyNames().OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                    {
                        using var instKey = busKey.OpenSubKey(instance, writable: false);
                        if (instKey == null) continue;

                        foreach (string device in instKey.GetSubKeyNames().OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                        {
                            using var devKey = instKey.OpenSubKey(device, writable: false);
                            if (devKey == null) continue;

                            object friendlyName = devKey.GetValue("FriendlyName");
                            if (friendlyName is string fn && fn.Contains(model, StringComparison.OrdinalIgnoreCase))
                            {
                                return $@"{busType}\{instance}\{device}";
                            }
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        private static List<DiskEntryWithPath> EnumeratePhysicalDisks(PipelineLogger log)
        {
            var entries = new List<DiskEntryWithPath>();
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT SerialNumber, Model, InterfaceType, PNPDeviceID FROM Win32_DiskDrive");
                int index = 0;
                foreach (ManagementObject disk in searcher.Get())
                {
                    try
                    {
                        string serial = (disk["SerialNumber"] as string)?.Trim() ?? string.Empty;
                        string model = (disk["Model"] as string)?.Trim() ?? "Unknown";
                        string interfaceType = (disk["InterfaceType"] as string)?.Trim() ?? "Unknown";
                        string pnpDeviceId = (disk["PNPDeviceID"] as string)?.Trim() ?? string.Empty;

                        if (string.IsNullOrWhiteSpace(serial))
                        {
                            serial = GenerateRandomAlnum(12);
                        }

                        string fakeModel = GenerateFakeDiskModel(model, index);
                        string fakeSerial = GenerateFakeDiskSerial(serial, index);
                        string regPath = BuildDiskRegistryPath(model, pnpDeviceId);

                        var entry = new DiskEntryWithPath
                        {
                            MatchSerial = serial,
                            FakeModel = fakeModel,
                            FakeSerial = fakeSerial,
                            RegPath = regPath
                        };
                        entries.Add(entry);
                        log.Log($"[Disks] Enumerated disk {index}: Interface={interfaceType}, Model={model}, Serial={serial}, PNPDeviceID={pnpDeviceId}, RegSubPath={regPath} -> FakeModel={fakeModel}, FakeSerial={fakeSerial}");
                        index++;
                    }
                    catch (Exception ex)
                    {
                        log.Log($"[Disks] Error processing disk: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                log.Log($"[Disks] Failed to enumerate physical disks: {ex.Message}");
            }
            return entries;
        }

        private static string GenerateFakeDiskModel(string originalModel, int index)
        {
            if (string.IsNullOrWhiteSpace(originalModel))
                return GenerateRandomAlnum(20);

            string clean = originalModel.Trim();
            string upperClean = clean.ToUpperInvariant();

            if (upperClean.Contains("NVMe") || upperClean.Contains("KINGSTON") || upperClean.Contains("Samsung") || upperClean.Contains("CRITICAL") || upperClean.Contains("WD") || upperClean.Contains("WDC"))
            {
                string prefix = clean.Split(' ')[0];
                string[] parts = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 1)
                {
                    string modelNum = parts.Length > 1 ? parts[^1] : GenerateRandomAlnum(4);
                    return $"{prefix} {modelNum}";
                }
            }

            if (clean.StartsWith("0000_0000_0000_0000_", StringComparison.OrdinalIgnoreCase))
            {
                return $"KINGSTON SNV2S500G_{index:D4}";
            }

            return GenerateRandomAlnum(Math.Max(10, Math.Min(48, clean.Length + RandomNumberGenerator.GetInt32(0, 10))));
        }

        private static string GenerateFakeDiskSerial(string originalSerial, int index)
        {
            if (string.IsNullOrWhiteSpace(originalSerial))
                return GenerateRandomAlnum(12);

            string clean = originalSerial.Trim() ?? "";

            if (clean.StartsWith("0000_0000_0000_0000_", StringComparison.OrdinalIgnoreCase))
            {
                return $"0000_0000_0000_0000_{GenerateRandomAlnum(6).ToUpperInvariant()}";
            }

            if (clean.Length <= 12)
            {
                return GenerateRandomAlnum(Math.Max(8, clean.Length + RandomNumberGenerator.GetInt32(2, 6))).ToUpperInvariant();
            }

            return GenerateRandomAlnum(12).ToUpperInvariant();
        }

        private static void RefreshStorageCache(PipelineLogger log, CancellationToken ct)
        {
            var (exitCode, _, stderr) = RunPowerShellBounded(
                "Update-HostStorageCache -ErrorAction SilentlyContinue",
                ct);
            log.Log(exitCode == 0
                ? "[Disks] Storage cache refreshed via Update-HostStorageCache."
                : $"[Disks] Storage cache refresh returned exit={exitCode}: {TruncateSingleLine(stderr, 160)}");
        }

        private static int ApplyVolatileScsiSerials(BackupStore backupStore, PipelineLogger log)
        {
            int updated = 0;
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var scsiRoot = hklm.OpenSubKey(ScsiDeviceMapPath, writable: false);
                if (scsiRoot == null)
                {
                    log.Log("[Disks] HKLM\\HARDWARE\\DEVICEMAP\\Scsi not found.");
                    return 0;
                }

                foreach (string lunPath in EnumerateScsiLunPaths(scsiRoot))
                {
                    try
                    {
                        using var lunKey = hklm.OpenSubKey(lunPath, writable: true);
                        if (lunKey == null) continue;

                        string deviceType = lunKey.GetValue("DeviceType")?.ToString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(deviceType) &&
                            !string.Equals(deviceType, "DiskPeripheral", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (lunKey.GetValue("SerialNumber") is not string currentSerial ||
                            string.IsNullOrWhiteSpace(currentSerial))
                        {
                            continue;
                        }

                        RegValueBackup backup = CaptureRegistryValue(hklm, lunPath, "SerialNumber");
                        backupStore.AddRegistryIfMissing(backup);

                        string newSerial = GeneratePatternMatchedSerial(currentSerial);
                        lunKey.SetValue("SerialNumber", newSerial, RegistryValueKind.String);
                        updated++;
                        log.Log($"[Disks] {lunPath}\\SerialNumber -> {newSerial}");
                    }
                    catch (Exception ex)
                    {
                        log.Log($"[Disks] Failed SCSI write at {lunPath}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                log.Log($"[Disks] SCSI enumeration failed: {ex.Message}");
            }

            return updated;
        }

        private static IEnumerable<string> EnumerateScsiLunPaths(RegistryKey scsiRoot)
        {
            foreach (string port in scsiRoot.GetSubKeyNames().OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
            {
                using var portKey = scsiRoot.OpenSubKey(port, writable: false);
                if (portKey == null) continue;

                foreach (string bus in portKey.GetSubKeyNames()
                    .Where(n => n.StartsWith("Scsi Bus", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                {
                    using var busKey = portKey.OpenSubKey(bus, writable: false);
                    if (busKey == null) continue;

                    foreach (string target in busKey.GetSubKeyNames()
                        .Where(n => n.StartsWith("Target Id", StringComparison.OrdinalIgnoreCase))
                        .OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                    {
                        using var targetKey = busKey.OpenSubKey(target, writable: false);
                        if (targetKey == null) continue;

                        foreach (string lun in targetKey.GetSubKeyNames()
                            .Where(n => n.StartsWith("Logical Unit Id", StringComparison.OrdinalIgnoreCase))
                            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                        {
                            yield return $@"{ScsiDeviceMapPath}\{port}\{bus}\{target}\{lun}";
                        }
                    }
                }
            }
        }

        #endregion

        #region Apply Stage 2: SMBIOS

        private static (StageState State, string BadgeText, string DetailMessage) ApplySmbiosStage(
            string outDir,
            BackupStore backupStore,
            SpoofPersona persona,
            bool kernelConfigActive,
            PipelineLogger log,
            CancellationToken ct)
        {
            log.Log("--- Stage 2/6 [SMBIOS] ---");

            string driversDir = Path.Combine(outDir, "drivers");
            bool cpuConfigSent = false;
            uint cpuIdPatched = 0;
            uint cpuIdDiag = 0;
            int cpuWin32 = 0;

            if (persona.KernelConfig.EnableCpuProcessorId == 1)
            {
                cpuConfigSent = TrySendKernelCpuProcessorIdConfig(
                    driversDir, persona.KernelConfig, log,
                    out bool cpuReachable, out cpuIdPatched, out cpuIdDiag, out cpuWin32);
                if (cpuReachable)
                {
                    var (wExit, wOut, wErr) = RefreshWinmgmtPreservingVmms(log, ct);
                    log.Log($"[SMBIOS-CPU] winmgmt refresh exit={wExit}: {TruncateSingleLine(wOut + " " + wErr, 160)}");
                }

                string rsmbHex = ReadLiveRsmbProcessorIdHex();
                string wmiId = ReadWmiProcessorId();
                log.Log($"[SMBIOS-CPU] CpuIdPatched={cpuIdPatched} CpuIdDiagnosticCode={cpuIdDiag} win32={cpuWin32}");
                log.Log($"[SMBIOS-CPU] RSMB Type4 ProcessorId hex={rsmbHex}");
                log.Log($"[SMBIOS-CPU] Win32_Processor.ProcessorId={(string.IsNullOrEmpty(wmiId) ? "<n/a>" : wmiId)}");
            }

            bool biosVersionPatched = TrySendKernelBiosVersionConfig(
                driversDir, persona.Smbios.BiosVersion, log, out uint biosVersionStatus);

            if (biosVersionPatched)
            {
                log.Log($"[SMBIOS-BIOS] BIOS version patched (status={biosVersionStatus})");
            }

            // Check if a kernel SMBIOS RSMB RAM patch actually altered live SMBIOS tables away from baseline.
            if (kernelConfigActive && HasKernelSmbiosRamPatchTakenEffect(backupStore.State))
            {
                log.Log("[SMBIOS] Kernel SMBIOS RAM patch verified active in live RSMB table.");
                return (StageState.Updated, "UPDATED", "Kernel SMBIOS RAM patch active.");
            }

            int regUpdated = ApplyVolatileSmbiosAndCpuRegistry(backupStore, persona, log);

            string amidewinPath = ResolveToolPath(outDir, "AMIDEWINx64.exe");
            int amideApplied = 0;
            int amideFailed = 0;

            if (!string.IsNullOrEmpty(amidewinPath))
            {
                CaptureFirmwareDmiOriginalsIfMissing(amidewinPath, backupStore, log, ct);
                backupStore.Save();

                foreach (AmideFieldSpec spec in AmideFields)
                {
                    ct.ThrowIfCancellationRequested();
                    string newVal = spec.PersonaValueSelector(persona);
                    if (string.IsNullOrWhiteSpace(newVal)) continue;

                    if (WriteAmidewinField(amidewinPath, spec.Switch, newVal, out string detail, ct))
                    {
                        amideApplied++;
                        log.Log($"[SMBIOS-DMI] {spec.BackupField} ({spec.Switch}) -> {newVal}");
                    }
                    else
                    {
                        amideFailed++;
                        log.Log($"[SMBIOS-DMI] {spec.BackupField} ({spec.Switch}) failed: {detail}");
                    }
                }

                if (amideApplied > 0)
                {
                    RegisterBootScheduledTask(Stage1ArmRevertTaskName, "--stage1-arm-revert", log, ct);
                    backupStore.Save();
                    return (
                        StageState.PendingReboot,
                        "REBOOT 1x",
                        $"RAM BIOS/CPU updated ({regUpdated}); NVRAM DMI wrote {amideApplied}/9 fields (failed={amideFailed}); armed {Stage1ArmRevertTaskName}.");
                }
            }
            else
            {
                log.Log("[SMBIOS] AMIDEWINx64.exe not found in Out\\tools; applied RAM-volatile BIOS/SystemInfo/CPU only.");
            }

            backupStore.Save();

            if (regUpdated > 0)
            {
                return (StageState.Updated, "UPDATED", $"RAM-volatile BIOS, SystemInformation, and CPU names updated ({regUpdated} entries).");
            }

            return (StageState.Failed, "FAILED", "Failed to apply SMBIOS registry or NVRAM updates.");
        }

        private static int ApplyVolatileSmbiosAndCpuRegistry(
            BackupStore backupStore,
            SpoofPersona persona,
            PipelineLogger log)
        {
            int updated = 0;
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

            var biosPairs = new (string Field, string Value)[]
            {
                ("BaseBoardManufacturer", persona.Smbios.BaseboardManufacturer),
                ("BaseBoardProduct", persona.Smbios.BaseboardProduct),
                ("BaseBoardVersion", persona.Smbios.BaseboardVersion),
                ("BIOSVendor", persona.Smbios.BiosVendor),
                ("BIOSVersion", persona.Smbios.BiosVersion),
                ("BIOSReleaseDate", persona.Smbios.BiosReleaseDate),
                ("SystemManufacturer", persona.Smbios.SystemVendor),
                ("SystemProductName", persona.Smbios.SystemProduct),
                ("SystemSKU", persona.Smbios.SystemSku),
                ("SystemFamily", persona.Smbios.SystemFamily),
                ("SystemVersion", persona.Smbios.SystemVersion)
            };

            foreach (var (field, value) in biosPairs)
            {
                if (WriteHklmStringWithBackup(hklm, SmbiosTempEngine.HardwareBiosPath, field, value,
                    b => backupStore.AddSmbiosRegistryIfMissing(b), log))
                {
                    updated++;
                }
            }

            var sysInfoPairs = new (string Field, string Value)[]
            {
                ("SystemManufacturer", persona.Smbios.SystemVendor),
                ("SystemProductName", persona.Smbios.SystemProduct),
                ("BIOSVersion", persona.Smbios.BiosVersion),
                ("BIOSReleaseDate", persona.Smbios.BiosReleaseDate)
            };

            foreach (var (field, value) in sysInfoPairs)
            {
                if (WriteHklmStringWithBackup(hklm, SmbiosTempEngine.SystemInfoPath, field, value,
                    b => backupStore.AddSmbiosRegistryIfMissing(b), log))
                {
                    updated++;
                }
            }

            try
            {
                using var cpuRoot = hklm.OpenSubKey(CentralProcessorPath, writable: false);
                if (cpuRoot != null)
                {
                    foreach (string coreKey in cpuRoot.GetSubKeyNames()
                        .OrderBy(s => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : int.MaxValue)
                        .ThenBy(s => s, StringComparer.OrdinalIgnoreCase))
                    {
                        string corePath = $@"{CentralProcessorPath}\{coreKey}";
                        using var ck = hklm.OpenSubKey(corePath, writable: true);
                        if (ck == null) continue;

                        object rawName = ck.GetValue("ProcessorNameString");
                        object rawIdent = ck.GetValue("Identifier");
                        backupStore.AddCpuIfMissing(new CpuBackup
                        {
                            CoreKey = coreKey,
                            ProcessorNameExisted = rawName != null,
                            OriginalProcessorNameString = rawName?.ToString(),
                            IdentifierExisted = rawIdent != null,
                            OriginalIdentifier = rawIdent?.ToString()
                        });

                        ck.SetValue("ProcessorNameString", persona.Smbios.CpuName, RegistryValueKind.String);
                        ck.SetValue("Identifier", persona.Smbios.CpuIdentifier, RegistryValueKind.String);
                        updated += 2;
                    }
                    log.Log($"[SMBIOS] CPU ProcessorNameString -> {persona.Smbios.CpuName}");
                }
            }
            catch (Exception ex)
            {
                log.Log($"[SMBIOS] CPU registry update error: {ex.Message}");
            }

            return updated;
        }

        private static void CaptureFirmwareDmiOriginalsIfMissing(
            string amidewinPath,
            BackupStore backupStore,
            PipelineLogger log,
            CancellationToken ct)
        {
            var rsmbFallback = ReadLiveRsmbFields();
            foreach (AmideFieldSpec spec in AmideFields)
            {
                ct.ThrowIfCancellationRequested();
                bool alreadyPresent = backupStore.State.FirmwareDmi.Any(f =>
                    string.Equals(f.Field, spec.BackupField, StringComparison.OrdinalIgnoreCase));
                if (alreadyPresent) continue;

                string value = ReadAmidewinField(amidewinPath, spec.Switch, ct);
                if (string.IsNullOrWhiteSpace(value) && rsmbFallback.TryGetValue(spec.BackupField, out string rsmbVal))
                {
                    value = rsmbVal;
                }

                if (!string.IsNullOrWhiteSpace(value))
                {
                    backupStore.AddFirmwareIfMissing(new FirmwareBackup
                    {
                        Field = spec.BackupField,
                        OriginalValue = value
                    });
                    log.Log($"[SMBIOS-DMI] Captured baseline {spec.BackupField} = {value}");
                }
            }
        }

        #endregion

        #region Apply Stage 3: Network

        private static (StageState State, string BadgeText, string DetailMessage) ApplyNetworkStage(
            string outDir,
            BackupStore backupStore,
            SpoofPersona persona,
            PipelineLogger log,
            CancellationToken ct)
        {
            log.Log("--- Stage 3/6 [Network] ---");
            int slotsUpdated = 0;
            int slotsSkippedProtected = 0;
            var usedMacs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Capture and disable vEthernet first (and leave disabled; NEVER edit vmsmp\SwitchList).
            var vEthernetAdapters = QueryNetAdapters(
                "Get-NetAdapter | Where-Object { ($_.Name -like 'vEthernet*') -or ($_.InterfaceDescription -like '*Hyper-V Virtual Ethernet*') } | ForEach-Object { \"$($_.Name)|$($_.InterfaceGuid)|$($_.Status)|$($_.MacAddress)|$($_.InterfaceDescription)\" }",
                log,
                ct);

            var vEthernetGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var vNic in vEthernetAdapters)
            {
                string normGuid = NormalizeGuidToken(vNic.InterfaceGuid);
                if (!string.IsNullOrEmpty(normGuid))
                {
                    vEthernetGuids.Add(normGuid);
                }

                string subKey = RealUserModeEngine.FindNetClassSubkeyForAdapter(vNic.InterfaceGuid, null);
                string newVethMac = GenerateUniqueLocallyAdministeredMac(usedMacs);
                CaptureHyperVBackupIfMissing(backupStore, vNic, subKey, newVethMac);

                if (!string.IsNullOrWhiteSpace(subKey))
                {
                    if (SetNetClassNetworkAddress(subKey, newVethMac, log))
                    {
                        slotsUpdated++;
                    }
                }

                string escapedName = EscapePsSingleQuoted(vNic.Name);
                var (rc, _, err) = RunPowerShellBounded(
                    $"Disable-NetAdapter -Name '{escapedName}' -Confirm:$false -ErrorAction SilentlyContinue",
                    ct);
                log.Log(rc == 0
                    ? $"[Network] Disabled {vNic.Name} with new MAC {newVethMac} (kept disabled; vmsmp\\SwitchList untouched)."
                    : $"[Network] Disable-NetAdapter '{vNic.Name}' exit={rc}: {TruncateSingleLine(err, 140)}");
            }

            // Spoof all safe numeric {4d36e972...} slots (0000..max).
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var netRoot = hklm.OpenSubKey(RealUserModeEngine.NetClassBasePath, writable: false))
            {
                if (netRoot != null)
                {
                    var numericSlots = netRoot.GetSubKeyNames()
                        .Where(IsAsciiDigits)
                        .OrderBy(ParseSortableNumber)
                        .ThenBy(n => n, StringComparer.Ordinal)
                        .ToList();

                    foreach (string slot in numericSlots)
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            using var sk = netRoot.OpenSubKey(slot, writable: false);
                            if (sk == null) continue;

                            string desc = sk.GetValue("DriverDesc")?.ToString()?.Trim() ?? string.Empty;
                            string cfgId = sk.GetValue("NetCfgInstanceId")?.ToString()?.Trim() ?? string.Empty;
                            if (string.IsNullOrWhiteSpace(desc) && string.IsNullOrWhiteSpace(cfgId))
                            {
                                continue;
                            }

                            if (IsProtectedNetAdapterDescription(desc))
                            {
                                slotsSkippedProtected++;
                                log.Log($"[Network] Protected slot [{slot}] '{desc}' skipped (anti-freeze rule).");
                                continue;
                            }

                            string normCfgGuid = NormalizeGuidToken(cfgId);
                            if (!string.IsNullOrEmpty(normCfgGuid) && vEthernetGuids.Contains(normCfgGuid))
                            {
                                // Already updated and disabled above.
                                continue;
                            }

                            object origObj = sk.GetValue("NetworkAddress");
                            byte[] origBytes = origObj != null ? Encoding.Unicode.GetBytes(origObj.ToString() ?? string.Empty) : null;
                            backupStore.AddMacIfMissing(new MacBackup
                            {
                                ClassGuid = RealUserModeEngine.NetClassGuid,
                                Instance = slot,
                                DriverDesc = desc,
                                NetCfgInstanceId = cfgId,
                                OriginalNetworkAddressString = origObj?.ToString(),
                                OriginalNetworkAddress = origBytes,
                                NetworkAddressExisted = origObj != null
                            });

                            string newMac = GenerateUniqueLocallyAdministeredMac(usedMacs, origObj?.ToString());
                            if (SetNetClassNetworkAddress(slot, newMac, log))
                            {
                                slotsUpdated++;
                            }
                        }
                        catch (Exception ex)
                        {
                            log.Log($"[Network] Slot [{slot}] error: {ex.Message}");
                        }
                    }
                }
            }

            // Recycle active physical adapters cleanly with strict 8000ms timeouts.
            var physicalAdapters = QueryNetAdapters(
                "Get-NetAdapter | Where-Object { $_.HardwareInterface -eq $true -and $_.Status -ne 'Disabled' -and $_.Name -notlike 'vEthernet*' -and $_.InterfaceDescription -notlike '*Kernel Debug*' -and $_.InterfaceDescription -notlike '*Virtual Switch Extension*' } | ForEach-Object { \"$($_.Name)|$($_.InterfaceGuid)|$($_.Status)|$($_.MacAddress)|$($_.InterfaceDescription)\" }",
                log,
                ct);

            int recycled = 0;
            var macLogEntries = new List<string>();
            foreach (var nic in physicalAdapters)
            {
                ct.ThrowIfCancellationRequested();
                string escapedName = EscapePsSingleQuoted(nic.Name);
                string beforeMac = RealUserModeEngine.NormalizeMacHex(nic.MacAddress);

                var (rc, _, err) = RunPowerShellBounded(
                    $"Restart-NetAdapter -Name '{escapedName}' -Confirm:$false -ErrorAction SilentlyContinue",
                    ct);
                if (rc == 0)
                {
                    recycled++;
                    log.Log($"[Network] Recycled physical adapter '{nic.Name}'.");
                }
                else
                {
                    log.Log($"[Network] Recycle '{nic.Name}' returned exit={rc}: {TruncateSingleLine(err, 140)}");
                }
            }

            foreach (var nic in physicalAdapters)
            {
                if (string.IsNullOrEmpty(nic.InterfaceDescription)) continue;

                string[] pnputilPatterns = {
                    "RTL8188EU",
                    "RTL8188",
                    "Wireless",
                    "Wi-Fi"
                };

                if (pnputilPatterns.Any(p => nic.InterfaceDescription.Contains(p, StringComparison.OrdinalIgnoreCase)))
                {
                    string escapedDesc = EscapePsSingleQuoted(nic.InterfaceDescription);
                    var (rc, stdout, stderr) = RunToolProcess(
                        "pnputil.exe",
                        $"/restart-device \"{nic.InterfaceDescription}\"",
                        null,
                        ProcessTimeoutMs,
                        ct);
                    log.Log($"[Network] pnputil restart '{nic.Name}' ({nic.InterfaceDescription}) exit={rc}: {TruncateSingleLine(stdout + " " + stderr, 140)}");
                }

                string microsoftWifiVirtualPattern = "Microsoft Wi-Fi Direct Virtual Adapter";
                if (nic.InterfaceDescription.Contains(microsoftWifiVirtualPattern, StringComparison.OrdinalIgnoreCase))
                {
                    string escapedDesc = EscapePsSingleQuoted(nic.InterfaceDescription);
                    var (rc, stdout, stderr) = RunToolProcess(
                        "pnputil.exe",
                        $"/restart-device \"{nic.InterfaceDescription}\"",
                        null,
                        ProcessTimeoutMs,
                        ct);
                    log.Log($"[Network] pnputil restart '{nic.Name}' ({nic.InterfaceDescription}) exit={rc}: {TruncateSingleLine(stdout + " " + stderr, 140)}");
                }
            }

            // Update Tcpip6\Parameters\Dhcpv6DUID.
            bool duidUpdated = UpdateDhcpv6Duid(backupStore, persona.Dhcpv6Duid, log);
            backupStore.Save();

            // Build and send NSI MAC list for Wi-Fi, Local Area Connection, Bluetooth adapters (including disconnected).
            var nsiAdapters = QueryNsiAdaptersWmi(log, ct);
            var nsiMacList = BuildNsiMacList(nsiAdapters, log);
            bool nsiMacsUpdated = false;

            using var orchestrator = new DriverOrchestrator(Path.Combine(outDir, "drivers"), backupStore, msg => log.Log(msg));
            if (nsiMacList.Count > 0 && nsiMacList.Count <= HardwareConstants.MaxNsiMacs)
            {
                OrchestratedRunResult nsiRun = orchestrator.SetNsiMacs(nsiMacList);
                int win32 = nsiRun.LastWin32Error;
                if (nsiRun.KernelConfigApplied)
                {
                    log.Log($"[Network-NSI] SetNsiMacs -> ok (count={nsiMacList.Count}, win32=0).");
                    nsiMacsUpdated = true;
                }
                else
                {
                    log.Log($"[Network-NSI] SetNsiMacs -> fail (count={nsiMacList.Count}, win32={win32}).");
                }

                TempEngineStatus kernelStatus = orchestrator.GetKernelStatus();
                log.Log($"[KernelStatus] DiskHookActive={kernelStatus.DiskHookActive} DiskIoctlHitCount={kernelStatus.DiskIoctlHitCount} BiosVersionPatched={kernelStatus.BiosVersionPatched} CpuIdPatched={kernelStatus.CpuIdPatched} CpuIdDiag={kernelStatus.CpuIdDiagnosticCode} NsiHookActive={kernelStatus.NsiHookActive} NsiPatchCount={kernelStatus.NsiPatchCount}.");
            }

            if (slotsUpdated > 0 || duidUpdated || nsiMacsUpdated)
            {
                return (
                    StageState.Updated,
                    "UPDATED",
                    $"Updated {slotsUpdated} NIC slots (skipped {slotsSkippedProtected} protected), recycled {recycled} physical NIC(s), Dhcpv6DUID={(duidUpdated ? "updated" : "unchanged")}, NSI MACs={(nsiMacsUpdated ? "spoofed" : "unchanged")}.");
            }

            return (StageState.Failed, "FAILED", "No network adapters or Dhcpv6DUID could be updated.");
        }

        private static NsiMacList BuildNsiMacList(List<NsiAdapter> adapters, PipelineLogger log)
        {
            var list = new NsiMacList();
            int idx = 0;

            foreach (var nic in adapters)
            {
                if (string.IsNullOrEmpty(nic.Name) || string.IsNullOrEmpty(nic.InterfaceDescription)) continue;

                string[] namePatterns = { "Wi-Fi", "Local Area Connection", "Bluetooth" };
                bool matches = namePatterns.Any(p =>
                    nic.Name.StartsWith(p, StringComparison.OrdinalIgnoreCase) ||
                    nic.InterfaceDescription.Contains(p, StringComparison.OrdinalIgnoreCase));

                if (!matches) continue;

                string liveMac = RealUserModeEngine.NormalizeMacHex(nic.MacAddress);
                if (string.IsNullOrEmpty(liveMac) || liveMac == "000000000000") continue;

                byte[] origBytes = StringToBytes(liveMac);
                if (origBytes == null) continue;

                byte[] fakeBytes = GenerateFakeNsiMac();

                if (idx < HardwareConstants.MaxNsiMacs)
                {
                    var entry = new NsiMacEntry();
                    Array.Copy(origBytes, entry.Original, 6);
                    Array.Copy(fakeBytes, entry.Fake, 6);
                    list.Entries[idx] = entry;
                    idx++;
                    log.Log($"[Network-NSI] SetNsiMacs candidate {idx}: Name={nic.Name}, Original={liveMac}, Fake={BitConverter.ToString(fakeBytes)}");
                }
            }

            list.Count = (uint)idx;
            return list;
        }

        private sealed record NsiAdapter(
            string Name,
            string MacAddress,
            string InterfaceDescription);

        private static List<NsiAdapter> QueryNsiAdaptersWmi(PipelineLogger log, CancellationToken ct)
        {
            var list = new List<NsiAdapter>();
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    "SELECT Name, MACAddress, InterfaceDescription FROM Win32_NetworkAdapter WHERE MACAddress IS NOT NULL AND MACAddress <> ''");

                foreach (ManagementObject adapter in searcher.Get())
                {
                    try
                    {
                        string name = adapter["Name"]?.ToString()?.Trim() ?? string.Empty;
                        string mac = adapter["MACAddress"]?.ToString()?.Trim() ?? string.Empty;
                        string desc = adapter["InterfaceDescription"]?.ToString()?.Trim() ?? string.Empty;

                        if (!string.IsNullOrEmpty(mac))
                        {
                            list.Add(new NsiAdapter(name, mac, desc));
                        }
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                log.Log($"[Network] WMI enumeration failed: {ex.Message}");
            }
            return list;
        }

        private static byte[] StringToBytes(string hex)
        {
            if (string.IsNullOrEmpty(hex) || hex.Length != 12) return null;
            byte[] result = new byte[6];
            for (int i = 0; i < 6; i++)
            {
                string byteStr = hex.Substring(i * 2, 2);
                if (!byte.TryParse(byteStr, System.Globalization.NumberStyles.HexNumber, null, out byte b))
                {
                    return null;
                }
                result[i] = b;
            }
            return result;
        }

        private static byte[] GenerateFakeNsiMac()
        {
            var bytes = new byte[6];
            RandomNumberGenerator.Fill(bytes);
            bytes[0] = (byte)((bytes[0] & 0xFE) | 0x02);
            bytes[1] = (byte)(bytes[1] & 0x0F | 0x02);
            return bytes;
        }

        private static bool UpdateDhcpv6Duid(BackupStore backupStore, byte[] newDuid, PipelineLogger log)
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                backupStore.AddRegistryIfMissing(CaptureRegistryValue(hklm, Tcpip6ParametersPath, "Dhcpv6DUID"));

                using var key = hklm.OpenSubKey(Tcpip6ParametersPath, writable: true)
                    ?? hklm.CreateSubKey(Tcpip6ParametersPath, writable: true);
                if (key == null) return false;

                key.SetValue("Dhcpv6DUID", newDuid, RegistryValueKind.Binary);
                log.Log($"[Network] Tcpip6\\Parameters\\Dhcpv6DUID -> {BitConverter.ToString(newDuid)}");
                return true;
            }
            catch (Exception ex)
            {
                log.Log($"[Network] Dhcpv6DUID update failed: {ex.Message}");
                return false;
            }
        }

        #endregion

        #region Apply Stage 4: System

        private static (StageState State, string BadgeText, string DetailMessage) ApplySystemStage(
            BackupStore backupStore,
            SpoofPersona persona,
            PipelineLogger log)
        {
            log.Log("--- Stage 4/6 [System] ---");
            int updated = 0;
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

            var stringTargets = new (string Path, string ValueName, string NewValue)[]
            {
                (CryptographyPath, "MachineGuid", persona.System.MachineGuid),
                (SqmClientPath, "MachineId", persona.System.MachineId),
                (HwProfilePath, "HwProfileGuid", persona.System.HwProfileGuid),
                /* ActiveComputerName intentionally left untouched: modifying it live
                 * breaks DCOM/RPC/WMI in the running session (0x80010002). */
                (ComputerNamePath, "ComputerName", persona.System.ComputerName),
                (TcpipParametersPath, "Hostname", persona.System.ComputerName),
                (TcpipParametersPath, "NV Hostname", persona.System.ComputerName),
                (CurrentVersionPath, "ProductId", persona.System.ProductId),
                (WindowsUpdatePath, "SusClientId", persona.System.SusClientId)
            };

            foreach (var (path, name, val) in stringTargets)
            {
                if (WriteHklmStringWithBackup(hklm, path, name, val,
                    b => backupStore.AddRegistryIfMissing(b), log))
                {
                    updated++;
                }
            }

            // Preserve existing RegistryValueKind for InstallDate, InstallTime, and ComputerHardwareId.
            if (WriteInstallDateWithBackup(hklm, backupStore, persona.System.InstallDateUnix, log)) updated++;
            if (WriteInstallTimeWithBackup(hklm, backupStore, persona.System.InstallDateUnix, persona.System.InstallTimeFileTime, log)) updated++;
            if (WriteComputerHardwareIdWithBackup(hklm, backupStore, persona.System.ComputerHardwareId, log)) updated++;

            backupStore.Save();

            return updated > 0
                ? (StageState.Updated, "UPDATED", $"Updated {updated} OS/System identifiers (ComputerName={persona.System.ComputerName}).")
                : (StageState.Failed, "FAILED", "Unable to update System registry identifiers.");
        }

        private static bool WriteInstallDateWithBackup(
            RegistryKey hklm,
            BackupStore backupStore,
            uint installDateUnix,
            PipelineLogger log)
        {
            try
            {
                backupStore.AddRegistryIfMissing(CaptureRegistryValue(hklm, CurrentVersionPath, "InstallDate"));
                using var key = hklm.OpenSubKey(CurrentVersionPath, writable: true);
                if (key == null) return false;

                RegistryValueKind kind = key.GetValue("InstallDate") != null
                    ? key.GetValueKind("InstallDate")
                    : RegistryValueKind.DWord;

                if (kind == RegistryValueKind.String || kind == RegistryValueKind.ExpandString)
                {
                    string s = installDateUnix.ToString(CultureInfo.InvariantCulture);
                    key.SetValue("InstallDate", s, RegistryValueKind.String);
                    log.Log($"[System] InstallDate (String) -> {s}");
                }
                else
                {
                    key.SetValue("InstallDate", unchecked((int)installDateUnix), RegistryValueKind.DWord);
                    log.Log($"[System] InstallDate (DWord) -> {installDateUnix}");
                }
                return true;
            }
            catch (Exception ex)
            {
                log.Log($"[System] InstallDate failed: {ex.Message}");
                return false;
            }
        }

        private static bool WriteInstallTimeWithBackup(
            RegistryKey hklm,
            BackupStore backupStore,
            uint installDateUnix,
            long installTimeFileTime,
            PipelineLogger log)
        {
            try
            {
                backupStore.AddRegistryIfMissing(CaptureRegistryValue(hklm, CurrentVersionPath, "InstallTime"));
                using var key = hklm.OpenSubKey(CurrentVersionPath, writable: true);
                if (key == null) return false;

                RegistryValueKind kind = key.GetValue("InstallTime") != null
                    ? key.GetValueKind("InstallTime")
                    : RegistryValueKind.QWord;

                if (kind == RegistryValueKind.DWord)
                {
                    key.SetValue("InstallTime", unchecked((int)installDateUnix), RegistryValueKind.DWord);
                    log.Log($"[System] InstallTime (DWord) -> {installDateUnix}");
                }
                else if (kind == RegistryValueKind.String || kind == RegistryValueKind.ExpandString)
                {
                    string s = installTimeFileTime.ToString(CultureInfo.InvariantCulture);
                    key.SetValue("InstallTime", s, RegistryValueKind.String);
                    log.Log($"[System] InstallTime (String) -> {s}");
                }
                else
                {
                    key.SetValue("InstallTime", installTimeFileTime, RegistryValueKind.QWord);
                    log.Log($"[System] InstallTime (QWord) -> {installTimeFileTime}");
                }
                return true;
            }
            catch (Exception ex)
            {
                log.Log($"[System] InstallTime failed: {ex.Message}");
                return false;
            }
        }

        private static bool WriteComputerHardwareIdWithBackup(
            RegistryKey hklm,
            BackupStore backupStore,
            string computerHardwareId,
            PipelineLogger log)
        {
            const string path = SmbiosTempEngine.SystemInfoPath;
            try
            {
                backupStore.AddRegistryIfMissing(CaptureRegistryValue(hklm, path, "ComputerHardwareId"));
                using var key = hklm.OpenSubKey(path, writable: true) ?? hklm.CreateSubKey(path, writable: true);
                if (key == null) return false;

                RegistryValueKind kind = key.GetValue("ComputerHardwareId") != null
                    ? key.GetValueKind("ComputerHardwareId")
                    : RegistryValueKind.String;

                if (kind == RegistryValueKind.MultiString)
                {
                    key.SetValue("ComputerHardwareId", new[] { computerHardwareId }, RegistryValueKind.MultiString);
                }
                else
                {
                    key.SetValue("ComputerHardwareId", computerHardwareId, RegistryValueKind.String);
                }

                log.Log($"[System] ComputerHardwareId -> {computerHardwareId}");
                return true;
            }
            catch (Exception ex)
            {
                log.Log($"[System] ComputerHardwareId failed: {ex.Message}");
                return false;
            }
        }

        #endregion

        #region Apply Stage 5: Volumes

        private static (StageState State, string BadgeText, string DetailMessage) ApplyVolumesStage(
            string outDir,
            BackupStore backupStore,
            PipelineLogger log,
            CancellationToken ct)
        {
            log.Log("--- Stage 5/6 [Volumes] ---");

            string volumeIdPath = ResolveToolPath(outDir, "VolumeId64.exe");
            if (string.IsNullOrEmpty(volumeIdPath))
            {
                log.Log("[Volumes] Out\\tools\\VolumeId64.exe not found.");
                return (StageState.Failed, "FAILED", "Out\\tools\\VolumeId64.exe not found.");
            }

            EnsureSysinternalsVolumeIdEulaAccepted(log);

            List<VolumeTargetInfo> volumes = VolumeSerialEngine.EnumerateFixedVolumes();
            if (volumes.Count == 0)
            {
                return (StageState.Failed, "FAILED", "No fixed volumes enumerated.");
            }

            int updated = 0;
            int failed = 0;
            bool systemDriveRebootPending = false;

            foreach (VolumeTargetInfo vol in volumes)
            {
                ct.ThrowIfCancellationRequested();

                backupStore.AddVolumeIfMissing(new VolumeBackup
                {
                    VolumeRoot = vol.VolumeRoot,
                    FileSystem = vol.FileSystem,
                    OriginalSerial = vol.Serial32,
                    OriginalSerial64 = vol.Serial64,
                    OriginalSerialExisted = true
                });

                uint targetSerial = GenerateNonZeroSerial32(vol.Serial32);
                string formattedTarget = VolumeSerialEngine.FormatSerial32(targetSerial);

                var (exitCode, stdout, stderr) = RunToolProcess(
                    volumeIdPath,
                    $"-accepteula {vol.VolumeRoot} {formattedTarget}",
                    Path.GetDirectoryName(volumeIdPath),
                    ProcessTimeoutMs,
                    ct);

                string combined = TruncateSingleLine($"{stdout} {stderr}", 200);
                if (exitCode == 0)
                {
                    updated++;
                    uint liveAfter = ReadLiveVolumeSerial32(vol.RootPath);
                    bool rebootNeeded = vol.IsSystemDrive && liveAfter != targetSerial;
                    if (rebootNeeded) systemDriveRebootPending = true;

                    log.Log($"[Volumes] {vol.VolumeRoot} target={formattedTarget}, liveAfter={VolumeSerialEngine.FormatSerial32(liveAfter)} ({combined})");
                }
                else
                {
                    failed++;
                    log.Log($"[Volumes] {vol.VolumeRoot} failed (exit={exitCode}): {combined}");
                }
            }

            backupStore.Save();

            if (updated == 0 && failed > 0)
            {
                return (StageState.Failed, "FAILED", $"VolumeId64 failed on all {failed} drive(s).");
            }

            if (systemDriveRebootPending)
            {
                return (StageState.PendingReboot, "REBOOT FOR C:", $"Updated {updated} fixed drive(s); C: serial queued for next reboot.");
            }

            return (StageState.Updated, "UPDATED", $"Updated {updated} fixed volume serial(s) (failed={failed}).");
        }

        private static void EnsureSysinternalsVolumeIdEulaAccepted(PipelineLogger log)
        {
            try
            {
                using var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
                using var key = hkcu.CreateSubKey(SysinternalsVolumeIdKey, writable: true);
                key?.SetValue("EulaAccepted", 1, RegistryValueKind.DWord);
            }
            catch (Exception ex)
            {
                log.Log($"[Volumes] Warning pre-accepting EULA in HKCU: {ex.Message}");
            }
        }

        #endregion

        #region Apply Stage 6: Monitor

        private static (StageState State, string BadgeText, string DetailMessage) ApplyMonitorStage(
            BackupStore backupStore,
            PipelineLogger log)
        {
            log.Log("--- Stage 6/6 [Monitor] ---");
            int updated = 0;
            int failed = 0;
            int index = 0;

            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var dispRoot = hklm.OpenSubKey(RealUserModeEngine.DisplayEnumBasePath, writable: false);
            if (dispRoot == null)
            {
                log.Log("[Monitor] DISPLAY registry key not found.");
                return (StageState.Failed, "FAILED", "DISPLAY registry key not found.");
            }

            foreach (string hwId in dispRoot.GetSubKeyNames().OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
            {
                using var hwKey = dispRoot.OpenSubKey(hwId, writable: false);
                if (hwKey == null) continue;

                foreach (string inst in hwKey.GetSubKeyNames().OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                {
                    string enumPath = $@"{RealUserModeEngine.DisplayEnumBasePath}\{hwId}\{inst}";
                    string dpPath = $@"{enumPath}\Device Parameters";
                    try
                    {
                        using var dpKey = hklm.OpenSubKey(dpPath, writable: true);
                        if (dpKey == null) continue;

                        byte[] rawEdid = dpKey.GetValue("EDID") as byte[];
                        byte[] origOverride0 = null;
                        bool overrideSubkeyExisted;
                        Dictionary<string, byte[]> origOverrideBlocks = null;
                        List<RegValueBackup> origOverrideExtras = null;

                        using (var ovKey = dpKey.OpenSubKey("EDID_OVERRIDE", writable: false))
                        {
                            overrideSubkeyExisted = ovKey != null;
                            if (ovKey != null)
                            {
                                origOverride0 = ovKey.GetValue("0") as byte[];
                                foreach (string valName in ovKey.GetValueNames())
                                {
                                    if (string.Equals(valName, "0", StringComparison.Ordinal)) continue;
                                    if (ovKey.GetValue(valName) is byte[] blk)
                                    {
                                        origOverrideBlocks ??= new Dictionary<string, byte[]>(StringComparer.Ordinal);
                                        origOverrideBlocks[valName] = blk;
                                    }
                                    else
                                    {
                                        origOverrideExtras ??= new List<RegValueBackup>();
                                        origOverrideExtras.Add(CaptureRegistryValue(hklm, $@"{dpPath}\EDID_OVERRIDE", valName));
                                    }
                                }
                            }
                        }

                        byte[] sourceBlob = (rawEdid != null && rawEdid.Length >= 128)
                            ? rawEdid
                            : (origOverride0 != null && origOverride0.Length >= 128 ? origOverride0 : null);

                        if (sourceBlob == null) continue;

                        index++;
                        backupStore.AddEdidIfMissing(new EdidBackup
                        {
                            MonitorIndex = index,
                            EnumPath = enumPath,
                            InstanceId = $@"DISPLAY\{hwId}\{inst}",
                            DeviceParametersKey = dpPath,
                            OriginalEdid = rawEdid,
                            OriginalEdidOverride = origOverride0,
                            EdidExisted = rawEdid != null,
                            EdidOverrideExisted = origOverride0 != null,
                            EdidOverrideSubkeyExisted = overrideSubkeyExisted,
                            OriginalEdidOverrideBlocks = origOverrideBlocks,
                            OriginalEdidOverrideExtraValues = origOverrideExtras
                        });

                        uint oldIdSerial = BitConverter.ToUInt32(sourceBlob, 12);
                        uint newIdSerial = GenerateNonZeroSerial32(oldIdSerial);
                        string newAsciiSerial = "MON" + GenerateRandomAlnum(8);

                        byte[] patchedEdid = PatchEdidBuffer(sourceBlob, newIdSerial, newAsciiSerial);
                        var overrideBlock0 = new byte[128];
                        Array.Copy(patchedEdid, 0, overrideBlock0, 0, 128);

                        if (rawEdid != null && rawEdid.Length >= 128)
                        {
                            dpKey.SetValue("EDID", patchedEdid, RegistryValueKind.Binary);
                        }

                        using (var ovWrite = dpKey.CreateSubKey("EDID_OVERRIDE", writable: true))
                        {
                            ovWrite?.SetValue("0", overrideBlock0, RegistryValueKind.Binary);
                        }

                        updated++;
                        log.Log($"[Monitor] {hwId}\\{inst}: ID=0x{newIdSerial:X8}, CS=0x{overrideBlock0[127]:X2} (EDID & EDID_OVERRIDE\\0 updated; no PnP restart).");
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        log.Log($"[Monitor] {hwId}\\{inst} failed: {ex.Message}");
                    }
                }
            }

            backupStore.Save();

            if (updated > 0)
            {
                return (StageState.Updated, "UPDATED", $"Patched EDID & EDID_OVERRIDE\\0 for {updated} display instance(s) (failed={failed}).");
            }

            return (StageState.Failed, "FAILED", failed > 0 ? $"Failed patching {failed} display instance(s)." : "No EDID display instances found.");
        }

        private static byte[] PatchEdidBuffer(byte[] sourceEdid, uint newIdSerial, string newAsciiSerial)
        {
            var buf = new byte[sourceEdid.Length];
            Array.Copy(sourceEdid, buf, sourceEdid.Length);

            // Patch Block 0 ID serial (bytes 12..15, little-endian uint32).
            byte[] idBytes = BitConverter.GetBytes(newIdSerial);
            Array.Copy(idBytes, 0, buf, 12, 4);

            // Patch any Block 0 ASCII Serial Number descriptor (tag 0xFF) if present.
            int[] descriptorOffsets = { 54, 72, 90, 108 };
            foreach (int off in descriptorOffsets)
            {
                if (off + 18 > 128) continue;
                if (buf[off] == 0x00 && buf[off + 1] == 0x00 && buf[off + 2] == 0x00 &&
                    buf[off + 3] == 0xFF && buf[off + 4] == 0x00)
                {
                    WriteEdidDescriptorText(buf, off + 5, 13, newAsciiSerial);
                }
            }

            // Recompute Block 0 checksum at byte 127 so sum(bytes[0..127]) & 0xFF == 0.
            int sum = 0;
            for (int i = 0; i < 127; i++)
            {
                sum += buf[i];
            }
            buf[127] = (byte)((256 - (sum & 0xFF)) & 0xFF);

            return buf;
        }

        private static void WriteEdidDescriptorText(byte[] buf, int start, int length, string text)
        {
            string clean = string.IsNullOrEmpty(text) ? string.Empty : text.Trim();
            int copyLen = Math.Min(clean.Length, length);
            for (int i = 0; i < copyLen; i++)
            {
                buf[start + i] = (byte)clean[i];
            }

            if (copyLen < length)
            {
                buf[start + copyLen] = 0x0A;
                for (int i = copyLen + 1; i < length; i++)
                {
                    buf[start + i] = 0x20;
                }
            }
        }

        #endregion

        #region Revert Stages (Reverse Order: Monitor -> Volumes -> System -> Network -> SMBIOS -> Disks)

        private static (StageState State, string BadgeText, string DetailMessage) RevertMonitorStage(
            bool hasBaseline,
            StoredState baseline,
            PipelineLogger log)
        {
            log.Log("--- Revert 1/6 [Monitor] ---");
            if (!hasBaseline)
            {
                return (StageState.Failed, "NO BACKUP", "Original backup missing; cannot revert Monitor EDIDs.");
            }

            if (baseline.MonitorEdids == null || baseline.MonitorEdids.Count == 0)
            {
                return (StageState.Updated, "REVERTED", "No Monitor EDID entries recorded in backup.");
            }

            int restored = 0;
            int failed = 0;
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

            foreach (EdidBackup edid in baseline.MonitorEdids)
            {
                try
                {
                    using var dpKey = hklm.OpenSubKey(edid.DeviceParametersKey, writable: true);
                    if (dpKey == null)
                    {
                        log.Log($"[Monitor-Revert] Key missing: {edid.DeviceParametersKey}");
                        continue;
                    }

                    if (edid.EdidExisted && edid.OriginalEdid != null)
                    {
                        dpKey.SetValue("EDID", edid.OriginalEdid, RegistryValueKind.Binary);
                    }
                    else if (!edid.EdidExisted)
                    {
                        dpKey.DeleteValue("EDID", throwOnMissingValue: false);
                    }

                    if (edid.EdidOverrideSubkeyExisted)
                    {
                        using var ovKey = dpKey.CreateSubKey("EDID_OVERRIDE", writable: true);
                        if (ovKey != null)
                        {
                            if (edid.EdidOverrideExisted && edid.OriginalEdidOverride != null)
                            {
                                ovKey.SetValue("0", edid.OriginalEdidOverride, RegistryValueKind.Binary);
                            }
                            else
                            {
                                ovKey.DeleteValue("0", throwOnMissingValue: false);
                            }

                            if (edid.OriginalEdidOverrideBlocks != null)
                            {
                                foreach (var kvp in edid.OriginalEdidOverrideBlocks)
                                {
                                    ovKey.SetValue(kvp.Key, kvp.Value, RegistryValueKind.Binary);
                                }
                            }

                            if (edid.OriginalEdidOverrideExtraValues != null)
                            {
                                foreach (RegValueBackup extra in edid.OriginalEdidOverrideExtraValues)
                                {
                                    RestoreRegistryValue(hklm, extra, log);
                                }
                            }
                        }
                    }
                    else
                    {
                        dpKey.DeleteSubKeyTree("EDID_OVERRIDE", throwOnMissingSubKey: false);
                    }

                    restored++;
                    log.Log($"[Monitor-Revert] Restored {edid.InstanceId}");
                }
                catch (Exception ex)
                {
                    failed++;
                    log.Log($"[Monitor-Revert] Failed {edid.InstanceId}: {ex.Message}");
                }
            }

            return failed == 0
                ? (StageState.Updated, "REVERTED", $"Restored {restored} monitor EDID entries (no PnP restart).")
                : (StageState.Failed, "FAILED", $"Restored {restored}, failed {failed} monitor EDID entries.");
        }

        private static (StageState State, string BadgeText, string DetailMessage) RevertVolumesStage(
            string outDir,
            bool hasBaseline,
            StoredState baseline,
            PipelineLogger log,
            CancellationToken ct)
        {
            log.Log("--- Revert 2/6 [Volumes] ---");
            if (!hasBaseline)
            {
                return (StageState.Failed, "NO BACKUP", "Original backup missing; cannot revert Volume serials.");
            }

            if (baseline.VolumeSerials == null || baseline.VolumeSerials.Count == 0)
            {
                return (StageState.Updated, "REVERTED", "No Volume serial entries recorded in backup.");
            }

            string volumeIdPath = ResolveToolPath(outDir, "VolumeId64.exe");
            if (string.IsNullOrEmpty(volumeIdPath))
            {
                return (StageState.Failed, "FAILED", "Out\\tools\\VolumeId64.exe not found.");
            }

            EnsureSysinternalsVolumeIdEulaAccepted(log);
            string systemDrive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").TrimEnd('\\');

            int restored = 0;
            int failed = 0;
            bool systemDriveRebootPending = false;

            foreach (VolumeBackup vol in baseline.VolumeSerials)
            {
                ct.ThrowIfCancellationRequested();
                if (!vol.OriginalSerialExisted || vol.OriginalSerial == 0) continue;

                string rootWithSlash = vol.VolumeRoot.TrimEnd('\\') + "\\";
                string origFormatted = VolumeSerialEngine.FormatSerial32(vol.OriginalSerial);
                uint currentSerial = ReadLiveVolumeSerial32(rootWithSlash);

                if (currentSerial == vol.OriginalSerial)
                {
                    restored++;
                    log.Log($"[Volumes-Revert] {vol.VolumeRoot} already at original {origFormatted}.");
                    continue;
                }

                var (exitCode, stdout, stderr) = RunToolProcess(
                    volumeIdPath,
                    $"-accepteula {vol.VolumeRoot} {origFormatted}",
                    Path.GetDirectoryName(volumeIdPath),
                    ProcessTimeoutMs,
                    ct);

                string combined = TruncateSingleLine($"{stdout} {stderr}", 200);
                if (exitCode == 0)
                {
                    restored++;
                    uint liveAfter = ReadLiveVolumeSerial32(rootWithSlash);
                    bool isSys = string.Equals(vol.VolumeRoot.TrimEnd('\\'), systemDrive, StringComparison.OrdinalIgnoreCase);
                    if (isSys && liveAfter != vol.OriginalSerial)
                    {
                        systemDriveRebootPending = true;
                    }
                    log.Log($"[Volumes-Revert] {vol.VolumeRoot} -> {origFormatted} (liveAfter={VolumeSerialEngine.FormatSerial32(liveAfter)}; {combined})");
                }
                else
                {
                    failed++;
                    log.Log($"[Volumes-Revert] {vol.VolumeRoot} failed (exit={exitCode}): {combined}");
                }
            }

            if (failed > 0 && restored == 0)
            {
                return (StageState.Failed, "FAILED", $"VolumeId64 revert failed on {failed} drive(s).");
            }

            if (systemDriveRebootPending)
            {
                return (StageState.PendingReboot, "REBOOT FOR C:", $"Restored {restored} drive(s); C: serial queued for next reboot.");
            }

            return failed == 0
                ? (StageState.Updated, "REVERTED", $"Restored {restored} fixed volume serial(s).")
                : (StageState.Failed, "FAILED", $"Restored {restored}, failed {failed} fixed volume serial(s).");
        }

        private static (StageState State, string BadgeText, string DetailMessage) RevertSystemStage(
            bool hasBaseline,
            StoredState baseline,
            PipelineLogger log)
        {
            log.Log("--- Revert 3/6 [System] ---");
            if (!hasBaseline)
            {
                return (StageState.Failed, "NO BACKUP", "Original backup missing; cannot revert System identifiers.");
            }

            int restored = 0;
            int failed = 0;
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

            foreach (RegValueBackup entry in baseline.Registry ?? Enumerable.Empty<RegValueBackup>())
            {
                if (IsScsiPath(entry.KeyPath) || IsTcpip6DuidEntry(entry))
                {
                    continue;
                }

                if (RestoreRegistryValue(hklm, entry, log))
                {
                    restored++;
                }
                else
                {
                    failed++;
                }
            }

            return failed == 0
                ? (StageState.Updated, "REVERTED", $"Restored {restored} System registry value(s).")
                : (StageState.Failed, "FAILED", $"Restored {restored}, failed {failed} System registry value(s).");
        }

        private static (StageState State, string BadgeText, string DetailMessage) RevertNetworkStage(
            bool hasBaseline,
            StoredState baseline,
            PipelineLogger log,
            CancellationToken ct)
        {
            log.Log("--- Revert 4/6 [Network] ---");
            if (!hasBaseline)
            {
                return (StageState.Failed, "NO BACKUP", "Original backup missing; cannot revert Network identifiers.");
            }

            int restored = 0;
            int failed = 0;
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

            // Restore Tcpip6 Dhcpv6DUID if present in baseline.
            foreach (RegValueBackup entry in (baseline.Registry ?? Enumerable.Empty<RegValueBackup>()).Where(IsTcpip6DuidEntry))
            {
                if (RestoreRegistryValue(hklm, entry, log)) restored++;
                else failed++;
            }

            // Restore MAC addresses on safe numeric NetClass slots.
            foreach (MacBackup mac in baseline.MacAddresses ?? Enumerable.Empty<MacBackup>())
            {
                ct.ThrowIfCancellationRequested();
                if (IsProtectedNetAdapterDescription(mac.DriverDesc))
                {
                    log.Log($"[Network-Revert] Protected slot [{mac.Instance}] '{mac.DriverDesc}' skipped.");
                    continue;
                }

                if (RestoreMacSlot(hklm, mac.Instance, mac.NetworkAddressExisted, mac.OriginalNetworkAddressString, log))
                {
                    restored++;
                }
                else
                {
                    failed++;
                }
            }

            // Restore vEthernet slots & re-enable if originally enabled (no vmsmp\SwitchList edits).
            foreach (HyperVAdapterBackup hv in baseline.HyperVAdapters ?? Enumerable.Empty<HyperVAdapterBackup>())
            {
                ct.ThrowIfCancellationRequested();
                string subKey = !string.IsNullOrWhiteSpace(hv.NetClassSubkey)
                    ? hv.NetClassSubkey
                    : RealUserModeEngine.FindNetClassSubkeyForAdapter(hv.InterfaceGuid, hv.PnPDeviceId);

                if (!string.IsNullOrWhiteSpace(subKey))
                {
                    if (RestoreMacSlot(hklm, subKey, hv.NetClassNetworkAddressExisted, hv.OriginalNetClassNetworkAddress, log))
                    {
                        restored++;
                    }
                    else
                    {
                        failed++;
                    }
                }

                if (hv.OriginalEnabled && !string.IsNullOrWhiteSpace(hv.AdapterName))
                {
                    string escaped = EscapePsSingleQuoted(hv.AdapterName);
                    var (rc, _, err) = RunPowerShellBounded(
                        $"Enable-NetAdapter -Name '{escaped}' -Confirm:$false -ErrorAction SilentlyContinue",
                        ct);
                    log.Log(rc == 0
                        ? $"[Network-Revert] Re-enabled {hv.AdapterName}."
                        : $"[Network-Revert] Enable-NetAdapter '{hv.AdapterName}' exit={rc}: {TruncateSingleLine(err, 140)}");
                }
            }

            // Recycle active physical adapters so restored MACs apply live.
            var physicalAdapters = QueryNetAdapters(
                "Get-NetAdapter | Where-Object { $_.HardwareInterface -eq $true -and $_.Status -ne 'Disabled' -and $_.Name -notlike 'vEthernet*' -and $_.InterfaceDescription -notlike '*Kernel Debug*' -and $_.InterfaceDescription -notlike '*Virtual Switch Extension*' } | ForEach-Object { \"$($_.Name)|$($_.InterfaceGuid)|$($_.Status)|$($_.MacAddress)|$($_.InterfaceDescription)\" }",
                log,
                ct);

            int recycled = 0;
            foreach (var nic in physicalAdapters)
            {
                ct.ThrowIfCancellationRequested();
                string escaped = EscapePsSingleQuoted(nic.Name);
                var (rc, _, _) = RunPowerShellBounded(
                    $"Restart-NetAdapter -Name '{escaped}' -Confirm:$false -ErrorAction SilentlyContinue",
                    ct);
                if (rc == 0) recycled++;
            }

            return failed == 0
                ? (StageState.Updated, "REVERTED", $"Restored {restored} Network entries; recycled {recycled} physical NIC(s).")
                : (StageState.Failed, "FAILED", $"Restored {restored}, failed {failed} Network entries.");
        }

        private static (StageState State, string BadgeText, string DetailMessage) RevertSmbiosStage(
            string outDir,
            bool hasBaseline,
            StoredState baseline,
            PipelineLogger log,
            CancellationToken ct)
        {
            log.Log("--- Revert 5/6 [SMBIOS] ---");

            // Always clean up scheduled auto-revert tasks.
            DeleteScheduledTask(Stage1ArmRevertTaskName, log, ct);
            DeleteScheduledTask(AutoRevertOnBootTaskName, log, ct);

            if (!hasBaseline)
            {
                return (StageState.Failed, "NO BACKUP", "Original backup missing; cleared scheduled revert tasks only.");
            }

            int restored = 0;
            int failed = 0;
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

            foreach (RegValueBackup entry in baseline.SmbiosRegistry ?? Enumerable.Empty<RegValueBackup>())
            {
                if (RestoreRegistryValue(hklm, entry, log)) restored++;
                else failed++;
            }

            foreach (CpuBackup cpu in baseline.CpuNames ?? Enumerable.Empty<CpuBackup>())
            {
                string corePath = $@"{CentralProcessorPath}\{cpu.CoreKey}";
                try
                {
                    using var ck = hklm.OpenSubKey(corePath, writable: true);
                    if (ck == null) continue;

                    if (cpu.ProcessorNameExisted && cpu.OriginalProcessorNameString != null)
                        ck.SetValue("ProcessorNameString", cpu.OriginalProcessorNameString, RegistryValueKind.String);
                    else if (!cpu.ProcessorNameExisted)
                        ck.DeleteValue("ProcessorNameString", throwOnMissingValue: false);

                    if (cpu.IdentifierExisted && cpu.OriginalIdentifier != null)
                        ck.SetValue("Identifier", cpu.OriginalIdentifier, RegistryValueKind.String);
                    else if (!cpu.IdentifierExisted)
                        ck.DeleteValue("Identifier", throwOnMissingValue: false);

                    restored++;
                }
                catch (Exception ex)
                {
                    failed++;
                    log.Log($"[SMBIOS-Revert] CPU core {cpu.CoreKey} failed: {ex.Message}");
                }
            }

            bool dmiRebootPending = false;
            string amidewinPath = ResolveToolPath(outDir, "AMIDEWINx64.exe");
            if (!string.IsNullOrEmpty(amidewinPath) && baseline.FirmwareDmi != null && baseline.FirmwareDmi.Count > 0)
            {
                bool liveDiffers = DoesLiveRsmbDifferFromBaseline(baseline.FirmwareDmi);
                var (dmiApplied, _, dmiFailed) = RestoreFirmwareDmiValues(amidewinPath, baseline.FirmwareDmi, log, ct);
                restored += dmiApplied;
                failed += dmiFailed;
                if (dmiApplied > 0 && liveDiffers)
                {
                    dmiRebootPending = true;
                }
            }

            if (failed > 0 && restored == 0)
            {
                return (StageState.Failed, "FAILED", "SMBIOS revert failed.");
            }

            if (dmiRebootPending)
            {
                return (StageState.PendingReboot, "REBOOT 1x", $"Restored {restored} SMBIOS/CPU/DMI entries; 1 reboot loads factory NVRAM SMBIOS.");
            }

            return failed == 0
                ? (StageState.Updated, "REVERTED", $"Restored {restored} SMBIOS/CPU entries and cleared scheduled tasks.")
                : (StageState.Failed, "FAILED", $"Restored {restored}, failed {failed} SMBIOS/CPU entries.");
        }

        private static (StageState State, string BadgeText, string DetailMessage) RevertDisksStage(
            string outDir,
            bool hasBaseline,
            StoredState baseline,
            PipelineLogger log,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            log.Log("--- Revert 6/6 [Disks] ---");

            int restored = 0;
            int failed = 0;

            if (hasBaseline)
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                foreach (RegValueBackup entry in (baseline.Registry ?? Enumerable.Empty<RegValueBackup>()).Where(e => IsScsiPath(e.KeyPath)))
                {
                    if (RestoreRegistryValue(hklm, entry, log)) restored++;
                    else failed++;
                }
            }

            string driversDir = Path.Combine(outDir, "drivers");
            using var orch = new DriverOrchestrator(driversDir, logCallback: msg => log.Log(msg));
            OrchestratedRunResult clearRun = orch.ClearConfig();
            if (clearRun.LastWin32Error == 0)
            {
                log.Log($"[Disks-Revert] Kernel driver config cleared (rev={clearRun.KernelStatus.ConfigRevision}, DiskHookActive={clearRun.KernelStatus.DiskHookActive}).");
                RefreshStorageCache(log, ct);

                var (wExit, wOut, wErr) = RefreshWinmgmtPreservingVmms(log, ct);
                log.Log($"[Disks-Revert] winmgmt refresh exit={wExit}: {TruncateSingleLine(wOut + " " + wErr, 160)}");

                string rsmbHex = ReadLiveRsmbProcessorIdHex();
                string wmiId = ReadWmiProcessorId();
                log.Log($"[Disks-Revert] RSMB Type4 ProcessorId hex={rsmbHex}");
                log.Log($"[Disks-Revert] Win32_Processor.ProcessorId={(string.IsNullOrEmpty(wmiId) ? "<n/a>" : wmiId)}");
            }
            else
            {
                log.Log($"[Disks-Revert] Kernel control device unavailable (win32={clearRun.LastWin32Error}); volatile SCSI entries restored ({restored}).");
            }

            if (!hasBaseline && clearRun.LastWin32Error != 0)
            {
                return (StageState.Failed, "NO BACKUP", "No baseline backup and kernel control device unavailable.");
            }

            return failed == 0
                ? (StageState.Updated, "REVERTED", $"Restored {restored} SCSI entry/entries; kernel config cleared if loaded.")
                : (StageState.Failed, "FAILED", $"Restored {restored}, failed {failed} SCSI entries.");
        }

        #endregion

        #region Baseline Capture & Persona Generation

        private static StoredState CaptureFullBaselineState(
            string outDir,
            PipelineLogger log,
            CancellationToken ct)
        {
            var state = new StoredState
            {
                SchemaVersion = StoredState.CurrentSchemaVersion,
                IsBaselineCaptured = true,
                CapturedAtUtc = DateTime.UtcNow,
                CapturedAtUtcTicks = DateTime.UtcNow.Ticks,
                MachineNameAtCapture = Environment.MachineName
            };

            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

            // System + Tcpip6 values
            var regTargets = new (string Path, string Name)[]
            {
                (CryptographyPath, "MachineGuid"),
                (SqmClientPath, "MachineId"),
                (HwProfilePath, "HwProfileGuid"),
                (ActiveComputerNamePath, "ComputerName"),
                (ComputerNamePath, "ComputerName"),
                (TcpipParametersPath, "Hostname"),
                (TcpipParametersPath, "NV Hostname"),
                (CurrentVersionPath, "ProductId"),
                (CurrentVersionPath, "InstallDate"),
                (CurrentVersionPath, "InstallTime"),
                (WindowsUpdatePath, "SusClientId"),
                (SmbiosTempEngine.SystemInfoPath, "ComputerHardwareId"),
                (Tcpip6ParametersPath, "Dhcpv6DUID")
            };

            foreach (var (path, name) in regTargets)
            {
                state.Registry.Add(CaptureRegistryValue(hklm, path, name));
            }

            // Volatile SCSI SerialNumber entries
            using (var scsiRoot = hklm.OpenSubKey(ScsiDeviceMapPath, writable: false))
            {
                if (scsiRoot != null)
                {
                    foreach (string lunPath in EnumerateScsiLunPaths(scsiRoot))
                    {
                        using var lunKey = hklm.OpenSubKey(lunPath, writable: false);
                        if (lunKey?.GetValue("SerialNumber") != null)
                        {
                            state.Registry.Add(CaptureRegistryValue(hklm, lunPath, "SerialNumber"));
                        }
                    }
                }
            }

            // SMBIOS Registry
            foreach (string field in SmbiosTempEngine.HardwareBiosFields)
            {
                state.SmbiosRegistry.Add(CaptureRegistryValue(hklm, SmbiosTempEngine.HardwareBiosPath, field));
            }
            foreach (string field in SmbiosTempEngine.SystemInfoFields)
            {
                state.SmbiosRegistry.Add(CaptureRegistryValue(hklm, SmbiosTempEngine.SystemInfoPath, field));
            }

            // CPU Names
            using (var cpuRoot = hklm.OpenSubKey(CentralProcessorPath, writable: false))
            {
                if (cpuRoot != null)
                {
                    foreach (string coreKey in cpuRoot.GetSubKeyNames()
                        .OrderBy(s => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : int.MaxValue))
                    {
                        using var ck = cpuRoot.OpenSubKey(coreKey, writable: false);
                        if (ck == null) continue;
                        object pn = ck.GetValue("ProcessorNameString");
                        object id = ck.GetValue("Identifier");
                        state.CpuNames.Add(new CpuBackup
                        {
                            CoreKey = coreKey,
                            ProcessorNameExisted = pn != null,
                            OriginalProcessorNameString = pn?.ToString(),
                            IdentifierExisted = id != null,
                            OriginalIdentifier = id?.ToString()
                        });
                    }
                }
            }

            // Network NetClass slots (skipping protected adapters)
            using (var netRoot = hklm.OpenSubKey(RealUserModeEngine.NetClassBasePath, writable: false))
            {
                if (netRoot != null)
                {
                    foreach (string slot in netRoot.GetSubKeyNames()
                        .Where(IsAsciiDigits)
                        .OrderBy(ParseSortableNumber))
                    {
                        using var sk = netRoot.OpenSubKey(slot, writable: false);
                        if (sk == null) continue;
                        string desc = sk.GetValue("DriverDesc")?.ToString()?.Trim() ?? string.Empty;
                        string cfgId = sk.GetValue("NetCfgInstanceId")?.ToString()?.Trim() ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(desc) && string.IsNullOrWhiteSpace(cfgId)) continue;
                        if (IsProtectedNetAdapterDescription(desc)) continue;

                        object netAddr = sk.GetValue("NetworkAddress");
                        state.MacAddresses.Add(new MacBackup
                        {
                            ClassGuid = RealUserModeEngine.NetClassGuid,
                            Instance = slot,
                            DriverDesc = desc,
                            NetCfgInstanceId = cfgId,
                            OriginalNetworkAddressString = netAddr?.ToString(),
                            OriginalNetworkAddress = netAddr != null ? Encoding.Unicode.GetBytes(netAddr.ToString() ?? string.Empty) : null,
                            NetworkAddressExisted = netAddr != null
                        });
                    }
                }
            }

            // vEthernet adapters
            var vEthernet = QueryNetAdapters(
                "Get-NetAdapter | Where-Object { ($_.Name -like 'vEthernet*') -or ($_.InterfaceDescription -like '*Hyper-V Virtual Ethernet*') } | ForEach-Object { \"$($_.Name)|$($_.InterfaceGuid)|$($_.Status)|$($_.MacAddress)|$($_.InterfaceDescription)\" }",
                log,
                ct);

            foreach (var vNic in vEthernet)
            {
                string subKey = RealUserModeEngine.FindNetClassSubkeyForAdapter(vNic.InterfaceGuid, null);
                string origRegMac = null;
                bool origExisted = false;
                if (!string.IsNullOrWhiteSpace(subKey))
                {
                    using var sk = hklm.OpenSubKey($@"{RealUserModeEngine.NetClassBasePath}\{subKey}", writable: false);
                    object val = sk?.GetValue("NetworkAddress");
                    origExisted = val != null;
                    origRegMac = val?.ToString();
                }

                state.HyperVAdapters.Add(new HyperVAdapterBackup
                {
                    AdapterName = vNic.Name,
InterfaceDescription = vNic.InterfaceDescription,
                    InterfaceGuid = vNic.InterfaceGuid,
                    OriginalEnabled = !string.Equals(vNic.Status, "Disabled", StringComparison.OrdinalIgnoreCase),
                    OriginalLiveMac = RealUserModeEngine.NormalizeMacHex(vNic.MacAddress),
                    NetClassSubkey = subKey,
                    NetClassNetworkAddressExisted = origExisted,
                    OriginalNetClassNetworkAddress = origRegMac
                });
            }

            // Volumes
            foreach (VolumeTargetInfo vol in VolumeSerialEngine.EnumerateFixedVolumes())
            {
                state.VolumeSerials.Add(new VolumeBackup
                {
                    VolumeRoot = vol.VolumeRoot,
                    FileSystem = vol.FileSystem,
                    OriginalSerial = vol.Serial32,
                    OriginalSerial64 = vol.Serial64,
                    OriginalSerialExisted = true
                });
            }

            // Monitor EDIDs
            using (var dispRoot = hklm.OpenSubKey(RealUserModeEngine.DisplayEnumBasePath, writable: false))
            {
                if (dispRoot != null)
                {
                    int monIdx = 0;
                    foreach (string hwId in dispRoot.GetSubKeyNames().OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                    {
                        using var hwKey = dispRoot.OpenSubKey(hwId, writable: false);
                        if (hwKey == null) continue;
                        foreach (string inst in hwKey.GetSubKeyNames().OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                        {
                            string enumPath = $@"{RealUserModeEngine.DisplayEnumBasePath}\{hwId}\{inst}";
                            string dpPath = $@"{enumPath}\Device Parameters";
                            using var dpKey = hklm.OpenSubKey(dpPath, writable: false);
                            if (dpKey == null) continue;

                            byte[] edid = dpKey.GetValue("EDID") as byte[];
                            byte[] ov0 = null;
                            bool ovSubExisted;
                            using (var ovKey = dpKey.OpenSubKey("EDID_OVERRIDE", writable: false))
                            {
                                ovSubExisted = ovKey != null;
                                ov0 = ovKey?.GetValue("0") as byte[];
                            }

                            if (edid == null && ov0 == null) continue;
                            monIdx++;
                            state.MonitorEdids.Add(new EdidBackup
                            {
                                MonitorIndex = monIdx,
                                EnumPath = enumPath,
                                InstanceId = $@"DISPLAY\{hwId}\{inst}",
                                DeviceParametersKey = dpPath,
                                OriginalEdid = edid,
                                OriginalEdidOverride = ov0,
                                EdidExisted = edid != null,
                                EdidOverrideExisted = ov0 != null,
                                EdidOverrideSubkeyExisted = ovSubExisted
                            });
                        }
                    }
                }
            }

            // Firmware DMI (AMIDEWINx64 or RSMB fallback)
            string amidewinPath = ResolveToolPath(outDir, "AMIDEWINx64.exe");
            var rsmbFallback = ReadLiveRsmbFields();
            foreach (AmideFieldSpec spec in AmideFields)
            {
                ct.ThrowIfCancellationRequested();
                string val = !string.IsNullOrEmpty(amidewinPath) ? ReadAmidewinField(amidewinPath, spec.Switch, ct) : null;
                if (string.IsNullOrWhiteSpace(val) && rsmbFallback.TryGetValue(spec.BackupField, out string fb))
                {
                    val = fb;
                }

                if (!string.IsNullOrWhiteSpace(val))
                {
                    state.FirmwareDmi.Add(new FirmwareBackup
                    {
                        Field = spec.BackupField,
                        OriginalValue = val
                    });
                }
            }

            return state;
        }

        private static SpoofPersona GenerateCoherentPersona(StoredState baseline, PipelineLogger log)
        {
            MachineTopology topo = null;
            try
            {
                topo = TopologyScanner.Scan();
            }
            catch
            {
                // Topology scan is optional for PersonaGenerator
            }

            TempEngineConfig kernelConfig = new PersonaGenerator().Generate(topo);

            string origProduct = baseline?.FirmwareDmi?.FirstOrDefault(f => f.Field == "SystemProduct")?.OriginalValue
                ?? baseline?.SmbiosRegistry?.FirstOrDefault(r => r.ValueName == "SystemProductName")?.StringValue
                ?? string.Empty;

            var candidateProfiles = SmbiosProfiles
                .Where(p => !string.Equals(p.SystemProduct, origProduct, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (candidateProfiles.Length == 0) candidateProfiles = SmbiosProfiles;
            SmbiosHardwareProfile profile = candidateProfiles[RandomNumberGenerator.GetInt32(candidateProfiles.Length)];

            string origCpu = baseline?.CpuNames?.FirstOrDefault()?.OriginalProcessorNameString ?? string.Empty;
            var cpuCandidates = CpuProfiles
                .Where(c => !string.Equals(c.Name, origCpu, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (cpuCandidates.Length == 0) cpuCandidates = CpuProfiles;
            var cpuChoice = cpuCandidates[RandomNumberGenerator.GetInt32(cpuCandidates.Length)];

            string compName = "DESKTOP-" + GenerateRandomAlnum(7);
            uint installUnix = (uint)DateTimeOffset.UtcNow.AddDays(-RandomNumberGenerator.GetInt32(15, 420)).ToUnixTimeSeconds();
            long installFt = DateTimeOffset.FromUnixTimeSeconds(installUnix).ToFileTime();

            string productId = string.Format(
                CultureInfo.InvariantCulture,
                "00330-{0:D5}-{1:D5}-AA{2:D3}",
                RandomNumberGenerator.GetInt32(10000, 99999),
                RandomNumberGenerator.GetInt32(10000, 99999),
                RandomNumberGenerator.GetInt32(100, 999));

            var duid = new byte[14];
            RandomNumberGenerator.Fill(duid);
            duid[0] = 0x00;
            duid[1] = 0x01; // DUID-LLT
            duid[2] = 0x00;
            duid[3] = 0x01; // Hardware type Ethernet
            duid[8] = (byte)((duid[8] & 0xFE) | 0x02); // Locally administered unicast MAC inside DUID

            var persona = new SpoofPersona
            {
                KernelConfig = kernelConfig,
                Smbios = new SmbiosPersona
                {
                    SystemVendor = profile.Vendor,
                    SystemProduct = profile.SystemProduct,
                    SystemVersion = profile.SystemVersion,
                    SystemSku = profile.SystemSku,
                    SystemFamily = profile.SystemFamily,
                    SystemSerial = GenerateRandomAlnum(14),
                    SystemUuidHex32 = Guid.NewGuid().ToString("N").ToUpperInvariant(),
                    BaseboardManufacturer = profile.Vendor,
                    BaseboardProduct = profile.BaseboardProduct,
                    BaseboardVersion = profile.BaseboardVersion,
                    BaseboardSerial = GenerateRandomAlnum(10),
                    BiosVendor = profile.BiosVendor,
                    BiosVersion = profile.BiosVersion,
                    BiosReleaseDate = profile.BiosReleaseDate,
                    ChassisSerial = GenerateRandomAlnum(14),
                    ChassisAssetTag = "AST-" + GenerateRandomAlnum(8),
                    CpuName = cpuChoice.Name,
                    CpuIdentifier = cpuChoice.Identifier
                },
                System = new SystemPersona
                {
                    MachineGuid = Guid.NewGuid().ToString("D"),
                    MachineId = "{" + Guid.NewGuid().ToString("D").ToUpperInvariant() + "}",
                    HwProfileGuid = "{" + Guid.NewGuid().ToString("D") + "}",
                    ComputerName = compName,
                    ProductId = productId,
                    InstallDateUnix = installUnix,
                    InstallTimeFileTime = installFt,
                    SusClientId = Guid.NewGuid().ToString("D"),
                    ComputerHardwareId = "{" + Guid.NewGuid().ToString("D") + "}"
                },
                Dhcpv6Duid = duid
            };

            log.Log($"[Persona] Generated coherent persona: Board={persona.Smbios.BaseboardProduct}, Host={persona.System.ComputerName}, CPU={persona.Smbios.CpuName}");
            return persona;
        }

        #endregion

        #region Shared Helpers (Registry, AMIDEWIN, RSMB, Network, Processes, Tasks)

        private static RegValueBackup CaptureRegistryValue(RegistryKey hklm, string keyPath, string valueName)
        {
            var entry = new RegValueBackup
            {
                Hive = "HKLM",
                KeyPath = keyPath,
                ValueName = valueName,
                Existed = false
            };

            try
            {
                using var key = hklm.OpenSubKey(keyPath, writable: false);
                object raw = key?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (raw == null) return entry;

                RegistryValueKind kind = key.GetValueKind(valueName);
                entry.Existed = true;
                entry.Kind = kind;

                switch (kind)
                {
                    case RegistryValueKind.DWord:
                        uint dw = unchecked((uint)Convert.ToInt32(raw, CultureInfo.InvariantCulture));
                        entry.DWordValue = dw;
                        entry.Data = BitConverter.GetBytes(dw);
                        break;

                    case RegistryValueKind.QWord:
                        long qw = Convert.ToInt64(raw, CultureInfo.InvariantCulture);
                        entry.QWordValue = qw;
                        entry.Data = BitConverter.GetBytes(qw);
                        break;

                    case RegistryValueKind.Binary:
                        entry.Data = raw as byte[] ?? Array.Empty<byte>();
                        break;

                    case RegistryValueKind.MultiString:
                        entry.MultiStringValue = raw as string[] ?? Array.Empty<string>();
                        break;

                    default:
                        string str = raw.ToString() ?? string.Empty;
                        entry.StringValue = str;
                        entry.Data = Encoding.Unicode.GetBytes(str);
                        break;
                }
            }
            catch
            {
                // Return non-existent placeholder if unreadable
            }

            return entry;
        }

        private static bool RestoreRegistryValue(RegistryKey hklm, RegValueBackup entry, PipelineLogger log)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.KeyPath)) return true;

            try
            {
                if (!entry.Existed)
                {
                    using var key = hklm.OpenSubKey(entry.KeyPath, writable: true);
                    key?.DeleteValue(entry.ValueName, throwOnMissingValue: false);
                    log.Log($"[Reg-Revert] Deleted {entry.KeyPath}\\{entry.ValueName}");
                    return true;
                }

                using var writeKey = hklm.OpenSubKey(entry.KeyPath, writable: true)
                    ?? hklm.CreateSubKey(entry.KeyPath, writable: true);
                if (writeKey == null)
                {
                    log.Log($"[Reg-Revert] Unable to open {entry.KeyPath}");
                    return false;
                }

                switch (entry.Kind)
                {
                    case RegistryValueKind.DWord:
                        uint dw = entry.DWordValue ?? (entry.Data != null && entry.Data.Length >= 4
                            ? BitConverter.ToUInt32(entry.Data, 0)
                            : 0u);
                        writeKey.SetValue(entry.ValueName, unchecked((int)dw), RegistryValueKind.DWord);
                        break;

                    case RegistryValueKind.QWord:
                        long qw = entry.QWordValue ?? (entry.Data != null && entry.Data.Length >= 8
                            ? BitConverter.ToInt64(entry.Data, 0)
                            : 0L);
                        writeKey.SetValue(entry.ValueName, qw, RegistryValueKind.QWord);
                        break;

                    case RegistryValueKind.Binary:
                        writeKey.SetValue(entry.ValueName, entry.Data ?? Array.Empty<byte>(), RegistryValueKind.Binary);
                        break;

                    case RegistryValueKind.MultiString:
                        writeKey.SetValue(entry.ValueName, entry.MultiStringValue ?? Array.Empty<string>(), RegistryValueKind.MultiString);
                        break;

                    case RegistryValueKind.ExpandString:
                        writeKey.SetValue(entry.ValueName, ResolveBackupString(entry), RegistryValueKind.ExpandString);
                        break;

                    default:
                        writeKey.SetValue(entry.ValueName, ResolveBackupString(entry), RegistryValueKind.String);
                        break;
                }

                return true;
            }
            catch (Exception ex)
            {
                log.Log($"[Reg-Revert] Failed {entry.KeyPath}\\{entry.ValueName}: {ex.Message}");
                return false;
            }
        }

        private static string ResolveBackupString(RegValueBackup entry)
        {
            if (entry.StringValue != null) return entry.StringValue;
            if (entry.Data != null && entry.Data.Length > 0)
            {
                return Encoding.Unicode.GetString(entry.Data).TrimEnd('\0');
            }
            return string.Empty;
        }

        private static bool WriteHklmStringWithBackup(
            RegistryKey hklm,
            string keyPath,
            string valueName,
            string newValue,
            Action<RegValueBackup> addBackup,
            PipelineLogger log)
        {
            try
            {
                addBackup(CaptureRegistryValue(hklm, keyPath, valueName));
                using var key = hklm.OpenSubKey(keyPath, writable: true) ?? hklm.CreateSubKey(keyPath, writable: true);
                if (key == null)
                {
                    log.Log($"[Registry] Unable to open/create {keyPath}");
                    return false;
                }

                key.SetValue(valueName, newValue ?? string.Empty, RegistryValueKind.String);
                log.Log($"[Registry] {keyPath}\\{valueName} -> {newValue}");
                return true;
            }
            catch (Exception ex)
            {
                log.Log($"[Registry] Failed {keyPath}\\{valueName}: {ex.Message}");
                return false;
            }
        }

        private static bool SetNetClassNetworkAddress(string slot, string macHex12, PipelineLogger log)
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var sk = hklm.OpenSubKey($@"{RealUserModeEngine.NetClassBasePath}\{slot}", writable: true);
                if (sk == null) return false;

                sk.SetValue("NetworkAddress", macHex12, RegistryValueKind.String);
                log.Log($"[Network] Slot [{slot}] NetworkAddress -> {macHex12}");
                return true;
            }
            catch (Exception ex)
            {
                log.Log($"[Network] Failed setting NetworkAddress on slot [{slot}]: {ex.Message}");
                return false;
            }
        }

        private static bool RestoreMacSlot(
            RegistryKey hklm,
            string slot,
            bool existed,
            string originalMac,
            PipelineLogger log)
        {
            if (string.IsNullOrWhiteSpace(slot)) return true;

            try
            {
                using var sk = hklm.OpenSubKey($@"{RealUserModeEngine.NetClassBasePath}\{slot}", writable: true);
                if (sk == null) return true;

                if (existed && !string.IsNullOrWhiteSpace(originalMac))
                {
                    sk.SetValue("NetworkAddress", originalMac, RegistryValueKind.String);
                }
                else
                {
                    sk.DeleteValue("NetworkAddress", throwOnMissingValue: false);
                }
                return true;
            }
            catch (Exception ex)
            {
                log.Log($"[Network-Revert] Failed slot [{slot}]: {ex.Message}");
                return false;
            }
        }

        private static (int Applied, int Skipped, int Failed) RestoreFirmwareDmiValues(
            string amidewinPath,
            List<FirmwareBackup> firmwareDmi,
            PipelineLogger log,
            CancellationToken ct)
        {
            int applied = 0;
            int skipped = 0;
            int failed = 0;

            foreach (AmideFieldSpec spec in AmideFields)
            {
                ct.ThrowIfCancellationRequested();
                FirmwareBackup item = firmwareDmi.FirstOrDefault(f =>
                    string.Equals(f.Field, spec.BackupField, StringComparison.OrdinalIgnoreCase));

                if (item == null || string.IsNullOrWhiteSpace(item.OriginalValue))
                {
                    skipped++;
                    continue;
                }

                string valToWrite = item.OriginalValue.Trim();
                if (string.Equals(spec.Switch, "/SU", StringComparison.OrdinalIgnoreCase))
                {
                    valToWrite = NormalizeAmidewinUuid(valToWrite);
                    if (string.IsNullOrEmpty(valToWrite))
                    {
                        skipped++;
                        continue;
                    }
                }

                if (WriteAmidewinField(amidewinPath, spec.Switch, valToWrite, out string detail, ct))
                {
                    applied++;
                    log.Log($"[SMBIOS-DMI-Revert] {spec.BackupField} ({spec.Switch}) restored -> {valToWrite}");
                }
                else
                {
                    failed++;
                    log.Log($"[SMBIOS-DMI-Revert] {spec.BackupField} ({spec.Switch}) failed: {detail}");
                }
            }

            return (applied, skipped, failed);
        }

        private static string ReadAmidewinField(string amidewinPath, string sw, CancellationToken ct)
        {
            var (exitCode, stdout, stderr) = RunToolProcess(
                amidewinPath,
                sw,
                Path.GetDirectoryName(amidewinPath),
                ProcessTimeoutMs,
                ct);

            string text = $"{stdout}\n{stderr}";
            foreach (string rawLine in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int doneIdx = rawLine.IndexOf("Done", StringComparison.OrdinalIgnoreCase);
                if (doneIdx < 0) continue;

                string afterDone = rawLine.Substring(doneIdx + 4).Trim();
                if (string.Equals(afterDone, "<empty>", StringComparison.OrdinalIgnoreCase))
                {
                    return string.Empty;
                }

                if (afterDone.Length >= 2 && afterDone.StartsWith("\"", StringComparison.Ordinal) && afterDone.EndsWith("\"", StringComparison.Ordinal))
                {
                    return afterDone.Substring(1, afterDone.Length - 2);
                }

                return afterDone;
            }

            return exitCode == 0 ? string.Empty : null;
        }

        private static bool WriteAmidewinField(
            string amidewinPath,
            string sw,
            string value,
            out string detail,
            CancellationToken ct)
        {
            string args = string.Equals(sw, "/SU", StringComparison.OrdinalIgnoreCase)
                ? $"{sw} {NormalizeAmidewinUuid(value)}"
                : $"{sw} \"{value.Replace("\"", string.Empty, StringComparison.Ordinal)}\"";

            var (exitCode, stdout, stderr) = RunToolProcess(
                amidewinPath,
                args,
                Path.GetDirectoryName(amidewinPath),
                ProcessTimeoutMs,
                ct);

            string combined = $"{stdout} {stderr}";
            bool hasError = combined.IndexOf("Invalid", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            combined.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0;

            detail = TruncateSingleLine(combined, 180);
            return exitCode == 0 && !hasError;
        }

        private static string NormalizeAmidewinUuid(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string s = raw.Trim();
            if (s.EndsWith("h", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(0, s.Length - 1);
            }
            s = s.Replace("-", string.Empty, StringComparison.Ordinal)
                 .Replace("{", string.Empty, StringComparison.Ordinal)
                 .Replace("}", string.Empty, StringComparison.Ordinal)
                 .Trim()
                 .ToUpperInvariant();
            return Hex32Regex.IsMatch(s) ? s : string.Empty;
        }

        private static bool HasKernelSmbiosRamPatchTakenEffect(StoredState baseline)
        {
            if (baseline?.FirmwareDmi == null || baseline.FirmwareDmi.Count == 0) return false;
            return DoesLiveRsmbDifferFromBaseline(baseline.FirmwareDmi);
        }

        private static bool DoesLiveRsmbDifferFromBaseline(List<FirmwareBackup> baselineDmi)
        {
            Dictionary<string, string> live = ReadLiveRsmbFields();
            if (live.Count == 0) return false;

            foreach (FirmwareBackup item in baselineDmi)
            {
                if (string.IsNullOrWhiteSpace(item.OriginalValue)) continue;
                if (!live.TryGetValue(item.Field, out string liveVal) || string.IsNullOrWhiteSpace(liveVal)) continue;

                string origNorm = string.Equals(item.Field, "SystemUUID", StringComparison.OrdinalIgnoreCase)
                    ? NormalizeAmidewinUuid(item.OriginalValue)
                    : item.OriginalValue.Trim();
                string liveNorm = string.Equals(item.Field, "SystemUUID", StringComparison.OrdinalIgnoreCase)
                    ? NormalizeAmidewinUuid(liveVal)
                    : liveVal.Trim();

                if (!string.IsNullOrEmpty(origNorm) &&
                    !string.IsNullOrEmpty(liveNorm) &&
                    !string.Equals(origNorm, liveNorm, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static Dictionary<string, string> ReadLiveRsmbFields()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                uint required = NativeMethods.GetSystemFirmwareTable(NativeMethods.RSMB_PROVIDER_SIGNATURE, 0, null, 0);
                if (required < 8) return map;

                byte[] buf = new byte[required];
                uint written = NativeMethods.GetSystemFirmwareTable(NativeMethods.RSMB_PROVIDER_SIGNATURE, 0, buf, required);
                if (written < 8) return map;

                int tableLen = BitConverter.ToInt32(buf, 4);
                int maxEnd = Math.Min(buf.Length, 8 + Math.Max(tableLen, 0));
                int pos = 8;

                while (pos + 4 <= maxEnd)
                {
                    byte type = buf[pos];
                    byte length = buf[pos + 1];
                    if (length < 4 || pos + length > maxEnd) break;

                    var strings = new List<string>();
                    int strPos = pos + length;
                    if (strPos + 1 < maxEnd && buf[strPos] == 0 && buf[strPos + 1] == 0)
                    {
                        strPos += 2;
                    }
                    else
                    {
                        while (strPos < maxEnd)
                        {
                            if (buf[strPos] == 0)
                            {
                                strPos++;
                                break;
                            }

                            int start = strPos;
                            while (strPos < maxEnd && buf[strPos] != 0) strPos++;
                            strings.Add(Encoding.ASCII.GetString(buf, start, strPos - start).Trim());
                            if (strPos < maxEnd) strPos++;
                            if (strPos < maxEnd && buf[strPos] == 0)
                            {
                                strPos++;
                                break;
                            }
                        }
                    }

                    string GetStr(int fieldOffset)
                    {
                        if (fieldOffset >= length) return string.Empty;
                        byte idx = buf[pos + fieldOffset];
                        return (idx == 0 || idx > strings.Count) ? string.Empty : strings[idx - 1];
                    }

                    switch (type)
                    {
                        case 1:
                            map["SystemVendor"] = GetStr(4);
                            map["SystemProduct"] = GetStr(5);
                            map["SystemSerial"] = GetStr(7);
                            if (length >= 24)
                            {
                                byte[] uuid = new byte[16];
                                Array.Copy(buf, pos + 8, uuid, 0, 16);
                                map["SystemUUID"] = BitConverter.ToString(uuid).Replace("-", string.Empty, StringComparison.Ordinal);
                            }
                            break;
                        case 2:
                            map["BaseboardManufacturer"] = GetStr(4);
                            map["BaseboardProduct"] = GetStr(5);
                            map["BaseboardSerial"] = GetStr(7);
                            break;
                        case 3:
                            map["ChassisSerial"] = GetStr(7);
                            map["ChassisAssetTag"] = GetStr(8);
                            break;
                        case 127:
                            return map;
                    }

                    if (strPos <= pos) break;
                    pos = strPos;
                }
            }
            catch
            {
                // Best-effort read-only RSMB inspect
            }

            return map;
        }

        private static string ReadLiveRsmbProcessorIdHex()
        {
            try
            {
                uint required = NativeMethods.GetSystemFirmwareTable(NativeMethods.RSMB_PROVIDER_SIGNATURE, 0, null, 0);
                if (required < 24) return string.Empty;

                byte[] buf = new byte[required];
                uint written = NativeMethods.GetSystemFirmwareTable(NativeMethods.RSMB_PROVIDER_SIGNATURE, 0, buf, required);
                if (written < 24) return string.Empty;

                int tableLen = BitConverter.ToInt32(buf, 4);
                int maxEnd = Math.Min(buf.Length, 8 + Math.Max(tableLen, 0));
                int pos = 8;

                while (pos + 4 <= maxEnd)
                {
                    byte type = buf[pos];
                    byte length = buf[pos + 1];
                    if (length < 4 || pos + length > maxEnd) { pos += Math.Max(length, (byte)4); continue; }

                    if (type == 4)
                    {
                        int offset0x08 = pos + 0x08;
                        if (offset0x08 + 8 <= maxEnd && length >= 0x10)
                        {
                            byte[] idBytes = new byte[8];
                            Array.Copy(buf, offset0x08, idBytes, 0, 8);
                            return BitConverter.ToString(idBytes).Replace("-", string.Empty);
                        }
                    }

                    int strPos = pos + length;
                    if (strPos + 1 < maxEnd && buf[strPos] == 0 && buf[strPos + 1] == 0)
                    {
                        strPos += 2;
                    }
                    else
                    {
                        while (strPos < maxEnd)
                        {
                            if (buf[strPos] == 0)
                            {
                                strPos++;
                                break;
                            }
                            while (strPos < maxEnd && buf[strPos] != 0) strPos++;
                            if (strPos < maxEnd) strPos++;
                        }
                    }
                    if (strPos <= pos) break;
                    pos = strPos;
                }
            }
            catch
            {
                // Best-effort read-only RSMB inspect
            }
            return string.Empty;
        }

        private static string ReadWmiProcessorId()
        {
            try
            {
                using var searcher = new ManagementObjectSearcher("Select ProcessorId from Win32_Processor");
                foreach (ManagementObject mo in searcher.Get())
                {
                    object val = mo["ProcessorId"];
                    if (val != null)
                    {
                        return val.ToString();
                    }
                }
            }
            catch
            {
                // Best-effort WMI read
            }
            return string.Empty;
        }

        private static (int ExitCode, string StdOut, string StdErr) RefreshWinmgmtPreservingVmms(PipelineLogger log, CancellationToken ct)
        {
            /* Restart only WmiPrvSE worker processes instead of stopping the
             * winmgmt service itself. Stopping winmgmt destructively
             * (net stop winmgmt /y) can orphan COM/DCOM apartments and cause
             * HRESULT 0x80010002 "Server execution failed" on the running
             * session. Killing WmiPrvSE workers forces them to respawn safely. */
            string script = @"
Get-Process WmiPrvSE -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
";
            var (exitCode, stdout, stderr) = RunPowerShellBounded(script, ct);

            // Actively wait for winmgmt to report Running (up to 6000ms),
            // then wait an additional 1000ms for WMI providers (cimwin32)
            // to initialize before querying Win32_Processor.ProcessorId.
            int waited = 0;
            while (waited < 6000)
            {
                try
                {
                    using var sc = new System.ServiceProcess.ServiceController("winmgmt");
                    if (sc.Status == System.ServiceProcess.ServiceControllerStatus.Running)
                    {
                        break;
                    }
                }
                catch
                {
                    // Service may not exist yet; keep waiting.
                }
                System.Threading.Thread.Sleep(200);
                waited += 200;
            }

            // Additional stabilization delay for WMI providers.
            System.Threading.Thread.Sleep(1000);

            log.Log($"[SMBIOS-CPU] WmiPrvSE restart exit={exitCode}; waited {waited}ms for winmgmt Running + 1000ms provider settle: {TruncateSingleLine(stdout + " " + stderr, 160)}");
            return (exitCode, stdout, stderr);
        }

        private static bool TrySendKernelCpuProcessorIdConfig(
            string driversDir,
            TempEngineConfig config,
            PipelineLogger log,
            out bool kernelReachable,
            out uint cpuIdPatched,
            out uint cpuIdDiag,
            out int lastWin32Error)
        {
            kernelReachable = false;
            cpuIdPatched = 0;
            cpuIdDiag = 0;
            lastWin32Error = 0;

            using var orch = new DriverOrchestrator(driversDir, logCallback: msg => log.Log(msg));
            bool reachable = orch.TryGetKernelStatus(out TempEngineStatus status, out lastWin32Error);
            kernelReachable = reachable;

            if (!reachable)
            {
                string kdmapperPath = ResolveToolPath(driversDir, "kdmapper.exe");
                string sysPath = Path.Combine(driversDir, "HWIDTempEngine.sys");
                if (!string.IsNullOrEmpty(kdmapperPath) && File.Exists(sysPath))
                {
                    var (exitCode, stdout, stderr) = RunToolProcess(
                        kdmapperPath,
                        $"\"{sysPath}\"",
                        Path.GetDirectoryName(kdmapperPath),
                        ProcessTimeoutMs,
                        CancellationToken.None);
                    log.Log($"[SMBIOS-CPU] kdmapper exited={exitCode}: {TruncateSingleLine(stdout + " " + stderr, 200)}");
                    reachable = orch.TryGetKernelStatus(out status, out lastWin32Error);
                    kernelReachable = reachable;
                }
            }

            if (reachable)
            {
                OrchestratedRunResult run = orch.SetConfig(config);
                kernelReachable = run.KernelConfigApplied;
                cpuIdPatched = run.KernelStatus.CpuIdPatched;
                cpuIdDiag = run.KernelStatus.CpuIdDiagnosticCode;
                lastWin32Error = run.LastWin32Error;
                log.Log($"[SMBIOS-CPU] IOCTL_HWID_SET_CONFIG applied={(run.KernelConfigApplied ? "yes" : "no")} CpuIdPatched={cpuIdPatched} CpuIdDiag={cpuIdDiag} win32={run.LastWin32Error}");
            }
            return reachable;
        }

        private static bool TrySendKernelBiosVersionConfig(
            string driversDir,
            string biosVersion,
            PipelineLogger log,
            out uint biosVersionStatus)
        {
            biosVersionStatus = 0;

            using var orch = new DriverOrchestrator(driversDir, logCallback: msg => log.Log(msg));
            bool reachable = orch.TryGetKernelStatus(out TempEngineStatus status, out int win32Error);

            if (!reachable)
            {
                string kdmapperPath = ResolveToolPath(driversDir, "kdmapper.exe");
                string sysPath = Path.Combine(driversDir, "HWIDTempEngine.sys");
                if (!string.IsNullOrEmpty(kdmapperPath) && File.Exists(sysPath))
                {
                    var (exitCode, stdout, stderr) = RunToolProcess(
                        kdmapperPath,
                        $"\"{sysPath}\"",
                        Path.GetDirectoryName(kdmapperPath),
                        ProcessTimeoutMs,
                        CancellationToken.None);
                    log.Log($"[SMBIOS-BIOS] kdmapper exited={exitCode}: {TruncateSingleLine(stdout + " " + stderr, 200)}");
                    reachable = orch.TryGetKernelStatus(out status, out win32Error);
                }
            }

            if (reachable && !string.IsNullOrWhiteSpace(biosVersion))
            {
                var biosBytes = Encoding.ASCII.GetBytes(biosVersion);
                byte[] biosBuffer = new byte[32];
                Array.Copy(biosBytes, biosBuffer, Math.Min(biosBytes.Length, 32));

                OrchestratedRunResult run = orch.SetBiosVersion(biosBuffer);
                biosVersionStatus = run.KernelStatus.BiosVersionPatched;
                log.Log($"[SMBIOS-BIOS] IOCTL_HWID_SET_BIOS_VER applied={(run.KernelConfigApplied ? "yes" : "no")} BiosVersionPatched={biosVersionStatus} win32={run.LastWin32Error}");
                return run.KernelConfigApplied;
            }

            return false;
        }

        private sealed record NetAdapterSummary(
            string Name,
            string InterfaceGuid,
            string Status,
            string MacAddress,
            string InterfaceDescription);

        private static List<NetAdapterSummary> QueryNetAdapters(
            string psScript,
            PipelineLogger log,
            CancellationToken ct)
        {
            var list = new List<NetAdapterSummary>();
            var (exitCode, stdout, stderr) = RunPowerShellBounded(psScript, ct);
            if (exitCode != 0 && string.IsNullOrWhiteSpace(stdout))
            {
                log.Log($"[Network] Adapter query exit={exitCode}: {TruncateSingleLine(stderr, 160)}");
                return list;
            }

            foreach (string line in stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = line.Split('|');
                if (parts.Length < 5) continue;
                list.Add(new NetAdapterSummary(
                    parts[0].Trim(),
                    parts[1].Trim(),
                    parts[2].Trim(),
                    parts[3].Trim(),
                    parts[4].Trim()));
            }

            return list;
        }

        private static void CaptureHyperVBackupIfMissing(
            BackupStore backupStore,
            NetAdapterSummary vNic,
            string subKey,
            string appliedMac)
        {
            bool existed = false;
            string origRegMac = null;
            if (!string.IsNullOrWhiteSpace(subKey))
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var sk = hklm.OpenSubKey($@"{RealUserModeEngine.NetClassBasePath}\{subKey}", writable: false);
                object val = sk?.GetValue("NetworkAddress");
                existed = val != null;
                origRegMac = val?.ToString();
            }

            backupStore.AddHyperVAdapterIfMissing(new HyperVAdapterBackup
            {
                AdapterName = vNic.Name,
                InterfaceDescription = vNic.InterfaceDescription,
                InterfaceGuid = vNic.InterfaceGuid,
                OriginalEnabled = !string.Equals(vNic.Status, "Disabled", StringComparison.OrdinalIgnoreCase),
                OriginalLiveMac = RealUserModeEngine.NormalizeMacHex(vNic.MacAddress),
                AppliedMac = appliedMac,
                NetClassSubkey = subKey,
                NetClassNetworkAddressExisted = existed,
                OriginalNetClassNetworkAddress = origRegMac
            });
        }

        private static void RegisterBootScheduledTask(
            string taskName,
            string cliArgument,
            PipelineLogger log,
            CancellationToken ct)
        {
            string exePath = ResolveCurrentExecutablePath();
            if (string.IsNullOrEmpty(exePath))
            {
                log.Log($"[AutoRevert] Unable to resolve executable path for task '{taskName}'.");
                return;
            }

            string tr = $"\\\"{exePath}\\\" {cliArgument}";
            string args = $"/Create /F /TN \"{taskName}\" /TR \"{tr}\" /SC ONSTART /RU SYSTEM /RL HIGHEST";
            var (exitCode, stdout, stderr) = RunToolProcess("schtasks.exe", args, null, ProcessTimeoutMs, ct);
            log.Log(exitCode == 0
                ? $"[AutoRevert] Registered boot task '{taskName}' -> \"{exePath}\" {cliArgument}"
                : $"[AutoRevert] Failed registering '{taskName}' (exit={exitCode}): {TruncateSingleLine(stdout + " " + stderr, 180)}");
        }

        private static void DeleteScheduledTask(string taskName, PipelineLogger log, CancellationToken ct)
        {
            var (exitCode, _, stderr) = RunToolProcess(
                "schtasks.exe",
                $"/Delete /F /TN \"{taskName}\"",
                null,
                ProcessTimeoutMs,
                ct);

            if (exitCode == 0)
            {
                log.Log($"[AutoRevert] Removed scheduled task '{taskName}'.");
            }
            else if (!string.IsNullOrWhiteSpace(stderr) &&
                     stderr.IndexOf("cannot find", StringComparison.OrdinalIgnoreCase) < 0)
            {
                log.Log($"[AutoRevert] Task cleanup '{taskName}' exit={exitCode}: {TruncateSingleLine(stderr, 140)}");
            }
        }

        private static string ResolveCurrentExecutablePath()
        {
            string procPath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(procPath) &&
                !string.Equals(Path.GetFileName(procPath), "dotnet.exe", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(procPath))
            {
                return procPath;
            }

            string outExe = Path.Combine(BackupStore.ResolveOutDirectory(), "FullHWIDTempEngine.exe");
            return File.Exists(outExe) ? outExe : procPath;
        }

        private static string ResolveToolPath(string outDir, string toolFileName)
        {
            string toolsPath = Path.Combine(outDir, "tools", toolFileName);
            if (File.Exists(toolsPath)) return toolsPath;

            string altToolPath = Path.Combine(outDir, "tool", toolFileName);
            return File.Exists(altToolPath) ? altToolPath : null;
        }

        private static (int ExitCode, string StdOut, string StdErr) RunPowerShellBounded(
            string script,
            CancellationToken ct)
        {
            string silenced = "$ProgressPreference = 'SilentlyContinue'; " + (script ?? string.Empty);
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(silenced));
            return RunToolProcess(
                "powershell.exe",
                $"-NoProfile -NonInteractive -EncodedCommand {encoded}",
                workingDirectory: null,
                ProcessTimeoutMs,
                ct);
        }

        private static (int ExitCode, string StdOut, string StdErr) RunToolProcess(
            string fileName,
            string arguments,
            string workingDirectory,
            int timeoutMs,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            int effectiveTimeout = Math.Clamp(timeoutMs, 1000, ProcessTimeoutMs);

            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments ?? string.Empty,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            if (!string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory))
            {
                psi.WorkingDirectory = workingDirectory;
            }

            try
            {
                using var proc = Process.Start(psi);
                if (proc == null) return (-1, string.Empty, "Process failed to start.");

                using CancellationTokenRegistration reg = ct.Register(() =>
                {
                    try
                    {
                        if (!proc.HasExited) proc.Kill(entireProcessTree: true);
                    }
                    catch
                    {
                        // Best-effort cancellation kill
                    }
                });

                Task<string> outTask = proc.StandardOutput.ReadToEndAsync();
                Task<string> errTask = proc.StandardError.ReadToEndAsync();

                if (!proc.WaitForExit(effectiveTimeout))
                {
                    try
                    {
                        if (!proc.HasExited)
                        {
                            proc.Kill(entireProcessTree: true);
                            proc.WaitForExit(500);
                        }
                    }
                    catch
                    {
                        // Best-effort timeout kill
                    }

                    ct.ThrowIfCancellationRequested();
                    string partialOut = SafeReadTask(outTask, 300);
                    return (-2, partialOut, $"Timed out after {effectiveTimeout}ms");
                }

                ct.ThrowIfCancellationRequested();
                string stdout = SafeReadTask(outTask, 500);
                string stderr = SafeReadTask(errTask, 500);
                return (proc.ExitCode, stdout, stderr);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return (-1, string.Empty, ex.Message);
            }
        }

        private static string SafeReadTask(Task<string> task, int waitMs)
        {
            try
            {
                return task.Wait(waitMs) ? (task.Result ?? string.Empty) : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static uint ReadLiveVolumeSerial32(string rootWithSlash)
        {
            var volName = new StringBuilder(261);
            var fsName = new StringBuilder(261);
            return NativeMethods.GetVolumeInformation(
                rootWithSlash,
                volName,
                volName.Capacity,
                out uint serial,
                out _,
                out _,
                fsName,
                fsName.Capacity)
                ? serial
                : 0u;
        }

        private static bool IsProtectedNetAdapterDescription(string driverDesc)
        {
            if (string.IsNullOrWhiteSpace(driverDesc)) return false;
            return driverDesc.Contains("Microsoft Kernel Debug Network Adapter", StringComparison.OrdinalIgnoreCase) ||
                   driverDesc.Contains("Hyper-V Virtual Switch Extension Adapter", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsScsiPath(string keyPath) =>
            !string.IsNullOrWhiteSpace(keyPath) &&
            keyPath.StartsWith(ScsiDeviceMapPath, StringComparison.OrdinalIgnoreCase);

        private static bool IsTcpip6DuidEntry(RegValueBackup entry) =>
            entry != null &&
            string.Equals(entry.KeyPath, Tcpip6ParametersPath, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.ValueName, "Dhcpv6DUID", StringComparison.OrdinalIgnoreCase);

        private static bool IsAsciiDigits(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] < '0' || text[i] > '9') return false;
            }
            return true;
        }

        private static ulong ParseSortableNumber(string digits) =>
            ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out ulong v) ? v : ulong.MaxValue;

        private static string NormalizeGuidToken(string raw) =>
            string.IsNullOrWhiteSpace(raw) ? string.Empty : raw.Trim().Trim('{', '}').ToUpperInvariant();

        private static string EscapePsSingleQuoted(string text) =>
            string.IsNullOrEmpty(text) ? string.Empty : text.Replace("'", "''", StringComparison.Ordinal);

        private static string GenerateUniqueLocallyAdministeredMac(HashSet<string> used, string avoidMac = null)
        {
            string avoidNorm = RealUserModeEngine.NormalizeMacHex(avoidMac);
            var bytes = new byte[6];
            for (int attempt = 0; attempt < 32; attempt++)
            {
                RandomNumberGenerator.Fill(bytes);
                bytes[0] = (byte)((bytes[0] & 0xFE) | 0x02);
                byte secondByte = (byte)(bytes[1] & 0x0F);
                secondByte = (byte)(secondByte | 0x02);
                bytes[1] = secondByte;
                string candidate = BitConverter.ToString(bytes).Replace("-", string.Empty, StringComparison.Ordinal);
                if (!string.Equals(candidate, "000000000000", StringComparison.Ordinal) &&
                    !string.Equals(candidate, avoidNorm, StringComparison.OrdinalIgnoreCase) &&
                    IsLocallyAdministeredUnicast(candidate) &&
                    used.Add(candidate))
                {
                    return candidate;
                }
            }
            return "02A1B2C3D4E5";
        }

        private static bool IsLocallyAdministeredUnicast(string macHex)
        {
            if (string.IsNullOrEmpty(macHex) || macHex.Length != 12) return false;
            if (!System.Text.RegularExpressions.Regex.IsMatch(macHex, "^[0-9A-F]{12}$")) return false;
            char secondChar = macHex[1];
            return secondChar == '2' || secondChar == '6' || secondChar == 'A' || secondChar == 'E';
        }

        private static uint GenerateNonZeroSerial32(uint avoid)
        {
            var buf = new byte[4];
            for (int i = 0; i < 16; i++)
            {
                RandomNumberGenerator.Fill(buf);
                uint val = BitConverter.ToUInt32(buf, 0);
                if (val != 0 && val != avoid) return val;
            }
            return avoid ^ 0x5A3C19E7u;
        }

        private static string GenerateRandomAlnum(int length)
        {
            const string alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
            var chars = new char[length];
            for (int i = 0; i < length; i++)
            {
                chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
            }
            return new string(chars);
        }

        private static string GeneratePatternMatchedSerial(string original)
        {
            const string upperHex = "0123456789ABCDEF";
            const string upperAlnum = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";

            if (string.IsNullOrWhiteSpace(original)) return GenerateRandomAlnum(12);

            bool looksHexOnly = original.All(c =>
                (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f') ||
                c == '_' || c == '-' || c == '.');

            // Preserve leading "0000_0000_" NVMe prefix if present.
            int preservePrefixLen = 0;
            if (original.StartsWith("0000_0000_0000_0000_", StringComparison.Ordinal))
            {
                preservePrefixLen = 20;
            }

            var sb = new StringBuilder(original.Length);
            for (int attempt = 0; attempt < 8; attempt++)
            {
                sb.Clear();
                for (int i = 0; i < original.Length; i++)
                {
                    char c = original[i];
                    if (i < preservePrefixLen)
                    {
                        sb.Append(c);
                    }
                    else if (c >= '0' && c <= '9')
                    {
                        sb.Append(looksHexOnly
                            ? upperHex[RandomNumberGenerator.GetInt32(upperHex.Length)]
                            : (char)('0' + RandomNumberGenerator.GetInt32(10)));
                    }
                    else if (c >= 'A' && c <= 'Z')
                    {
                        sb.Append(looksHexOnly
                            ? upperHex[RandomNumberGenerator.GetInt32(upperHex.Length)]
                            : upperAlnum[RandomNumberGenerator.GetInt32(upperAlnum.Length)]);
                    }
                    else if (c >= 'a' && c <= 'z')
                    {
                        char ch = upperAlnum[RandomNumberGenerator.GetInt32(upperAlnum.Length)];
                        sb.Append(char.ToLowerInvariant(ch));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }

                string candidate = sb.ToString();
                if (!string.Equals(candidate, original, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }

            return GenerateRandomAlnum(original.Length);
        }

        private static string TruncateSingleLine(string text, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string clean = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return clean.Length <= maxLength ? clean : clean.Substring(0, maxLength - 3) + "...";
        }

        private static string BuildPipelineSummary(string opName, List<StageProgressUpdate> stages)
        {
            int updated = stages.Count(s => s.State == StageState.Updated);
            int reboot = stages.Count(s => s.State == StageState.PendingReboot);
            int needsKernel = stages.Count(s => s.State == StageState.NeedsKernel);
            int failed = stages.Count(s => s.State == StageState.Failed);
            return $"{opName}: Updated={updated}, PendingReboot={reboot}, NeedsKernel={needsKernel}, Failed={failed}";
        }

        #endregion
    }
}
