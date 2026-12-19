using System;
using System.Runtime.InteropServices;

namespace FullHWIDTempEngine
{
    internal static class HardwareConstants
    {
        internal const int MaxDisks = 8;
        internal const int MaxDiskModels = 8;
        internal const int MaxNsiMacs = 8;
        internal const int MaxSmbiosEntries = 16;
        internal const int MaxSystemIds = 8;
        internal const int MaxVolumes = 16;
        internal const int MaxNetworkAdapters = 8;
        internal const int MaxMonitors = 8;
    }

    public struct DiskOverrideEntry
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 160)]
        public byte[] RegSubPath;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] FakeModel;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] FakeSerial;

        public byte BusType;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)]
        public byte[] Reserved;

        public DiskOverrideEntry(int dummy = 0)
        {
            RegSubPath = new byte[160];
            FakeModel = new byte[64];
            FakeSerial = new byte[64];
            BusType = 0;
            Reserved = new byte[3];
        }

        public static void SetString(byte[] buffer, string value)
        {
            if (buffer == null) return;
            Array.Clear(buffer, 0, buffer.Length);
            if (!string.IsNullOrEmpty(value))
            {
                int len = Math.Min(value.Length, buffer.Length - 1);
                for (int i = 0; i < len; i++)
                {
                    buffer[i] = (byte)value[i];
                }
            }
        }

        public static string ToStringFromBytes(byte[] buffer)
        {
            if (buffer == null) return string.Empty;
            int nul = Array.IndexOf(buffer, (byte)0);
            if (nul >= 0)
                return System.Text.Encoding.ASCII.GetString(buffer, 0, nul);
            return System.Text.Encoding.ASCII.GetString(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct DiskModelEntry
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 160)]
        public byte[] RegSubPath;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] FakeModel;

        public DiskModelEntry(int dummy = 0)
        {
            RegSubPath = new byte[160];
            FakeModel = new byte[64];
        }

        public static void SetString(byte[] buffer, string value)
        {
            if (buffer == null) return;
            Array.Clear(buffer, 0, buffer.Length);
            if (!string.IsNullOrEmpty(value))
            {
                int len = Math.Min(value.Length, buffer.Length - 1);
                for (int i = 0; i < len; i++)
                {
                    buffer[i] = (byte)value[i];
                }
            }
        }

        public static string ToStringFromBytes(byte[] buffer)
        {
            if (buffer == null) return string.Empty;
            int nul = Array.IndexOf(buffer, (byte)0);
            if (nul >= 0)
                return System.Text.Encoding.ASCII.GetString(buffer, 0, nul);
            return System.Text.Encoding.ASCII.GetString(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct DiskModelList
    {
        public uint Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = HardwareConstants.MaxDiskModels)]
        public DiskModelEntry[] Entries;

        public DiskModelList(int dummy = 0)
        {
            Count = 0;
            Entries = new DiskModelEntry[HardwareConstants.MaxDiskModels];
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct SmbiosOverrideEntry
    {
        public byte Type;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)]
        public byte[] Reserved;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] Serial;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] AssetTag;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 36)]
        public byte[] UUID;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] BaseboardProduct;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] BaseboardManufacturer;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] ChassisSerial;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] SystemProduct;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] SystemVendor;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] SystemVersion;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] SystemSKU;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] SystemFamily;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] BiosVendor;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] BiosVersion;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] BiosReleaseDate;

        public byte EnableCpuProcessorId;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)]
        public byte[] Reserved2;

        public SmbiosOverrideEntry(int dummy = 0)
        {
            Type = 0;
            Reserved = new byte[3];
            Serial = new byte[64];
            AssetTag = new byte[64];
            UUID = new byte[36];
            BaseboardProduct = new byte[64];
            BaseboardManufacturer = new byte[64];
            ChassisSerial = new byte[64];
            SystemProduct = new byte[64];
            SystemVendor = new byte[64];
            SystemVersion = new byte[64];
            SystemSKU = new byte[64];
            SystemFamily = new byte[64];
            BiosVendor = new byte[64];
            BiosVersion = new byte[64];
            BiosReleaseDate = new byte[64];
            EnableCpuProcessorId = 0;
            Reserved2 = new byte[3];
        }

        public static void SetString(byte[] buffer, string value)
        {
            if (buffer == null) return;
            Array.Clear(buffer, 0, buffer.Length);
            if (!string.IsNullOrEmpty(value))
            {
                int len = Math.Min(value.Length, buffer.Length - 1);
                for (int i = 0; i < len; i++)
                {
                    buffer[i] = (byte)value[i];
                }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct SmbiosOverrideList
    {
        public uint Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = HardwareConstants.MaxSmbiosEntries)]
        public SmbiosOverrideEntry[] Entries;

        public SmbiosOverrideList(int dummy = 0)
        {
            Count = 0;
            Entries = new SmbiosOverrideEntry[HardwareConstants.MaxSmbiosEntries];
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct SystemIdOverrideEntry
    {
        public uint IdType;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 80)]
        public byte[] Value;

        public SystemIdOverrideEntry(int dummy = 0)
        {
            IdType = 0;
            Value = new byte[80];
        }

        public static void SetString(byte[] buffer, string value)
        {
            if (buffer == null) return;
            Array.Clear(buffer, 0, buffer.Length);
            if (!string.IsNullOrEmpty(value))
            {
                int len = Math.Min(value.Length, buffer.Length - 1);
                for (int i = 0; i < len; i++)
                {
                    buffer[i] = (byte)value[i];
                }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct SystemIdOverrideList
    {
        public uint Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = HardwareConstants.MaxSystemIds)]
        public SystemIdOverrideEntry[] Entries;

        public SystemIdOverrideList(int dummy = 0)
        {
            Count = 0;
            Entries = new SystemIdOverrideEntry[HardwareConstants.MaxSystemIds];
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct VolumeSerialEntry
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public ushort[] VolumeRoot;

        public uint Serial32;
        public byte IsSystemVolume;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)]
        public byte[] Reserved;

        public VolumeSerialEntry(int dummy = 0)
        {
            VolumeRoot = new ushort[64];
            Serial32 = 0;
            IsSystemVolume = 0;
            Reserved = new byte[3];
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct VolumeSerialList
    {
        public uint Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = HardwareConstants.MaxVolumes)]
        public VolumeSerialEntry[] Entries;

        public VolumeSerialList(int dummy = 0)
        {
            Count = 0;
            Entries = new VolumeSerialEntry[HardwareConstants.MaxVolumes];
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct NetworkMacEntry
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 80)]
        public byte[] NetCfgInstanceId;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] Description;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
        public byte[] OriginalMac;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
        public byte[] FakeMac;

        public byte IsVirtual;
        public byte IsPresent;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 2)]
        public byte[] Reserved;

        public NetworkMacEntry(int dummy = 0)
        {
            NetCfgInstanceId = new byte[80];
            Description = new byte[128];
            OriginalMac = new byte[6];
            FakeMac = new byte[6];
            IsVirtual = 0;
            IsPresent = 0;
            Reserved = new byte[2];
        }

        public static void SetString(byte[] buffer, string value)
        {
            if (buffer == null) return;
            Array.Clear(buffer, 0, buffer.Length);
            if (!string.IsNullOrEmpty(value))
            {
                int len = Math.Min(value.Length, buffer.Length - 1);
                for (int i = 0; i < len; i++)
                {
                    buffer[i] = (byte)value[i];
                }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct NetworkMacList
    {
        public uint Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = HardwareConstants.MaxNetworkAdapters)]
        public NetworkMacEntry[] Entries;

        public NetworkMacList(int dummy = 0)
        {
            Count = 0;
            Entries = new NetworkMacEntry[HardwareConstants.MaxNetworkAdapters];
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct MonitorEdidEntry
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 160)]
        public byte[] DeviceParametersKey;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] OriginalEdid;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] FakeEdid;

        public byte HasEdidOverride;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)]
        public byte[] Reserved;

        public MonitorEdidEntry(int dummy = 0)
        {
            DeviceParametersKey = new byte[160];
            OriginalEdid = new byte[128];
            FakeEdid = new byte[128];
            HasEdidOverride = 0;
            Reserved = new byte[3];
        }

        public static void SetString(byte[] buffer, string value)
        {
            if (buffer == null) return;
            Array.Clear(buffer, 0, buffer.Length);
            if (!string.IsNullOrEmpty(value))
            {
                int len = Math.Min(value.Length, buffer.Length - 1);
                for (int i = 0; i < len; i++)
                {
                    buffer[i] = (byte)value[i];
                }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct MonitorEdidList
    {
        public uint Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = HardwareConstants.MaxMonitors)]
        public MonitorEdidEntry[] Entries;

        public MonitorEdidList(int dummy = 0)
        {
            Count = 0;
            Entries = new MonitorEdidEntry[HardwareConstants.MaxMonitors];
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct TempEngineConfig
    {
        public uint StructVersion;
        public uint Flags;
        public uint LogLevel;
        public uint Reserved;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public ushort[] ProfileName;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public ushort[] SessionTag;

        public uint DiskCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = HardwareConstants.MaxDisks)]
        public DiskOverrideEntry[] Disks;

        public uint SmbiosCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = HardwareConstants.MaxSmbiosEntries)]
        public SmbiosOverrideEntry[] Smbios;

        public uint SystemIdCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = HardwareConstants.MaxSystemIds)]
        public SystemIdOverrideEntry[] SystemIds;

        public uint VolumeSerialCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = HardwareConstants.MaxVolumes)]
        public VolumeSerialEntry[] VolumeSerials;

        public uint NetworkMacCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = HardwareConstants.MaxNetworkAdapters)]
        public NetworkMacEntry[] NetworkMacs;

        public uint MonitorEdidCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = HardwareConstants.MaxMonitors)]
        public MonitorEdidEntry[] MonitorEdids;

        public byte EnableCpuProcessorId;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 7)]
        public byte[] CpuProcessorIdReserved;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public byte[] CpuProcessorId;
        public uint ExpectedSmbiosLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] ExpectedSmbiosHeader;

        public TempEngineConfig(int dummy = 0)
        {
            StructVersion = 0;
            Flags = 0;
            LogLevel = 0;
            Reserved = 0;
            ProfileName = new ushort[64];
            SessionTag = new ushort[64];
            DiskCount = 0;
            Disks = new DiskOverrideEntry[HardwareConstants.MaxDisks];
            SmbiosCount = 0;
            Smbios = new SmbiosOverrideEntry[HardwareConstants.MaxSmbiosEntries];
            SystemIdCount = 0;
            SystemIds = new SystemIdOverrideEntry[HardwareConstants.MaxSystemIds];
            VolumeSerialCount = 0;
            VolumeSerials = new VolumeSerialEntry[HardwareConstants.MaxVolumes];
            NetworkMacCount = 0;
            NetworkMacs = new NetworkMacEntry[HardwareConstants.MaxNetworkAdapters];
            MonitorEdidCount = 0;
            MonitorEdids = new MonitorEdidEntry[HardwareConstants.MaxMonitors];
            EnableCpuProcessorId = 0;
            CpuProcessorIdReserved = new byte[7];
            CpuProcessorId = new byte[8];
            ExpectedSmbiosLength = 0;
            ExpectedSmbiosHeader = new byte[32];
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct TempEngineStatus
    {
        public uint StructVersion;
        public uint DriverLoaded;
        public uint ConfigActive;
        public uint ActiveFlags;
        public uint ActiveLogLevel;
        public uint ConfigRevision;
        public uint TotalIoctlCount;
        public int LastNtStatus;

        public uint DiskHookActive;
        public uint DiskDevicesAttached;
        public uint DiskEntriesPatched;
        public uint DiskIoctlHitCount;

        public uint SmbiosHookActive;
        public uint SmbiosEntriesPatched;

        public uint SystemIdsHookActive;
        public uint SystemIdsEntriesPatched;

        public uint VolumesHookActive;
        public uint VolumesEntriesPatched;

        public uint NetworkHookActive;
        public uint NetworkEntriesPatched;

        public uint MonitorHookActive;
        public uint MonitorEntriesPatched;

        public uint CpuIdPatched;
        public uint CpuIdDiagnosticCode;
        public uint NsiHookActive;
        public uint NsiPatchCount;
        public uint BiosVersionPatched;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct DryRunEntry
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] SectionName;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] FieldName;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] OriginalValue;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] FakeValue;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] Status;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct DryRunResult
    {
        public uint StructVersion;
        public uint TotalEntries;
        public uint SuccessCount;
        public uint SkipCount;
        public uint ErrorCount;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 96)]
        public DryRunEntry[] Entries;

        public DryRunResult(int dummy = 0)
        {
            StructVersion = 0;
            TotalEntries = 0;
            SuccessCount = 0;
            SkipCount = 0;
            ErrorCount = 0;
            Entries = new DryRunEntry[96];
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct SelfCheckPath
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] SectionName;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] PathName;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] ExpectedValue;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] ActualValue;

        [MarshalAs(UnmanagedType.U1)]
        public bool Match;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)]
        public byte[] Reserved;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct SelfCheckSection
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] SectionName;

        public uint PathCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 24)]
        public SelfCheckPath[] Paths;

        public uint PassCount;
        public uint FailCount;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct SelfCheckResult
    {
        public uint StructVersion;
        public uint SectionCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
        public SelfCheckSection[] Sections;

        public uint TotalPaths;
        public uint TotalPass;
        public uint TotalFail;

        [MarshalAs(UnmanagedType.U1)]
        public bool OverallPass;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)]
        public byte[] Reserved;
    }

    public static class SharedContract
    {
        public const string DeviceName = @"\\.\HWIDTempEngine";

        public const uint IoctlSetConfig = 0x0022A004;
        public const uint IoctlClearConfig = 0x0022A008;
        public const uint IoctlGetStatus = 0x0022600C;
        public const uint IoctlGetConfig = 0x00226010;
        public const uint IoctlSetBiosVer = 0x0022A014;
        public const uint IoctlSetDiskModels = 0x0022A016;
        public const uint IoctlSetNsiMacs = 0x0022A018;
        public const uint IoctlSetSmbios = 0x0022A01A;
        public const uint IoctlSetSystemIds = 0x0022A01C;
        public const uint IoctlSetVolumeSerials = 0x0022A01E;
        public const uint IoctlSetNetworkMacs = 0x0022A020;
        public const uint IoctlSetMonitorEdid = 0x0022A022;
        public const uint IoctlDryRun = 0x00226024;
        public const uint IoctlSelfCheck = 0x00226028;

        public const uint ContractVersion = 2;
        public const int LabelChars = 64;

        public const uint FlagNone = 0x00000000;
        public const uint FlagDiagLogging = 0x00000001;
        public const uint FlagStrictValidate = 0x00000002;
        public const uint FlagDryRun = 0x00000004;
        public const uint FlagSelfCheck = 0x00000008;
        public const uint FlagValidMask = FlagDiagLogging | FlagStrictValidate | FlagDryRun | FlagSelfCheck;

        public const uint LogLevelOff = 0;
        public const uint LogLevelError = 1;
        public const uint LogLevelInfo = 2;
        public const uint LogLevelDebug = 3;
        public const uint LogLevelMax = LogLevelDebug;

        public const int ExpectedConfigSize = 24700;
        public const int ExpectedStatusSize = 108;
        public const int ExpectedDiskModelListSize = 1796;
        public const int ExpectedDiskOverrideEntrySize = 292;
        public const int ExpectedNetworkMacListSize = 1796;
        public const int ExpectedNsiMacListSize = 100;
        public const int ExpectedDryRunResultSize = 36884;
        public const int ExpectedSelfCheckResultSize = 51552;

        public static TempEngineConfig CreateConfig(
            string profileName = "TransparentWdmProfile",
            string sessionTag = "ManagedSession",
            uint flags = FlagDiagLogging | FlagStrictValidate,
            uint logLevel = LogLevelInfo)
        {
            if ((flags & ~FlagValidMask) != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(flags), $"Unsupported flags: 0x{flags:X8}");
            }

            if (logLevel > LogLevelMax)
            {
                throw new ArgumentOutOfRangeException(nameof(logLevel), $"LogLevel {logLevel} exceeds max {LogLevelMax}");
            }

            return new TempEngineConfig
            {
                StructVersion = ContractVersion,
                Flags = flags,
                LogLevel = logLevel,
                Reserved = 0,
                ProfileName = ToFixedWideUChars(profileName, LabelChars),
                SessionTag = ToFixedWideUChars(sessionTag, LabelChars),
                DiskCount = 0,
                Disks = new DiskOverrideEntry[HardwareConstants.MaxDisks],
                SmbiosCount = 0,
                Smbios = new SmbiosOverrideEntry[HardwareConstants.MaxSmbiosEntries],
                SystemIdCount = 0,
                SystemIds = new SystemIdOverrideEntry[HardwareConstants.MaxSystemIds],
                VolumeSerialCount = 0,
                VolumeSerials = new VolumeSerialEntry[HardwareConstants.MaxVolumes],
                NetworkMacCount = 0,
                NetworkMacs = new NetworkMacEntry[HardwareConstants.MaxNetworkAdapters],
                MonitorEdidCount = 0,
                MonitorEdids = new MonitorEdidEntry[HardwareConstants.MaxMonitors],
                EnableCpuProcessorId = 0,
                CpuProcessorIdReserved = new byte[7],
                CpuProcessorId = new byte[8],
                ExpectedSmbiosLength = 0,
                ExpectedSmbiosHeader = new byte[32]
            };
        }

        public static char[] ToFixedWideChars(string value, int capacity)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            var buffer = new char[capacity];
            if (!string.IsNullOrEmpty(value))
            {
                int copyLen = Math.Min(value.Length, capacity - 1);
                value.CopyTo(0, buffer, 0, copyLen);
            }
            buffer[capacity - 1] = '\0';
            return buffer;
        }

        public static ushort[] ToFixedWideUChars(string value, int capacity)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            var buffer = new ushort[capacity];
            if (!string.IsNullOrEmpty(value))
            {
                int copyLen = Math.Min(value.Length, capacity - 1);
                for (int i = 0; i < copyLen; i++)
                {
                    buffer[i] = (ushort)value[i];
                }
            }
            buffer[capacity - 1] = '\0';
            return buffer;
        }

        public static string ReadFixedWideString(char[] chars)
        {
            if (chars == null || chars.Length == 0) return string.Empty;
            int nul = Array.IndexOf(chars, '\0');
            return nul >= 0 ? new string(chars, 0, nul) : new string(chars);
        }

        public static string ReadFixedWideString(ushort[] chars)
        {
            if (chars == null || chars.Length == 0) return string.Empty;
            int nul = Array.IndexOf(chars, (ushort)'\0');
            int len = nul >= 0 ? nul : chars.Length;
            var result = new char[len];
            for (int i = 0; i < len; i++)
            {
                result[i] = (char)chars[i];
            }
            return new string(result);
        }

        public static void AssertSizes()
        {
            AssertLayout(verbose: true);
        }

        public static void AssertLayout(bool verbose = true)
        {
            int configSize = Marshal.SizeOf<TempEngineConfig>();
            int statusSize = Marshal.SizeOf<TempEngineStatus>();
            int diskEntrySize = Marshal.SizeOf<DiskOverrideEntry>();
            int diskModelListSize = Marshal.SizeOf<DiskModelList>();
            int networkMacListSize = Marshal.SizeOf<NetworkMacList>();
            int nsiMacListSize = Marshal.SizeOf<NsiMacList>();
            int dryRunSize = Marshal.SizeOf<DryRunResult>();
            int selfCheckSize = Marshal.SizeOf<SelfCheckResult>();

            if (verbose)
            {
                Console.WriteLine($"[SharedContract] TempEngineConfig = {configSize} bytes (expected {ExpectedConfigSize})");
                Console.WriteLine($"[SharedContract] TempEngineStatus = {statusSize} bytes (expected {ExpectedStatusSize})");
                Console.WriteLine($"[SharedContract] DiskOverrideEntry = {diskEntrySize} bytes (expected {ExpectedDiskOverrideEntrySize})");
                Console.WriteLine($"[SharedContract] DiskModelList = {diskModelListSize} bytes (expected {ExpectedDiskModelListSize})");
                Console.WriteLine($"[SharedContract] NetworkMacList = {networkMacListSize} bytes (expected {ExpectedNetworkMacListSize})");
                Console.WriteLine($"[SharedContract] NsiMacList = {nsiMacListSize} bytes (expected {ExpectedNsiMacListSize})");
                Console.WriteLine($"[SharedContract] DryRunResult = {dryRunSize} bytes (expected {ExpectedDryRunResultSize})");
                Console.WriteLine($"[SharedContract] SelfCheckResult = {selfCheckSize} bytes (expected {ExpectedSelfCheckResultSize})");
            }

            if (configSize != ExpectedConfigSize)
            {
                throw new InvalidOperationException($"TempEngineConfig size mismatch: {configSize} != {ExpectedConfigSize}");
            }

            if (statusSize != ExpectedStatusSize)
            {
                throw new InvalidOperationException($"TempEngineStatus size mismatch: {statusSize} != {ExpectedStatusSize}");
            }

            if (diskEntrySize != ExpectedDiskOverrideEntrySize)
            {
                throw new InvalidOperationException($"DiskOverrideEntry size mismatch: {diskEntrySize} != {ExpectedDiskOverrideEntrySize}");
            }

            if (diskModelListSize != ExpectedDiskModelListSize)
            {
                throw new InvalidOperationException($"DiskModelList size mismatch: {diskModelListSize} != {ExpectedDiskModelListSize}");
            }

            if (networkMacListSize != ExpectedNetworkMacListSize)
            {
                throw new InvalidOperationException($"NetworkMacList size mismatch: {networkMacListSize} != {ExpectedNetworkMacListSize}");
            }

            if (nsiMacListSize != ExpectedNsiMacListSize)
            {
                throw new InvalidOperationException($"NsiMacList size mismatch: {nsiMacListSize} != {ExpectedNsiMacListSize}");
            }

            if (dryRunSize != ExpectedDryRunResultSize)
            {
                throw new InvalidOperationException($"DryRunResult size mismatch: {dryRunSize} != {ExpectedDryRunResultSize}");
            }

            if (selfCheckSize != ExpectedSelfCheckResultSize)
            {
                throw new InvalidOperationException($"SelfCheckResult size mismatch: {selfCheckSize} != {ExpectedSelfCheckResultSize}");
            }

            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.StructVersion), 0);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.Flags), 4);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.LogLevel), 8);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.Reserved), 12);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.ProfileName), 16);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.SessionTag), 144);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.DiskCount), 272);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.Disks), 276);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.SmbiosCount), 2612);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.Smbios), 2616);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.SystemIdCount), 16632);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.SystemIds), 16636);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.VolumeSerialCount), 17308);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.VolumeSerials), 17312);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.NetworkMacCount), 19488);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.NetworkMacs), 19492);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.MonitorEdidCount), 21284);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.MonitorEdids), 21288);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.EnableCpuProcessorId), 24648);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.ExpectedSmbiosLength), 24664);
            AssertFieldOffset<TempEngineConfig>(nameof(TempEngineConfig.ExpectedSmbiosHeader), 24668);

            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.StructVersion), 0);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.DriverLoaded), 4);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.ConfigActive), 8);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.ActiveFlags), 12);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.ActiveLogLevel), 16);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.ConfigRevision), 20);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.TotalIoctlCount), 24);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.LastNtStatus), 28);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.DiskHookActive), 32);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.DiskDevicesAttached), 36);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.DiskEntriesPatched), 40);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.DiskIoctlHitCount), 44);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.SmbiosHookActive), 48);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.SmbiosEntriesPatched), 52);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.SystemIdsHookActive), 56);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.SystemIdsEntriesPatched), 60);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.VolumesHookActive), 64);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.VolumesEntriesPatched), 68);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.NetworkHookActive), 72);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.NetworkEntriesPatched), 76);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.MonitorHookActive), 80);
            AssertFieldOffset<TempEngineStatus>(nameof(TempEngineStatus.MonitorEntriesPatched), 84);
        }

        private static void AssertFieldOffset<T>(string fieldName, int expectedOffset) where T : struct
        {
            int actualOffset = (int)Marshal.OffsetOf<T>(fieldName);
            if (actualOffset != expectedOffset)
            {
                throw new InvalidOperationException(
                    $"{typeof(T).Name}.{fieldName} offset mismatch: {actualOffset} != {expectedOffset}");
            }
        }
    }
}