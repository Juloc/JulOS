namespace JulOS.Import;

/// <summary>One row of the old <c>instance_settings</c>: the key and the JSON value as stored.</summary>
public sealed record OldInstanceSetting(string Key, string Json);

/// <summary>One row of the old <c>user_settings</c>: the person (the old id, which the import keeps), the key and the JSON value as stored.</summary>
public sealed record OldPersonSetting(Guid UserId, string Key, string Json);

/// <summary>
/// The settings of the old JulOS (step 9b), from the same snapshot as the rest: the instance's and each person's, and the NUMBER of uploaded wallpapers (the pictures are not read: the base has no picture setting, so they are not carried).
/// A copy that lacks a table gives nothing for it.
/// </summary>
public sealed record OldSettings(IReadOnlyList<OldInstanceSetting> Instance, IReadOnlyList<OldPersonSetting> Person, int Wallpapers)
{
    public static OldSettings Empty { get; } = new([], [], 0);
}

/// <summary>A setting as the new JulOS will store it: a value that passed the NEW rule's <c>Normalize</c> (never the old text), for the installation (<see cref="UserId"/> null) or for one person.</summary>
public sealed record PlannedSetting(Guid? UserId, string Key, string Json);

/// <summary>A key and how many rows of the old copy had it (an instance key has one row, a person's key one per person).</summary>
public sealed record SettingKeyCount(string Key, int Count);

/// <summary>A value that could not be carried although its key is mapped: the new rule refused it, the new JulOS has no such setting, or its meaning would change. Never holds the value (it may be an address).</summary>
public sealed record SettingRefusal(string OldKey, string? NewKey, string Reason, int Count);

/// <summary>What happened to the rows of one scope of the old settings: how many there were, how many were carried (at least one new setting written), and where the others went.</summary>
public sealed record SettingsTally(int Old, int Carried, int OfPeopleNotCarried, IReadOnlyList<SettingKeyCount> Already, IReadOnlyList<SettingKeyCount> Dropped, IReadOnlyList<SettingKeyCount> Unknown,
    IReadOnlyList<SettingKeyCount> Empty, IReadOnlyList<SettingRefusal> Refused)
{
    /// <summary>Rows that were not carried: the report's "left out".</summary>
    public int Skipped => Old - Carried;
}

/// <summary>The settings part of the plan: the writes (already normalised by the new rules) and the account of every old row.</summary>
public sealed record SettingsPlan(IReadOnlyList<PlannedSetting> Writes, SettingsTally Instance, SettingsTally Person, int Wallpapers);
