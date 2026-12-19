using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;

namespace FullHWIDTempEngine
{
    public enum BusType { Unknown, Sata, Nvme, NvmeOverFabrics, SCSI, USB, NVMe, RAID }

    public class DiskInfo
    {
        public string DeviceId { get; set; }
        public string Model { get; set; }
        public string Serial { get; set; }
        public BusType BusType { get; set; }
        public string VendorStyle { get; set; }
        public ulong SizeBytes { get; set; }
        public uint DiskSignature { get; set; }
        public List<PartitionInfo> Partitions { get; set; } = new();
    }

    public class PartitionInfo
    {
        public string DeviceId { get; set; }
        public Guid GptId { get; set; }
        public uint MbrSignature { get; set; }
        public string VolumeLetter { get; set; }
        public uint VolumeSerialNumber { get; set; }
        public string VolumeLabel { get; set; }
        public string VolumeGuid { get; set; }
    }

    public class NicInfo
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public string MacAddress { get; set; }
        public string PnpDeviceId { get; set; }
    }

    public class MonitorInfo
    {
        public string InstanceName { get; set; }
        public string Manufacturer { get; set; }
        public string EdidRaw { get; set; }
    }

    public class MachineTopology
    {
        public List<DiskInfo> Disks { get; set; } = new();
        public List<PartitionInfo> Volumes { get; set; } = new();
        public List<NicInfo> Nics { get; set; } = new();
        public string PciSubsysVendor { get; set; }
        public string CpuName { get; set; }
        public List<MonitorInfo> Monitors { get; set; } = new();
    }

    public static class TopologyScanner
    {
        public static MachineTopology Scan()
        {
            var topo = new MachineTopology();
            ScanDisks(topo);
            ScanVolumes(topo);
            ScanNics(topo);
            ScanPciSubsys(topo);
            ScanCpu(topo);
            ScanMonitors(topo);
            return topo;
        }

        private static System.Management.EnumerationOptions CreateWmiOptions() => new()
        {
            Timeout = TimeSpan.FromSeconds(8),
            ReturnImmediately = true,
            Rewindable = false
        };

        static void ScanDisks(MachineTopology topo)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    new ManagementScope(@"\\.\root\cimv2"),
                    new ObjectQuery("SELECT DeviceID, Model, SerialNumber, Size, InterfaceType, Manufacturer FROM Win32_DiskDrive"),
                    CreateWmiOptions());
                using ManagementObjectCollection results = searcher.Get();
                foreach (ManagementObject disk in results)
                {
                    using (disk)
                    {
                        var info = new DiskInfo
                        {
                            DeviceId = TryStr(disk, "DeviceID"),
                            Model = TryStr(disk, "Model"),
                            Serial = TryStr(disk, "SerialNumber"),
                            SizeBytes = TryULong(disk, "Size"),
                            BusType = ParseBusType(TryStr(disk, "InterfaceType")),
                            VendorStyle = TryStr(disk, "Manufacturer")
                        };
                        topo.Disks.Add(info);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Topology] Disk scan warning: {ex.Message}");
            }
        }

        static void ScanVolumes(MachineTopology topo)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    new ManagementScope(@"\\.\root\cimv2"),
                    new ObjectQuery("SELECT DeviceID, VolumeSerialNumber, VolumeName FROM Win32_LogicalDisk WHERE DriveType=3"),
                    CreateWmiOptions());
                using ManagementObjectCollection results = searcher.Get();
                foreach (ManagementObject vol in results)
                {
                    using (vol)
                    {
                        var part = new PartitionInfo
                        {
                            DeviceId = TryStr(vol, "DeviceID"),
                            VolumeLetter = TryStr(vol, "DeviceID"),
                            VolumeSerialNumber = TryUInt(vol, "VolumeSerialNumber"),
                            VolumeLabel = TryStr(vol, "VolumeName"),
                            VolumeGuid = TryStr(vol, "VolumeName")
                        };
                        topo.Volumes.Add(part);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Topology] Volume scan warning: {ex.Message}");
            }
        }

        static void ScanNics(MachineTopology topo)
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up &&
                    nic.OperationalStatus != OperationalStatus.Unknown)
                    continue;
                var mac = nic.GetPhysicalAddress().ToString();
                if (string.IsNullOrEmpty(mac) || mac == "000000000000") continue;
                topo.Nics.Add(new NicInfo
                {
                    Name = nic.Name,
                    Description = nic.Description,
                    MacAddress = mac,
                    PnpDeviceId = nic.Id
                });
            }
        }

        static void ScanPciSubsys(MachineTopology topo)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    new ManagementScope(@"\\.\root\cimv2"),
                    new ObjectQuery("SELECT PNPDeviceID FROM Win32_PnPEntity WHERE PNPClass='ComputerSystem'"),
                    CreateWmiOptions());
                using ManagementObjectCollection results = searcher.Get();
                foreach (ManagementObject obj in results)
                {
                    using (obj)
                    {
                        var pnp = TryStr(obj, "PNPDeviceID");
                        if (pnp.Contains("PCI"))
                        {
                            topo.PciSubsysVendor = pnp;
                            return;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Topology] PCI scan warning: {ex.Message}");
            }
        }

        static void ScanCpu(MachineTopology topo)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    new ManagementScope(@"\\.\root\cimv2"),
                    new ObjectQuery("SELECT Name FROM Win32_Processor"),
                    CreateWmiOptions());
                using ManagementObjectCollection results = searcher.Get();
                foreach (ManagementObject obj in results)
                {
                    using (obj)
                    {
                        topo.CpuName = TryStr(obj, "Name");
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Topology] CPU scan warning: {ex.Message}");
            }
            if (string.IsNullOrEmpty(topo.CpuName)) topo.CpuName = "Unknown CPU";
        }

        static void ScanMonitors(MachineTopology topo)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    new ManagementScope(@"\\.\root\wmi"),
                    new ObjectQuery("SELECT InstanceName, ManufacturerName FROM WmiMonitorID"),
                    CreateWmiOptions());
                using ManagementObjectCollection results = searcher.Get();
                foreach (ManagementObject obj in results)
                {
                    using (obj)
                    {
                        string mfr = string.Empty;
                        try
                        {
                            if (obj["ManufacturerName"] is ushort[] codes)
                            {
                                var chars = codes.TakeWhile(c => c != 0 && c >= 0x20 && c <= 0x7E).Select(c => (char)c).ToArray();
                                mfr = new string(chars).Trim();
                            }
                        }
                        catch
                        {
                            mfr = string.Empty;
                        }

                        topo.Monitors.Add(new MonitorInfo
                        {
                            InstanceName = TryStr(obj, "InstanceName"),
                            Manufacturer = mfr
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Topology] Monitor scan warning: {ex.Message}");
            }
        }

        static string TryStr(ManagementObject obj, string prop)
        {
            try { return obj[prop]?.ToString() ?? string.Empty; }
            catch { return string.Empty; }
        }

        static uint TryUInt(ManagementObject obj, string prop)
        {
            try { return Convert.ToUInt32(obj[prop]); }
            catch { return 0; }
        }

        static ulong TryULong(ManagementObject obj, string prop)
        {
            try { return Convert.ToUInt64(obj[prop]); }
            catch { return 0; }
        }

        static BusType ParseBusType(string iface)
        {
            var s = (iface ?? "").ToUpperInvariant();
            if (s.Contains("NVME")) return BusType.Nvme;
            if (s.Contains("SATA") || s.Contains("IDE")) return BusType.Sata;
            if (s.Contains("SCSI")) return BusType.SCSI;
            if (s.Contains("USB")) return BusType.USB;
            if (s.Contains("RAID")) return BusType.RAID;
            return BusType.Unknown;
        }
    }
}
