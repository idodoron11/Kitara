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

    /// <summary>Transient state of the user interface or a job; never stored.</summary>
    Status,
}
