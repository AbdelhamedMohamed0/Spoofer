using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace FullHWIDTempEngine
{
    public sealed class LiveFieldSnapshot
    {
        public string Category { get; init; }
        public string Field { get; init; }
        public string Value { get; init; }
        public string Detail { get; init; }
        public bool IsError { get; init; }
    }

    public sealed class LiveSystemSnapshot
    {
        public DateTime CapturedAtUtc { get; init; } = DateTime.UtcNow;
        public List<LiveFieldSnapshot> Fields { get; } = new();
    }

    public sealed class LiveDiffItem
    {
        public string Category { get; init; }
        public string Field { get; init; }
        public string Before { get; init; }
        public string After { get; init; }
        public bool HasBaseline { get; init; }
        public bool Changed { get; init; }
        public string Reason { get; init; }
    }

    public sealed class LiveDiffReport
    {
        public List<LiveDiffItem> Items { get; } = new();
        public int ChangedCount => Items.Count(i => i.HasBaseline && i.Changed);
        public int UnchangedCount => Items.Count(i => i.HasBaseline && !i.Changed);
        public int NoBaselineCount => Items.Count(i => !i.HasBaseline);
        public int TotalCount => Items.Count;

        public string SummaryLine =>
            $"{ChangedCount} changed / {UnchangedCount} unchanged / {NoBaselineCount} no baseline";

        public List<AuditEntry> ToAuditEntries()
        {
            return Items.Select(i => new AuditEntry
            {
                Category = i.Category,
                Field = i.Field,
                Before = i.Before,
                After = i.After,
                Status = !i.HasBaseline ? "NO BASELINE" : (i.Changed ? "CHANGED" : "UNCHANGED"),
                Detail = i.Reason
            }).ToList();
        }

        public string FormatReportText()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"=== READ-ONLY LIVE VERIFICATION DIFF ({SummaryLine}) ===");
            foreach (var item in Items)
            {
                if (!item.HasBaseline)
                {
                    string suffix = string.IsNullOrWhiteSpace(item.Reason) ? string.Empty : $" ({item.Reason})";
                    sb.AppendLine($"[NO BASELINE]    [{item.Category}] {item.Field}: {item.After}{suffix}");
                }
                else if (item.Changed)
                {
                    sb.AppendLine($"[CHANGED]        [{item.Category}] {item.Field}: {item.Before} -> {item.After}");
                }
                else
                {
                    string suffix = string.IsNullOrWhiteSpace(item.Reason) ? string.Empty : $" ({item.Reason})";
                    sb.AppendLine($"[UNCHANGED]      [{item.Category}] {item.Field}: {item.After}{suffix}");
                }
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// Strictly read-only live scanner querying documented Windows WMI, Win32 API,
    /// and Registry sources with bounded timeouts and safe resource cleanup.
    /// Comparisons emit [CHANGED] or [UNCHANGED] only when a trustworthy baseline
    /// exists; otherwise they emit [NO BASELINE].
    /// </summary>
    public static class LiveSystemVerifier
    {
        private static readonly TimeSpan DefaultWmiTimeout = TimeSpan.FromSeconds(8);

        public static LiveSystemSnapshot Capture()
        {
            var snap = new LiveSystemSnapshot();
            CaptureSystemAndOs(snap);
            CaptureCpu(snap);
            CaptureSmbios(snap);
            CaptureDisksAndPhysicalMedia(snap);
            CaptureVolumes(snap);
            CaptureNetworkAdapters(snap);
            CaptureMonitors(snap);
            return snap;
        }

        public static LiveDiffReport Diff(LiveSystemSnapshot before, LiveSystemSnapshot after)
        {
            var report = new LiveDiffReport();
            bool hasBeforeSnapshot = before != null && before.Fields.Count > 0;

            var beforeMap = new Dictionary<string, LiveFieldSnapshot>(StringComparer.OrdinalIgnoreCase);
            if (hasBeforeSnapshot)
            {
                foreach (var f in before.Fields)
                {
                    string key = MakeKey(f.Category, f.Field);
                    if (!beforeMap.ContainsKey(key)) beforeMap[key] = f;
                }
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (after != null)
            {
                foreach (var a in after.Fields)
                {
                    string key = MakeKey(a.Category, a.Field);
                    if (!seen.Add(key)) continue;

                    string afterVal = a.Value ?? "(absent)";
                    bool foundBaseline = hasBeforeSnapshot && beforeMap.TryGetValue(key, out var b);
                    bool trustworthyBaseline = foundBaseline &&
                                               !IsUntrustworthyValue(beforeMap[key]) &&
                                               !IsUntrustworthyValue(a);

                    if (!trustworthyBaseline)
                    {
                        string noBaselineReason = !hasBeforeSnapshot
                            ? "No baseline snapshot provided"
                            : (!foundBaseline
                                ? "Field absent from baseline snapshot"
                                : "Baseline or current query returned an error/timeout");

                        report.Items.Add(new LiveDiffItem
                        {
                            Category = a.Category,
                            Field = a.Field,
                            Before = foundBaseline ? (beforeMap[key].Value ?? "(absent)") : "(no baseline)",
                            After = afterVal,
                            HasBaseline = false,
                            Changed = false,
                            Reason = noBaselineReason
                        });
                        continue;
                    }

                    string beforeVal = beforeMap[key].Value ?? "(absent)";
                    bool changed = !string.Equals(beforeVal, afterVal, StringComparison.OrdinalIgnoreCase);

                    report.Items.Add(new LiveDiffItem
                    {
                        Category = a.Category,
                        Field = a.Field,
                        Before = beforeVal,
                        After = afterVal,
                        HasBaseline = true,
                        Changed = changed,
                        Reason = changed ? "Observed value differs from baseline" : "Matches baseline"
                    });
                }
            }

            if (hasBeforeSnapshot)
            {
                foreach (var b in before.Fields)
                {
                    string key = MakeKey(b.Category, b.Field);
                    if (seen.Contains(key)) continue;

                    bool trustworthyBefore = !IsUntrustworthyValue(b);
                    report.Items.Add(new LiveDiffItem
                    {
                        Category = b.Category,
                        Field = b.Field,
                        Before = b.Value ?? "(absent)",
                        After = "(absent)",
                        HasBaseline = trustworthyBefore,
                        Changed = trustworthyBefore && !string.Equals(b.Value, "(absent)", StringComparison.OrdinalIgnoreCase),
                        Reason = trustworthyBefore
                            ? "Field no longer present in current snapshot"
                            : "Baseline query failed; comparison unavailable"
                    });
                }
            }

            return report;
        }

        private static bool IsUntrustworthyValue(LiveFieldSnapshot field)
        {
            if (field == null || field.IsError) return true;
            string v = field.Value ?? string.Empty;
            return v.StartsWith("(error:", StringComparison.OrdinalIgnoreCase) ||
                   v.StartsWith("(timeout:", StringComparison.OrdinalIgnoreCase);
        }

        #region Read-Only Live Scanners

        private static void CaptureSystemAndOs(LiveSystemSnapshot snap)
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                AddReg(snap, hklm, "System", "MachineGuid", @"SOFTWARE\Microsoft\Cryptography", "MachineGuid");
                AddReg(snap, hklm, "System", "MachineId", @"SOFTWARE\Microsoft\SQMClient", "MachineId");
                AddReg(snap, hklm, "System", "HwProfileGuid", @"SYSTEM\CurrentControlSet\Control\IDConfigDB\Hardware Profiles\0001", "HwProfileGuid");
                AddReg(snap, hklm, "System", "ActiveComputerName", @"SYSTEM\CurrentControlSet\Control\ComputerName\ActiveComputerName", "ComputerName");
                AddReg(snap, hklm, "System", "ComputerName", @"SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName", "ComputerName");
                AddReg(snap, hklm, "System", "Hostname", @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters", "Hostname");
                AddReg(snap, hklm, "System", "NV Hostname", @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters", "NV Hostname");
                AddReg(snap, hklm, "System", "ProductId", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductId");
                AddReg(snap, hklm, "System", "InstallDate", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "InstallDate");
                AddReg(snap, hklm, "System", "InstallTime", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "InstallTime");
                AddReg(snap, hklm, "System", "ProductName", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName");
                AddReg(snap, hklm, "System", "DisplayVersion", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion");
                AddReg(snap, hklm, "System", "CurrentBuildNumber", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber");
            }
            catch (Exception ex)
            {
                AddErrorField(snap, "System", "Registry HKLM", ex.Message);
            }
        }

        private static void CaptureCpu(LiveSystemSnapshot snap)
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                AddReg(snap, hklm, "CPU", @"Registry Core 0 ProcessorNameString", @"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString");
            }
            catch (Exception ex)
            {
                AddErrorField(snap, "CPU", "Registry Core 0", ex.Message);
            }

            var (rows, error) = QueryWmiBounded(
                null,
                "SELECT DeviceID, Name, ProcessorId FROM Win32_Processor",
                new[] { "DeviceID", "Name", "ProcessorId" },
                DefaultWmiTimeout);

            if (error != null)
            {
                AddErrorField(snap, "CPU", "Win32_Processor", error);
                return;
            }

            if (rows.Count == 0)
            {
                AddField(snap, "CPU", "Win32_Processor", "(empty)");
                return;
            }

            int idx = 0;
            foreach (var row in rows)
            {
                idx++;
                string dev = row["DeviceID"];
                string label = string.IsNullOrWhiteSpace(dev) ? $"CPU{idx}" : dev;
                AddField(snap, "CPU", $"Win32_Processor ({label}) Name", row["Name"]);
                AddField(snap, "CPU", $"Win32_Processor ({label}) ProcessorId", row["ProcessorId"]);
            }
        }

        private static void CaptureSmbios(LiveSystemSnapshot snap)
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                foreach (string field in SmbiosTempEngine.HardwareBiosFields)
                {
                    AddReg(snap, hklm, "SMBIOS", $"BIOS Hive {field}", SmbiosTempEngine.HardwareBiosPath, field);
                }
                foreach (string field in SmbiosTempEngine.SystemInfoFields)
                {
                    AddReg(snap, hklm, "SMBIOS", $"SystemInfo {field}", SmbiosTempEngine.SystemInfoPath, field);
                }
            }
            catch (Exception ex)
            {
                AddErrorField(snap, "SMBIOS", "BIOS Hive", ex.Message);
            }

            QueryWmiFields(snap, "SMBIOS", "Win32_ComputerSystemProduct", new[]
            {
                ("System UUID", "UUID"),
                ("System Serial (IdentifyingNumber)", "IdentifyingNumber"),
                ("System Name", "Name"),
                ("System Vendor", "Vendor")
            });

            QueryWmiFields(snap, "SMBIOS", "Win32_BaseBoard", new[]
            {
                ("Baseboard SerialNumber", "SerialNumber"),
                ("Baseboard Product", "Product"),
                ("Baseboard Manufacturer", "Manufacturer")
            });

            QueryWmiFields(snap, "SMBIOS", "Win32_BIOS", new[]
            {
                ("BIOS SerialNumber", "SerialNumber"),
                ("BIOS SMBIOSBIOSVersion", "SMBIOSBIOSVersion")
            });

            QueryWmiFields(snap, "SMBIOS", "Win32_SystemEnclosure", new[]
            {
                ("Chassis SerialNumber", "SerialNumber"),
                ("Chassis SMBIOSAssetTag", "SMBIOSAssetTag")
            });
        }

        private static void CaptureDisksAndPhysicalMedia(LiveSystemSnapshot snap)
        {
            var (diskRows, diskErr) = QueryWmiBounded(
                null,
                "SELECT Index, DeviceID, Model, SerialNumber FROM Win32_DiskDrive",
                new[] { "Index", "DeviceID", "Model", "SerialNumber" },
                DefaultWmiTimeout);

            if (diskErr != null)
            {
                AddErrorField(snap, "Disk", "Win32_DiskDrive", diskErr);
            }
            else if (diskRows.Count == 0)
            {
                AddField(snap, "Disk", "Win32_DiskDrive", "(empty)");
            }
            else
            {
                var ordered = diskRows
                    .Select((r, i) => (
                        Index: int.TryParse(r["Index"], out int parsed) ? parsed : i,
                        Model: r["Model"],
                        Serial: r["SerialNumber"]))
                    .OrderBy(x => x.Index);

                foreach (var d in ordered)
                {
                    AddField(snap, "Disk", $"Disk {d.Index} Model", d.Model);
                    AddField(snap, "Disk", $"Disk {d.Index} SerialNumber", d.Serial);
                }
            }

            var (pmRows, pmErr) = QueryWmiBounded(
                null,
                "SELECT Tag, SerialNumber FROM Win32_PhysicalMedia",
                new[] { "Tag", "SerialNumber" },
                DefaultWmiTimeout);

            if (pmErr != null)
            {
                AddErrorField(snap, "PhysicalMedia", "Win32_PhysicalMedia", pmErr);
            }
            else
            {
                int idx = 0;
                foreach (var row in pmRows.OrderBy(r => r["Tag"], StringComparer.OrdinalIgnoreCase))
                {
                    string tag = row["Tag"];
                    string serial = row["SerialNumber"];
                    if (string.IsNullOrWhiteSpace(tag) && string.IsNullOrWhiteSpace(serial)) continue;
                    idx++;
                    AddField(snap, "PhysicalMedia", $"PhysicalMedia {idx} ({tag})", serial);
                }

                if (idx == 0)
                {
                    AddField(snap, "PhysicalMedia", "Win32_PhysicalMedia", "(empty)");
                }
            }
        }

        private static void CaptureVolumes(LiveSystemSnapshot snap)
        {
            var seenDrives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                foreach (var v in VolumeSerialEngine.EnumerateFixedVolumes())
                {
                    seenDrives.Add(v.VolumeRoot);
                    string formatted = VolumeSerialEngine.FormatSerial32(v.Serial32);
                    AddField(snap, "Volume", $"{v.VolumeRoot} ({v.FileSystem})", formatted);
                }
            }
            catch (Exception ex)
            {
                AddErrorField(snap, "Volume", "Win32 Fixed Volumes", ex.Message);
            }

            var (wmiVols, wmiErr) = QueryWmiBounded(
                null,
                "SELECT DeviceID, FileSystem, VolumeSerialNumber FROM Win32_LogicalDisk WHERE DriveType=3",
                new[] { "DeviceID", "FileSystem", "VolumeSerialNumber" },
                DefaultWmiTimeout);

            if (wmiErr != null)
            {
                AddErrorField(snap, "Volume", "Win32_LogicalDisk", wmiErr);
                return;
            }

            foreach (var row in wmiVols.OrderBy(r => r["DeviceID"], StringComparer.OrdinalIgnoreCase))
            {
                string dev = row["DeviceID"];
                if (!string.IsNullOrWhiteSpace(dev) && !seenDrives.Contains(dev))
                {
                    AddField(snap, "Volume", $"{dev} ({row["FileSystem"]})", row["VolumeSerialNumber"]);
                }
            }
        }

        private static void CaptureNetworkAdapters(LiveSystemSnapshot snap)
        {
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                                n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                    .OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase))
                {
                    string mac = nic.GetPhysicalAddress()?.ToString();
                    string display = string.IsNullOrWhiteSpace(mac) || mac == "000000000000"
                        ? $"{nic.OperationalStatus} | MAC=(none)"
                        : $"{nic.OperationalStatus} | MAC={mac}";
                    AddField(snap, "Network", $"Adapter {nic.Name} ({nic.Description})", display);
                }
            }
            catch (Exception ex)
            {
                AddErrorField(snap, "Network", "NetworkInterface", ex.Message);
            }

            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var netRoot = hklm.OpenSubKey(RealUserModeEngine.NetClassBasePath, writable: false);
                if (netRoot != null)
                {
                    int totalAdapters = 0;
                    int withNetworkAddress = 0;

                    var numericKeys = netRoot.GetSubKeyNames()
                        .Where(n => !string.IsNullOrEmpty(n) && n.All(char.IsDigit))
                        .OrderBy(n => int.TryParse(n, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : int.MaxValue)
                        .ToList();

                    foreach (string sub in numericKeys)
                    {
                        using var sk = netRoot.OpenSubKey(sub, writable: false);
                        if (sk == null) continue;
                        string desc = sk.GetValue("DriverDesc")?.ToString() ?? string.Empty;
                        string cfgId = sk.GetValue("NetCfgInstanceId")?.ToString() ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(desc) && string.IsNullOrWhiteSpace(cfgId)) continue;

                        totalAdapters++;
                        string labelDesc = !string.IsNullOrWhiteSpace(desc) ? desc.Trim() : cfgId.Trim();
                        string netAddrRaw = sk.GetValue("NetworkAddress")?.ToString()?.Trim();
                        string formattedMac = FormatMacColon(netAddrRaw);
                        if (!string.IsNullOrWhiteSpace(netAddrRaw))
                        {
                            withNetworkAddress++;
                            AddField(snap, "Network", $"Reg [{sub}] {labelDesc}",
                                !string.IsNullOrEmpty(formattedMac) ? formattedMac : netAddrRaw);
                        }
                        else
                        {
                            AddField(snap, "Network", $"Reg [{sub}] {labelDesc}", "(absent)");
                        }
                    }

                    AddField(snap, "Network", "Registry NetClass Summary",
                        $"{withNetworkAddress}/{totalAdapters} slots have NetworkAddress set");
                }
            }
            catch (Exception ex)
            {
                AddErrorField(snap, "Network", "Registry NetClass", ex.Message);
            }
        }

        private static void CaptureMonitors(LiveSystemSnapshot snap)
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var dispRoot = hklm.OpenSubKey(RealUserModeEngine.DisplayEnumBasePath, writable: false);
                if (dispRoot != null)
                {
                    int monIdx = 0;
                    foreach (string hwId in dispRoot.GetSubKeyNames().OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                    {
                        using var hwKey = dispRoot.OpenSubKey(hwId, writable: false);
                        if (hwKey == null) continue;
                        foreach (string inst in hwKey.GetSubKeyNames().OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                        {
                            using var dpKey = hwKey.OpenSubKey($@"{inst}\Device Parameters", writable: false);
                            if (dpKey == null) continue;

                            byte[] overrideBlock0 = null;
                            using (var overrideSubKey = dpKey.OpenSubKey("EDID_OVERRIDE", writable: false))
                            {
                                overrideBlock0 = overrideSubKey?.GetValue("0") as byte[];
                            }

                            byte[] edidBlob = dpKey.GetValue("EDID") as byte[];
                            bool hasOverrideBlock0 = overrideBlock0 != null && overrideBlock0.Length >= 128;
                            byte[] activeBlob = hasOverrideBlock0 ? overrideBlock0 : edidBlob;
                            if (activeBlob == null || activeBlob.Length < 128) continue;

                            monIdx++;
                            string tag = hasOverrideBlock0 ? @"EDID_OVERRIDE\0" : "EDID";
                            AddField(snap, "Monitor", $"Monitor {monIdx} Reg ({hwId}\\{inst})", $"{tag}: {SummarizeEdid(activeBlob)}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AddErrorField(snap, "Monitor", "Registry DISPLAY", ex.Message);
            }

            var (wmiRows, wmiErr) = QueryWmiBoundedRaw(
                @"root\wmi",
                "SELECT InstanceName, SerialNumberID FROM WmiMonitorID",
                new[] { "InstanceName", "SerialNumberID" },
                DefaultWmiTimeout);

            if (wmiErr != null)
            {
                AddErrorField(snap, "Monitor", "WmiMonitorID", wmiErr);
                return;
            }

            int wmiIdx = 0;
            foreach (var row in wmiRows.OrderBy(r => r["InstanceName"]?.ToString() ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            {
                wmiIdx++;
                string inst = row["InstanceName"]?.ToString()?.Trim() ?? $"Monitor{wmiIdx}";
                string sn = DecodeWmiUInt16String(row["SerialNumberID"]);
                AddField(
                    snap,
                    "Monitor",
                    $"Monitor {wmiIdx} WmiMonitorID ({inst})",
                    string.IsNullOrWhiteSpace(sn) ? "(empty)" : sn);
            }

            if (wmiIdx == 0)
            {
                AddField(snap, "Monitor", "WmiMonitorID", "(none reported)");
            }
        }

        #endregion

        #region Bounded WMI & Formatting Helpers

        private static void QueryWmiFields(
            LiveSystemSnapshot snap,
            string category,
            string wmiClass,
            (string Label, string Property)[] props)
        {
            string select = string.Join(", ", props.Select(p => p.Property));
            var (rows, error) = QueryWmiBounded(
                null,
                $"SELECT {select} FROM {wmiClass}",
                props.Select(p => p.Property).ToArray(),
                DefaultWmiTimeout);

            if (error != null)
            {
                AddErrorField(snap, category, wmiClass, error);
                return;
            }

            if (rows.Count == 0)
            {
                foreach (var (label, _) in props) AddField(snap, category, label, "(empty)");
                return;
            }

            var first = rows[0];
            foreach (var (label, prop) in props)
            {
                AddField(snap, category, label, first[prop]);
            }
        }

        private static (List<Dictionary<string, string>> Rows, string Error) QueryWmiBounded(
            string scopePath,
            string query,
            string[] properties,
            TimeSpan timeout)
        {
            var (rawRows, error) = QueryWmiBoundedRaw(scopePath, query, properties, timeout);
            if (error != null)
            {
                return (new List<Dictionary<string, string>>(), error);
            }

            var strRows = new List<Dictionary<string, string>>(rawRows.Count);
            foreach (var raw in rawRows)
            {
                var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string p in properties)
                {
                    d[p] = raw.TryGetValue(p, out object val) ? (val?.ToString()?.Trim() ?? string.Empty) : string.Empty;
                }
                strRows.Add(d);
            }

            return (strRows, null);
        }

        private static (List<Dictionary<string, object>> Rows, string Error) QueryWmiBoundedRaw(
            string scopePath,
            string query,
            string[] properties,
            TimeSpan timeout)
        {
            var task = Task.Run(() =>
            {
                var result = new List<Dictionary<string, object>>();
                var options = new System.Management.EnumerationOptions
                {
                    Timeout = timeout,
                    ReturnImmediately = true,
                    Rewindable = false
                };

                ManagementScope scope = string.IsNullOrWhiteSpace(scopePath)
                    ? new ManagementScope(@"\\.\root\cimv2")
                    : new ManagementScope(scopePath);
                scope.Options.Timeout = timeout;
                scope.Connect();

                using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(query), options);
                using ManagementObjectCollection collection = searcher.Get();
                foreach (ManagementBaseObject mbo in collection)
                {
                    using (mbo)
                    {
                        var row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                        foreach (string prop in properties)
                        {
                            try { row[prop] = mbo[prop]; }
                            catch { row[prop] = null; }
                        }
                        result.Add(row);
                    }
                }

                return result;
            });

            try
            {
                if (!task.Wait(timeout))
                {
                    return (new List<Dictionary<string, object>>(), $"WMI query timed out after {(int)timeout.TotalMilliseconds}ms");
                }

                return (task.Result, null);
            }
            catch (AggregateException aex)
            {
                Exception inner = aex.Flatten().InnerExceptions.FirstOrDefault() ?? aex;
                return (new List<Dictionary<string, object>>(), inner.Message);
            }
            catch (Exception ex)
            {
                return (new List<Dictionary<string, object>>(), ex.Message);
            }
        }

        private static void AddReg(
            LiveSystemSnapshot snap,
            RegistryKey hklm,
            string category,
            string label,
            string keyPath,
            string valueName)
        {
            try
            {
                using var key = hklm.OpenSubKey(keyPath, writable: false);
                object raw = key?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (raw == null)
                {
                    AddField(snap, category, label, "(absent)");
                    return;
                }

                RegistryValueKind kind = key.GetValueKind(valueName);
                string formatted = kind switch
                {
                    RegistryValueKind.DWord => unchecked((uint)Convert.ToInt32(raw, CultureInfo.InvariantCulture)).ToString(CultureInfo.InvariantCulture),
                    RegistryValueKind.QWord => Convert.ToInt64(raw, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
                    _ => raw.ToString()
                };
                AddField(snap, category, label, formatted);
            }
            catch (Exception ex)
            {
                AddErrorField(snap, category, label, ex.Message);
            }
        }

        private static void AddField(LiveSystemSnapshot snap, string category, string field, string value, string detail = null)
        {
            snap.Fields.Add(new LiveFieldSnapshot
            {
                Category = category,
                Field = field,
                Value = string.IsNullOrWhiteSpace(value) ? "(empty)" : value.Trim(),
                Detail = detail,
                IsError = false
            });
        }

        private static void AddErrorField(LiveSystemSnapshot snap, string category, string field, string errorMessage)
        {
            bool isTimeout = !string.IsNullOrWhiteSpace(errorMessage) &&
                             errorMessage.Contains("timed out", StringComparison.OrdinalIgnoreCase);
            string prefix = isTimeout ? "timeout" : "error";
            snap.Fields.Add(new LiveFieldSnapshot
            {
                Category = category,
                Field = field,
                Value = $"({prefix}: {errorMessage})",
                Detail = errorMessage,
                IsError = true
            });
        }

        private static string DecodeWmiUInt16String(object raw)
        {
            if (raw == null) return string.Empty;
            if (raw is ushort[] ushorts)
            {
                return DecodeWmiCodePoints(ushorts);
            }

            if (raw is Array arr)
            {
                var codes = new List<ushort>(arr.Length);
                foreach (object item in arr)
                {
                    if (item == null) continue;
                    try
                    {
                        codes.Add(Convert.ToUInt16(item, CultureInfo.InvariantCulture));
                    }
                    catch
                    {
                        // Ignore malformed element
                    }
                }
                return DecodeWmiCodePoints(codes);
            }

            return string.Empty;
        }

        private static string DecodeWmiCodePoints(IEnumerable<ushort> codes)
        {
            var sb = new StringBuilder();
            foreach (ushort code in codes)
            {
                if (code == 0) break;
                if (code >= 0x20 && code <= 0x7E) sb.Append((char)code);
            }
            return sb.ToString().Trim();
        }

        private static string SummarizeEdid(byte[] edid)
        {
            uint idSerial = BitConverter.ToUInt32(edid, 12);
            string descSerial = null;
            foreach (int offset in new[] { 54, 72, 90, 108 })
            {
                if (offset + 18 <= edid.Length &&
                    edid[offset] == 0x00 && edid[offset + 1] == 0x00 &&
                    edid[offset + 2] == 0x00 && edid[offset + 3] == 0xFF && edid[offset + 4] == 0x00)
                {
                    var sb = new StringBuilder();
                    for (int i = 5; i < 18; i++)
                    {
                        byte b = edid[offset + i];
                        if (b == 0x0A || b == 0x00) break;
                        if (b >= 0x20 && b <= 0x7E) sb.Append((char)b);
                    }
                    descSerial = sb.ToString().Trim();
                    break;
                }
            }
            return string.IsNullOrEmpty(descSerial)
                ? $"ID=0x{idSerial:X8} CS=0x{edid[127]:X2}"
                : $"ID=0x{idSerial:X8} SN={descSerial} CS=0x{edid[127]:X2}";
        }

        private static string FormatMacColon(string raw)
        {
            string norm = RealUserModeEngine.NormalizeMacHex(raw);
            if (norm.Length != 12) return string.Empty;
            return string.Join(":", Enumerable.Range(0, 6).Select(i => norm.Substring(i * 2, 2)));
        }

        private static string MakeKey(string category, string field) => $"{category}|{field}";

        #endregion
    }
}
