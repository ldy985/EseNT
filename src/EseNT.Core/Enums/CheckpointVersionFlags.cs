namespace EseNT.Core.Enums;

/// <summary>Checkpoint header fVersion byte (src\inc\log.hxx:255; fCheckpointAttachInfoPresent, log.hxx:291).</summary>
[Flags]
public enum CheckpointVersionFlags : byte
{
    /// <summary>fCheckpointAttachInfoPresent (log.hxx:291): the attach list was written.</summary>
    AttachInfoPresent = 0x1,
}