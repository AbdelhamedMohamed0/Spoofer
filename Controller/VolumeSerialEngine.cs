using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FullHWIDTempEngine
{
    public sealed class VolumeTargetInfo
    {
        public string VolumeRoot { get; set; }
        public string RootPath { get; set; }
        public string FileSystem { get; set; }
        public uint Serial32 { get; set; }
        public ulong? Serial64 { get; set; }
        public bool IsSystemDrive { get; set; }
    }

    public sealed class VolumeOperationResult
    {
        public bool Succeeded => FailedCount == 0;
        public int AppliedCount { get; set; }
        public int SkippedCount { get; set; }
        public int FailedCount { get; set; }
        public List<AuditEntry> Entries { get; } = new();
        public List<string> Logs { get; } = new();
    }

    /// <summary>
    /// Neutralized volume module. All direct disk/VBR sector writes and
    /// external volume-serial tool invocations have been removed. Only
    /// read-only volume enumeration and formatting remain.
    /// </summary>
    public sealed class VolumeSerialEngine
    {
        public VolumeSerialEngine(BackupStore backupStore = null, Action<string> logCallback = null)
        {
            _ = backupStore;
            _ = logCallback;
        }

        public static List<VolumeTargetInfo> EnumerateFixedVolumes()
        {
            var list = new List<VolumeTargetInfo>();
            string systemDrive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").TrimEnd('\\');

            foreach (var drive in DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
            {
                string vol = drive.Name.TrimEnd('\\');
                string rootPath = vol + "\\";
                uint serial32 = ReadVolumeSerial32(rootPath, out string fs);
                if (string.IsNullOrWhiteSpace(fs))
                {
                    try { fs = drive.DriveFormat; } catch { fs = "Unknown"; }
                }

                list.Add(new VolumeTargetInfo
                {
                    VolumeRoot = vol,
                    RootPath = rootPath,
                    FileSystem = fs ?? "Unknown",
                    Serial32 = serial32,
                    Serial64 = null,
                    IsSystemDrive = string.Equals(vol, systemDrive, StringComparison.OrdinalIgnoreCase)
                });
            }

            return list;
        }

        public VolumeOperationResult Apply(Dictionary<string, ulong> targetSerialsByVolume = null)
        {
            _ = targetSerialsByVolume;
            var result = new VolumeOperationResult { SkippedCount = 1 };
            result.Logs.Add("[VolumeSerialEngine] Disk and volume-serial writes are disabled.");
            return result;
        }

        public VolumeOperationResult Revert()
        {
            var result = new VolumeOperationResult { SkippedCount = 1 };
            result.Logs.Add("[VolumeSerialEngine] Disk and volume-serial writes are disabled.");
            return result;
        }

        public static string ResolveVolumeIdToolPath()
        {
            return null;
        }

        public static string FormatSerial32(uint serial)
        {
            return $"{(serial >> 16):X4}-{(serial & 0xFFFF):X4}";
        }

        private static uint ReadVolumeSerial32(string rootPath, out string fileSystem)
        {
            var volName = new StringBuilder(261);
            var fsName = new StringBuilder(261);
            if (NativeMethods.GetVolumeInformation(
                rootPath,
                volName,
                volName.Capacity,
                out uint serial,
                out _,
                out _,
                fsName,
                fsName.Capacity))
            {
                fileSystem = fsName.ToString();
                return serial;
            }

            fileSystem = "Unknown";
            return 0;
        }
    }
}
