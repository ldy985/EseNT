using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using EseNT.Core.Enums;

namespace EseNT.Testing;

/// <summary>The sort keys of the running Windows: the reference for the managed ones. Only tests call Windows; the library does not.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class WindowsSortKeys
{
    /// <summary>NLS_FUNCTION (winnls.h).</summary>
    private enum NlsFunction : uint
    {
        CompareString = 1,   // COMPARE_STRING
    }

    /// <summary>The dwFlags of EnumSystemLocalesEx (winnls.h).</summary>
    [Flags]
    private enum LocaleKinds : uint
    {
        All = 0,             // LOCALE_ALL
        AlternateSorts = 4,  // LOCALE_ALTERNATE_SORTS
    }

    /// <summary>Writes the key LCMapStringEx gives and returns its length; 0 when it refuses the string or the key does not fit.</summary>
    public static int GetSortKey(string locale, ReadOnlySpan<char> source, Span<byte> destination, SortKeyFlags flags) =>
        LCMapStringEx(locale, (uint)flags, source, source.Length, destination, destination.Length, 0, 0, 0);

    /// <summary>The NLS version and the sort id Windows uses for a locale.</summary>
    public static (uint Version, Guid SortId) GetVersion(string locale)
    {
        var version = new NlsVersionInfoEx { Size = (uint)sizeof(NlsVersionInfoEx) };
        return GetNLSVersionEx(NlsFunction.CompareString, locale, &version) ? (version.NlsVersion, version.CustomVersion) : throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    /// <summary>One locale name per sort id, the first in ordinal order; alternate sorts (es-ES_tradnl) included.</summary>
    public static IReadOnlyList<string> LocalePerSortId()
    {
        var names = new List<string>();
        GCHandle handle = GCHandle.Alloc(names);
        try
        {
            foreach (LocaleKinds which in (ReadOnlySpan<LocaleKinds>)[LocaleKinds.All, LocaleKinds.AlternateSorts])
            {
                if (!EnumSystemLocalesEx(&AddName, which, GCHandle.ToIntPtr(handle), 0))
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }
            }
        }
        finally
        {
            handle.Free();
        }

        return [.. names.Where(n => n.Length > 0).Distinct().Order(StringComparer.Ordinal).DistinctBy(name => GetVersion(name).SortId)];
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int AddName(char* name, uint flags, nint names)
    {
        ((List<string>)GCHandle.FromIntPtr(names).Target!).Add(new string(name));
        return 1;
    }

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int LCMapStringEx(string localeName, uint mapFlags, ReadOnlySpan<char> source, int sourceLength, Span<byte> destination, int destinationLength,
        nint versionInformation, nint reserved, nint sortHandle);

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNLSVersionEx(NlsFunction function, string localeName, NlsVersionInfoEx* versionInformation);

    [LibraryImport("kernel32", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumSystemLocalesEx(delegate* unmanaged[Stdcall]<char*, uint, nint, int> callback, LocaleKinds flags, nint parameter, nint reserved);

    /// <summary>NLSVERSIONINFOEX (winnls.h): 32 bytes.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct NlsVersionInfoEx
    {
        public uint Size;            // dwNLSVersionInfoSize
        public uint NlsVersion;      // dwNLSVersion
        public uint DefinedVersion;  // dwDefinedVersion
        public uint EffectiveId;     // dwEffectiveId
        public Guid CustomVersion;   // guidCustomVersion
    }
}
