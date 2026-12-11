namespace EseNT.Core.Schema;

/// <summary>Flag byte of one IDXSEG of an index key (src\inc\daedef.hxx:710-712).</summary>
[Flags]
public enum IdxSegFlags : byte
{
    /// <summary>fIDXSEGMustBeNull (daedef.hxx:712).</summary>
    MustBeNull = 0x20,
    /// <summary>fIDXSEGDescending (daedef.hxx:711).</summary>
    Descending = 0x40,
    /// <summary>fIDXSEGTemplateColumn (daedef.hxx:710).</summary>
    TemplateColumn = 0x80,
}