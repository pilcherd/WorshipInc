using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Worship;

// The URL, including the SAS, only crosses this boundary, the Azure SDK and the paired session.
public sealed class LibraryKeys
{
    public LibraryAccess? Editor
    {
        get;
    }

    public LibraryAccess? Reader
    {
        get;
    }

    public LibraryAccess Primary => Editor ?? Reader ?? throw new InvalidOperationException(Messages.InvalidSas);

    public LibraryKeys(string editor, string reader)
    {
        if (!string.IsNullOrWhiteSpace(editor))
        {
            Editor = new(editor, true);
        }

        if (!string.IsNullOrWhiteSpace(reader))
        {
            Reader = new(reader, false);
        }

        if (Editor == null && Reader == null)
        {
            throw new InvalidDataException(Messages.InvalidSas);
        }

        if (Reader != null && Editor != null && (Reader.Container != Editor.Container || Reader.Secret == Editor.Secret))
        {
            throw new InvalidDataException(Messages.DistinctUrls);
        }
    }

    public LibraryKeys(LibraryAccess access, LibraryAccess? existingReader = null)
        : this(access.Editor ? access.Secret : "",
            access.Editor ? existingReader?.Secret ?? "" : access.Secret)
    {
    }
}

public sealed class LibrarySecrets(string folder)
{
    private readonly ProfileSecret secret = new(folder, "azure.credential");

    public LibraryKeys? Load()
    {
        if (secret.Read() is not { } bytes)
        {
            return null;
        }

        try
        {
            var values = Encoding.UTF8.GetString(bytes).Split('\n');
            if (values.Length != 2)
            {
                throw new InvalidDataException("Invalid saved settings.");
            }

            return new(values[0], values[1]);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Save(LibraryKeys keys)
    {
        var bytes = Encoding.UTF8.GetBytes(keys.Editor?.Secret + "\n" + keys.Reader?.Secret);
        secret.Write(bytes);
    }

    public void Remove() => secret.Remove();
}

internal sealed class ProfileSecret(string folder, string name)
{
    private readonly string file = Path.Combine(folder, name);

    public byte[]? Read()
    {
        if (!File.Exists(file))
        {
            return null;
        }

        return OperatingSystem.IsWindows()
            ? ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser)
            : AppleKeychain.Read(File.ReadAllText(file));
    }

    public void Write(byte[] bytes)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var encrypted = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(file + ".new", encrypted);
                File.Move(file + ".new", file, true);
            }
            else
            {
                var id = File.Exists(file) ? File.ReadAllText(file) : Guid.NewGuid().ToString("N");
                AppleKeychain.Store(id, bytes);
                File.WriteAllText(file + ".new", id);
                File.Move(file + ".new", file, true);
            }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Remove()
    {
        if (!File.Exists(file))
        {
            return;
        }

        if (!OperatingSystem.IsWindows())
        {
            AppleKeychain.Remove(File.ReadAllText(file));
        }

        File.Delete(file);
    }
}

// Security.framework generic passwords, shared by the macOS and iPadOS builds.
// Use CoreFoundation's object equality and lifetime rules for keychain queries.
internal static class AppleKeychain
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private static readonly nint SecurityLib = NativeLibrary.Load(Security);
    private static readonly nint Foundation = NativeLibrary.Load(CF);

    private static nint Constant(string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(
        name.StartsWith("kCF") ? Foundation : SecurityLib, name));

    private static nint Dict() => CFDictionaryCreateMutable(0, 0,
        NativeLibrary.GetExport(Foundation, "kCFTypeDictionaryKeyCallBacks"),
        NativeLibrary.GetExport(Foundation, "kCFTypeDictionaryValueCallBacks"));

    private static void Set(nint dict, string key, nint value) => CFDictionarySetValue(dict, Constant(key), value);

    private const int Missing = -25300;

    private static void Check(int code)
    {
        if (code != 0)
        {
            throw new InvalidOperationException(string.Format(Messages.KeychainErrorFormat, code));
        }
    }

    private static void Query(string id, Action<nint> operation)
    {
        if (!Guid.TryParseExact(id, "N", out _))
        {
            throw new InvalidDataException("Invalid Keychain reference.");
        }

        var dict = Dict();
        var service = CFStringCreateWithCString(0, "com.worshipinc.next.azure", 0x08000100);
        var name = CFStringCreateWithCString(0, id, 0x08000100);
        try
        {
            Set(dict, "kSecClass", Constant("kSecClassGenericPassword"));
            Set(dict, "kSecAttrService", service);
            Set(dict, "kSecAttrAccount", name);
            operation(dict);
        }
        finally { CFRelease(dict); CFRelease(name); CFRelease(service); }
    }

    public static byte[] Read(string id)
    {
        byte[] bytes = [];
        Query(id, dict =>
        {
            Set(dict, "kSecReturnData", Constant("kCFBooleanTrue"));
            Check(SecItemCopyMatching(dict, out var data));
            try
            {
                bytes = new byte[checked((int)CFDataGetLength(data))];
                Marshal.Copy(CFDataGetBytePtr(data), bytes, 0, bytes.Length);
            }
            finally { CFRelease(data); }
        });
        return bytes;
    }

    public static void Store(string id, byte[] value) => Query(id, dict =>
    {
        var data = CFDataCreate(0, value, value.Length);
        var updates = Dict();
        try
        {
            Set(updates, "kSecValueData", data);
            int result = SecItemUpdate(dict, updates);
            if (result == Missing)
            {
                Set(dict, "kSecValueData", data);
                Set(dict, "kSecAttrAccessible", Constant("kSecAttrAccessibleWhenUnlockedThisDeviceOnly"));
                result = SecItemAdd(dict, 0);
            }

            Check(result);
        }
        finally { CFRelease(updates); CFRelease(data); }
    });

    public static void Remove(string id) => Query(id, dict =>
    {
        int code = SecItemDelete(dict);
        if (code != Missing)
        {
            Check(code);
        }
    });

    [DllImport(Security)] private static extern int SecItemCopyMatching(nint query, out nint data);

    [DllImport(Security)] private static extern int SecItemAdd(nint query, nint result);

    [DllImport(Security)] private static extern int SecItemDelete(nint query);

    [DllImport(Security)] private static extern int SecItemUpdate(nint query, nint values);

    [DllImport(CF)] private static extern nint CFDictionaryCreateMutable(nint allocator, nint size, nint keys, nint values);

    [DllImport(CF)] private static extern void CFDictionarySetValue(nint dict, nint key, nint val);

    [DllImport(CF)] private static extern nint CFStringCreateWithCString(nint allocator, string str, uint encoding);

    [DllImport(CF)] private static extern nint CFDataCreate(nint allocator, byte[] data, nint length);

    [DllImport(CF)] private static extern nint CFDataGetLength(nint data);

    [DllImport(CF)] private static extern nint CFDataGetBytePtr(nint data);

    [DllImport(CF)] private static extern void CFRelease(nint obj);
}
