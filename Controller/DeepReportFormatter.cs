using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace FullHWIDTempEngine
{
    public sealed class DeepReportBundle
    {
        public DateTime CapturedAtUtc { get; init; } = DateTime.UtcNow;
        public string ReportText { get; init; }
        public string SavedPath { get; init; }
    }

    /// <summary>
    /// Read-only deep hardware, firmware, and OS inspection engine with
    /// fixed-width text formatting and automatic report export to Out\reports\.
    /// Performs zero registry, disk, or firmware modifications.
    /// </summary>
    public static class DeepReportFormatter
    {
        private const int KeyWidth = 34;

        public static DeepReportBundle CaptureAndSave(string prefix = "DeepReport")
        {
            DateTime nowUtc = DateTime.UtcNow;
            string reportText = CaptureFormattedReport(nowUtc);
            string savedPath = SaveReport(reportText, prefix, nowUtc);
            return new DeepReportBundle
            {
                CapturedAtUtc = nowUtc,
                ReportText = reportText,
                SavedPath = savedPath
            };
        }

        public static string SaveReport(string reportText, string prefix = "DeepReport", DateTime? timestampUtc = null)
        {
            string reportsDir = Path.Combine(BackupStore.ResolveOutDirectory(), "reports");
            Directory.CreateDirectory(reportsDir);
            string stamp = (timestampUtc ?? DateTime.UtcNow).ToLocalTime().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string path = Path.Combine(reportsDir, $"{prefix}_{stamp}.txt");
            File.WriteAllText(path, reportText ?? string.Empty, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return path;
        }

        public static string CaptureFormattedReport(DateTime? timestampUtc = null)
        {
            DateTime utc = timestampUtc ?? DateTime.UtcNow;
            var sb = new StringBuilder(16384);

            sb.AppendLine("================================================================================");
            sb.AppendLine("  HWIDTempEngine - Ultra-Deep Read-Only Hardware & Firmware Inspection Report");
            sb.AppendLine($"  Captured (UTC)   : {utc:yyyy-MM-dd HH:mm:ss} UTC");
            sb.AppendLine($"  Captured (Local) : {utc.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"  Machine / User   : {Environment.MachineName} / {Environment.UserName}");
            sb.AppendLine("  Mode             : Read-Only Audit (Zero System/Registry/Disk/Firmware Writes)");
            sb.AppendLine("================================================================================");
            sb.AppendLine();

            AppendDisksSection(sb);
            AppendSmbiosAndFirmwareSection(sb);
            AppendNetworkSection(sb);
            AppendSystemOsSection(sb);
            AppendVolumesSection(sb);
            AppendMonitorsSection(sb);
            AppendGpuAndPeripheralsSection(sb);

            sb.AppendLine("================================================================================");
            sb.AppendLine("  END OF READ-ONLY DEEP INSPECTION REPORT");
            sb.AppendLine("================================================================================");

            return sb.ToString();
        }

        #region Section 1: Disks & PhysicalMedia

        private static void AppendDisksSection(StringBuilder sb)
        {
            AppendSectionHeader(sb, "[Disks & PhysicalMedia - Multi-Source]");

            var physicalMediaSerials = QueryPhysicalMediaSerials();
            var msftDisks = QueryMsftStorageDisks();
            var wmiDisks = QueryWmiDiskDrives();

            if (wmiDisks.Count == 0)
            {
                AppendKV(sb, "Disks", "(none enumerated)");
            }
            else
            {
                foreach (var disk in wmiDisks)
                {
                    var ioctlInfo = QueryStorageDeviceProperty(disk.DeviceId);
                    physicalMediaSerials.TryGetValue(disk.DeviceId, out string physSerial);
                    msftDisks.TryGetValue(disk.Index, out var msft);

                    string bus = !string.IsNullOrWhiteSpace(ioctlInfo.BusType) ? ioctlInfo.BusType : disk.InterfaceType;
                    string capacity = FormatCapacity(disk.SizeBytes);
                    string partStyle = msft != null ? msft.PartitionStyle : "Unknown";
                    string diskGuidOrSig = msft != null && !string.IsNullOrWhiteSpace(msft.GuidOrSignature)
                        ? msft.GuidOrSignature
                        : (disk.Signature != 0 ? $"0x{disk.Signature:X8}" : "(unavailable)");

                    string wmiNorm = NormalizeSerial(disk.SerialNumber);
                    string rawNorm = NormalizeSerial(ioctlInfo.SerialNumber);
                    bool mismatch = !string.IsNullOrEmpty(wmiNorm) &&
                                    !string.IsNullOrEmpty(rawNorm) &&
                                    !string.Equals(wmiNorm, rawNorm, StringComparison.OrdinalIgnoreCase);

                    sb.AppendLine($"  --- {disk.DeviceId} ---");
                    AppendKV(sb, "  Model (WMI)", NonEmpty(disk.Model));
                    AppendKV(sb, "  Model (Raw IOCTL)", NonEmpty(ioctlInfo.ModelDisplay));
                    AppendKV(sb, "  Bus Type", NonEmpty(bus));
                    AppendKV(sb, "  Capacity", capacity);
                    AppendKV(sb, "  Partition Style", partStyle);
                    AppendKV(sb, "  Disk GUID / Signature", diskGuidOrSig);
                    AppendKV(sb, "  Serial (Win32_DiskDrive)", NonEmpty(disk.SerialNumber));
                    AppendKV(sb, "  Serial (Win32_PhysicalMedia)", NonEmpty(physSerial));
                    AppendKV(sb, "  Serial (IOCTL_STORAGE_QUERY)", NonEmpty(ioctlInfo.SerialNumber) + (mismatch ? " [MISMATCH]" : string.Empty));
                    if (!string.IsNullOrWhiteSpace(ioctlInfo.ErrorNote))
                    {
                        AppendKV(sb, "  IOCTL Query Note", ioctlInfo.ErrorNote);
                    }
                }
            }

            sb.AppendLine("  --- Volatile HKLM\\HARDWARE\\DEVICEMAP\\Scsi ---");
            int scsiCount = 0;
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var scsiRoot = hklm.OpenSubKey(@"HARDWARE\DEVICEMAP\Scsi", writable: false);
                if (scsiRoot != null)
                {
                    foreach (string port in scsiRoot.GetSubKeyNames().OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                    {
                        using var portKey = scsiRoot.OpenSubKey(port, writable: false);
                        if (portKey == null) continue;
                        foreach (string bus in portKey.GetSubKeyNames().Where(n => n.StartsWith("Scsi Bus", StringComparison.OrdinalIgnoreCase)))
                        {
                            using var busKey = portKey.OpenSubKey(bus, writable: false);
                            if (busKey == null) continue;
                            foreach (string target in busKey.GetSubKeyNames().Where(n => n.StartsWith("Target Id", StringComparison.OrdinalIgnoreCase)))
                            {
                                using var targetKey = busKey.OpenSubKey(target, writable: false);
                                if (targetKey == null) continue;
                                foreach (string lun in targetKey.GetSubKeyNames().Where(n => n.StartsWith("Logical Unit Id", StringComparison.OrdinalIgnoreCase)))
                                {
                                    using var lunKey = targetKey.OpenSubKey(lun, writable: false);
                                    if (lunKey == null) continue;
                                    string ident = lunKey.GetValue("Identifier")?.ToString()?.Trim();
                                    string serial = lunKey.GetValue("SerialNumber")?.ToString()?.Trim();
                                    if (string.IsNullOrWhiteSpace(ident) && string.IsNullOrWhiteSpace(serial)) continue;
                                    scsiCount++;
                                    string pathLabel = $"{port}\\{bus}\\{target}\\{lun}";
                                    AppendKV(sb, $"  SCSI [{scsiCount}]", $"{pathLabel} | Ident={NonEmpty(ident)} | Serial={NonEmpty(serial)}");
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppendKV(sb, "  SCSI Enumeration Error", ex.Message);
            }

            if (scsiCount == 0)
            {
                AppendKV(sb, "  SCSI Entries", "(none found)");
            }

            sb.AppendLine();
        }

        private sealed class WmiDiskEntry
        {
            public int Index { get; init; }
            public string DeviceId { get; init; }
            public string Model { get; init; }
            public string InterfaceType { get; init; }
            public ulong SizeBytes { get; init; }
            public string SerialNumber { get; init; }
            public uint Signature { get; init; }
        }

        private sealed class MsftDiskEntry
        {
            public string PartitionStyle { get; init; }
            public string GuidOrSignature { get; init; }
        }

        private sealed class RawStoragePropertyResult
        {
            public string ModelDisplay { get; init; }
            public string SerialNumber { get; init; }
            public string BusType { get; init; }
            public string ErrorNote { get; init; }
        }

        private static List<WmiDiskEntry> QueryWmiDiskDrives()
        {
            var list = new List<WmiDiskEntry>();
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    "SELECT Index, DeviceID, Model, InterfaceType, Size, SerialNumber, Signature FROM Win32_DiskDrive");
                foreach (ManagementObject obj in searcher.Get())
                {
                    int idx = obj["Index"] != null ? Convert.ToInt32(obj["Index"], CultureInfo.InvariantCulture) : list.Count;
                    ulong size = obj["Size"] != null ? Convert.ToUInt64(obj["Size"], CultureInfo.InvariantCulture) : 0;
                    uint sig = obj["Signature"] != null ? Convert.ToUInt32(obj["Signature"], CultureInfo.InvariantCulture) : 0;
                    list.Add(new WmiDiskEntry
                    {
                        Index = idx,
                        DeviceId = obj["DeviceID"]?.ToString() ?? $@"\\.\PHYSICALDRIVE{idx}",
                        Model = obj["Model"]?.ToString()?.Trim(),
                        InterfaceType = obj["InterfaceType"]?.ToString()?.Trim(),
                        SizeBytes = size,
                        SerialNumber = obj["SerialNumber"]?.ToString()?.Trim(),
                        Signature = sig
                    });
                }
            }
            catch
            {
                // Best-effort read-only WMI
            }

            return list.OrderBy(d => d.Index).ToList();
        }

        private static Dictionary<string, string> QueryPhysicalMediaSerials()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Tag, SerialNumber FROM Win32_PhysicalMedia");
                foreach (ManagementObject obj in searcher.Get())
                {
                    string tag = obj["Tag"]?.ToString()?.Trim();
                    string serial = obj["SerialNumber"]?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(tag))
                    {
                        map[tag] = serial ?? string.Empty;
                    }
                }
            }
            catch
            {
                // Best-effort read-only WMI
            }

            return map;
        }

        private static Dictionary<int, MsftDiskEntry> QueryMsftStorageDisks()
        {
            var map = new Dictionary<int, MsftDiskEntry>();
            try
            {
                var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
                scope.Connect();
                using var searcher = new ManagementObjectSearcher(
                    scope,
                    new ObjectQuery("SELECT Number, PartitionStyle, Guid, Signature FROM MSFT_Disk"));
                foreach (ManagementObject obj in searcher.Get())
                {
                    if (obj["Number"] == null) continue;
                    int num = Convert.ToInt32(obj["Number"], CultureInfo.InvariantCulture);
                    int styleCode = obj["PartitionStyle"] != null ? Convert.ToInt32(obj["PartitionStyle"], CultureInfo.InvariantCulture) : 0;
                    string style = styleCode switch
                    {
                        1 => "MBR",
                        2 => "GPT",
                        _ => "RAW/Unknown"
                    };

                    string guid = obj["Guid"]?.ToString()?.Trim();
                    string sig = obj["Signature"] != null
                        ? $"0x{Convert.ToUInt32(obj["Signature"], CultureInfo.InvariantCulture):X8}"
                        : string.Empty;

                    map[num] = new MsftDiskEntry
                    {
                        PartitionStyle = style,
                        GuidOrSignature = styleCode == 2 ? NonEmpty(guid) : NonEmpty(sig)
                    };
                }
            }
            catch
            {
                // Optional storage namespace
            }

            return map;
        }

        private static RawStoragePropertyResult QueryStorageDeviceProperty(string devicePath)
        {
            if (string.IsNullOrWhiteSpace(devicePath))
            {
                return new RawStoragePropertyResult { ErrorNote = "Invalid device path" };
            }

            try
            {
                // Access=0 requests metadata/IOCTL query without requiring raw read/write volume privileges
                using SafeFileHandle handle = NativeMethods.CreateFile(
                    devicePath,
                    0,
                    NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    NativeMethods.OPEN_EXISTING,
                    0,
                    IntPtr.Zero);

                if (handle == null || handle.IsInvalid)
                {
                    int err = Marshal.GetLastWin32Error();
                    return new RawStoragePropertyResult { ErrorNote = $"CreateFile failed (win32={err})" };
                }

                var query = new STORAGE_PROPERTY_QUERY
                {
                    PropertyId = 0, // StorageDeviceProperty
                    QueryType = 0,  // PropertyStandardQuery
                    AdditionalParameters = 0
                };

                int querySize = Marshal.SizeOf<STORAGE_PROPERTY_QUERY>();
                const int outSize = 4096;
                IntPtr inBuf = Marshal.AllocHGlobal(querySize);
                IntPtr outBuf = Marshal.AllocHGlobal(outSize);
                try
                {
                    Marshal.StructureToPtr(query, inBuf, fDeleteOld: false);
                    bool ok = NativeMethods.DeviceIoControl(
                        handle,
                        NativeMethods.IOCTL_STORAGE_QUERY_PROPERTY,
                        inBuf,
                        (uint)querySize,
                        outBuf,
                        (uint)outSize,
                        out uint bytesReturned,
                        IntPtr.Zero);

                    if (!ok)
                    {
                        int err = Marshal.GetLastWin32Error();
                        return new RawStoragePropertyResult { ErrorNote = $"DeviceIoControl failed (win32={err})" };
                    }

                    int descSize = Marshal.SizeOf<STORAGE_DEVICE_DESCRIPTOR>();
                    if (bytesReturned < descSize)
                    {
                        return new RawStoragePropertyResult { ErrorNote = $"Short descriptor ({bytesReturned} bytes)" };
                    }

                    byte[] raw = new byte[bytesReturned];
                    Marshal.Copy(outBuf, raw, 0, (int)bytesReturned);
                    var desc = Marshal.PtrToStructure<STORAGE_DEVICE_DESCRIPTOR>(outBuf);

                    string vendor = ReadAsciiZ(raw, desc.VendorIdOffset);
                    string product = ReadAsciiZ(raw, desc.ProductIdOffset);
                    string rev = ReadAsciiZ(raw, desc.ProductRevisionOffset);
                    string serial = ReadAsciiZ(raw, desc.SerialNumberOffset);
                    string modelDisplay = string.Join(" ", new[] { vendor, product, rev }.Where(s => !string.IsNullOrWhiteSpace(s)));

                    return new RawStoragePropertyResult
                    {
                        ModelDisplay = modelDisplay,
                        SerialNumber = serial,
                        BusType = FormatStorageBusType(desc.BusType)
                    };
                }
                finally
                {
                    Marshal.FreeHGlobal(inBuf);
                    Marshal.FreeHGlobal(outBuf);
                }
            }
            catch (Exception ex)
            {
                return new RawStoragePropertyResult { ErrorNote = ex.Message };
            }
        }

        private static string FormatStorageBusType(uint busType)
        {
            return busType switch
            {
                1 => "SCSI",
                2 => "ATAPI",
                3 => "ATA",
                7 => "USB",
                8 => "RAID",
                9 => "iSCSI",
                10 => "SAS",
                11 => "SATA",
                12 => "SD",
                13 => "MMC",
                14 => "Virtual",
                15 => "FileBackedVirtual",
                16 => "Spaces",
                17 => "NVMe",
                _ => $"BusType({busType})"
            };
        }

        #endregion

        #region Section 2: SMBIOS & Firmware

        private static void AppendSmbiosAndFirmwareSection(StringBuilder sb)
        {
            AppendSectionHeader(sb, "[SMBIOS & Firmware - Multi-Layer Cross-Check]");

            sb.AppendLine("  --- Layer 1: Raw GetSystemFirmwareTable('RSMB') ---");
            var rsmb = ReadAndParseRawSmbios();
            if (!string.IsNullOrWhiteSpace(rsmb.Error))
            {
                AppendKV(sb, "  RSMB Status", rsmb.Error);
            }
            else
            {
                AppendKV(sb, "  SMBIOS Version", $"{rsmb.MajorVersion}.{rsmb.MinorVersion} ({rsmb.TableLength} bytes)");
                AppendKV(sb, "  Type 0 BIOS Vendor", NonEmpty(rsmb.BiosVendor));
                AppendKV(sb, "  Type 0 BIOS Version", NonEmpty(rsmb.BiosVersion));
                AppendKV(sb, "  Type 0 BIOS Release Date", NonEmpty(rsmb.BiosReleaseDate));
                AppendKV(sb, "  Type 1 System Manufacturer", NonEmpty(rsmb.SystemManufacturer));
                AppendKV(sb, "  Type 1 System Product", NonEmpty(rsmb.SystemProduct));
                AppendKV(sb, "  Type 1 System Serial", NonEmpty(rsmb.SystemSerial));
                AppendKV(sb, "  Type 1 System UUID", NonEmpty(rsmb.SystemUuid));
                AppendKV(sb, "  Type 2 Baseboard Manufacturer", NonEmpty(rsmb.BoardManufacturer));
                AppendKV(sb, "  Type 2 Baseboard Product", NonEmpty(rsmb.BoardProduct));
                AppendKV(sb, "  Type 2 Baseboard Serial", NonEmpty(rsmb.BoardSerial));
                AppendKV(sb, "  Type 3 Chassis Serial", NonEmpty(rsmb.ChassisSerial));
                AppendKV(sb, "  Type 3 Chassis Asset Tag", NonEmpty(rsmb.ChassisAssetTag));
                AppendKV(sb, "  Type 4 Processor Version", NonEmpty(rsmb.ProcessorVersion));
                AppendKV(sb, "  Type 4 Processor ID", NonEmpty(rsmb.ProcessorIdHex));
            }

            sb.AppendLine("  --- Layer 2: Live WMI SMBIOS ---");
            AppendWmiSingle(sb, "Win32_ComputerSystemProduct", new[]
            {
                ("WMI System Vendor", "Vendor"),
                ("WMI System Name", "Name"),
                ("WMI System Serial", "IdentifyingNumber"),
                ("WMI System UUID", "UUID")
            });
            AppendWmiSingle(sb, "Win32_BaseBoard", new[]
            {
                ("WMI Baseboard Manufacturer", "Manufacturer"),
                ("WMI Baseboard Product", "Product"),
                ("WMI Baseboard Serial", "SerialNumber")
            });
            AppendWmiSingle(sb, "Win32_BIOS", new[]
            {
                ("WMI BIOS Manufacturer", "Manufacturer"),
                ("WMI BIOS Version", "SMBIOSBIOSVersion"),
                ("WMI BIOS Serial", "SerialNumber")
            });
            AppendWmiSingle(sb, "Win32_SystemEnclosure", new[]
            {
                ("WMI Chassis Serial", "SerialNumber"),
                ("WMI Chassis Asset Tag", "SMBIOSAssetTag")
            });
            AppendWmiSingle(sb, "Win32_Processor", new[]
            {
                ("WMI Processor Name", "Name"),
                ("WMI ProcessorId", "ProcessorId")
            });

            sb.AppendLine("  --- Layer 3: External Firmware Tool Readback ---");
            AppendKV(sb, "  External NVRAM Tool", "Disabled (read-only OS/WMI/RSMB sources used)");

            sb.AppendLine("  --- Layer 4: RAM BIOS Hive & SystemInformation ---");
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            {
                foreach (string field in SmbiosTempEngine.HardwareBiosFields)
                {
                    AppendKV(sb, $"  BIOS Hive {field}", ReadRegValueDisplay(hklm, SmbiosTempEngine.HardwareBiosPath, field));
                }
                AppendKV(sb, "  SystemInfo ComputerHardwareId", ReadRegValueDisplay(hklm, SmbiosTempEngine.SystemInfoPath, "ComputerHardwareId"));
            }

            sb.AppendLine("  --- Read-Only Firmware Security Audit ---");
            AppendKV(sb, "  Firmware Type", QueryFirmwareType());
            AppendKV(sb, "  Secure Boot State", QuerySecureBootState());
            AppendTpmAudit(sb);

            sb.AppendLine();
        }

        private sealed class ParsedSmbiosInfo
        {
            public byte MajorVersion { get; set; }
            public byte MinorVersion { get; set; }
            public int TableLength { get; set; }
            public string Error { get; set; }
            public string BiosVendor { get; set; }
            public string BiosVersion { get; set; }
            public string BiosReleaseDate { get; set; }
            public string SystemManufacturer { get; set; }
            public string SystemProduct { get; set; }
            public string SystemSerial { get; set; }
            public string SystemUuid { get; set; }
            public string BoardManufacturer { get; set; }
            public string BoardProduct { get; set; }
            public string BoardSerial { get; set; }
            public string ChassisSerial { get; set; }
            public string ChassisAssetTag { get; set; }
            public string ProcessorVersion { get; set; }
            public string ProcessorIdHex { get; set; }
        }

        private static ParsedSmbiosInfo ReadAndParseRawSmbios()
        {
            var info = new ParsedSmbiosInfo();
            try
            {
                uint required = NativeMethods.GetSystemFirmwareTable(NativeMethods.RSMB_PROVIDER_SIGNATURE, 0, null, 0);
                if (required < 8)
                {
                    info.Error = $"GetSystemFirmwareTable('RSMB') returned {required} (win32={Marshal.GetLastWin32Error()})";
                    return info;
                }

                byte[] buf = new byte[required];
                uint written = NativeMethods.GetSystemFirmwareTable(NativeMethods.RSMB_PROVIDER_SIGNATURE, 0, buf, required);
                if (written < 8)
                {
                    info.Error = $"GetSystemFirmwareTable('RSMB') read failed (win32={Marshal.GetLastWin32Error()})";
                    return info;
                }

                info.MajorVersion = buf[1];
                info.MinorVersion = buf[2];
                int tableLen = BitConverter.ToInt32(buf, 4);
                int maxEnd = Math.Min(buf.Length, 8 + Math.Max(tableLen, 0));
                info.TableLength = maxEnd - 8;

                int pos = 8;
                while (pos + 4 <= maxEnd)
                {
                    byte type = buf[pos];
                    byte length = buf[pos + 1];
                    if (length < 4 || pos + length > maxEnd)
                    {
                        break;
                    }

                    // Collect 1-based ASCII string table immediately following the formatted section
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
                            while (strPos < maxEnd && buf[strPos] != 0)
                            {
                                strPos++;
                            }

                            strings.Add(Encoding.ASCII.GetString(buf, start, strPos - start).Trim());
                            if (strPos < maxEnd) strPos++; // skip NUL
                            if (strPos < maxEnd && buf[strPos] == 0)
                            {
                                strPos++; // double NUL terminator
                                break;
                            }
                        }
                    }

                    string GetStr(int fieldOffset)
                    {
                        if (fieldOffset >= length) return string.Empty;
                        byte idx = buf[pos + fieldOffset];
                        if (idx == 0 || idx > strings.Count) return string.Empty;
                        return strings[idx - 1];
                    }

                    switch (type)
                    {
                        case 0: // BIOS
                            info.BiosVendor ??= GetStr(4);
                            info.BiosVersion ??= GetStr(5);
                            info.BiosReleaseDate ??= GetStr(8);
                            break;

                        case 1: // System
                            info.SystemManufacturer ??= GetStr(4);
                            info.SystemProduct ??= GetStr(5);
                            info.SystemSerial ??= GetStr(7);
                            if (length >= 24 && string.IsNullOrEmpty(info.SystemUuid))
                            {
                                byte[] uuidBytes = new byte[16];
                                Array.Copy(buf, pos + 8, uuidBytes, 0, 16);
                                info.SystemUuid = FormatSmbiosUuid(uuidBytes);
                            }
                            break;

                        case 2: // Baseboard
                            info.BoardManufacturer ??= GetStr(4);
                            info.BoardProduct ??= GetStr(5);
                            info.BoardSerial ??= GetStr(7);
                            break;

                        case 3: // Chassis
                            info.ChassisSerial ??= GetStr(7);
                            info.ChassisAssetTag ??= GetStr(8);
                            break;

                        case 4: // Processor
                            if (string.IsNullOrEmpty(info.ProcessorVersion))
                            {
                                info.ProcessorVersion = GetStr(16);
                            }
                            if (length >= 16 && string.IsNullOrEmpty(info.ProcessorIdHex))
                            {
                                ulong pid = BitConverter.ToUInt64(buf, pos + 8);
                                info.ProcessorIdHex = pid.ToString("X16", CultureInfo.InvariantCulture);
                            }
                            break;

                        case 127: // End-of-table
                            return info;
                    }

                    if (strPos <= pos) break;
                    pos = strPos;
                }
            }
            catch (Exception ex)
            {
                info.Error = ex.Message;
            }

            return info;
        }

        private static string FormatSmbiosUuid(byte[] b)
        {
            if (b == null || b.Length != 16) return string.Empty;
            // SMBIOS 2.6+ stores first 3 fields little-endian, matching .NET Guid(byte[])
            return new Guid(b).ToString("D").ToUpperInvariant();
        }

        private static string QueryFirmwareType()
        {
            try
            {
                if (NativeMethods.GetFirmwareType(out uint fwType))
                {
                    return fwType switch
                    {
                        1 => "Legacy BIOS",
                        2 => "UEFI",
                        _ => $"Unknown ({fwType})"
                    };
                }
            }
            catch
            {
                // Fallback
            }

            return "Unknown";
        }

        private static string QuerySecureBootState()
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var key = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", writable: false);
                object val = key?.GetValue("UEFISecureBootEnabled");
                if (val != null)
                {
                    int enabled = Convert.ToInt32(val, CultureInfo.InvariantCulture);
                    return enabled == 1 ? "Enabled (1)" : $"Disabled ({enabled})";
                }
            }
            catch
            {
                // Best effort
            }

            return "Unavailable / Unsupported";
        }

        private static void AppendTpmAudit(StringBuilder sb)
        {
            try
            {
                var scope = new ManagementScope(@"\\.\root\cimv2\Security\MicrosoftTpm");
                scope.Connect();
                using var searcher = new ManagementObjectSearcher(
                    scope,
                    new ObjectQuery("SELECT IsActivated_InitialValue, IsEnabled_InitialValue, SpecVersion, ManufacturerIdTxt FROM Win32_Tpm"));
                bool found = false;
                foreach (ManagementObject obj in searcher.Get())
                {
                    found = true;
                    string spec = obj["SpecVersion"]?.ToString()?.Trim();
                    string mfr = obj["ManufacturerIdTxt"]?.ToString()?.Trim();
                    string enabled = obj["IsEnabled_InitialValue"]?.ToString();
                    string activated = obj["IsActivated_InitialValue"]?.ToString();
                    AppendKV(sb, "  TPM Status", $"Present | Enabled={NonEmpty(enabled)} | Activated={NonEmpty(activated)}");
                    AppendKV(sb, "  TPM Spec / Manufacturer", $"Spec={NonEmpty(spec)} | Manufacturer={NonEmpty(mfr)}");
                    break;
                }

                if (!found)
                {
                    AppendKV(sb, "  TPM Status", "Not detected via Win32_Tpm");
                }
            }
            catch (Exception ex)
            {
                AppendKV(sb, "  TPM Status", $"Unavailable ({ex.Message})");
            }
        }

        #endregion

        #region Section 3: Network

        private static void AppendNetworkSection(StringBuilder sb)
        {
            AppendSectionHeader(sb, "[Network - Active, Permanent Burned-in MAC, Registry & IPv6]");

            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    .OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase))
                {
                    string curMac = FormatMacBytes(nic.GetPhysicalAddress()?.GetAddressBytes());
                    string permMac = QueryPermanentNdisMac(nic.Id);
                    bool diff = !string.IsNullOrEmpty(curMac) &&
                                !string.IsNullOrEmpty(permMac) &&
                                !string.Equals(curMac, permMac, StringComparison.OrdinalIgnoreCase);

                    sb.AppendLine($"  --- {nic.Name} ({nic.OperationalStatus}) ---");
                    AppendKV(sb, "  Description", NonEmpty(nic.Description));
                    AppendKV(sb, "  Interface GUID", NonEmpty(nic.Id));
                    AppendKV(sb, "  Current MAC", NonEmpty(curMac));
                    AppendKV(sb, "  Permanent MAC (NDIS OID)", NonEmpty(permMac) + (diff ? " [DIFFERS FROM CURRENT]" : string.Empty));
                }
            }
            catch (Exception ex)
            {
                AppendKV(sb, "  Adapter Enumeration Error", ex.Message);
            }

            sb.AppendLine("  --- Registry Network Class Slots (0000..Max) ---");
            int slotCount = 0;
            int withAddressCount = 0;
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var netRoot = hklm.OpenSubKey(RealUserModeEngine.NetClassBasePath, writable: false);
                if (netRoot != null)
                {
                    foreach (string sub in netRoot.GetSubKeyNames()
                        .Where(n => !string.IsNullOrEmpty(n) && n.All(char.IsDigit))
                        .OrderBy(n => int.TryParse(n, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : int.MaxValue))
                    {
                        using var sk = netRoot.OpenSubKey(sub, writable: false);
                        if (sk == null) continue;
                        string desc = sk.GetValue("DriverDesc")?.ToString()?.Trim();
                        string cfgId = sk.GetValue("NetCfgInstanceId")?.ToString()?.Trim();
                        if (string.IsNullOrWhiteSpace(desc) && string.IsNullOrWhiteSpace(cfgId)) continue;

                        string labelDesc = !string.IsNullOrWhiteSpace(desc) ? desc : cfgId;
                        string regMacRaw = sk.GetValue("NetworkAddress")?.ToString()?.Trim();
                        string regMac = FormatMacString(regMacRaw);
                        string displayVal;
                        if (!string.IsNullOrWhiteSpace(regMacRaw))
                        {
                            withAddressCount++;
                            displayVal = !string.IsNullOrEmpty(regMac) ? regMac : regMacRaw;
                        }
                        else
                        {
                            displayVal = "(absent)";
                        }

                        slotCount++;
                        AppendKV(sb, $"  Reg [{sub}] {labelDesc}", displayVal);
                    }

                    AppendKV(sb, "  Registry NetClass Summary", $"{withAddressCount}/{slotCount} slots have NetworkAddress set");
                }
            }
            catch (Exception ex)
            {
                AppendKV(sb, "  Registry Slot Error", ex.Message);
            }

            if (slotCount == 0)
            {
                AppendKV(sb, "  Registry Network Slots", "(none found)");
            }

            sb.AppendLine("  --- IPv6 DUID & ARP Table ---");
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            {
                AppendKV(sb, "  Tcpip6 Dhcpv6DUID", ReadRegBinaryHex(hklm, @"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters", "Dhcpv6DUID"));
            }
            AppendKV(sb, "  Live ARP Entry Count", QueryArpEntryCount().ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();
        }

        private static string QueryPermanentNdisMac(string adapterGuid)
        {
            if (string.IsNullOrWhiteSpace(adapterGuid)) return "N/A";
            try
            {
                string devicePath = @"\\.\" + adapterGuid.Trim();
                using SafeFileHandle handle = NativeMethods.CreateFile(
                    devicePath,
                    0,
                    NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    NativeMethods.OPEN_EXISTING,
                    0,
                    IntPtr.Zero);

                if (handle == null || handle.IsInvalid)
                {
                    return "N/A";
                }

                IntPtr inBuf = Marshal.AllocHGlobal(sizeof(uint));
                IntPtr outBuf = Marshal.AllocHGlobal(6);
                try
                {
                    Marshal.WriteInt32(inBuf, unchecked((int)NativeMethods.OID_802_3_PERMANENT_ADDRESS));
                    bool ok = NativeMethods.DeviceIoControl(
                        handle,
                        NativeMethods.IOCTL_NDIS_QUERY_GLOBAL_STATS,
                        inBuf,
                        sizeof(uint),
                        outBuf,
                        6,
                        out uint bytesReturned,
                        IntPtr.Zero);

                    if (!ok || bytesReturned < 6)
                    {
                        return "N/A";
                    }

                    byte[] mac = new byte[6];
                    Marshal.Copy(outBuf, mac, 0, 6);
                    return FormatMacBytes(mac);
                }
                finally
                {
                    Marshal.FreeHGlobal(inBuf);
                    Marshal.FreeHGlobal(outBuf);
                }
            }
            catch
            {
                return "N/A";
            }
        }

        private static int QueryArpEntryCount()
        {
            try
            {
                int size = 0;
                NativeMethods.GetIpNetTable(IntPtr.Zero, ref size, bOrder: false);
                if (size < 4) return 0;

                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    int rc = NativeMethods.GetIpNetTable(buffer, ref size, bOrder: false);
                    if (rc == 0)
                    {
                        return Marshal.ReadInt32(buffer);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch
            {
                // Best effort
            }

            return 0;
        }

        #endregion

        #region Section 4: System & OS Identity

        private static void AppendSystemOsSection(StringBuilder sb)
        {
            AppendSectionHeader(sb, "[System & OS Identity]");

            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            AppendKV(sb, "  MachineGuid", ReadRegValueDisplay(hklm, @"SOFTWARE\Microsoft\Cryptography", "MachineGuid"));
            AppendKV(sb, "  MachineId (SQM)", ReadRegValueDisplay(hklm, @"SOFTWARE\Microsoft\SQMClient", "MachineId"));
            AppendKV(sb, "  HwProfileGuid", ReadRegValueDisplay(hklm, @"SYSTEM\CurrentControlSet\Control\IDConfigDB\Hardware Profiles\0001", "HwProfileGuid"));
            AppendKV(sb, "  ActiveComputerName", ReadRegValueDisplay(hklm, @"SYSTEM\CurrentControlSet\Control\ComputerName\ActiveComputerName", "ComputerName"));
            AppendKV(sb, "  ComputerName", ReadRegValueDisplay(hklm, @"SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName", "ComputerName"));
            AppendKV(sb, "  Hostname", ReadRegValueDisplay(hklm, @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters", "Hostname"));
            AppendKV(sb, "  NV Hostname", ReadRegValueDisplay(hklm, @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters", "NV Hostname"));
            AppendKV(sb, "  ProductId", ReadRegValueDisplay(hklm, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductId"));
            AppendKV(sb, "  InstallDate", ReadRegValueDisplay(hklm, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "InstallDate"));
            AppendKV(sb, "  InstallTime", ReadRegValueDisplay(hklm, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "InstallTime"));
            AppendKV(sb, "  SusClientId", ReadRegValueDisplay(hklm, @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate", "SusClientId"));
            AppendKV(sb, "  ComputerHardwareId", ReadRegValueDisplay(hklm, @"SYSTEM\CurrentControlSet\Control\SystemInformation", "ComputerHardwareId"));

            string prodName = ReadRegValueDisplay(hklm, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName");
            string dispVer = ReadRegValueDisplay(hklm, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion");
            string buildNum = ReadRegValueDisplay(hklm, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber");
            string ubr = ReadRegValueDisplay(hklm, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR");
            string rtlVer = QueryRtlVersion();

            AppendKV(sb, "  OS Product / DisplayVersion", $"{prodName} ({dispVer})");
            AppendKV(sb, "  OS Build (Registry)", $"{buildNum}.{ubr}");
            AppendKV(sb, "  OS Version (RtlGetVersion)", rtlVer);
            sb.AppendLine();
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
                // Best effort
            }

            return Environment.OSVersion.VersionString;
        }

        #endregion

        #region Section 5: Volumes

        private static void AppendVolumesSection(StringBuilder sb)
        {
            AppendSectionHeader(sb, "[Volumes]");

            int count = 0;
            foreach (var drive in DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
            {
                count++;
                string rootPath = drive.Name.EndsWith("\\", StringComparison.Ordinal) ? drive.Name : drive.Name + "\\";
                var volName = new StringBuilder(261);
                var fsName = new StringBuilder(261);
                uint serial32 = 0;
                if (NativeMethods.GetVolumeInformation(
                    rootPath,
                    volName,
                    volName.Capacity,
                    out uint ser,
                    out _,
                    out _,
                    fsName,
                    fsName.Capacity))
                {
                    serial32 = ser;
                }

                var volGuid = new StringBuilder(128);
                string guidStr = NativeMethods.GetVolumeNameForVolumeMountPoint(rootPath, volGuid, (uint)volGuid.Capacity)
                    ? volGuid.ToString()
                    : "(unavailable)";

                string fs = fsName.Length > 0 ? fsName.ToString() : drive.DriveFormat;
                string label = volName.Length > 0 ? volName.ToString() : "(no label)";

                sb.AppendLine($"  --- Volume {rootPath} ---");
                AppendKV(sb, "  Filesystem / Label", $"{NonEmpty(fs)} | Label={label}");
                AppendKV(sb, "  OS Volume Serial", VolumeSerialEngine.FormatSerial32(serial32));
                AppendKV(sb, "  Volume GUID", guidStr);
            }

            if (count == 0)
            {
                AppendKV(sb, "  Volumes", "(none found)");
            }

            sb.AppendLine();
        }

        #endregion

        #region Section 6: Monitors (Deep Raw EDID Decoder)

        private static void AppendMonitorsSection(StringBuilder sb)
        {
            AppendSectionHeader(sb, "[Monitors - Deep Raw EDID Decoder]");

            int regCount = 0;
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var dispRoot = hklm.OpenSubKey(RealUserModeEngine.DisplayEnumBasePath, writable: false);
                if (dispRoot != null)
                {
                    foreach (string monId in dispRoot.GetSubKeyNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                    {
                        using var monKey = dispRoot.OpenSubKey(monId, writable: false);
                        if (monKey == null) continue;
                        foreach (string inst in monKey.GetSubKeyNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                        {
                            using var devParams = monKey.OpenSubKey($@"{inst}\Device Parameters", writable: false);
                            if (devParams == null) continue;

                            byte[] rawEdid = devParams.GetValue("EDID") as byte[];
                            byte[] overrideEdid = null;
                            using (var ovKey = devParams.OpenSubKey("EDID_OVERRIDE", writable: false))
                            {
                                overrideEdid = ovKey?.GetValue("0") as byte[];
                            }

                            if (rawEdid == null && overrideEdid == null) continue;

                            regCount++;
                            sb.AppendLine($"  --- {monId}\\{inst} ---");
                            AppendKV(sb, "  Raw EDID", DecodeEdidSummary(rawEdid));
                            AppendKV(sb, "  EDID_OVERRIDE\\0", overrideEdid != null ? DecodeEdidSummary(overrideEdid) : "(not set)");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppendKV(sb, "  Registry EDID Error", ex.Message);
            }

            if (regCount == 0)
            {
                AppendKV(sb, "  Registry Monitors", "(none found)");
            }

            sb.AppendLine("  --- Live WMI (root\\wmi WmiMonitorID) ---");
            int wmiCount = 0;
            try
            {
                var scope = new ManagementScope(@"\\.\root\wmi");
                scope.Connect();
                using var searcher = new ManagementObjectSearcher(
                    scope,
                    new ObjectQuery("SELECT InstanceName, ManufacturerName, UserFriendlyName, SerialNumberID FROM WmiMonitorID"));
                foreach (ManagementObject obj in searcher.Get())
                {
                    wmiCount++;
                    string instName = obj["InstanceName"]?.ToString()?.Trim();
                    string mfr = DecodeWmiUInt16String(obj["ManufacturerName"] as ushort[]);
                    string friendly = DecodeWmiUInt16String(obj["UserFriendlyName"] as ushort[]);
                    string serial = DecodeWmiUInt16String(obj["SerialNumberID"] as ushort[]);
                    AppendKV(sb, $"  WmiMonitorID [{wmiCount}]", $"{NonEmpty(instName)} | Mfr={NonEmpty(mfr)} | Name={NonEmpty(friendly)} | Serial={NonEmpty(serial)}");
                }
            }
            catch (Exception ex)
            {
                AppendKV(sb, "  WmiMonitorID Status", $"Unavailable ({ex.Message})");
            }

            if (wmiCount == 0)
            {
                AppendKV(sb, "  WmiMonitorID", "(none reported)");
            }

            sb.AppendLine();
        }

        private static string DecodeEdidSummary(byte[] edid)
        {
            if (edid == null || edid.Length < 128)
            {
                return edid == null ? "(missing)" : $"(invalid length: {edid.Length}B)";
            }

            // EISA 3-char manufacturer code at bytes 8..9
            ushort mfgRaw = (ushort)((edid[8] << 8) | edid[9]);
            char c1 = (char)(((mfgRaw >> 10) & 0x1F) + 'A' - 1);
            char c2 = (char)(((mfgRaw >> 5) & 0x1F) + 'A' - 1);
            char c3 = (char)((mfgRaw & 0x1F) + 'A' - 1);
            string eisa = $"{c1}{c2}{c3}";

            uint dwordSerial = BitConverter.ToUInt32(edid, 12);
            string asciiSerial = string.Empty;
            string monName = string.Empty;

            int[] descriptorOffsets = { 54, 72, 90, 108 };
            foreach (int off in descriptorOffsets)
            {
                if (off + 18 > 128) continue;
                if (edid[off] == 0x00 && edid[off + 1] == 0x00 && edid[off + 2] == 0x00)
                {
                    byte tag = edid[off + 3];
                    if (tag == 0xFF)
                    {
                        asciiSerial = DecodeEdidDescriptorText(edid, off + 5, 13);
                    }
                    else if (tag == 0xFC)
                    {
                        monName = DecodeEdidDescriptorText(edid, off + 5, 13);
                    }
                }
            }

            int sum = 0;
            for (int i = 0; i < 128; i++) sum += edid[i];
            bool checksumOk = (sum & 0xFF) == 0;

            return $"EISA={eisa} | dword=0x{dwordSerial:X8} | Serial={NonEmpty(asciiSerial)} | Name={NonEmpty(monName)} | Checksum=0x{edid[127]:X2} ({(checksumOk ? "OK" : "BAD")}) | {edid.Length}B";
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

        private static string DecodeWmiUInt16String(ushort[] values)
        {
            if (values == null || values.Length == 0) return string.Empty;
            var sb = new StringBuilder(values.Length);
            foreach (ushort v in values)
            {
                if (v == 0) break;
                sb.Append((char)v);
            }
            return sb.ToString().Trim();
        }

        #endregion

        #region Section 7: GPU & Peripherals

        private static void AppendGpuAndPeripheralsSection(StringBuilder sb)
        {
            AppendSectionHeader(sb, "[GPU & Peripherals - Read-Only Audit]");

            int gpuIdx = 0;
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name, PNPDeviceID, DriverVersion FROM Win32_VideoController");
                foreach (ManagementObject obj in searcher.Get())
                {
                    gpuIdx++;
                    AppendKV(sb, $"  GPU [{gpuIdx}] Name", NonEmpty(obj["Name"]?.ToString()?.Trim()));
                    AppendKV(sb, $"  GPU [{gpuIdx}] PNPDeviceID", NonEmpty(obj["PNPDeviceID"]?.ToString()?.Trim()));
                    AppendKV(sb, $"  GPU [{gpuIdx}] DriverVersion", NonEmpty(obj["DriverVersion"]?.ToString()?.Trim()));
                }
            }
            catch (Exception ex)
            {
                AppendKV(sb, "  GPU Audit Error", ex.Message);
            }

            int audioIdx = 0;
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name, PNPDeviceID FROM Win32_SoundDevice");
                foreach (ManagementObject obj in searcher.Get())
                {
                    audioIdx++;
                    AppendKV(sb, $"  Audio [{audioIdx}]", $"{NonEmpty(obj["Name"]?.ToString()?.Trim())} | {NonEmpty(obj["PNPDeviceID"]?.ToString()?.Trim())}");
                }
            }
            catch (Exception ex)
            {
                AppendKV(sb, "  Audio Audit Error", ex.Message);
            }

            int usbCount = 0;
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_USBController");
                foreach (ManagementObject _ in searcher.Get())
                {
                    usbCount++;
                }
            }
            catch
            {
                // Best effort
            }

            AppendKV(sb, "  USB Host Controllers Count", usbCount.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();
        }

        #endregion

        #region Shared Formatting & Read-Only Helpers

        private static void AppendSectionHeader(StringBuilder sb, string title)
        {
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine(title);
            sb.AppendLine("--------------------------------------------------------------------------------");
        }

        private static void AppendKV(StringBuilder sb, string key, string value)
        {
            sb.AppendLine($"{SanitizePrintable(key),-KeyWidth} : {SanitizePrintable(value ?? "(none)")}");
        }

        private static string SanitizePrintable(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var clean = new StringBuilder(text.Length);
            foreach (char ch in text)
            {
                if (ch == '\0') continue;
                if (ch == '\r' || ch == '\n' || ch == '\t')
                {
                    clean.Append(' ');
                }
                else if (ch >= 0x20)
                {
                    clean.Append(ch);
                }
            }
            return clean.ToString();
        }

        private static void AppendWmiSingle(StringBuilder sb, string wmiClass, (string Label, string Prop)[] fields)
        {
            try
            {
                string propList = string.Join(", ", fields.Select(f => f.Prop).Distinct(StringComparer.OrdinalIgnoreCase));
                using var searcher = new ManagementObjectSearcher($"SELECT {propList} FROM {wmiClass}");
                foreach (ManagementObject obj in searcher.Get())
                {
                    foreach (var (label, prop) in fields)
                    {
                        AppendKV(sb, $"  {label}", NonEmpty(obj[prop]?.ToString()?.Trim()));
                    }
                    return;
                }
            }
            catch (Exception ex)
            {
                AppendKV(sb, $"  {wmiClass}", $"Unavailable ({ex.Message})");
            }
        }

        private static string ReadRegValueDisplay(RegistryKey root, string subKeyPath, string valueName)
        {
            try
            {
                using var key = root.OpenSubKey(subKeyPath, writable: false);
                object val = key?.GetValue(valueName);
                if (val == null) return "(not set)";
                if (val is byte[] bytes)
                {
                    return BitConverter.ToString(bytes).Replace("-", string.Empty);
                }
                if (val is string[] multi)
                {
                    return string.Join(" | ", multi);
                }
                return val.ToString();
            }
            catch (Exception ex)
            {
                return $"(error: {ex.Message})";
            }
        }

        private static string ReadRegBinaryHex(RegistryKey root, string subKeyPath, string valueName)
        {
            try
            {
                using var key = root.OpenSubKey(subKeyPath, writable: false);
                if (key?.GetValue(valueName) is byte[] bytes && bytes.Length > 0)
                {
                    return $"{BitConverter.ToString(bytes)} ({bytes.Length}B)";
                }
            }
            catch (Exception ex)
            {
                return $"(error: {ex.Message})";
            }

            return "(not set)";
        }

        private static string ReadAsciiZ(byte[] buf, uint offset)
        {
            if (buf == null || offset == 0 || offset >= buf.Length) return string.Empty;
            int end = (int)offset;
            while (end < buf.Length && buf[end] != 0) end++;
            return Encoding.ASCII.GetString(buf, (int)offset, end - (int)offset).Trim();
        }

        private static string FormatCapacity(ulong bytes)
        {
            if (bytes == 0) return "Unknown";
            double gb = bytes / (1024.0 * 1024.0 * 1024.0);
            if (gb >= 1024.0)
            {
                return $"{gb / 1024.0:F2} TB ({gb:F1} GB)";
            }
            return $"{gb:F1} GB";
        }

        private static string FormatMacBytes(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return string.Empty;
            return string.Join(":", bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
        }

        private static string FormatMacString(string raw)
        {
            string norm = RealUserModeEngine.NormalizeMacHex(raw);
            if (norm.Length != 12) return string.Empty;
            return string.Join(":", Enumerable.Range(0, 6).Select(i => norm.Substring(i * 2, 2)));
        }

        private static string NormalizeSerial(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            return new string(raw.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        }

        private static string NonEmpty(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? "(none)" : value.Trim();
        }

        #endregion
    }
}
