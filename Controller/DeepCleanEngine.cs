using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace FullHWIDTempEngine
{
    public enum CleanTier { Standard = 1, Aggressive = 2, Nuclear = 3 }

    public enum CleanOutcome { Deleted, Quarantined, Missing, Skipped, Failed }

    public sealed class CleanItemResult
    {
        public string Category { get; init; }
        public string Target { get; init; }
        public CleanTier Tier { get; init; }
        public CleanOutcome Outcome { get; init; }
        public string Detail { get; init; }
    }

    public sealed class CleanReport
    {
        public CleanTier Tier { get; init; }
        public IReadOnlyList<CleanItemResult> Items { get; init; } = Array.Empty<CleanItemResult>();
        public int Touched { get; init; }
        public int Failed { get; init; }
        public bool Succeeded => Failed == 0;
        public string SummaryLine { get; init; }
    }

    public sealed class DeepCleanEngine
    {
        private readonly string _gameDir;
        private readonly string _outDir;
        private readonly bool _quarantine;
        private readonly Action<string> _log;
        private string _quarantineRoot;

        private sealed record FileRule(string Root, string[] Patterns, bool Recursive, CleanTier Tier, string Note);
        private sealed record RegRule(RegistryHive Hive, string SubKey, string ValueGlob, bool DeleteTree, bool DeleteChildren, CleanTier Tier, string Note);
        private sealed record CmdRule(CleanTier Tier, string FileName, string Arguments, string Note);

        private static readonly FileRule[] _fileRules =
        {
            new(@"%ProgramData%\EasyAntiCheat", new[] { "*.*" }, true, CleanTier.Standard, "EAC persistent state"),
            new(@"%LOCALAPPDATA%\EasyAntiCheat", new[] { "*.*" }, true, CleanTier.Standard, "EAC user cache"),
            new(@"%ProgramData%\Epic\EasyAntiCheat", new[] { "*.*" }, true, CleanTier.Standard, "Epic EAC cache"),
            new("{GAMEDIR}\\EasyAntiCheat", new[] { "*.dat", "*.eac", "*.json", "*.log" }, false, CleanTier.Standard, "EAC game folder residue"),

            // Addition: WER parent contains ReportArchive/ReportQueue and per-app metadata.
            new(@"%LOCALAPPDATA%\Microsoft\Windows\WER", new[] { "*.*" }, true, CleanTier.Aggressive, "WER metadata/queues"),
            new(@"%WINDIR%\Prefetch", new[] { "*.pf" }, false, CleanTier.Aggressive, "Prefetch execution history"),
            new(@"%WINDIR%\Minidump", new[] { "*.dmp" }, false, CleanTier.Aggressive, "Crash dumps"),
            new(@"%LOCALAPPDATA%\CrashReportClient", new[] { "*.*" }, true, CleanTier.Aggressive, "Crash reporter"),
            new(@"%LOCALAPPDATA%Low", new[] { "*.dmp" }, true, CleanTier.Aggressive, "Low-integrity crash dumps"),
            new(@"%LOCALAPPDATA%Low\CrashDumps", new[] { "*.*" }, true, CleanTier.Aggressive, "Low-integrity CrashDumps"),
            new(@"%LOCALAPPDATA%Low\Unity", new[] { "*log*", "*.dmp" }, true, CleanTier.Aggressive, "Unity telemetry/crash logs"),
            new(@"%ProgramFiles(x86)%\Steam\logs", new[] { "*.log", "*.txt" }, true, CleanTier.Aggressive, "Steam logs"),
            new(@"%ProgramFiles%\Steam\logs", new[] { "*.log", "*.txt" }, true, CleanTier.Aggressive, "Steam logs (alt)"),
            new(@"%LOCALAPPDATA%\EpicGamesLauncher\Saved\Logs", new[] { "*.log" }, true, CleanTier.Aggressive, "Epic launcher logs"),
            new("{GAMEDIR}", new[] { "*.log", "*.dmp", "crash_*", "CrashReport_*" }, false, CleanTier.Aggressive, "Game top-level logs/dumps"),

            // File-rooted rules are handled as single-file targets.
            new(@"%WINDIR%\INF\setupapi.dev.log", new[] { "setupapi.dev.log" }, false, CleanTier.Nuclear, "Driver install log"),
            new(@"%WINDIR%\INF\setupapi.app.log", new[] { "setupapi.app.log" }, false, CleanTier.Nuclear, "App driver install log"),
            new(@"%WINDIR%\MEMORY.DMP", new[] { "MEMORY.DMP" }, false, CleanTier.Nuclear, "Kernel crash dump"),
            new(@"%LOCALAPPDATA%\Roblox\logs", new[] { "*.log" }, true, CleanTier.Nuclear, "Roblox logs"),
            new(@"%LOCALAPPDATA%\Roblox\LocalStorage", new[] { "*.*" }, true, CleanTier.Nuclear, "Roblox LocalStorage"),
            new(@"%LOCALAPPDATA%\Riot Games\Riot Client\Data", new[] { "*.json", "*.log" }, true, CleanTier.Nuclear, "Riot client metadata"),
            new(@"%ProgramData%\Riot Games\Metadata", new[] { "*.*" }, true, CleanTier.Nuclear, "Riot machine metadata"),
        };

        private static readonly RegRule[] _regRules =
        {
            new(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\EasyAntiCheat", null, true, false, CleanTier.Standard, "EAC 32-bit config"),
            new(RegistryHive.LocalMachine, @"SOFTWARE\EasyAntiCheat", null, true, false, CleanTier.Standard, "EAC 64-bit config"),
            new(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Epic Games\EasyAntiCheat", null, true, false, CleanTier.Standard, "Epic EAC config"),
            new(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\MountPoints2", null, true, false, CleanTier.Aggressive, "MountPoints2 device history"),
            new(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\NetworkList\Profiles", null, false, true, CleanTier.Aggressive, "Network profiles (identity)"),
            new(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\NetworkList\Signatures\Unmanaged", null, false, true, CleanTier.Aggressive, "Network signatures - Unmanaged container"),
            new(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\NetworkList\Signatures\Managed", null, false, true, CleanTier.Aggressive, "Network signatures - Managed container"),
            new(RegistryHive.CurrentUser, @"Software\Valve\Steam", "MachineID", false, false, CleanTier.Nuclear, "Steam machine ID"),
            new(RegistryHive.LocalMachine, @"SOFTWARE\Valve\Steam", "MachineID", false, false, CleanTier.Nuclear, "Steam machine ID (64-bit)"),
            new(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "MachineID", false, false, CleanTier.Nuclear, "Steam machine ID (32-bit)"),
        };

        private static readonly CmdRule[] _cmdRules =
        {
            new(CleanTier.Nuclear, "ipconfig.exe", "/flushdns", "Flush DNS cache"),
            new(CleanTier.Nuclear, "arp.exe", "-d *", "Clear ARP cache"),
            new(CleanTier.Nuclear, "nbtstat.exe", "-R", "Refresh NetBIOS names"),
            new(CleanTier.Nuclear, "wevtutil.exe", "cl System", "Clear System event log"),
            new(CleanTier.Nuclear, "wevtutil.exe", "cl Application", "Clear Application event log"),
        };

        private static readonly string[] ProtectedAssetExtensions =
        {
            ".exe", ".dll", ".pak", ".ucas", ".utoc", ".bundle", ".asset", ".wem", ".ogg", ".wav",
            ".png", ".jpg", ".jpeg", ".tga", ".dds", ".bik", ".mkv", ".mp4", ".fsh", ".shore"
        };

        public DeepCleanEngine(string gameDir, string outDir, bool quarantine, Action<string> log)
        {
            _gameDir = gameDir ?? string.Empty;
            _outDir = outDir ?? BackupStore.ResolveOutDirectory();
            _quarantine = quarantine;
            _log = log ?? (msg => { });
        }

        public CleanReport Run(CleanTier tier, bool stopProcesses = true, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            var items = new List<CleanItemResult>();
            bool elevated = IsElevated();
            Log($"Start tier={tier} gameDir={_gameDir} outDir={_outDir} quarantine={_quarantine} elevated={elevated}");
            if (!elevated)
            {
                Log("Warning: not elevated; protected operations may fail and will be reported.");
            }

            if (_quarantine)
            {
                try
                {
                    _quarantineRoot = Path.Combine(_outDir, "quarantine", DateTime.UtcNow.ToString("yyyyMMdd_HHmmss"));
                    Directory.CreateDirectory(_quarantineRoot);
                    Log($"Quarantine root: {_quarantineRoot}");
                }
                catch (Exception ex)
                {
                    items.Add(new CleanItemResult
                    {
                        Category = "Quarantine",
                        Target = Path.Combine(_outDir, "quarantine"),
                        Tier = tier,
                        Outcome = CleanOutcome.Failed,
                        Detail = ex.Message
                    });
                    return BuildReport(tier, items);
                }
            }

            if (stopProcesses)
            {
                StopProcessesAndServices(tier, ct, items);
            }

            ProcessFileRules(tier, ct, items);
            ProcessRegRules(tier, ct, items);
            ProcessCmdRules(tier, ct, items);

            return BuildReport(tier, items);
        }

        private static CleanReport BuildReport(CleanTier tier, List<CleanItemResult> items)
        {
            int touched = items.Count(i => i.Outcome == CleanOutcome.Deleted || i.Outcome == CleanOutcome.Quarantined);
            int failed = items.Count(i => i.Outcome == CleanOutcome.Failed);
            string summary = $"TIER={tier} TOUCHED={touched} FAILED={failed} ITEMS={items.Count}";
            return new CleanReport
            {
                Tier = tier,
                Items = items,
                Touched = touched,
                Failed = failed,
                SummaryLine = summary
            };
        }

        private void Log(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            string line = message.StartsWith("[DeepClean]", StringComparison.Ordinal)
                ? message
                : $"[DeepClean] {message}";
            _log(line);
        }

        private static bool IsElevated()
        {
            try
            {
                using WindowsIdentity identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        private void StopProcessesAndServices(CleanTier tier, CancellationToken ct, List<CleanItemResult> items)
        {
            string[] processNames =
            {
                "EasyAntiCheat", "EasyAntiCheat_EOS", "EasyAntiCheat_launcher",
                "vgc", "vgtray", "RobloxPlayerBeta", "RobloxCrashHandler",
                "EpicGamesLauncher", "steam", "steamwebhelper", "RiotClientServices"
            };

            foreach (string procName in processNames)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    Process[] procs = Process.GetProcessesByName(procName);
                    if (procs.Length == 0)
                    {
                        items.Add(new CleanItemResult { Category = "Process", Target = procName, Tier = tier, Outcome = CleanOutcome.Missing, Detail = "Not running" });
                        continue;
                    }

                    foreach (Process p in procs)
                    {
                        try
                        {
                            if (p.HasExited)
                            {
                                items.Add(new CleanItemResult { Category = "Process", Target = $"{procName} (PID {p.Id})", Tier = tier, Outcome = CleanOutcome.Missing, Detail = "Already exited" });
                                continue;
                            }

                            p.Kill(true);
                            if (!p.WaitForExit(6000))
                            {
                                items.Add(new CleanItemResult { Category = "Process", Target = $"{procName} (PID {p.Id})", Tier = tier, Outcome = CleanOutcome.Failed, Detail = "Kill timeout" });
                            }
                            else
                            {
                                items.Add(new CleanItemResult { Category = "Process", Target = $"{procName} (PID {p.Id})", Tier = tier, Outcome = CleanOutcome.Deleted, Detail = "Terminated" });
                            }
                        }
                        catch (Exception ex)
                        {
                            items.Add(new CleanItemResult { Category = "Process", Target = $"{procName} (PID {p.Id})", Tier = tier, Outcome = CleanOutcome.Failed, Detail = ex.Message });
                        }
                    }
                }
                catch (Exception ex)
                {
                    items.Add(new CleanItemResult { Category = "Process", Target = procName, Tier = tier, Outcome = CleanOutcome.Failed, Detail = ex.Message });
                }
            }

            string[] serviceNames = { "EasyAntiCheat", "EasyAntiCheat_EOS", "vgk" };
            foreach (string svcName in serviceNames)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var sc = new ServiceController(svcName);
                    if (sc.Status == ServiceControllerStatus.Stopped)
                    {
                        items.Add(new CleanItemResult { Category = "Service", Target = svcName, Tier = tier, Outcome = CleanOutcome.Missing, Detail = "Already stopped" });
                        continue;
                    }

                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(8));
                    items.Add(new CleanItemResult { Category = "Service", Target = svcName, Tier = tier, Outcome = CleanOutcome.Deleted, Detail = "Stopped" });
                }
                catch (InvalidOperationException)
                {
                    items.Add(new CleanItemResult { Category = "Service", Target = svcName, Tier = tier, Outcome = CleanOutcome.Missing, Detail = "Service not installed" });
                }
                catch (Exception ex)
                {
                    items.Add(new CleanItemResult { Category = "Service", Target = svcName, Tier = tier, Outcome = CleanOutcome.Failed, Detail = ex.Message });
                }
            }
        }

        private void ProcessFileRules(CleanTier tier, CancellationToken ct, List<CleanItemResult> items)
        {
            foreach (var rule in _fileRules)
            {
                ct.ThrowIfCancellationRequested();
                if ((int)rule.Tier > (int)tier) continue;
                if (string.IsNullOrEmpty(rule.Root)) continue; // null-root: skip silently

                string expandedRoot = ExpandVars(rule.Root);
                if (expandedRoot == null) continue; // {GAMEDIR} without a game folder: skip silently

                if (File.Exists(expandedRoot))
                {
                    if (IsProtectedPath(expandedRoot))
                    {
                        items.Add(new CleanItemResult { Category = "File", Target = expandedRoot, Tier = rule.Tier, Outcome = CleanOutcome.Skipped, Detail = "Protected path" });
                        continue;
                    }

                    if (!WildcardMatches(expandedRoot, rule.Patterns))
                    {
                        items.Add(new CleanItemResult { Category = "File", Target = expandedRoot, Tier = rule.Tier, Outcome = CleanOutcome.Missing, Detail = rule.Note });
                        continue;
                    }

                    ProcessFileTarget(expandedRoot, rule, ct, items);
                    continue;
                }

                if (!Directory.Exists(expandedRoot))
                {
                    items.Add(new CleanItemResult { Category = "File", Target = expandedRoot, Tier = rule.Tier, Outcome = CleanOutcome.Missing, Detail = rule.Note });
                    continue;
                }

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (string file in EnumerateRuleFiles(expandedRoot, rule))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!seen.Add(file)) continue;

                        if (IsProtectedPath(file))
                        {
                            items.Add(new CleanItemResult { Category = "File", Target = file, Tier = rule.Tier, Outcome = CleanOutcome.Skipped, Detail = "Protected path" });
                            continue;
                        }

                        ProcessFileTarget(file, rule, ct, items);
                    }
                }
                catch (Exception ex)
                {
                    items.Add(new CleanItemResult { Category = "File", Target = expandedRoot, Tier = rule.Tier, Outcome = CleanOutcome.Failed, Detail = ex.Message });
                }
            }
        }

        private static IEnumerable<string> EnumerateRuleFiles(string root, FileRule rule)
        {
            bool hasPathPattern = rule.Patterns.Any(p =>
                p.Contains(Path.DirectorySeparatorChar) || p.Contains(Path.AltDirectorySeparatorChar));

            var options = new EnumerationOptions
            {
                RecurseSubdirectories = rule.Recursive || hasPathPattern,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };

            if (!hasPathPattern)
            {
                foreach (string pattern in rule.Patterns)
                {
                    foreach (string file in Directory.EnumerateFiles(root, pattern, options))
                    {
                        yield return file;
                    }
                }
                yield break;
            }

            foreach (string file in Directory.EnumerateFiles(root, "*", options))
            {
                string relative = Path.GetRelativePath(root, file);
                if (rule.Patterns.Any(p => WildcardMatch(relative, p)))
                {
                    yield return file;
                }
            }
        }

        private void ProcessFileTarget(string file, FileRule rule, CancellationToken ct, List<CleanItemResult> items)
        {
            try
            {
                StripAttributes(file);
                if (_quarantine)
                {
                    if (string.IsNullOrEmpty(_quarantineRoot))
                    {
                        items.Add(new CleanItemResult { Category = "File", Target = file, Tier = rule.Tier, Outcome = CleanOutcome.Failed, Detail = "Quarantine root unavailable" });
                        return;
                    }

                    string full = Path.GetFullPath(file);
                    string root = Path.GetPathRoot(full) ?? string.Empty;
                    string relative = full.Substring(root.Length);
                    string driveFolder = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    string dest = Path.Combine(_quarantineRoot, driveFolder, relative);
                    string destDir = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrEmpty(destDir))
                    {
                        Directory.CreateDirectory(destDir);
                    }

                    File.Move(file, dest, true);
                    items.Add(new CleanItemResult { Category = "File", Target = file, Tier = rule.Tier, Outcome = CleanOutcome.Quarantined, Detail = rule.Note });
                }
                else
                {
                    File.Delete(file);
                    items.Add(new CleanItemResult { Category = "File", Target = file, Tier = rule.Tier, Outcome = CleanOutcome.Deleted, Detail = rule.Note });
                }
            }
            catch (Exception ex)
            {
                items.Add(new CleanItemResult { Category = "File", Target = file, Tier = rule.Tier, Outcome = CleanOutcome.Failed, Detail = ex.Message });
            }
        }

        private static bool WildcardMatches(string path, string[] patterns)
        {
            string name = Path.GetFileName(path);
            foreach (string pattern in patterns)
            {
                if (WildcardMatch(name, pattern)) return true;
            }
            return false;
        }

        private static bool WildcardMatch(string value, string pattern)
        {
            string regex = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            return Regex.IsMatch(value, regex, RegexOptions.IgnoreCase);
        }

        private void ProcessRegRules(CleanTier tier, CancellationToken ct, List<CleanItemResult> items)
        {
            foreach (var rule in _regRules)
            {
                ct.ThrowIfCancellationRequested();
                if ((int)rule.Tier > (int)tier) continue;

                foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        using var hive = RegistryKey.OpenBaseKey(rule.Hive, view);
                        using var key = hive.OpenSubKey(rule.SubKey, writable: true);
                        if (key == null)
                        {
                            items.Add(new CleanItemResult { Category = "Registry", Target = $"{rule.Hive}\\{rule.SubKey} ({view})", Tier = rule.Tier, Outcome = CleanOutcome.Missing, Detail = rule.Note });
                            continue;
                        }

                        if (rule.DeleteChildren)
                        {
                            try
                            {
                                string[] children = key.GetSubKeyNames();
                                if (children.Length == 0)
                                {
                                    items.Add(new CleanItemResult { Category = "Registry", Target = $"{rule.Hive}\\{rule.SubKey} ({view})", Tier = rule.Tier, Outcome = CleanOutcome.Skipped, Detail = "No child subkeys" });
                                    continue;
                                }

                                foreach (string child in children)
                                {
                                    ct.ThrowIfCancellationRequested();
                                    try
                                    {
                                        key.DeleteSubKeyTree(child, false);
                                        items.Add(new CleanItemResult { Category = "Registry", Target = $"{rule.Hive}\\{rule.SubKey}\\{child} ({view})", Tier = rule.Tier, Outcome = CleanOutcome.Deleted, Detail = rule.Note });
                                    }
                                    catch (Exception ex)
                                    {
                                        items.Add(new CleanItemResult { Category = "Registry", Target = $"{rule.Hive}\\{rule.SubKey}\\{child} ({view})", Tier = rule.Tier, Outcome = CleanOutcome.Failed, Detail = ex.Message });
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                items.Add(new CleanItemResult { Category = "Registry", Target = $"{rule.Hive}\\{rule.SubKey} ({view})", Tier = rule.Tier, Outcome = CleanOutcome.Failed, Detail = ex.Message });
                            }
                            continue;
                        }

                        if (rule.DeleteTree)
                        {
                            try
                            {
                                hive.DeleteSubKeyTree(rule.SubKey, false);
                                items.Add(new CleanItemResult { Category = "Registry", Target = $"{rule.Hive}\\{rule.SubKey} ({view})", Tier = rule.Tier, Outcome = CleanOutcome.Deleted, Detail = rule.Note });
                            }
                            catch (Exception ex)
                            {
                                items.Add(new CleanItemResult { Category = "Registry", Target = $"{rule.Hive}\\{rule.SubKey} ({view})", Tier = rule.Tier, Outcome = CleanOutcome.Failed, Detail = ex.Message });
                            }
                        }
                        else if (!string.IsNullOrEmpty(rule.ValueGlob))
                        {
                            string[] valueNames = key.GetValueNames();
                            string pattern = "^" + Regex.Escape(rule.ValueGlob).Replace("\\*", ".*") + "$";
                            var regex = new Regex(pattern, RegexOptions.IgnoreCase);
                            foreach (string vName in valueNames)
                            {
                                ct.ThrowIfCancellationRequested();
                                if (regex.IsMatch(vName))
                                {
                                    try
                                    {
                                        key.DeleteValue(vName, false);
                                        items.Add(new CleanItemResult { Category = "Registry", Target = $"{rule.Hive}\\{rule.SubKey}\\{vName} ({view})", Tier = rule.Tier, Outcome = CleanOutcome.Deleted, Detail = rule.Note });
                                    }
                                    catch (Exception ex)
                                    {
                                        items.Add(new CleanItemResult { Category = "Registry", Target = $"{rule.Hive}\\{rule.SubKey}\\{vName} ({view})", Tier = rule.Tier, Outcome = CleanOutcome.Failed, Detail = ex.Message });
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        items.Add(new CleanItemResult { Category = "Registry", Target = $"{rule.Hive}\\{rule.SubKey} ({view})", Tier = rule.Tier, Outcome = CleanOutcome.Failed, Detail = ex.Message });
                    }
                }
            }
        }

        private void ProcessCmdRules(CleanTier tier, CancellationToken ct, List<CleanItemResult> items)
        {
            foreach (var rule in _cmdRules)
            {
                ct.ThrowIfCancellationRequested();
                if ((int)rule.Tier > (int)tier) continue;

                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = rule.FileName,
                        Arguments = rule.Arguments,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };

                    using var proc = Process.Start(psi);
                    if (proc == null)
                    {
                        items.Add(new CleanItemResult { Category = "Command", Target = $"{rule.FileName} {rule.Arguments}", Tier = rule.Tier, Outcome = CleanOutcome.Failed, Detail = "Process start failed" });
                        continue;
                    }

                    string stdout = proc.StandardOutput.ReadToEnd();
                    string stderr = proc.StandardError.ReadToEnd();
                    string combinedOutput = (stdout + " " + stderr).Trim();

                    if (!proc.WaitForExit(15000))
                    {
                        try { proc.Kill(true); } catch { }
                        items.Add(new CleanItemResult { Category = "Command", Target = $"{rule.FileName} {rule.Arguments}", Tier = rule.Tier, Outcome = CleanOutcome.Failed, Detail = "Timeout" });
                        continue;
                    }

                    if (proc.ExitCode != 0 && rule.FileName.Equals("arp.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        // Idempotence: if the ARP cache was already empty, the desired end state is reached.
                        if (!ArpHasEntries())
                        {
                            items.Add(new CleanItemResult { Category = "Command", Target = $"{rule.FileName} {rule.Arguments}", Tier = rule.Tier, Outcome = CleanOutcome.Deleted, Detail = "No ARP entries to delete" });
                            continue;
                        }
                    }

                    if (proc.ExitCode != 0 && rule.FileName.Equals("nbtstat.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        string lower = combinedOutput.ToLowerInvariant();
                        bool netbtDisabledOrEmpty = string.IsNullOrEmpty(lower)
                            || lower.Contains("netbt")
                            || lower.Contains("no names")
                            || lower.Contains("failed to access")
                            || lower.Contains("disabled");
                        if (netbtDisabledOrEmpty)
                        {
                            items.Add(new CleanItemResult { Category = "Command", Target = $"{rule.FileName} {rule.Arguments}", Tier = rule.Tier, Outcome = CleanOutcome.Skipped, Detail = combinedOutput });
                            continue;
                        }
                    }

                    items.Add(new CleanItemResult
                    {
                        Category = "Command",
                        Target = $"{rule.FileName} {rule.Arguments}",
                        Tier = rule.Tier,
                        Outcome = proc.ExitCode == 0 ? CleanOutcome.Deleted : CleanOutcome.Failed,
                        Detail = rule.Note + (proc.ExitCode != 0 ? $" (exit={proc.ExitCode})" : "")
                    });
                }
                catch (Exception ex)
                {
                    items.Add(new CleanItemResult { Category = "Command", Target = $"{rule.FileName} {rule.Arguments}", Tier = rule.Tier, Outcome = CleanOutcome.Failed, Detail = ex.Message });
                }
            }
        }

        private static bool ArpHasEntries()
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "arp.exe",
                    Arguments = "-a",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var proc = Process.Start(psi);
                if (proc == null) return false;

                string output = proc.StandardOutput.ReadToEnd();
                if (!proc.WaitForExit(5000))
                {
                    try { proc.Kill(true); } catch { }
                    return false;
                }

                return Regex.IsMatch(output,
                    @"^\s*\d{1,3}(\.\d{1,3}){3}\s+([0-9a-fA-F]{2}[:-]){5}[0-9a-fA-F]{2}\s+(dynamic|static)\b",
                    RegexOptions.IgnoreCase | RegexOptions.Multiline);
            }
            catch
            {
                return false;
            }
        }

        private string ExpandVars(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            if (path.Contains("{GAMEDIR}", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(_gameDir))
            {
                return null;
            }

            string result = Environment.ExpandEnvironmentVariables(path);
            if (!string.IsNullOrEmpty(_gameDir) && result.Contains("{GAMEDIR}", StringComparison.OrdinalIgnoreCase))
            {
                result = result.Replace("{GAMEDIR}", _gameDir, StringComparison.OrdinalIgnoreCase);
            }
            return result;
        }

        private bool IsProtectedPath(string filePath)
        {
            try
            {
                string full = Path.GetFullPath(filePath);
                string outRoot = Path.GetFullPath(_outDir)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (full.StartsWith(outRoot, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (!string.IsNullOrEmpty(_gameDir))
                {
                    string gameRoot = Path.GetFullPath(_gameDir)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    if (full.StartsWith(gameRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        string ext = Path.GetExtension(full).ToLowerInvariant();
                        if (ext is ".exe" or ".dll" or ".pak" or ".ucas" or ".utoc")
                        {
                            return true;
                        }

                        if (Array.Exists(ProtectedAssetExtensions, allowed => string.Equals(allowed, ext, StringComparison.OrdinalIgnoreCase)))
                        {
                            return true;
                        }

                        string fileName = Path.GetFileName(full).ToLowerInvariant();
                        if (fileName == "easyanticheat.sys" || fileName == "easyanticheat_setup.exe")
                        {
                            return true;
                        }
                    }
                }
            }
            catch
            {
                return false;
            }
            return false;
        }

        private void StripAttributes(string filePath)
        {
            try
            {
                FileAttributes attrs = File.GetAttributes(filePath);
                if ((attrs & FileAttributes.ReadOnly) != 0 || (attrs & FileAttributes.Hidden) != 0 || (attrs & FileAttributes.System) != 0)
                {
                    File.SetAttributes(filePath, FileAttributes.Normal);
                }
            }
            catch
            {
                // Per-file failure is handled by the caller's delete/move try.
            }
        }

        public static string FormatReport(CleanReport report)
        {
            if (report == null) return "[DeepClean] No report";

            var sb = new StringBuilder();
            sb.AppendLine(report.SummaryLine);

            var categories = report.Items
                .GroupBy(i => i.Category)
                .OrderBy(g => g.Key);

            foreach (var cat in categories)
            {
                int ok = cat.Count(i => i.Outcome == CleanOutcome.Deleted || i.Outcome == CleanOutcome.Quarantined);
                int fail = cat.Count(i => i.Outcome == CleanOutcome.Failed);
                int skip = cat.Count(i => i.Outcome == CleanOutcome.Skipped);
                int miss = cat.Count(i => i.Outcome == CleanOutcome.Missing);
                sb.AppendLine($"  {cat.Key}: OK={ok} FAIL={fail} SKIP={skip} MISS={miss}");

                foreach (var item in cat.Where(i => i.Outcome == CleanOutcome.Failed))
                {
                    sb.AppendLine($"    FAIL: {item.Target} -> {item.Detail}");
                }
            }

            return sb.ToString();
        }
    }
}