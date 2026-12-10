using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Sts2Launcher.Core.Steam;

namespace Sts2Launcher.Core.IO;

/// <summary>Where <see cref="KeychainProtector"/> keeps its one encryption key.</summary>
public interface IKeyStorage
{
    /// <summary>The stored key, or null when there is none yet.</summary>
    byte[]? Read();

    void Add(byte[] key);
}

/// <summary>
/// The macOS counterpart of DPAPI: secrets are encrypted with AES-GCM under a random key that lives in the user's
/// login keychain. Files copied to another Mac or user cannot be decrypted there.
/// </summary>
public sealed class KeychainProtector(IKeyStorage storage) : ISecretProtector
{
    private const byte Version = 1;
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int HeaderSize = 1 + NonceSize + TagSize;

    private readonly object _gate = new();
    private byte[]? _key;

    public KeychainProtector() : this(new MacKeychain())
    {
    }

    public byte[] Protect(byte[] plain)
    {
        var result = new byte[HeaderSize + plain.Length];
        result[0] = Version;
        var nonce = result.AsSpan(1, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(Key(create: true), TagSize);
        aes.Encrypt(nonce, plain, result.AsSpan(HeaderSize), result.AsSpan(1 + NonceSize, TagSize));
        return result;
    }

    public byte[] Unprotect(byte[] protectedData)
    {
        if (protectedData.Length < HeaderSize || protectedData[0] != Version)
        {
            throw new CryptographicException("无法识别保存的加密数据。");
        }
        var plain = new byte[protectedData.Length - HeaderSize];
        using var aes = new AesGcm(Key(create: false), TagSize);
        aes.Decrypt(protectedData.AsSpan(1, NonceSize), protectedData.AsSpan(HeaderSize),
            protectedData.AsSpan(1 + NonceSize, TagSize), plain);
        return plain;
    }

    private byte[] Key(bool create)
    {
        lock (_gate)
        {
            if (_key != null) return _key;
            byte[]? key = storage.Read();
            if (key == null)
            {
                if (!create) throw new CryptographicException("钥匙串里没有启动器的密钥，请重新输入密码。");
                key = RandomNumberGenerator.GetBytes(KeySize);
                storage.Add(key);
            }
            if (key.Length != KeySize) throw new CryptographicException("钥匙串里的启动器密钥已损坏。");
            return _key = key;
        }
    }
}

/// <summary>A generic password item in the login keychain, through the Security framework.</summary>
public sealed class MacKeychain(string service = "Sts2Launcher", string account = "secret-key-v1") : IKeyStorage
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const int Success = 0;
    private const int ItemNotFound = -25300;

    private readonly byte[] _service = Encoding.UTF8.GetBytes(service);
    private readonly byte[] _account = Encoding.UTF8.GetBytes(account);

    public byte[]? Read()
    {
        RequireMac();
        int status = SecKeychainFindGenericPassword(IntPtr.Zero, (uint)_service.Length, _service,
            (uint)_account.Length, _account, out uint length, out IntPtr data, IntPtr.Zero);
        if (status == ItemNotFound) return null;
        if (status != Success) throw Failed("读取", status);
        try
        {
            var result = new byte[length];
            Marshal.Copy(data, result, 0, result.Length);
            return result;
        }
        finally
        {
            _ = SecKeychainItemFreeContent(IntPtr.Zero, data);
        }
    }

    public void Add(byte[] key)
    {
        RequireMac();
        int status = SecKeychainAddGenericPassword(IntPtr.Zero, (uint)_service.Length, _service,
            (uint)_account.Length, _account, (uint)key.Length, key, IntPtr.Zero);
        if (status != Success) throw Failed("写入", status);
    }

    private static void RequireMac()
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("钥匙串只在 macOS 上可用。");
    }

    private static CryptographicException Failed(string verb, int status) =>
        new($"{verb}钥匙串失败（错误 {status}）。如果系统弹出了钥匙串授权窗口，请选择“始终允许”。");

    [DllImport(Security)]
    private static extern int SecKeychainFindGenericPassword(IntPtr keychain, uint serviceLength, byte[] service,
        uint accountLength, byte[] account, out uint passwordLength, out IntPtr passwordData, IntPtr itemRef);

    [DllImport(Security)]
    private static extern int SecKeychainAddGenericPassword(IntPtr keychain, uint serviceLength, byte[] service,
        uint accountLength, byte[] account, uint passwordLength, byte[] passwordData, IntPtr itemRef);

    [DllImport(Security)]
    private static extern int SecKeychainItemFreeContent(IntPtr attributes, IntPtr data);
}
