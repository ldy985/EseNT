namespace EseNT.Core.Enums;

/// <summary>DBMS_PARAM fDBMSPARAMFlags (daedef.hxx:3822).</summary>
[Flags]
public enum DbmsParamFlags : byte
{
    /// <summary>No flag set.</summary>
    None = 0,

    /// <summary>fDBMSPARAMCircularLogging (0x1).</summary>
    CircularLogging = 0x1,
}
