using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Hub.Install;

internal static unsafe class Authenticode
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfo
    {
        public uint Size;
        public char* Path;
        public nint File, KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public nint Policy, Sip;
        public uint Ui, Revocation, UnionChoice;
        public FileInfo* File;
        public uint Action;
        public nint State, UrlReference;
        public uint Flags, UiContext;
        public nint SignatureSettings;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProviderCert
    {
        public uint Size;
        public nint Certificate;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(nint window, ref Guid policy, ref TrustData data);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern nint WTHelperProvDataFromStateData(nint state);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern nint WTHelperGetProvSignerFromChain(nint provider, uint index, int counterSigner, uint counterIndex);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern ProviderCert* WTHelperGetProvCertFromChain(nint signer, uint index);

    public static void Check(string path, string? expected)
    {
        if (expected is null) return;
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Authenticode requires Windows.");
        Guid policy = new("00AAC56B-CD44-11D0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
        fixed (char* fileName = path)
        {
            FileInfo file = new() { Size = (uint)sizeof(FileInfo), Path = fileName };
            TrustData data = new()
            {
                Size = (uint)sizeof(TrustData), Ui = 2, UnionChoice = 1, File = &file,
                Action = 1, Flags = 0x80 // WTD_STATEACTION_VERIFY, WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT
            };
            try
            {
                var result = WinVerifyTrust(-1, ref policy, ref data);
                if (result != 0)
                    throw new InvalidDataException($"Windows rejected the signature for {Path.GetFileName(path)} (0x{result:X8}).");

                // Read the signer Windows actually verified, including on multiply signed binaries.
                var provider = WTHelperProvDataFromStateData(data.State);
                var signer = provider == 0 ? 0 : WTHelperGetProvSignerFromChain(provider, 0, 0, 0);
                var entry = signer == 0 ? null : WTHelperGetProvCertFromChain(signer, 0);
                if (entry == null || entry->Certificate == 0)
                    throw new InvalidDataException("The verified publisher could not be determined.");
                using var cert = new X509Certificate2(entry->Certificate);
                var actual = cert.GetNameInfo(X509NameType.SimpleName, false);
                if (string.IsNullOrWhiteSpace(expected) || !actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Expected publisher {expected}, found {actual}.");
            }
            finally
            {
                data.Action = 2; // WTD_STATEACTION_CLOSE
                WinVerifyTrust(-1, ref policy, ref data);
            }
        }
    }
}
