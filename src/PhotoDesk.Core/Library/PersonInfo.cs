namespace PhotoDesk.Core.Library;

/// <summary>A person of the library: name (empty when not named yet), birth date, photos and years.</summary>
public sealed record PersonInfo(string Id, string Name, DateOnly? BirthDate, bool IsHidden, int Photos, int? FirstYear, int? LastYear);
