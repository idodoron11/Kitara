namespace Kitara.Fields;

/// <summary>Where a <b>Field</b>'s value lives (LT-06).</summary>
public enum StorageClass
{
    /// <summary>Read from (and later written to) the media file's <b>Tag</b>.</summary>
    File,

    /// <summary>A read-only property of the file or its stream, such as size or duration.</summary>
    Prop,

    /// <summary>Kept only in the <b>Library</b> database; a <b>Scan</b> never overwrites it.</summary>
    Db,

    /// <summary>Computed from other <b>Fields</b> when read; never stored.</summary>
    Derived,

    /// <summary>
    /// State of a <b>Track</b> in the user interface or a job (an alert, a download's progress).
    /// Stored in the <b>Library</b> database like a Db field (ADR 0002 stores the File, Prop, Db and
    /// Status classes), never in the file; a <b>Scan</b> never writes it.
    /// </summary>
    Status,
}
