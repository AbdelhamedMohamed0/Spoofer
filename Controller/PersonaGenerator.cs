using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace FullHWIDTempEngine
{
    /// <summary>
    /// Builds configuration payloads for the transparent WDM driver, including
    /// a temporary in-RAM CPU ProcessorId (SMBIOS Type 4 offset 0x08) spoof
    /// value plus build-independent SMBIOS table resolution hints
    /// (ExpectedSmbiosLength + ExpectedSmbiosHeader) captured from the live
    /// RSMB firmware table. The ProcessorId lives only in driver RAM and
    /// reverts on reboot or REVERT.
    /// </summary>
    public sealed class PersonaGenerator
    {
        private static readonly uint[] ValidIntelEaxModels = { 0x0E, 0x16, 0x17, 0x1A, 0x1C, 0x2D, 0x3A, 0x4F, 0x56, 0x66, 0x67, 0x6A, 0x6C, 0x7E, 0x86, 0x8C, 0x96, 0x97, 0x9A, 0xA5 };

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetSystemFirmwareTable(
            uint firmwareTableProviderSignature,
            uint firmwareTableID,
            [Out] byte[] pFirmwareTableBuffer,
            uint bufferSize);

        private const uint RSMB_PROVIDER_SIGNATURE = 0x52534D42; // 'RSMB'

        public TempEngineConfig Generate(MachineTopology topo = null)
        {
            _ = topo;
            SharedContract.AssertLayout(verbose: false);

            TempEngineConfig config = SharedContract.CreateConfig(
                profileName: "TransparentWdmProfile",
                sessionTag: "DiagnosticSession",
                flags: SharedContract.FlagDiagLogging | SharedContract.FlagStrictValidate,
                logLevel: SharedContract.LogLevelInfo);

            config.EnableCpuProcessorId = 1;
            config.CpuProcessorIdReserved = new byte[7];
            config.CpuProcessorId = GenerateCpuProcessorId();

            // Capture build-independent SMBIOS resolution hints from the live
            // RSMB firmware table so the kernel can locate the table without
            // fragile code-byte pattern scanning.
            CaptureRsmbHints(ref config);

            return config;
        }

        private static void CaptureRsmbHints(ref TempEngineConfig config)
        {
            try
            {
                uint required = GetSystemFirmwareTable(RSMB_PROVIDER_SIGNATURE, 0, null, 0);
                if (required < 8) return;

                byte[] buf = new byte[required];
                uint written = GetSystemFirmwareTable(RSMB_PROVIDER_SIGNATURE, 0, buf, required);
                if (written < 8) return;

                // RSMB layout: buf[0..3] header, buf[4..7] = table data length (Int32 LE),
                // buf[8..] = first SMBIOS structure header.
                uint tableLen = BitConverter.ToUInt32(buf, 4);
                if (tableLen < 64 || tableLen > 65536) return;

                config.ExpectedSmbiosLength = tableLen;

                int headerBytes = (int)Math.Min(32, written - 8);
                if (headerBytes > 0)
                {
                    config.ExpectedSmbiosHeader = new byte[32];
                    Array.Copy(buf, 8, config.ExpectedSmbiosHeader, 0, headerBytes);
                }
                else
                {
                    config.ExpectedSmbiosHeader = new byte[32];
                }
            }
            catch
            {
                // Best-effort; zero-initialized hints are already set by CreateConfig.
                config.ExpectedSmbiosLength = 0;
                config.ExpectedSmbiosHeader = new byte[32];
            }
        }

        private static byte[] GenerateCpuProcessorId()
        {
            // EDX: realistic Intel feature flags (BFEBFBFF is a common observed value).
            uint edx = 0xBFEBFBFFu;

            // EAX: family=6, randomized valid model + stepping.
            uint model = ValidIntelEaxModels[RandomNumberGenerator.GetInt32(ValidIntelEaxModels.Length)];
            uint stepping = (uint)RandomNumberGenerator.GetInt32(0, 16);
            uint eax = (6u << 8) | (model << 4) | stepping;

            byte[] id = new byte[8];
            // Bytes 0..3 = EAX little-endian.
            id[0] = (byte)(eax & 0xFF);
            id[1] = (byte)((eax >> 8) & 0xFF);
            id[2] = (byte)((eax >> 16) & 0xFF);
            id[3] = (byte)((eax >> 24) & 0xFF);
            // Bytes 4..7 = EDX little-endian.
            id[4] = (byte)(edx & 0xFF);
            id[5] = (byte)((edx >> 8) & 0xFF);
            id[6] = (byte)((edx >> 16) & 0xFF);
            id[7] = (byte)((edx >> 24) & 0xFF);
            return id;
        }
    }
}
