namespace EseNT.Core.Enums;

/// <summary>Version-store operation code (OPER, src\inc\ver.hxx:337; stored as a USHORT in LRUNDO/LRUNDOINFO le_oper, logapi.hxx:816, 840; operations ver.hxx:346-370).</summary>
public enum VerOper : ushort
{
    /// <summary>operInsert (ver.hxx:346).</summary>
    Insert = 0x0001,
    /// <summary>operReplace (ver.hxx:348).</summary>
    Replace = 0x0002,
    /// <summary>operFlagDelete (ver.hxx:350).</summary>
    FlagDelete = 0x0003,
    /// <summary>operDelta (ver.hxx:353).</summary>
    Delta = 0x0004,
    /// <summary>operReadLock (ver.hxx:355).</summary>
    ReadLock = 0x0005,
    /// <summary>operWriteLock (ver.hxx:357).</summary>
    WriteLock = 0x0006,
    /// <summary>operAllocExt (ver.hxx:367).</summary>
    AllocExt = 0x0007,
    /// <summary>operDelta64 (ver.hxx:370).</summary>
    Delta64 = 0x0009,
    /// <summary>operPreInsert (ver.hxx:365).</summary>
    PreInsert = 0x0080,
}