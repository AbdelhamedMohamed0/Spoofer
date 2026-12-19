using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace FullHWIDTempEngine
{
    public sealed class UserModeOperationResult
    {
        public bool Succeeded => FailedCount == 0;
        public int AppliedCount { get; set; }
        public int SkippedCount { get; set; }
        public int FailedCount { get; set; }
        public List<AuditEntry> Entries { get; } = new();
        public List<string> Logs { get; } = new();
    }

    /// <summary>
    /// Neutralized user-mode module. All registry, CPU, NIC MAC, and monitor
    /// EDID mutation paths have been removed. Only read-only inspection helpers
    /// consumed by LiveSystemVerifier remain.
    /// </summary>
    public sealed class RealUserModeEngine
    {
        public const string NetClassGuid = "{4d36e972-e325-11ce-bfc1-08002be10318}";
        public const string NetClassBasePath = @"SYSTEM\CurrentControlSet\Control\Class\" + NetClassGuid;
        public const string DisplayEnumBasePath = @"SYSTEM\CurrentControlSet\Enum\DISPLAY";
        internal static readonly Dictionary<string, string> LastAppliedHyperVMacs = new(StringComparer.OrdinalIgnoreCase);

        public RealUserModeEngine(BackupStore backupStore = null, Action<string> logCallback = null)
        {
            _ = backupStore;
            _ = logCallback;
        }

        public UserModeOperationResult Apply()
        {
            var result = new UserModeOperationResult { SkippedCount = 1 };
            result.Logs.Add("[RealUserModeEngine] Registry and hardware-identifier modifications are disabled.");
            return result;
        }

        public UserModeOperationResult Revert()
        {
            var result = new UserModeOperationResult { SkippedCount = 1 };
            result.Logs.Add("[RealUserModeEngine] Registry and hardware-identifier modifications are disabled.");
            return result;
        }

        internal static string FindNetClassSubkeyForAdapter(string interfaceGuid, string pnpDeviceId)
        {
            if (string.IsNullOrWhiteSpace(interfaceGuid) && string.IsNullOrWhiteSpace(pnpDeviceId))
                return null;

            string normGuid = NormalizeGuidToken(interfaceGuid);
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var netRoot = hklm.OpenSubKey(NetClassBasePath, writable: false);
                if (netRoot == null) return null;

                foreach (string sub in netRoot.GetSubKeyNames()
                    .Where(n => n.Length == 4 && n.All(char.IsDigit))
                    .OrderBy(n => n, StringComparer.Ordinal))
                {
                    using var sk = netRoot.OpenSubKey(sub, writable: false);
                    if (sk == null) continue;

                    string cfgId = sk.GetValue("NetCfgInstanceId")?.ToString();
                    if (!string.IsNullOrWhiteSpace(normGuid) &&
                        string.Equals(NormalizeGuidToken(cfgId), normGuid, StringComparison.OrdinalIgnoreCase))
                    {
                        return sub;
                    }

                    string devInst = sk.GetValue("DeviceInstanceID")?.ToString();
                    if (!string.IsNullOrWhiteSpace(pnpDeviceId) &&
                        !string.IsNullOrWhiteSpace(devInst) &&
                        string.Equals(devInst.Trim(), pnpDeviceId.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        return sub;
                    }
                }
            }
            catch
            {
                // Best-effort read-only lookup
            }

            return null;
        }

        internal static string NormalizeMacHex(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string clean = raw.Replace("-", string.Empty).Replace(":", string.Empty).Replace(" ", string.Empty).Trim().ToUpperInvariant();
            return Regex.IsMatch(clean, "^[0-9A-F]{12}$") ? clean : string.Empty;
        }

        internal static (int ExitCode, string StdOut, string StdErr) RunPowerShellScript(string script, int timeoutMs)
        {
            string silencedScript = "$ProgressPreference = 'SilentlyContinue'; " + (script ?? string.Empty);
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(silencedScript));
            return RunHiddenProcess(
                "powershell.exe",
                $"-NoProfile -NonInteractive -EncodedCommand {encoded}",
                timeoutMs);
        }

        internal static (int ExitCode, string StdOut, string StdErr) RunHiddenProcess(string fileName, string arguments, int timeoutMs)
        {
            // Enforce a bounded timeout (1s..15s) so callers never wait indefinitely.
            int effectiveTimeout = timeoutMs > 0 ? Math.Clamp(timeoutMs, 1000, 15000) : 8000;
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            try
            {
                using var proc = Process.Start(psi);
                if (proc == null) return (-1, string.Empty, "Process failed to start");

                Task<string> outTask = proc.StandardOutput.ReadToEndAsync();
                Task<string> errTask = proc.StandardError.ReadToEndAsync();

                if (!proc.WaitForExit(effectiveTimeout))
                {
                    try
                    {
                        if (!proc.HasExited)
                        {
                            proc.Kill(entireProcessTree: true);
                            proc.WaitForExit(1000);
                        }
                    }
                    catch
                    {
                        // Best-effort process cleanup
                    }

                    string partialOut = SafeReadTask(outTask, 500);
                    return (-2, partialOut, $"Timed out after {effectiveTimeout}ms");
                }

                string stdout = SafeReadTask(outTask, 1000);
                string stderr = SafeReadTask(errTask, 1000);
                return (proc.ExitCode, stdout, stderr);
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

        private static string NormalizeGuidToken(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            return raw.Trim().Trim('{', '}').ToUpperInvariant();
        }
    }
}
