using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Backseat.Core.Contracts;

namespace Backseat.Windows.Security;

/// <summary>
/// Windows Credential Manager backed <see cref="ISecretStore"/> using zero-NuGet
/// advapi32 P/Invoke (<c>CredWriteW</c>, <c>CredReadW</c>, <c>CredDeleteW</c>,
/// <c>CredFree</c>). Secrets are stored as per-user generic credentials with
/// <c>CRED_PERSIST_LOCAL_MACHINE</c> persistence.
/// </summary>
public sealed class WindowsCredentialSecretStore : ISecretStore
{
    public const string DefaultTargetPrefix = "Backseat:";
    public const int MaxSecretBytes = 2560;
    public const string CredentialManagerDescription = "Windows Credential Manager";

    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;
    private const int MaxTargetNameLength = 32767;

    private readonly string _targetPrefix;

    public WindowsCredentialSecretStore(string targetPrefix = DefaultTargetPrefix)
    {
        if (string.IsNullOrWhiteSpace(targetPrefix))
        {
            throw new ArgumentException("Credential target prefix must not be empty or whitespace.", nameof(targetPrefix));
        }

        if (targetPrefix.IndexOf('\0') >= 0)
        {
            throw new ArgumentException("Credential target prefix must not contain a null character.", nameof(targetPrefix));
        }

        if (targetPrefix.Length > MaxTargetNameLength)
        {
            throw new ArgumentException(
                $"Credential target prefix exceeds the {MaxTargetNameLength} character Windows limit.",
                nameof(targetPrefix));
        }

        _targetPrefix = targetPrefix;
    }

    public string TargetPrefix => _targetPrefix;

    public bool IsPersistent => true;

    public string StoreDescription => CredentialManagerDescription;

    public bool HasSecret(string key)
    {
        string target = BuildTargetName(key);
        IntPtr credentialPtr = IntPtr.Zero;
        try
        {
            if (CredReadW(target, CredTypeGeneric, 0, out credentialPtr))
            {
                return true;
            }

            int error = Marshal.GetLastWin32Error();
            if (error == ErrorNotFound)
            {
                return false;
            }

            throw new Win32Exception(
                error,
                $"Windows Credential Manager could not read the credential '{target}'.");
        }
        finally
        {
            if (credentialPtr != IntPtr.Zero)
            {
                CredFree(credentialPtr);
            }
        }
    }

    public string? GetSecret(string key)
    {
        string target = BuildTargetName(key);
        IntPtr credentialPtr = IntPtr.Zero;
        byte[]? blobBytes = null;
        try
        {
            if (!CredReadW(target, CredTypeGeneric, 0, out credentialPtr))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == ErrorNotFound)
                {
                    return null;
                }

                throw new Win32Exception(
                    error,
                    $"Windows Credential Manager could not read the credential '{target}'.");
            }

            NativeCredential credential = Marshal.PtrToStructure<NativeCredential>(credentialPtr);
            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0)
            {
                return string.Empty;
            }

            int byteCount = checked((int)credential.CredentialBlobSize);
            blobBytes = new byte[byteCount];
            Marshal.Copy(credential.CredentialBlob, blobBytes, 0, byteCount);
            return Encoding.UTF8.GetString(blobBytes);
        }
        finally
        {
            try
            {
                if (blobBytes is not null)
                {
                    CryptographicOperations.ZeroMemory(blobBytes);
                }
            }
            finally
            {
                if (credentialPtr != IntPtr.Zero)
                {
                    CredFree(credentialPtr);
                }
            }
        }
    }

    public void SetSecret(string key, string value)
    {
        string target = BuildTargetName(key);
        if (value is null)
        {
            throw new ArgumentNullException(nameof(value));
        }

        if (value.Length == 0)
        {
            throw new ArgumentException("Secret value must not be empty.", nameof(value));
        }

        byte[]? managedBytes = null;
        IntPtr blobPtr = IntPtr.Zero;
        IntPtr targetPtr = IntPtr.Zero;
        try
        {
            managedBytes = Encoding.UTF8.GetBytes(value);
            if (managedBytes.Length > MaxSecretBytes)
            {
                throw new ArgumentException(
                    $"Secret value is {managedBytes.Length} UTF-8 bytes; Windows Credential Manager allows at most {MaxSecretBytes} bytes.",
                    nameof(value));
            }

            targetPtr = Marshal.StringToHGlobalUni(target);
            if (managedBytes.Length > 0)
            {
                blobPtr = Marshal.AllocHGlobal(managedBytes.Length);
                Marshal.Copy(managedBytes, 0, blobPtr, managedBytes.Length);
            }

            var credential = new NativeCredential
            {
                Flags = 0,
                Type = CredTypeGeneric,
                TargetName = targetPtr,
                Comment = IntPtr.Zero,
                LastWritten = default,
                CredentialBlobSize = (uint)managedBytes.Length,
                CredentialBlob = blobPtr,
                Persist = CredPersistLocalMachine,
                AttributeCount = 0,
                Attributes = IntPtr.Zero,
                TargetAlias = IntPtr.Zero,
                UserName = IntPtr.Zero,
            };

            if (!CredWriteW(ref credential, 0))
            {
                int error = Marshal.GetLastWin32Error();
                throw new Win32Exception(
                    error,
                    $"Windows Credential Manager could not save the credential '{target}'.");
            }
        }
        finally
        {
            if (blobPtr != IntPtr.Zero)
            {
                if (managedBytes is not null)
                {
                    ZeroUnmanagedBytes(blobPtr, managedBytes.Length);
                }

                Marshal.FreeHGlobal(blobPtr);
            }

            if (targetPtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(targetPtr);
            }

            if (managedBytes is not null)
            {
                CryptographicOperations.ZeroMemory(managedBytes);
            }
        }
    }

    public bool DeleteSecret(string key)
    {
        string target = BuildTargetName(key);
        if (CredDeleteW(target, CredTypeGeneric, 0))
        {
            return true;
        }

        int error = Marshal.GetLastWin32Error();
        if (error == ErrorNotFound)
        {
            return false;
        }

        throw new Win32Exception(
            error,
            $"Windows Credential Manager could not delete the credential '{target}'.");
    }

    public IReadOnlyList<string> ListKnownPresentKeys(IEnumerable<string> candidateKeys)
    {
        if (candidateKeys is null)
        {
            throw new ArgumentNullException(nameof(candidateKeys));
        }

        var present = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string candidate in candidateKeys)
        {
            if (string.IsNullOrWhiteSpace(candidate) || !seen.Add(candidate))
            {
                continue;
            }

            if (HasSecret(candidate))
            {
                present.Add(candidate);
            }
        }

        return present;
    }

    private string BuildTargetName(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("Secret key must not be empty or whitespace.", nameof(key));
        }

        if (key.IndexOf('\0') >= 0)
        {
            throw new ArgumentException("Secret key must not contain a null character.", nameof(key));
        }

        string target = _targetPrefix + key;
        if (target.Length > MaxTargetNameLength)
        {
            throw new ArgumentException(
                $"Credential target name exceeds the {MaxTargetNameLength} character Windows limit.",
                nameof(key));
        }

        return target;
    }

    private static void ZeroUnmanagedBytes(IntPtr pointer, int length)
    {
        for (int index = 0; index < length; index++)
        {
            Marshal.WriteByte(pointer, index, 0);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWriteW([In] ref NativeCredential userCredential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredReadW(string targetName, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDeleteW(string targetName, uint type, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredFree", ExactSpelling = true)]
    private static extern void CredFree(IntPtr buffer);
}
