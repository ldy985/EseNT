namespace EseNT.Core.Records;

/// <summary>Flags byte of an LVROOT2 (LVROOTFLAGS is a BYTE, src\inc\rec.hxx:243; fLVEncrypted, rec.hxx:244).</summary>
[Flags]
public enum LvRootFlags : byte
{
    /// <summary>fLVEncrypted (rec.hxx:244).</summary>
    Encrypted = 0x01,
}