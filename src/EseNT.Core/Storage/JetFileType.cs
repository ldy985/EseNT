namespace EseNT.Core.Storage;

/// <summary>File type, the le_filetype field of database, log and checkpoint headers (JET_filetype*, published\inc\jethdr.w:5427-5443).</summary>
public enum JetFileType : uint
{
    /// <summary>JET_filetypeUnknown.</summary>
    Unknown = 0,
    /// <summary>JET_filetypeDatabase.</summary>
    Database = 1,
    /// <summary>JET_filetypeStreamingFile (obsolete).</summary>
    StreamingFile = 2,
    /// <summary>JET_filetypeLog.</summary>
    Log = 3,
    /// <summary>JET_filetypeCheckpoint.</summary>
    Checkpoint = 4,
    /// <summary>JET_filetypeTempDatabase.</summary>
    TempDatabase = 5,
    /// <summary>JET_filetypeFTL.</summary>
    Ftl = 6,
    /// <summary>JET_filetypeFlushMap.</summary>
    FlushMap = 7,
    /// <summary>JET_filetypeCachedFile.</summary>
    CachedFile = 8,
    /// <summary>JET_filetypeCachingFile.</summary>
    CachingFile = 9,
    /// <summary>JET_filetypeSnapshot.</summary>
    Snapshot = 10,
    /// <summary>JET_filetypeRBSRevertCheckpoint.</summary>
    RbsRevertCheckpoint = 11,
}