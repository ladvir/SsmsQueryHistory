using System;

namespace SsmsQueryHistory
{
    /// <summary>Musí odpovídat sekci Symbols v SsmsQueryHistoryPackage.vsct.</summary>
    internal static class PackageIds
    {
        public const string PackageGuidString = "DF6CF03D-AC9D-4B22-BCA9-9E89BCBC11C7";
        public const string CommandSetGuidString = "D76768AD-42CE-4BF7-AF0C-94CB38B82C12";

        public static readonly Guid CommandSet = new Guid(CommandSetGuidString);

        public const int ShowHistoryWindowCommandId = 0x0100;
    }
}
