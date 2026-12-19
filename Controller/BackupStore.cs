using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text;
using Microsoft.Win32;

namespace FullHWIDTempEngine
{
    public sealed class BackupStore
    {
        public const string DefaultBackupFileName = "original_hwid_backup.json";
        private static readonly object FileSync = new();

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        public string BackupPath { get; }
        public string BackupDirectory => Path.GetDirectoryName(BackupPath) ?? AppContext.BaseDirectory;
        public StoredState State { get; private set; } = new();
        public bool HasBackup => File.Exists(BackupPath);

        public BackupStore()
            : this(ResolveDefaultBackupPath())
        {
        }

        public BackupStore(string backupPathOrDir)
        {
            if (string.IsNullOrWhiteSpace(backupPathOrDir))
            {
                BackupPath = ResolveDefaultBackupPath();
            }
            else if (backupPathOrDir.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                BackupPath = Path.GetFullPath(backupPathOrDir);
            }
            else
            {
                BackupPath = Path.GetFullPath(Path.Combine(backupPathOrDir, DefaultBackupFileName));
            }

            Directory.CreateDirectory(BackupDirectory);
            Load();
        }

        public static string ResolveOutDirectory()
        {
            string baseDir = AppContext.BaseDirectory;

            // Case 1: Running directly from Out\ (e.g., published single-file EXE)
            if (string.Equals(
                    Path.GetFileName(baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                    "Out",
                    StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetFullPath(baseDir);
            }

            // Case 2: Out\ exists directly beneath current base directory or working directory
            string childOut = Path.Combine(baseDir, "Out");
            if (Directory.Exists(childOut))
            {
                return Path.GetFullPath(childOut);
            }

            string cwdOut = Path.Combine(Environment.CurrentDirectory, "Out");
            if (Directory.Exists(cwdOut))
            {
                return Path.GetFullPath(cwdOut);
            }

            // Case 3: Running from Controller\bin\Release\net8.0-windows\... -> walk upward to locate Out\
            DirectoryInfo cursor = new DirectoryInfo(baseDir);
            for (int depth = 0; depth < 6 && cursor != null; depth++)
            {
                string candidateOut = Path.Combine(cursor.FullName, "Out");
                if (Directory.Exists(candidateOut))
                {
                    return Path.GetFullPath(candidateOut);
                }

                string candidateProj = Path.Combine(cursor.FullName, "Controller", "FullHWIDTempEngine.csproj");
                if (File.Exists(candidateProj))
                {
                    return Path.GetFullPath(candidateOut);
                }

                cursor = cursor.Parent;
            }

            return Path.GetFullPath(childOut);
        }

        public static string ResolveDefaultBackupPath()
        {
            return Path.Combine(ResolveOutDirectory(), DefaultBackupFileName);
        }

        private const string SettingsFileName = "settings.json";

        public static string ResolveSettingsPath()
        {
            return Path.Combine(ResolveOutDirectory(), SettingsFileName);
        }

        public static string LoadGameDirectory()
        {
            try
            {
                string path = ResolveSettingsPath();
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    var settings = JsonSerializer.Deserialize<Settings>(json, JsonOptions);
                    if (settings != null && !string.IsNullOrWhiteSpace(settings.GameDirectory) && Directory.Exists(settings.GameDirectory))
                    {
                        return settings.GameDirectory;
                    }
                }
            }
            catch { }
            return string.Empty;
        }

        public static void SaveGameDirectory(string gameDir)
        {
            try
            {
                string path = ResolveSettingsPath();
                var settings = new Settings { GameDirectory = gameDir ?? string.Empty };
                string json = JsonSerializer.Serialize(settings, JsonOptions);
                File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch { }
        }

        private sealed class Settings
        {
            public string GameDirectory { get; set; } = string.Empty;
        }

        public void Load()
        {
            lock (FileSync)
            {
                if (!HasBackup)
                {
                    State = new StoredState();
                    return;
                }

                try
                {
                    string json = File.ReadAllText(BackupPath);
                    State = JsonSerializer.Deserialize<StoredState>(json, JsonOptions) ?? new StoredState();
                }
                catch
                {
                    State = new StoredState();
                }
            }
        }

        public bool TryLoadBaseline(out StoredState state, out string error)
        {
            lock (FileSync)
            {
                state = null;
                error = null;

                if (!HasBackup)
                {
                    error = $"Backup file not found: {BackupPath}";
                    return false;
                }

                try
                {
                    string json = File.ReadAllText(BackupPath);
                    StoredState loaded = JsonSerializer.Deserialize<StoredState>(json, JsonOptions);
                    if (loaded == null)
                    {
                        error = $"Backup file could not be deserialized: {BackupPath}";
                        return false;
                    }

                    State = loaded;
                    state = loaded;
                    return true;
                }
                catch (Exception ex)
                {
                    error = $"Failed to read backup file '{BackupPath}': {ex.Message}";
                    return false;
                }
            }
        }

        /// <summary>
        /// Captures and atomically persists the original baseline snapshot ONLY if
        /// Out\original_hwid_backup.json does not already exist. Repeated Apply calls
        /// will never overwrite the true original baseline.
        /// </summary>
        public bool EnsureBaselineSnapshot(Func<StoredState> captureCallback)
        {
            if (captureCallback == null)
                throw new ArgumentNullException(nameof(captureCallback));

            lock (FileSync)
            {
                if (HasBackup)
                {
                    Load();
                    if (State != null && State.HasAnyEntries())
                    {
                        return false;
                    }
                }

                StoredState captured = captureCallback() ?? new StoredState();
                captured.SchemaVersion = StoredState.CurrentSchemaVersion;
                captured.IsBaselineCaptured = true;
                captured.CapturedAtUtc = DateTime.UtcNow;
                captured.CapturedAtUtcTicks = captured.CapturedAtUtc.Ticks;
                captured.MachineNameAtCapture = Environment.MachineName;

                State = captured;
                WriteAtomic(State, allowOverwrite: true);
                return true;
            }
        }

        /// <summary>
        /// Saves state atomically. If a valid baseline already exists on disk, only newly added
        /// entries (keys not already in the baseline) are merged so original baseline values
        /// are never overwritten by spoofed values on repeated Apply calls.
        /// </summary>
        public void Save()
        {
            lock (FileSync)
            {
                if (HasBackup)
                {
                    try
                    {
                        string existingJson = File.ReadAllText(BackupPath);
                        StoredState existing = JsonSerializer.Deserialize<StoredState>(existingJson, JsonOptions);
                        if (existing != null && existing.HasAnyEntries())
                        {
                            MergeMissingEntries(existing, State);
                            State = existing;
                            WriteAtomic(State, allowOverwrite: true);
                            return;
                        }
                    }
                    catch
                    {
                        // If existing file is corrupt/unreadable, fall through and write State atomically.
                    }
                }

                State ??= new StoredState();
                State.SchemaVersion = StoredState.CurrentSchemaVersion;
                State.IsBaselineCaptured = true;
                if (State.CapturedAtUtc == default)
                {
                    State.CapturedAtUtc = DateTime.UtcNow;
                    State.CapturedAtUtcTicks = State.CapturedAtUtc.Ticks;
                }
                if (string.IsNullOrWhiteSpace(State.MachineNameAtCapture))
                {
                    State.MachineNameAtCapture = Environment.MachineName;
                }

                WriteAtomic(State, allowOverwrite: true);
            }
        }

        /// <summary>
        /// Loads the backup, executes the restore callback, and archives or deletes
        /// Out\original_hwid_backup.json ONLY if restoration reports complete success.
        /// </summary>
        public BackupRestoreOutcome RestoreAndFinalize(
            Func<StoredState, bool> restoreCallback,
            bool archiveOnSuccess = true)
        {
            if (restoreCallback == null)
                throw new ArgumentNullException(nameof(restoreCallback));

            if (!TryLoadBaseline(out StoredState baseline, out string loadError))
            {
                return new BackupRestoreOutcome
                {
                    BackupFound = false,
                    RestoredSuccessfully = false,
                    BackupCleared = false,
                    Message = loadError
                };
            }

            bool restoredOk = restoreCallback(baseline);
            if (!restoredOk)
            {
                return new BackupRestoreOutcome
                {
                    BackupFound = true,
                    RestoredSuccessfully = false,
                    BackupCleared = false,
                    Message = $"Restore reported errors; preserved backup file at '{BackupPath}' so Revert can be retried."
                };
            }

            string archivedPath = FinalizeAfterSuccessfulRestore(archiveOnSuccess);
            return new BackupRestoreOutcome
            {
                BackupFound = true,
                RestoredSuccessfully = true,
                BackupCleared = !File.Exists(BackupPath),
                ArchivedBackupPath = archivedPath,
                Message = archiveOnSuccess && !string.IsNullOrEmpty(archivedPath)
                    ? $"All original values restored and backup archived to '{archivedPath}'."
                    : "All original values restored and backup file removed."
            };
        }

        /// <summary>
        /// Archives or deletes Out\original_hwid_backup.json after a verified restore.
        /// </summary>
        public string FinalizeAfterSuccessfulRestore(bool archiveInsteadOfDelete = true)
        {
            lock (FileSync)
            {
                string archivedPath = null;
                if (HasBackup)
                {
                    if (archiveInsteadOfDelete)
                    {
                        string archiveDir = Path.Combine(BackupDirectory, "backup_archive");
                        Directory.CreateDirectory(archiveDir);
                        string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
                        archivedPath = Path.Combine(archiveDir, $"original_hwid_backup_restored_{stamp}.json");
                        File.Move(BackupPath, archivedPath, overwrite: true);
                    }
                    else
                    {
                        File.Delete(BackupPath);
                    }
                }

                State = new StoredState();
                return archivedPath;
            }
        }

        public void Clear()
        {
            lock (FileSync)
            {
                State = new StoredState();
                if (HasBackup)
                {
                    File.Delete(BackupPath);
                }
            }
        }

        public void AddRegistryIfMissing(RegValueBackup entry)
        {
            if (entry == null) return;
            bool exists = State.Registry.Any(r =>
                string.Equals(r.Hive, entry.Hive, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.KeyPath, entry.KeyPath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.ValueName, entry.ValueName, StringComparison.OrdinalIgnoreCase));
            if (!exists) State.Registry.Add(entry);
        }

        public void AddCpuIfMissing(CpuBackup entry)
        {
            if (entry == null) return;
            bool exists = State.CpuNames.Any(c =>
                string.Equals(c.CoreKey, entry.CoreKey, StringComparison.OrdinalIgnoreCase));
            if (!exists) State.CpuNames.Add(entry);
        }

        public void AddMacIfMissing(MacBackup entry)
        {
            if (entry == null) return;
            bool exists = State.MacAddresses.Any(m =>
                string.Equals(m.ClassGuid, entry.ClassGuid, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(m.Instance, entry.Instance, StringComparison.OrdinalIgnoreCase));
            if (!exists) State.MacAddresses.Add(entry);
        }

        public void AddEdidIfMissing(EdidBackup entry)
        {
            if (entry == null) return;
            bool exists = State.MonitorEdids.Any(e =>
                string.Equals(e.DeviceParametersKey, entry.DeviceParametersKey, StringComparison.OrdinalIgnoreCase));
            if (!exists) State.MonitorEdids.Add(entry);
        }

        public void AddVolumeIfMissing(VolumeBackup entry)
        {
            if (entry == null) return;
            bool exists = State.VolumeSerials.Any(v =>
                string.Equals(v.VolumeRoot, entry.VolumeRoot, StringComparison.OrdinalIgnoreCase));
            if (!exists) State.VolumeSerials.Add(entry);
        }

        public void AddFirmwareIfMissing(FirmwareBackup entry)
        {
            if (entry == null) return;
            bool exists = State.FirmwareDmi.Any(f =>
                string.Equals(f.Field, entry.Field, StringComparison.OrdinalIgnoreCase));
            if (!exists) State.FirmwareDmi.Add(entry);
        }

        public void AddHyperVAdapterIfMissing(HyperVAdapterBackup entry)
        {
            if (entry == null) return;
            bool exists = State.HyperVAdapters.Any(h =>
                (!string.IsNullOrWhiteSpace(entry.InterfaceGuid) &&
                 string.Equals(h.InterfaceGuid, entry.InterfaceGuid, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(entry.AdapterName) &&
                 string.Equals(h.AdapterName, entry.AdapterName, StringComparison.OrdinalIgnoreCase)));
            if (!exists) State.HyperVAdapters.Add(entry);
        }

        public void AddSmbiosRegistryIfMissing(RegValueBackup entry)
        {
            if (entry == null) return;
            State.SmbiosRegistry ??= new List<RegValueBackup>();
            bool exists = State.SmbiosRegistry.Any(r =>
                string.Equals(r.Hive, entry.Hive, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.KeyPath, entry.KeyPath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.ValueName, entry.ValueName, StringComparison.OrdinalIgnoreCase));
            if (!exists) State.SmbiosRegistry.Add(entry);
        }

        private static void MergeMissingEntries(StoredState target, StoredState source)
        {
            if (target == null || source == null) return;

            foreach (var r in source.Registry)
            {
                if (!target.Registry.Any(x =>
                    string.Equals(x.Hive, r.Hive, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(x.KeyPath, r.KeyPath, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(x.ValueName, r.ValueName, StringComparison.OrdinalIgnoreCase)))
                {
                    target.Registry.Add(r);
                }
            }

            foreach (var c in source.CpuNames)
            {
                if (!target.CpuNames.Any(x =>
                    string.Equals(x.CoreKey, c.CoreKey, StringComparison.OrdinalIgnoreCase)))
                {
                    target.CpuNames.Add(c);
                }
            }

            foreach (var m in source.MacAddresses)
            {
                if (!target.MacAddresses.Any(x =>
                    string.Equals(x.ClassGuid, m.ClassGuid, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(x.Instance, m.Instance, StringComparison.OrdinalIgnoreCase)))
                {
                    target.MacAddresses.Add(m);
                }
            }

            foreach (var e in source.MonitorEdids)
            {
                if (!target.MonitorEdids.Any(x =>
                    string.Equals(x.DeviceParametersKey, e.DeviceParametersKey, StringComparison.OrdinalIgnoreCase)))
                {
                    target.MonitorEdids.Add(e);
                }
            }

            foreach (var v in source.VolumeSerials)
            {
                if (!target.VolumeSerials.Any(x =>
                    string.Equals(x.VolumeRoot, v.VolumeRoot, StringComparison.OrdinalIgnoreCase)))
                {
                    target.VolumeSerials.Add(v);
                }
            }

            foreach (var f in source.FirmwareDmi)
            {
                if (!target.FirmwareDmi.Any(x =>
                    string.Equals(x.Field, f.Field, StringComparison.OrdinalIgnoreCase)))
                {
                    target.FirmwareDmi.Add(f);
                }
            }

            if (source.HyperVAdapters != null)
            {
                target.HyperVAdapters ??= new List<HyperVAdapterBackup>();
                foreach (var h in source.HyperVAdapters)
                {
                    if (!target.HyperVAdapters.Any(x =>
                        (!string.IsNullOrWhiteSpace(h.InterfaceGuid) &&
                         string.Equals(x.InterfaceGuid, h.InterfaceGuid, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrWhiteSpace(h.AdapterName) &&
                         string.Equals(x.AdapterName, h.AdapterName, StringComparison.OrdinalIgnoreCase))))
                    {
                        target.HyperVAdapters.Add(h);
                    }
                }
            }

            if (source.SmbiosRegistry != null)
            {
                target.SmbiosRegistry ??= new List<RegValueBackup>();
                foreach (var s in source.SmbiosRegistry)
                {
                    if (!target.SmbiosRegistry.Any(x =>
                        string.Equals(x.Hive, s.Hive, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(x.KeyPath, s.KeyPath, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(x.ValueName, s.ValueName, StringComparison.OrdinalIgnoreCase)))
                    {
                        target.SmbiosRegistry.Add(s);
                    }
                }
            }
        }

        private void WriteAtomic(StoredState state, bool allowOverwrite)
        {
            Directory.CreateDirectory(BackupDirectory);
            string tempPath = BackupPath + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                byte[] utf8 = JsonSerializer.SerializeToUtf8Bytes(state, JsonOptions);
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    fs.Write(utf8, 0, utf8.Length);
                    fs.Flush(flushToDisk: true);
                }

                if (File.Exists(BackupPath))
                {
                    if (!allowOverwrite)
                    {
                        File.Delete(tempPath);
                        return;
                    }

                    File.Replace(tempPath, BackupPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tempPath, BackupPath);
                }
            }
            catch
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                    // Best-effort temp cleanup
                }
                throw;
            }
        }
    }

    public sealed class BackupRestoreOutcome
    {
        public bool BackupFound { get; set; }
        public bool RestoredSuccessfully { get; set; }
        public bool BackupCleared { get; set; }
        public string ArchivedBackupPath { get; set; }
        public string Message { get; set; }
    }

    public class StoredState
    {
        public const int CurrentSchemaVersion = 2;

        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public bool IsBaselineCaptured { get; set; }
        public DateTime CapturedAtUtc { get; set; } = DateTime.UtcNow;
        public long CapturedAtUtcTicks { get; set; } = DateTime.UtcNow.Ticks;
        public string MachineNameAtCapture { get; set; }

        public List<RegValueBackup> Registry { get; set; } = new();
        public List<RegValueBackup> SmbiosRegistry { get; set; } = new();
        public List<MacBackup> MacAddresses { get; set; } = new();
        public List<HyperVAdapterBackup> HyperVAdapters { get; set; } = new();
        public List<EdidBackup> MonitorEdids { get; set; } = new();
        public List<CpuBackup> CpuNames { get; set; } = new();
        public List<VolumeBackup> VolumeSerials { get; set; } = new();
        public List<FirmwareBackup> FirmwareDmi { get; set; } = new();

        public bool HasAnyEntries()
        {
            return (Registry != null && Registry.Count > 0) ||
                   (SmbiosRegistry != null && SmbiosRegistry.Count > 0) ||
                   (MacAddresses != null && MacAddresses.Count > 0) ||
                   (HyperVAdapters != null && HyperVAdapters.Count > 0) ||
                   (MonitorEdids != null && MonitorEdids.Count > 0) ||
                   (CpuNames != null && CpuNames.Count > 0) ||
                   (VolumeSerials != null && VolumeSerials.Count > 0) ||
                   (FirmwareDmi != null && FirmwareDmi.Count > 0);
        }
    }

    public class RegValueBackup
    {
        public string Hive { get; set; } = "HKLM";
        public string KeyPath { get; set; }
        public string ValueName { get; set; }
        public RegistryValueKind Kind { get; set; }
        public bool Existed { get; set; }
        public byte[] Data { get; set; }
        public string StringValue { get; set; }
        public uint? DWordValue { get; set; }
        public long? QWordValue { get; set; }
        public string[] MultiStringValue { get; set; }
    }

    public class MacBackup
    {
        public string ClassGuid { get; set; } = "{4d36e972-e325-11ce-bfc1-08002be10318}";
        public string Instance { get; set; }
        public string DriverDesc { get; set; }
        public string NetCfgInstanceId { get; set; }
        public string OriginalNetworkAddressString { get; set; }
        public byte[] OriginalNetworkAddress { get; set; }
        public bool NetworkAddressExisted { get; set; }
    }

    public class HyperVAdapterBackup
    {
        public string AdapterName { get; set; }
        public string InterfaceDescription { get; set; }
        public string InterfaceGuid { get; set; }
        public string PnPDeviceId { get; set; }
        public string AssociatedSwitchPnPDeviceId { get; set; }
        public bool OriginalEnabled { get; set; } = true;
        public string OriginalLiveMac { get; set; }
        public string AppliedMac { get; set; }

        public string NetClassSubkey { get; set; }
        public bool NetClassNetworkAddressExisted { get; set; }
        public string OriginalNetClassNetworkAddress { get; set; }

        public bool ManagementOsQueried { get; set; }
        public string ManagementOsAdapterName { get; set; }
        public string ManagementOsComputerName { get; set; }
        public bool OriginalDynamicMacAddressEnabled { get; set; }
        public string OriginalManagementOsMac { get; set; }

        public string VmsmpNicKeyPath { get; set; }
        public List<RegValueBackup> OriginalVmsmpValues { get; set; } = new();
    }

    public class EdidBackup
    {
        public int MonitorIndex { get; set; }
        public string EnumPath { get; set; }
        public string InstanceId { get; set; }
        public string DeviceParametersKey { get; set; }
        public byte[] OriginalEdid { get; set; }
        public byte[] OriginalEdidOverride { get; set; }
        public bool EdidExisted { get; set; }
        public bool EdidOverrideExisted { get; set; }
        public bool EdidOverrideSubkeyExisted { get; set; }
        public Dictionary<string, byte[]> OriginalEdidOverrideBlocks { get; set; }
        public List<RegValueBackup> OriginalEdidOverrideExtraValues { get; set; }
    }

    public class CpuBackup
    {
        public string CoreKey { get; set; }
        public string OriginalProcessorNameString { get; set; }
        public string OriginalIdentifier { get; set; }
        public bool ProcessorNameExisted { get; set; }
        public bool IdentifierExisted { get; set; }
    }

    public class VolumeBackup
    {
        public string VolumeRoot { get; set; }
        public string FileSystem { get; set; }
        public uint OriginalSerial { get; set; }
        public ulong? OriginalSerial64 { get; set; }
        public bool OriginalSerialExisted { get; set; }
        public byte[] OriginalBootSector { get; set; }
        public int BootSectorBytesRead { get; set; }
    }

    public class FirmwareBackup
    {
        public string Field { get; set; }
        public string OriginalValue { get; set; }
    }
}
