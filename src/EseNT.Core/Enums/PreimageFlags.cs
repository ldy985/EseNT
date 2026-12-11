namespace EseNT.Core.Enums;

/// <summary>Flags of the page before-image of a split or merge log record (le_flags, src\inc\logapi.hxx:922-923).</summary>
[Flags]
public enum PreimageFlags : uint
{
    /// <summary>fPreimageDehydrated (logapi.hxx:922).</summary>
    Dehydrated = 0x1,
    /// <summary>fPreimageXpress (logapi.hxx:923): the image is a stored (compressed) value.</summary>
    Xpress = 0x2,
}