namespace LocalRag.SyncState;

/// <summary>A single admin-configurable setting stored as a key/value pair.</summary>
public sealed class AdminSetting
{
    public string Key { get; set; } = "";

    public string Value { get; set; } = "";
}
