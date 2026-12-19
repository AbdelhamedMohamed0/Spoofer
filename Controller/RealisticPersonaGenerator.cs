using System;

namespace FullHWIDTempEngine
{
    /// <summary>
    /// Safe configuration builder wrapper for the transparent WDM contract.
    /// </summary>
    public class RealisticPersonaGenerator
    {
        private readonly PersonaGenerator _inner = new();

        public TempEngineConfig Generate(MachineTopology topo)
        {
            return _inner.Generate(topo);
        }

        public static void Validate(TempEngineConfig config)
        {
            SharedContract.AssertLayout(verbose: false);
            if (config.StructVersion != SharedContract.ContractVersion)
                throw new InvalidOperationException($"Unsupported StructVersion: {config.StructVersion}");
            if ((config.Flags & ~SharedContract.FlagValidMask) != 0)
                throw new InvalidOperationException($"Unsupported Flags: 0x{config.Flags:X8}");
            if (config.LogLevel > SharedContract.LogLevelMax)
                throw new InvalidOperationException($"LogLevel exceeds max: {config.LogLevel}");
            if (config.Reserved != 0)
                throw new InvalidOperationException("Reserved must be 0");
        }
    }
}
