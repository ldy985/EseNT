namespace EseNT.Core.Enums;

/// <summary>Flag in the cb field of a Replace/ReplaceD log record (le_cb, src\inc\logapi.hxx:716; cbMask 0x7fff is the size, logapi.hxx:715).</summary>
[Flags]
public enum LrReplaceFlags : ushort
{
    /// <summary>fDiff2 (logapi.hxx:716): the diff stream uses DIFFHDR2 entries instead of DIFFHDR.</summary>
    Diff2 = 0x8000,
}