using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace FullHWIDTempEngine
{
    public sealed record HardwareIdentityRow(string Label, string Value, string RightMeta);

    public sealed class HardwareIdentitySection
    {
        public string Name { get; }
        public IReadOnlyList<HardwareIdentityRow> Rows { get; }

        public HardwareIdentitySection(string name, IReadOnlyList<HardwareIdentityRow> rows)
        {
            Name = name ?? string.Empty;
            Rows = rows ?? Array.Empty<HardwareIdentityRow>();
        }
    }

    public sealed class HardwareIdentitySnapshot
    {
        public static readonly string[] OrderedSectionNames =
        {
            "Disks",
            "SMBIOS",
            "Network",
            "System",
            "Volumes",
            "Monitor"
        };

        public DateTime CapturedAtUtc { get; }
        public IReadOnlyList<HardwareIdentitySection> Sections { get; }
        public IReadOnlyList<string> Diagnostics { get; }
        public int TotalValueCount { get; }

        public HardwareIdentitySnapshot(
            DateTime capturedAtUtc,
            IReadOnlyList<HardwareIdentitySection> sections,
            IReadOnlyList<string> diagnostics)
        {
            CapturedAtUtc = capturedAtUtc;
            Sections = sections ?? Array.Empty<HardwareIdentitySection>();
            Diagnostics = diagnostics ?? Array.Empty<string>();
            TotalValueCount = Sections.Sum(s => s.Rows.Count);
        }

        public string FormatFixedWidthReport()
        {
            var sb = new StringBuilder(4096);
            int maxLabel = 24;
            int maxValue = 32;

            foreach (HardwareIdentitySection section in Sections)
            {
                foreach (HardwareIdentityRow row in section.Rows)
                {
                    if (!string.IsNullOrEmpty(row.Label))
                    {
                        maxLabel = Math.Max(maxLabel, Math.Min(36, row.Label.Length));
                    }
                    if (!string.IsNullOrEmpty(row.Value))
                    {
                        maxValue = Math.Max(maxValue, Math.Min(56, row.Value.Length));
                    }
                }
            }

            sb.AppendLine($"FullHWIDTempEngine - Hardware Identity ({CapturedAtUtc:yyyy-MM-dd HH:mm:ss} UTC)");
            sb.AppendLine($"Summary: {TotalValueCount} values across {Sections.Count} sections");
            sb.AppendLine();

            foreach (HardwareIdentitySection section in Sections)
            {
                sb.AppendLine($"[{section.Name}]");
                if (section.Rows.Count == 0)
                {
                    sb.AppendLine("  (none)");
                    sb.AppendLine();
                    continue;
                }

                foreach (HardwareIdentityRow row in section.Rows)
                {
                    string label = SanitizeText(row.Label);
                    string value = SanitizeText(row.Value);
                    string meta = SanitizeText(row.RightMeta);

                    string line = string.Format(
                        CultureInfo.InvariantCulture,
                        "  {0}  {1}  {2}",
                        label.PadRight(maxLabel),
                        value.PadRight(maxValue),
                        meta).TrimEnd();
                    sb.AppendLine(line);
                }

                sb.AppendLine();
            }

            return sb.ToString().TrimEnd() + Environment.NewLine;
        }

        private static string SanitizeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new StringBuilder(text.Length);
            foreach (char ch in text)
            {
                if (ch == '\0') continue;
                sb.Append(ch == '\r' || ch == '\n' || ch == '\t' ? ' ' : ch);
            }
            return sb.ToString().Trim();
        }
    }

    /// <summary>
    /// Strictly read-only, parallel hardware inventory scanner returning six ordered sections:
    /// Disks, SMBIOS, Network, System, Volumes, and Monitor.
    /// Disposes all WMI and Registry handles and bounds all queries.
    /// </summary>
    public static class HardwareIdentityScanner
    {
        private const string UnavailablePlaceholder = "(unavailable)";
        private const string EmptyPlaceholder = "(none)";
        private static readonly TimeSpan DefaultWmiTimeout = TimeSpan.FromMilliseconds(4000);
        private static readonly TimeSpan VolumeQueryTimeout = TimeSpan.FromMilliseconds(3500);
        private static readonly Regex Hex12Regex = new("^[0-9A-F]{12}$", RegexOptions.Compiled);

        private sealed record SectionScanOutput(
            string SectionName,
            List<HardwareIdentityRow> Rows,
            List<string> Diagnostics);

        private const int SectionTimeoutMs = 5000;

        public static HardwareIdentitySnapshot Capture(CancellationToken cancellationToken = default)
        {
            return CaptureAsync(cancellationToken).GetAwaiter().GetResult();
        }

        public static async Task<HardwareIdentitySnapshot> CaptureAsync(CancellationToken cancellationToken = default)
        {
            string[] names = HardwareIdentitySnapshot.OrderedSectionNames;
            var sections = new List<HardwareIdentitySection>(names.Length);
            var diagnostics = new List<string>();

            for (int i = 0; i < names.Length; i++)
            {
                SectionScanOutput res = await RunSectionScanTaskWithTimeout(names[i], cancellationToken).ConfigureAwait(false);
                sections.Add(new HardwareIdentitySection(res.SectionName, res.Rows));
                if (res.Diagnostics.Count > 0)
                {
                    diagnostics.AddRange(res.Diagnostics);
                }
            }

            return new HardwareIdentitySnapshot(DateTime.UtcNow, sections, diagnostics);
        }

        private static async Task<SectionScanOutput> RunSectionScanTaskWithTimeout(string sectionName, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Task<SectionScanOutput> scanTask = RunSectionScanTask(sectionName, ct);
            Task timeoutTask = Task.Delay(SectionTimeoutMs, ct);

            Task completedTask = await Task.WhenAny(scanTask, timeoutTask).ConfigureAwait(false);

            if (completedTask == timeoutTask || ct.IsCancellationRequested)
            {
                return new SectionScanOutput(sectionName, new List<HardwareIdentityRow>(), new List<string>())
                {
                    Diagnostics = new List<string> { $"Section {sectionName} timed out after {SectionTimeoutMs}ms" }
                };
            }

            return await scanTask.ConfigureAwait(false);
        }

        /// <summary>
        /// Runs only the requested section's fast read-only scanner ("Disks", "SMBIOS",
        /// "Network", "System", "Volumes", or "Monitor") and returns the updated section.
        /// </summary>
        public static async Task<HardwareIdentitySection> CaptureSectionAsync(
            string sectionName,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            SectionScanOutput res = await RunSectionScanTask(sectionName, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return new HardwareIdentitySection(res.SectionName, res.Rows);
        }

        private static Task<SectionScanOutput> RunSectionScanTask(string sectionName, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(sectionName))
            {
                throw new ArgumentException("Section name must not be null or whitespace.", nameof(sectionName));
            }

            return sectionName.Trim().ToUpperInvariant() switch
            {
                "DISKS" => Task.Run(() => ScanDisksAsync(ct), ct),
                "SMBIOS" => Task.Run(() => ScanSmbiosAsync(ct), ct),
                "NETWORK" => Task.Run(() => ScanNetwork(), ct),
                "SYSTEM" => Task.Run(() => ScanSystem(), ct),
                "VOLUMES" => Task.Run(() => ScanVolumesAsync(ct), ct),
                "MONITOR" => Task.Run(() => ScanMonitors(), ct),
                _ => throw new ArgumentException(
                    $"Unknown hardware identity section '{sectionName}'. Expected one of: {string.Join(", ", HardwareIdentitySnapshot.OrderedSectionNames)}.",
                    nameof(sectionName))
            };
        }

        #region 1. Disks

        private static async Task<SectionScanOutput> ScanDisksAsync(CancellationToken ct)
        {
            var rows = new List<HardwareIdentityRow>();
            var diagnostics = new List<string>();

            var diskQueryTask = QueryWmiAsync(
                "SELECT Index, DeviceID, Model, InterfaceType, SerialNumber, Size FROM Win32_DiskDrive",
                new[] { "Index", "DeviceID", "Model", "InterfaceType", "SerialNumber", "Size" },
                DefaultWmiTimeout,
                ct);

            var pmQueryTask = QueryWmiAsync(
                "SELECT Tag, SerialNumber FROM Win32_PhysicalMedia",
                new[] { "Tag", "SerialNumber" },
                DefaultWmiTimeout,
                ct);

            await Task.WhenAll(diskQueryTask, pmQueryTask).ConfigureAwait(false);

            var (diskRows, diskErr) = await diskQueryTask.ConfigureAwait(false);
            if (diskErr != null)
            {
                diagnostics.Add($"Disks (Win32_DiskDrive): {diskErr}");
                rows.Add(new HardwareIdentityRow("Win32_DiskDrive", UnavailablePlaceholder, TruncateWithEllipsis(diskErr, 42)));
            }
            else if (diskRows.Count > 0)
            {
                var orderedDisks = diskRows
                    .Select((r, ordinal) =>
                    {
                        string devId = GetCleanString(r, "DeviceID");
                        int index = ParseDiskIndex(GetCleanString(r, "Index"), devId, ordinal);
                        ulong.TryParse(GetCleanString(r, "Size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong sizeBytes);
                        return new
                        {
                            Index = index,
                            DeviceId = devId,
                            Model = GetCleanString(r, "Model"),
                            InterfaceType = GetCleanString(r, "InterfaceType"),
                            Serial = CleanSerial(GetCleanString(r, "SerialNumber")),
                            SizeBytes = sizeBytes
                        };
                    })
                    .OrderBy(d => d.Index)
                    .ThenBy(d => d.DeviceId, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                foreach (var disk in orderedDisks)
                {
                    string modelVal = string.IsNullOrWhiteSpace(disk.Model) ? EmptyPlaceholder : disk.Model;
                    string serialVal = string.IsNullOrWhiteSpace(disk.Serial) ? EmptyPlaceholder : disk.Serial;
                    string sizeMeta = FormatCapacity(disk.SizeBytes);

                    rows.Add(new HardwareIdentityRow($"Disk {disk.Index} model", modelVal, disk.InterfaceType));
                    rows.Add(new HardwareIdentityRow($"Disk {disk.Index} serial", serialVal, sizeMeta));
                }
            }

            var (pmRows, pmErr) = await pmQueryTask.ConfigureAwait(false);
            if (pmErr != null)
            {
                diagnostics.Add($"Disks (Win32_PhysicalMedia): {pmErr}");
                rows.Add(new HardwareIdentityRow("Win32_PhysicalMedia", UnavailablePlaceholder, TruncateWithEllipsis(pmErr, 42)));
            }
            else
            {
                var physicalDrives = pmRows
                    .Select(r => new
                    {
                        Tag = GetCleanString(r, "Tag"),
                        Serial = CleanSerial(GetCleanString(r, "SerialNumber"))
                    })
                    .Where(x => x.Tag.StartsWith(@"\\.\PHYSICALDRIVE", StringComparison.OrdinalIgnoreCase))
                    .Select((x, ordinal) => new
                    {
                        x.Tag,
                        x.Serial,
                        DriveNum = ParsePhysicalDriveSuffix(x.Tag, ordinal)
                    })
                    .OrderBy(x => x.DriveNum)
                    .ThenBy(x => x.Tag, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var usedIndices = new HashSet<int>();
                int fallbackIdx = 0;
                foreach (var pm in physicalDrives)
                {
                    int labelIdx = pm.DriveNum;
                    if (labelIdx == int.MaxValue || !usedIndices.Add(labelIdx))
                    {
                        while (!usedIndices.Add(fallbackIdx)) fallbackIdx++;
                        labelIdx = fallbackIdx;
                    }

                    string serialVal = string.IsNullOrWhiteSpace(pm.Serial) ? EmptyPlaceholder : pm.Serial;
                    rows.Add(new HardwareIdentityRow($"PhysicalMedia {labelIdx}", serialVal, pm.Tag));
                }
            }

            return new SectionScanOutput("Disks", rows, diagnostics);
        }

        private static int ParseDiskIndex(string indexText, string deviceId, int fallback)
        {
            if (int.TryParse(indexText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed >= 0)
            {
                return parsed;
            }

            int suffix = ParsePhysicalDriveSuffix(deviceId, int.MaxValue);
            return suffix != int.MaxValue ? suffix : fallback;
        }

        private static int ParsePhysicalDriveSuffix(string tag, int fallback)
        {
            const string prefix = @"\\.\PHYSICALDRIVE";
            if (!string.IsNullOrWhiteSpace(tag) &&
                tag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                string rest = tag.Substring(prefix.Length).Trim();
                if (int.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num) && num >= 0)
                {
                    return num;
                }
            }

            return fallback;
        }

        private static string FormatCapacity(ulong bytes)
        {
            if (bytes == 0) return string.Empty;
            double gb = bytes / (1024.0 * 1024.0 * 1024.0);
            if (gb >= 1024.0)
            {
                double tb = gb / 1024.0;
                return string.Format(CultureInfo.InvariantCulture, "{0:F1} TB", tb);
            }
            if (gb >= 1.0)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0:F1} GB", gb);
            }

            double mb = bytes / (1024.0 * 1024.0);
            return string.Format(CultureInfo.InvariantCulture, "{0:F0} MB", mb);
        }

        #endregion

        #region 2. SMBIOS

        private static async Task<SectionScanOutput> ScanSmbiosAsync(CancellationToken ct)
        {
            var rows = new List<HardwareIdentityRow>(13);
            var diagnostics = new List<string>();

            var cspTask = QueryFirstWmiRowAsync(
                "SMBIOS",
                "Win32_ComputerSystemProduct",
                new[] { "UUID", "IdentifyingNumber", "Name", "Vendor" },
                ct);

            var boardTask = QueryFirstWmiRowAsync(
                "SMBIOS",
                "Win32_BaseBoard",
                new[] { "SerialNumber", "Product", "Manufacturer" },
                ct);

            var biosTask = QueryFirstWmiRowAsync(
                "SMBIOS",
                "Win32_BIOS",
                new[] { "SerialNumber", "SMBIOSBIOSVersion", "Version" },
                ct);

            var enclosureTask = QueryFirstWmiRowAsync(
                "SMBIOS",
                "Win32_SystemEnclosure",
                new[] { "SerialNumber", "SMBIOSAssetTag" },
                ct);

            var cpuTask = QueryFirstWmiRowAsync(
                "SMBIOS",
                "Win32_Processor",
                new[] { "ProcessorId", "Name" },
                ct);

            await Task.WhenAll(cspTask, boardTask, biosTask, enclosureTask, cpuTask).ConfigureAwait(false);

            var csp = await cspTask.ConfigureAwait(false);
            var board = await boardTask.ConfigureAwait(false);
            var bios = await biosTask.ConfigureAwait(false);
            var enclosure = await enclosureTask.ConfigureAwait(false);
            var cpu = await cpuTask.ConfigureAwait(false);

            AddDiagnosticIfPresent(diagnostics, csp.Diagnostic);
            AddDiagnosticIfPresent(diagnostics, board.Diagnostic);
            AddDiagnosticIfPresent(diagnostics, bios.Diagnostic);
            AddDiagnosticIfPresent(diagnostics, enclosure.Diagnostic);
            AddDiagnosticIfPresent(diagnostics, cpu.Diagnostic);

            rows.Add(new HardwareIdentityRow("System UUID", FormatWmiField(csp.Row, csp.Failed, "UUID"), "Type 1"));
            rows.Add(new HardwareIdentityRow("System IdentifyingNumber", FormatWmiField(csp.Row, csp.Failed, "IdentifyingNumber"), "Type 1"));
            rows.Add(new HardwareIdentityRow("System Name", FormatWmiField(csp.Row, csp.Failed, "Name"), "Type 1"));
            rows.Add(new HardwareIdentityRow("System Vendor", FormatWmiField(csp.Row, csp.Failed, "Vendor"), "Type 1"));

            rows.Add(new HardwareIdentityRow("Baseboard serial", FormatWmiField(board.Row, board.Failed, "SerialNumber"), "Type 2"));
            rows.Add(new HardwareIdentityRow("Baseboard product", FormatWmiField(board.Row, board.Failed, "Product"), "Type 2"));
            rows.Add(new HardwareIdentityRow("Baseboard manufacturer", FormatWmiField(board.Row, board.Failed, "Manufacturer"), "Type 2"));

            rows.Add(new HardwareIdentityRow("BIOS serial", FormatWmiField(bios.Row, bios.Failed, "SerialNumber"), "Type 0"));
            string biosVersion = FormatWmiField(bios.Row, bios.Failed, "SMBIOSBIOSVersion");
            if (biosVersion == EmptyPlaceholder && bios.Row != null)
            {
                string fallbackVer = FormatWmiField(bios.Row, bios.Failed, "Version");
                if (fallbackVer != EmptyPlaceholder) biosVersion = fallbackVer;
            }
            rows.Add(new HardwareIdentityRow("BIOS version", biosVersion, "Type 0"));

            rows.Add(new HardwareIdentityRow("Chassis serial", FormatWmiField(enclosure.Row, enclosure.Failed, "SerialNumber"), "Type 3"));
            rows.Add(new HardwareIdentityRow("Chassis asset tag", FormatWmiField(enclosure.Row, enclosure.Failed, "SMBIOSAssetTag"), "Type 3"));

            rows.Add(new HardwareIdentityRow("CPU ProcessorId", FormatWmiField(cpu.Row, cpu.Failed, "ProcessorId"), "Type 4"));
            rows.Add(new HardwareIdentityRow("CPU Name", FormatWmiField(cpu.Row, cpu.Failed, "Name"), "Type 4"));

            return new SectionScanOutput("SMBIOS", rows, diagnostics);
        }

        private static async Task<(Dictionary<string, string> Row, bool Failed, string Diagnostic)> QueryFirstWmiRowAsync(
            string sectionName,
            string wmiClass,
            string[] properties,
            CancellationToken ct)
        {
            string select = string.Join(", ", properties);
            var (rows, err) = await QueryWmiAsync($"SELECT {select} FROM {wmiClass}", properties, DefaultWmiTimeout, ct).ConfigureAwait(false);
            if (err != null)
            {
                return (null, true, $"{sectionName} ({wmiClass}): {err}");
            }

            if (rows.Count == 0)
            {
                return (null, false, null);
            }

            return (rows[0], false, null);
        }

        private static string FormatWmiField(Dictionary<string, string> row, bool failed, string prop)
        {
            if (failed) return UnavailablePlaceholder;
            if (row == null) return EmptyPlaceholder;
            string val = GetCleanString(row, prop);
            return string.IsNullOrWhiteSpace(val) ? EmptyPlaceholder : val;
        }

        private static void AddDiagnosticIfPresent(List<string> diagnostics, string message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                diagnostics.Add(message);
            }
        }

        #endregion

        #region 3. Network

        private static SectionScanOutput ScanNetwork()
        {
            var rows = new List<HardwareIdentityRow>();
            var diagnostics = new List<string>();

            try
            {
                NetworkInterface[] allNics = NetworkInterface.GetAllNetworkInterfaces();
                var projected = new List<(string Name, string Mac, string Meta)>(allNics.Length);

                for (int i = 0; i < allNics.Length; i++)
                {
                    NetworkInterface nic = allNics[i];
                    NetworkInterfaceType nicType;
                    OperationalStatus status;
                    string nicName;
                    byte[] addrBytes;

                    try
                    {
                        nicType = nic.NetworkInterfaceType;
                        if (nicType == NetworkInterfaceType.Loopback || nicType == NetworkInterfaceType.Tunnel)
                        {
                            continue;
                        }

                        addrBytes = nic.GetPhysicalAddress()?.GetAddressBytes();
                        if (addrBytes == null || addrBytes.Length == 0 || AllZeroBytes(addrBytes))
                        {
                            continue;
                        }

                        nicName = SanitizeSingleLine(nic.Name);
                        status = nic.OperationalStatus;
                    }
                    catch
                    {
                        continue;
                    }

                    string mac = FormatMacBytes(addrBytes);
                    string rightMeta = $"{nicType} · {status}";
                    projected.Add((nicName, mac, rightMeta));
                }

                projected.Sort((a, b) =>
                {
                    int cmp = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
                    return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Mac, b.Mac);
                });

                for (int i = 0; i < projected.Count; i++)
                {
                    var item = projected[i];
                    rows.Add(new HardwareIdentityRow($"MAC {item.Name}", item.Mac, item.Meta));
                }
            }
            catch (Exception ex)
            {
                diagnostics.Add($"Network (Interfaces): {ex.Message}");
                rows.Add(new HardwareIdentityRow("Network adapters", UnavailablePlaceholder, TruncateWithEllipsis(ex.Message, 42)));
            }

            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var netRoot = hklm.OpenSubKey(RealUserModeEngine.NetClassBasePath, writable: false);
                if (netRoot != null)
                {
                    var numericKeys = netRoot.GetSubKeyNames()
                        .Where(IsAsciiDigits)
                        .OrderBy(ParseSortableNumber)
                        .ThenBy(n => n, StringComparer.Ordinal)
                        .ToList();

                    foreach (string subKeyName in numericKeys)
                    {
                        try
                        {
                            using var sk = netRoot.OpenSubKey(subKeyName, writable: false);
                            if (sk == null) continue;

                            string rawAddr = SanitizeSingleLine(sk.GetValue("NetworkAddress")?.ToString());
                            if (string.IsNullOrWhiteSpace(rawAddr)) continue;

                            string formattedMac = FormatMacIfValid(rawAddr);
                            string value = string.IsNullOrEmpty(formattedMac) ? rawAddr : formattedMac;

                            string driverDesc = SanitizeSingleLine(sk.GetValue("DriverDesc")?.ToString());
                            string rightMeta = TruncateWithEllipsis(driverDesc, 38);

                            rows.Add(new HardwareIdentityRow($"Reg override {subKeyName}", value, rightMeta));
                        }
                        catch (Exception ex)
                        {
                            diagnostics.Add($"Network (Class\\{subKeyName}): {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                diagnostics.Add($"Network (Registry NetClass): {ex.Message}");
            }

            return new SectionScanOutput("Network", rows, diagnostics);
        }

        private static bool AllZeroBytes(byte[] bytes)
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                if (bytes[i] != 0) return false;
            }
            return true;
        }

        private static string FormatMacBytes(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 3);
            for (int i = 0; i < bytes.Length; i++)
            {
                if (i > 0) sb.Append(':');
                sb.Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static bool IsAsciiDigits(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] < '0' || text[i] > '9') return false;
            }
            return true;
        }

        private static ulong ParseSortableNumber(string digits)
        {
            return ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out ulong v)
                ? v
                : ulong.MaxValue;
        }

        private static string FormatMacIfValid(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string clean = raw
                .Replace("-", string.Empty, StringComparison.Ordinal)
                .Replace(":", string.Empty, StringComparison.Ordinal)
                .Replace(".", string.Empty, StringComparison.Ordinal)
                .Replace(" ", string.Empty, StringComparison.Ordinal)
                .Trim()
                .ToUpperInvariant();

            if (!Hex12Regex.IsMatch(clean)) return string.Empty;
            return $"{clean.Substring(0, 2)}:{clean.Substring(2, 2)}:{clean.Substring(4, 2)}:{clean.Substring(6, 2)}:{clean.Substring(8, 2)}:{clean.Substring(10, 2)}";
        }

        #endregion

        #region 4. System

        private static SectionScanOutput ScanSystem()
        {
            var rows = new List<HardwareIdentityRow>(5);
            var diagnostics = new List<string>();

            RegistryKey hklm = null;
            try
            {
                hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            }
            catch (Exception ex)
            {
                diagnostics.Add($"System (HKLM Open): {ex.Message}");
            }

            using (hklm)
            {
                string machineGuid = ReadRegistryStringSafe(hklm, @"SOFTWARE\Microsoft\Cryptography", "MachineGuid", "System", diagnostics);
                string machineId = ReadRegistryStringSafe(hklm, @"SOFTWARE\Microsoft\SQMClient", "MachineId", "System", diagnostics);
                string hwProfileGuid = ReadRegistryStringSafe(hklm, @"SYSTEM\CurrentControlSet\Control\IDConfigDB\Hardware Profiles\0001", "HwProfileGuid", "System", diagnostics);

                string computerName = SanitizeSingleLine(Environment.MachineName);
                if (string.IsNullOrWhiteSpace(computerName))
                {
                    computerName = ReadRegistryStringSafe(hklm, @"SYSTEM\CurrentControlSet\Control\ComputerName\ActiveComputerName", "ComputerName", "System", diagnostics);
                }
                if (string.IsNullOrWhiteSpace(computerName))
                {
                    computerName = EmptyPlaceholder;
                }

                string osVersion = BuildOsVersionString(hklm, diagnostics);

                rows.Add(new HardwareIdentityRow("MachineGuid", machineGuid, "Cryptography"));
                rows.Add(new HardwareIdentityRow("MachineId (SQM)", machineId, "SQMClient"));
                rows.Add(new HardwareIdentityRow("HwProfileGuid", hwProfileGuid, "IDConfigDB"));
                rows.Add(new HardwareIdentityRow("Computer name", computerName, "ActiveName"));
                rows.Add(new HardwareIdentityRow("OS version", osVersion, "Kernel"));
            }

            return new SectionScanOutput("System", rows, diagnostics);
        }

        private static string ReadRegistryStringSafe(
            RegistryKey hklm,
            string subKeyPath,
            string valueName,
            string sectionName,
            List<string> diagnostics)
        {
            if (hklm == null) return UnavailablePlaceholder;

            try
            {
                using var key = hklm.OpenSubKey(subKeyPath, writable: false);
                object raw = key?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (raw == null) return EmptyPlaceholder;
                string s = SanitizeSingleLine(raw.ToString());
                return string.IsNullOrWhiteSpace(s) ? EmptyPlaceholder : s;
            }
            catch (Exception ex)
            {
                diagnostics.Add($"{sectionName} ({subKeyPath}\\{valueName}): {ex.Message}");
                return UnavailablePlaceholder;
            }
        }

        private static string BuildOsVersionString(RegistryKey hklm, List<string> diagnostics)
        {
            string productName = string.Empty;
            string displayVersion = string.Empty;
            string currentBuild = string.Empty;
            string ubr = string.Empty;

            if (hklm != null)
            {
                try
                {
                    using var ntKey = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", writable: false);
                    if (ntKey != null)
                    {
                        productName = SanitizeSingleLine(ntKey.GetValue("ProductName")?.ToString());
                        displayVersion = SanitizeSingleLine(ntKey.GetValue("DisplayVersion")?.ToString());
                        currentBuild = SanitizeSingleLine(ntKey.GetValue("CurrentBuildNumber")?.ToString());
                        ubr = SanitizeSingleLine(ntKey.GetValue("UBR")?.ToString());
                    }
                }
                catch (Exception ex)
                {
                    diagnostics.Add($"System (CurrentVersion): {ex.Message}");
                }
            }

            string rtlVer = QueryRtlVersion();
            string buildPart = string.IsNullOrEmpty(rtlVer) ? currentBuild : rtlVer;
            if (!string.IsNullOrEmpty(buildPart) && !string.IsNullOrEmpty(ubr))
            {
                buildPart = $"{buildPart}.{ubr}";
            }

            var parts = new List<string>(3);
            if (!string.IsNullOrEmpty(productName)) parts.Add(productName);
            if (!string.IsNullOrEmpty(displayVersion)) parts.Add(displayVersion);
            if (!string.IsNullOrEmpty(buildPart)) parts.Add($"({buildPart})");

            if (parts.Count > 0)
            {
                return string.Join(" ", parts);
            }

            string fallback = SanitizeSingleLine(Environment.OSVersion.VersionString);
            return string.IsNullOrWhiteSpace(fallback) ? UnavailablePlaceholder : fallback;
        }

        private static string QueryRtlVersion()
        {
            try
            {
                var info = new RTL_OSVERSIONINFOEXW
                {
                    dwOSVersionInfoSize = (uint)Marshal.SizeOf<RTL_OSVERSIONINFOEXW>()
                };
                if (NativeMethods.RtlGetVersion(ref info) == 0)
                {
                    return $"{info.dwMajorVersion}.{info.dwMinorVersion}.{info.dwBuildNumber}";
                }
            }
            catch
            {
                // Fallback handled by caller
            }

            return string.Empty;
        }

        #endregion

        #region 5. Volumes

        private static async Task<SectionScanOutput> ScanVolumesAsync(CancellationToken ct)
        {
            var rows = new List<HardwareIdentityRow>();
            var diagnostics = new List<string>();

            DriveInfo[] fixedDrives;
            try
            {
                fixedDrives = DriveInfo.GetDrives()
                    .Where(d => d.DriveType == DriveType.Fixed)
                    .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch (Exception ex)
            {
                diagnostics.Add($"Volumes (DriveInfo): {ex.Message}");
                rows.Add(new HardwareIdentityRow("Volumes", UnavailablePlaceholder, TruncateWithEllipsis(ex.Message, 42)));
                return new SectionScanOutput("Volumes", rows, diagnostics);
            }

            if (fixedDrives.Length == 0)
            {
                return new SectionScanOutput("Volumes", rows, diagnostics);
            }

            var probeTasks = new Task<(string DriveRoot, bool Available, uint Serial32, string FileSystem, string VolumeLabel, string Diagnostic)>[fixedDrives.Length];
            for (int i = 0; i < fixedDrives.Length; i++)
            {
                DriveInfo drive = fixedDrives[i];
                string driveRoot = drive.Name.TrimEnd('\\');
                string rootWithSlash = driveRoot + "\\";
                probeTasks[i] = ProbeFixedVolumeAsync(driveRoot, rootWithSlash, VolumeQueryTimeout, ct);
            }

            var probes = await Task.WhenAll(probeTasks).ConfigureAwait(false);
            foreach (var probe in probes)
            {
                if (!probe.Available)
                {
                    if (!string.IsNullOrWhiteSpace(probe.Diagnostic))
                    {
                        diagnostics.Add($"Volumes ({probe.DriveRoot}): {probe.Diagnostic}");
                    }
                    continue;
                }

                string serialText = VolumeSerialEngine.FormatSerial32(probe.Serial32);
                string fs = string.IsNullOrWhiteSpace(probe.FileSystem) ? "Unknown" : probe.FileSystem;
                string label = SanitizeSingleLine(probe.VolumeLabel);
                string rightMeta = string.IsNullOrWhiteSpace(label) ? fs : $"{fs} · {TruncateWithEllipsis(label, 28)}";

                rows.Add(new HardwareIdentityRow($"Volume {probe.DriveRoot}", serialText, rightMeta));
            }

            return new SectionScanOutput("Volumes", rows, diagnostics);
        }

        private static async Task<(string DriveRoot, bool Available, uint Serial32, string FileSystem, string VolumeLabel, string Diagnostic)> ProbeFixedVolumeAsync(
            string driveRoot,
            string rootWithSlash,
            TimeSpan timeout,
            CancellationToken ct)
        {
            var task = Task.Run(() =>
            {
                try
                {
                    var volName = new StringBuilder(261);
                    var fsName = new StringBuilder(261);
                    if (!NativeMethods.GetVolumeInformation(
                        rootWithSlash,
                        volName,
                        volName.Capacity,
                        out uint serial,
                        out _,
                        out _,
                        fsName,
                        fsName.Capacity))
                    {
                        int err = Marshal.GetLastWin32Error();
                        return (driveRoot, false, 0u, string.Empty, string.Empty, $"GetVolumeInformation failed (win32={err})");
                    }

                    string fs = fsName.ToString().Trim();
                    if (string.IsNullOrWhiteSpace(fs)) fs = "Unknown";
                    return (driveRoot, true, serial, fs, volName.ToString().Trim(), (string)null);
                }
                catch (Exception ex)
                {
                    return (driveRoot, false, 0u, string.Empty, string.Empty, ex.Message);
                }
            }, ct);

            ObserveTaskFaults(task);

            try
            {
                return await task.WaitAsync(timeout, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return (driveRoot, false, 0u, string.Empty, string.Empty, $"Timed out after {(int)timeout.TotalMilliseconds}ms");
            }
            catch (OperationCanceledException)
            {
                return (driveRoot, false, 0u, string.Empty, string.Empty, "Cancelled");
            }
            catch (Exception ex)
            {
                return (driveRoot, false, 0u, string.Empty, string.Empty, ex.Message);
            }
        }

        #endregion

        #region 6. Monitor

        private static SectionScanOutput ScanMonitors()
        {
            var rows = new List<HardwareIdentityRow>();
            var diagnostics = new List<string>();

            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var dispRoot = hklm.OpenSubKey(RealUserModeEngine.DisplayEnumBasePath, writable: false);
                if (dispRoot == null)
                {
                    return new SectionScanOutput("Monitor", rows, diagnostics);
                }

                foreach (string hwId in dispRoot.GetSubKeyNames().OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                {
                    RegistryKey hwKey = null;
                    try
                    {
                        hwKey = dispRoot.OpenSubKey(hwId, writable: false);
                    }
                    catch (Exception ex)
                    {
                        diagnostics.Add($"Monitor ({hwId}): {ex.Message}");
                    }

                    if (hwKey == null) continue;
                    using (hwKey)
                    {
                        string[] instances;
                        try
                        {
                            instances = hwKey.GetSubKeyNames().OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray();
                        }
                        catch (Exception ex)
                        {
                            diagnostics.Add($"Monitor ({hwId}): {ex.Message}");
                            continue;
                        }

                        foreach (string inst in instances)
                        {
                            try
                            {
                                using var dpKey = hwKey.OpenSubKey($@"{inst}\Device Parameters", writable: false);
                                if (dpKey == null) continue;

                                byte[] overrideBlob = null;
                                using (var ovKey = dpKey.OpenSubKey("EDID_OVERRIDE", writable: false))
                                {
                                    if (ovKey != null)
                                    {
                                        overrideBlob = ovKey.GetValue("0") as byte[];
                                    }
                                }

                                byte[] rawBlob = dpKey.GetValue("EDID") as byte[];
                                bool useOverride = overrideBlob != null;
                                byte[] activeBlob = useOverride ? overrideBlob : rawBlob;
                                if (activeBlob == null) continue;

                                string sourceTag = useOverride ? @"EDID_OVERRIDE\0" : "EDID";
                                rows.Add(DecodeEdidRow(hwId, inst, sourceTag, activeBlob, diagnostics));
                            }
                            catch (Exception ex)
                            {
                                diagnostics.Add($"Monitor ({hwId}\\{inst}): {ex.Message}");
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                diagnostics.Add($"Monitor (Registry DISPLAY): {ex.Message}");
                rows.Add(new HardwareIdentityRow("Registry DISPLAY", UnavailablePlaceholder, TruncateWithEllipsis(ex.Message, 42)));
            }

            return new SectionScanOutput("Monitor", rows, diagnostics);
        }

        private static HardwareIdentityRow DecodeEdidRow(
            string hwId,
            string instance,
            string sourceTag,
            byte[] edid,
            List<string> diagnostics)
        {
            string fallbackModel = SanitizeSingleLine(hwId);
            if (string.IsNullOrEmpty(fallbackModel)) fallbackModel = "Monitor";

            if (edid == null || edid.Length < 128)
            {
                int len = edid?.Length ?? 0;
                diagnostics.Add($"Monitor ({hwId}\\{instance} {sourceTag}): malformed EDID length ({len} bytes)");
                return new HardwareIdentityRow(fallbackModel, $"(malformed EDID: {len}B)", string.Empty);
            }

            bool validHeader = edid[0] == 0x00 && edid[1] == 0xFF && edid[2] == 0xFF && edid[3] == 0xFF &&
                               edid[4] == 0xFF && edid[5] == 0xFF && edid[6] == 0xFF && edid[7] == 0x00;
            int sum = 0;
            for (int i = 0; i < 128; i++) sum += edid[i];
            bool validChecksum = (sum & 0xFF) == 0;
            if (!validHeader || !validChecksum)
            {
                diagnostics.Add($"Monitor ({hwId}\\{instance} {sourceTag}): non-standard EDID header/checksum");
            }

            string modelCode = validHeader ? (DecodeEdidModelCode(edid) ?? fallbackModel) : fallbackModel;
            uint idSerial = BitConverter.ToUInt32(edid, 12);

            string asciiSerial = null;
            string monitorName = null;

            int[] descriptorOffsets = { 54, 72, 90, 108 };
            foreach (int off in descriptorOffsets)
            {
                if (off + 18 > edid.Length) continue;
                if (edid[off] == 0x00 && edid[off + 1] == 0x00 && edid[off + 2] == 0x00 && edid[off + 4] == 0x00)
                {
                    byte tag = edid[off + 3];
                    if (tag == 0xFF && string.IsNullOrEmpty(asciiSerial))
                    {
                        asciiSerial = DecodeEdidDescriptorText(edid, off + 5, 13);
                    }
                    else if (tag == 0xFC && string.IsNullOrEmpty(monitorName))
                    {
                        monitorName = DecodeEdidDescriptorText(edid, off + 5, 13);
                    }
                }
            }

            string hexDword = idSerial.ToString("X8", CultureInfo.InvariantCulture);
            string value = !string.IsNullOrEmpty(asciiSerial)
                ? $"{asciiSerial} (dword 0x{hexDword})"
                : $"0x{hexDword}";

            return new HardwareIdentityRow(modelCode, value, monitorName ?? string.Empty);
        }

        private static string DecodeEdidModelCode(byte[] edid)
        {
            if (edid == null || edid.Length < 12) return null;
            ushort mfgRaw = (ushort)((edid[8] << 8) | edid[9]);
            int i1 = (mfgRaw >> 10) & 0x1F;
            int i2 = (mfgRaw >> 5) & 0x1F;
            int i3 = mfgRaw & 0x1F;
            if (i1 < 1 || i1 > 26 || i2 < 1 || i2 > 26 || i3 < 1 || i3 > 26)
            {
                return null;
            }

            char c1 = (char)('A' + i1 - 1);
            char c2 = (char)('A' + i2 - 1);
            char c3 = (char)('A' + i3 - 1);
            ushort prod = (ushort)(edid[10] | (edid[11] << 8));
            return string.Format(CultureInfo.InvariantCulture, "{0}{1}{2}{3:X4}", c1, c2, c3, prod);
        }

        private static string DecodeEdidDescriptorText(byte[] edid, int start, int length)
        {
            var sb = new StringBuilder(length);
            for (int i = 0; i < length && start + i < edid.Length; i++)
            {
                byte b = edid[start + i];
                if (b == 0x0A || b == 0x00) break;
                if (b >= 0x20 && b <= 0x7E) sb.Append((char)b);
            }
            return sb.ToString().Trim();
        }

        #endregion

        #region Bounded Parallel WMI & Helpers

        private static async Task<(List<Dictionary<string, string>> Rows, string Error)> QueryWmiAsync(
            string query,
            string[] properties,
            TimeSpan timeout,
            CancellationToken ct)
        {
            var task = Task.Run(() =>
            {
                var rows = new List<Dictionary<string, string>>();
                var options = new System.Management.EnumerationOptions
                {
                    Timeout = timeout,
                    ReturnImmediately = true,
                    Rewindable = false
                };

                var scope = new ManagementScope(@"\\.\root\cimv2");
                scope.Options.Timeout = timeout;
                scope.Connect();

                using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(query), options);
                using ManagementObjectCollection collection = searcher.Get();
                foreach (ManagementBaseObject mbo in collection)
                {
                    using (mbo)
                    {
                        var row = new Dictionary<string, string>(properties.Length, StringComparer.OrdinalIgnoreCase);
                        for (int i = 0; i < properties.Length; i++)
                        {
                            string prop = properties[i];
                            try
                            {
                                object raw = mbo[prop];
                                row[prop] = SanitizeSingleLine(raw?.ToString());
                            }
                            catch
                            {
                                row[prop] = string.Empty;
                            }
                        }
                        rows.Add(row);
                    }
                }

                return rows;
            }, ct);

            ObserveTaskFaults(task);

            try
            {
                List<Dictionary<string, string>> rows = await task.WaitAsync(timeout, ct).ConfigureAwait(false);
                return (rows, null);
            }
            catch (TimeoutException)
            {
                return (new List<Dictionary<string, string>>(), $"WMI query timed out after {(int)timeout.TotalMilliseconds}ms");
            }
            catch (OperationCanceledException)
            {
                return (new List<Dictionary<string, string>>(), "WMI query cancelled");
            }
            catch (Exception ex)
            {
                return (new List<Dictionary<string, string>>(), ex.Message);
            }
        }

        private static void ObserveTaskFaults(Task task)
        {
            task.ContinueWith(
                t => _ = t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);
        }

        private static string GetCleanString(Dictionary<string, string> row, string key)
        {
            if (row == null || !row.TryGetValue(key, out string val)) return string.Empty;
            return SanitizeSingleLine(val);
        }

        private static string CleanSerial(string raw)
        {
            string s = SanitizeSingleLine(raw);
            return string.IsNullOrWhiteSpace(s) ? string.Empty : s;
        }

        private static string SanitizeSingleLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new StringBuilder(text.Length);
            bool prevSpace = false;
            foreach (char ch in text)
            {
                if (ch == '\0') continue;
                if (ch == '\r' || ch == '\n' || ch == '\t' || ch == ' ')
                {
                    if (!prevSpace && sb.Length > 0)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                }
                else if (ch >= 0x20)
                {
                    sb.Append(ch);
                    prevSpace = false;
                }
            }
            return sb.ToString().Trim();
        }

        private static string TruncateWithEllipsis(string text, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string clean = SanitizeSingleLine(text);
            if (clean.Length <= maxLength || maxLength <= 3) return clean;
            return clean.Substring(0, maxLength - 3).TrimEnd() + "...";
        }

        #endregion
    }
}
