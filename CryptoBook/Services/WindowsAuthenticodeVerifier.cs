using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CryptoBook.Services
{
    internal enum AuthenticodeStatus
    {
        Valid,
        NotSigned,
        Invalid,
        UntrustedPublisher
    }

    internal interface IAuthenticodeVerifier
    {
        AuthenticodeStatus Verify(string filePath);
    }

    internal sealed class WindowsAuthenticodeVerifier: IAuthenticodeVerifier
    {
        private const int ErrorSuccess = 0;
        private const int TrustENoSignature = unchecked((int)0x800B0100);
        private const uint WtdUiNone = 2;
        private const uint WtdRevokeNone = 0;
        private const uint WtdChoiceFile = 1;
        private const uint WtdStateActionIgnore = 0;
        private const uint WtdStateActionVerify = 1;
        private const uint WtdStateActionClose = 2;
        private const uint WtdRevocationCheckChainExcludeRoot = 0x00000080;
        private static readonly Guid VerifyAction = new(
            "00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        private readonly string? publisherReferencePath;

        internal WindowsAuthenticodeVerifier(string? publisherReferencePath = null) =>
            this.publisherReferencePath = publisherReferencePath;

        internal static WindowsAuthenticodeVerifier ForApplicationUpdates()
        {
            string? executable = Environment.ProcessPath;
            bool isApplication = string.Equals(Path.GetFileName(executable), "CryptoBook.exe",
                StringComparison.OrdinalIgnoreCase);
            return new WindowsAuthenticodeVerifier(isApplication ? executable : string.Empty);
        }

        public AuthenticodeStatus Verify(string filePath)
        {
            AuthenticodeStatus status = Verify(filePath, offline: false,
                readSigner: publisherReferencePath is not null, out _, out byte[]? signer);
            if(status != AuthenticodeStatus.Valid || publisherReferencePath is null)
                return status;
            if(publisherReferencePath.Length == 0)
                return AuthenticodeStatus.UntrustedPublisher;

            // Both keys must come from the signatures that Windows actually validated.
            AuthenticodeStatus referenceStatus = Verify(publisherReferencePath, offline: false,
                readSigner: true, out _, out byte[]? expectedSigner);
            return referenceStatus == AuthenticodeStatus.Valid && signer is not null &&
                expectedSigner is not null && CryptographicOperations.FixedTimeEquals(signer, expectedSigner)
                ? AuthenticodeStatus.Valid
                : AuthenticodeStatus.UntrustedPublisher;
        }

        internal AuthenticodeStatus VerifyOffline(string filePath, out int statusCode) =>
            Verify(filePath, offline: true, readSigner: false, out statusCode, out _);

        internal int VerifyCatalogOffline(string catalogPath, string memberPath,
            byte[] memberHash, IntPtr memberHandle, IntPtr catalogAdmin)
        {
            IntPtr hash = Marshal.AllocHGlobal(memberHash.Length);
            IntPtr catalog = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustCatalogInfo>());
            try
            {
                Marshal.Copy(memberHash, 0, hash, memberHash.Length);
                var info = new WinTrustCatalogInfo
                {
                    Size = (uint)Marshal.SizeOf<WinTrustCatalogInfo>(),
                    CatalogPath = catalogPath,
                    MemberTag = Convert.ToHexString(memberHash),
                    MemberPath = memberPath,
                    MemberHandle = memberHandle,
                    CalculatedHash = hash,
                    CalculatedHashSize = (uint)memberHash.Length,
                    CatalogAdmin = catalogAdmin
                };
                Marshal.StructureToPtr(info, catalog, false);
                var data = new WinTrustData
                {
                    StructureSize = (uint)Marshal.SizeOf<WinTrustData>(),
                    UiChoice = WtdUiNone,
                    UnionChoice = 2, // WTD_CHOICE_CATALOG
                    FileInfoPointer = catalog,
                    ProviderFlags = 0x00001010
                };
                IntPtr pointer = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustData>());
                try
                {
                    Marshal.StructureToPtr(data, pointer, false);
                    Guid action = VerifyAction;
                    return WinVerifyTrust(new IntPtr(-1), ref action, pointer);
                }
                finally { Marshal.DestroyStructure<WinTrustData>(pointer); Marshal.FreeHGlobal(pointer); }
            }
            finally
            {
                Marshal.DestroyStructure<WinTrustCatalogInfo>(catalog);
                Marshal.FreeHGlobal(catalog);
                Marshal.FreeHGlobal(hash);
            }
        }

        private static AuthenticodeStatus Verify(string filePath, bool offline, bool readSigner,
            out int statusCode, out byte[]? signer)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            signer = null;

            var fileInfo = new WinTrustFileInfo
            {
                StructureSize = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                FilePath = filePath
            };
            IntPtr fileInfoPointer = Marshal.AllocHGlobal(
                Marshal.SizeOf<WinTrustFileInfo>());

            try
            {
                Marshal.StructureToPtr(fileInfo, fileInfoPointer, false);
                var trustData = new WinTrustData
                {
                    StructureSize = (uint)Marshal.SizeOf<WinTrustData>(),
                    UiChoice = WtdUiNone,
                    RevocationChecks = WtdRevokeNone,
                    UnionChoice = WtdChoiceFile,
                    FileInfoPointer = fileInfoPointer,
                    StateAction = readSigner ? WtdStateActionVerify : WtdStateActionIgnore,
                    ProviderFlags = offline ? 0x00001010u : WtdRevocationCheckChainExcludeRoot
                };
                IntPtr trustDataPointer = Marshal.AllocHGlobal(
                    Marshal.SizeOf<WinTrustData>());

                try
                {
                    Marshal.StructureToPtr(trustData, trustDataPointer, false);
                    Guid action = VerifyAction;
                    int result = WinVerifyTrust(
                        new IntPtr(-1),
                        ref action,
                        trustDataPointer);
                    statusCode = result;
                    if(readSigner && result == ErrorSuccess)
                    {
                        WinTrustData verified = Marshal.PtrToStructure<WinTrustData>(trustDataPointer);
                        signer = ReadSignerKey(verified.StateData);
                    }
                    return result switch
                    {
                        ErrorSuccess => AuthenticodeStatus.Valid,
                        TrustENoSignature => AuthenticodeStatus.NotSigned,
                        unchecked((int)0x800B0003) when offline => AuthenticodeStatus.NotSigned,
                        _ => AuthenticodeStatus.Invalid
                    };
                }
                finally
                {
                    if(readSigner)
                    {
                        WinTrustData verified = Marshal.PtrToStructure<WinTrustData>(trustDataPointer);
                        if(verified.StateData != IntPtr.Zero)
                        {
                            verified.StateAction = WtdStateActionClose;
                            Marshal.StructureToPtr(verified, trustDataPointer, false);
                            Guid action = VerifyAction;
                            WinVerifyTrust(new IntPtr(-1), ref action, trustDataPointer);
                        }
                    }
                    Marshal.DestroyStructure<WinTrustData>(trustDataPointer);
                    Marshal.FreeHGlobal(trustDataPointer);
                }
            }
            finally
            {
                Marshal.DestroyStructure<WinTrustFileInfo>(fileInfoPointer);
                Marshal.FreeHGlobal(fileInfoPointer);
            }
        }

        private static byte[]? ReadSignerKey(IntPtr state)
        {
            if(state == IntPtr.Zero)
                return null;
            IntPtr provider = WTHelperProvDataFromStateData(state);
            if(provider == IntPtr.Zero)
                return null;
            IntPtr signer = WTHelperGetProvSignerFromChain(provider, 0, false, 0);
            if(signer == IntPtr.Zero)
                return null;
            IntPtr certificate = WTHelperGetProvCertFromChain(signer, 0);
            if(certificate == IntPtr.Zero)
                return null;
            IntPtr context = Marshal.PtrToStructure<WinTrustProviderCertificate>(certificate).Context;
            using X509Certificate2? signingCertificate = WindowsSignerCertificateReader.ReadContext(context);
            return signingCertificate?.PublicKey.ExportSubjectPublicKeyInfo();
        }

        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);

        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr provider, uint signer,
            [MarshalAs(UnmanagedType.Bool)] bool counterSigner, uint counterSignerIndex);

        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint certificate);

        [StructLayout(LayoutKind.Sequential)]
        private struct WinTrustProviderCertificate
        {
            public uint Size;
            public IntPtr Context;
        }

        [DllImport(
            "wintrust.dll",
            ExactSpelling = true,
            CharSet = CharSet.Unicode,
            SetLastError = true)]
        private static extern int WinVerifyTrust(
            IntPtr windowHandle,
            [In] ref Guid actionId,
            IntPtr trustData);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WinTrustCatalogInfo
        {
            public uint Size, CatalogVersion;
            [MarshalAs(UnmanagedType.LPWStr)] public string CatalogPath;
            [MarshalAs(UnmanagedType.LPWStr)] public string MemberTag;
            [MarshalAs(UnmanagedType.LPWStr)] public string MemberPath;
            public IntPtr MemberHandle, CalculatedHash;
            public uint CalculatedHashSize;
            public IntPtr CatalogContext, CatalogAdmin;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WinTrustFileInfo
        {
            public uint StructureSize;

            [MarshalAs(UnmanagedType.LPWStr)]
            public string FilePath;

            public IntPtr FileHandle;
            public IntPtr KnownSubject;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WinTrustData
        {
            public uint StructureSize;
            public IntPtr PolicyCallbackData;
            public IntPtr SipClientData;
            public uint UiChoice;
            public uint RevocationChecks;
            public uint UnionChoice;
            public IntPtr FileInfoPointer;
            public uint StateAction;
            public IntPtr StateData;
            public IntPtr UrlReference;
            public uint ProviderFlags;
            public uint UiContext;
            public IntPtr SignatureSettings;
        }
    }
}
