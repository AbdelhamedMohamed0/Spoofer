using System;
using System.Runtime.InteropServices;

namespace FullHWIDTempEngine
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct NsiMacEntry
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
        public byte[] Original;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
        public byte[] Fake;

        public NsiMacEntry()
        {
            Original = new byte[6];
            Fake = new byte[6];
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct NsiMacList
    {
        public uint Count;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public NsiMacEntry[] Entries;

        public NsiMacList()
        {
            Count = 0;
            Entries = new NsiMacEntry[8];
        }
    }
}