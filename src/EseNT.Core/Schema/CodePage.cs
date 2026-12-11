namespace EseNT.Core.Schema;

/// <summary>Code page of a text column (the catalog PagesOrLocale cell; FIELD.cp is a USHORT, src\inc\tdb.hxx:322). Other values can be stored; only these are created by the engine.</summary>
public enum CodePage : ushort
{
    /// <summary>No code page (binary columns; the engine turns 0 into 1252 for text, fcreate.cxx:909-919).</summary>
    None = 0,
    /// <summary>usUniCodePage (published\inc\os\norm.hxx:15).</summary>
    Unicode = 1200,
    /// <summary>usEnglishCodePage (published\inc\os\norm.hxx:16).</summary>
    English = 1252,
}