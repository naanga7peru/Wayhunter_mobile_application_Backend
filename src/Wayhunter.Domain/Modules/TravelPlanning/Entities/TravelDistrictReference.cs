namespace Wayhunter.Domain.Modules.TravelPlanning.Entities;

public sealed record TravelDistrictReference(
    [property: System.ComponentModel.DataAnnotations.Key] string DistrictCode,
    string DistrictName,
    bool IsActive,
    string ReferenceVersion)
{
    public const string Version = "lk-iso-dcs-2024-v1";

    public static IReadOnlyList<TravelDistrictReference> All { get; } = Array.AsReadOnly<TravelDistrictReference>(
    [
        new("LK-11", "Colombo", true, Version),
        new("LK-12", "Gampaha", true, Version),
        new("LK-13", "Kalutara", true, Version),
        new("LK-21", "Kandy", true, Version),
        new("LK-22", "Matale", true, Version),
        new("LK-23", "Nuwara Eliya", true, Version),
        new("LK-31", "Galle", true, Version),
        new("LK-32", "Matara", true, Version),
        new("LK-33", "Hambantota", true, Version),
        new("LK-41", "Jaffna", true, Version),
        new("LK-42", "Kilinochchi", true, Version),
        new("LK-43", "Mannar", true, Version),
        new("LK-44", "Vavuniya", true, Version),
        new("LK-45", "Mullaitivu", true, Version),
        new("LK-51", "Batticaloa", true, Version),
        new("LK-52", "Ampara", true, Version),
        new("LK-53", "Trincomalee", true, Version),
        new("LK-61", "Kurunegala", true, Version),
        new("LK-62", "Puttalam", true, Version),
        new("LK-71", "Anuradhapura", true, Version),
        new("LK-72", "Polonnaruwa", true, Version),
        new("LK-81", "Badulla", true, Version),
        new("LK-82", "Moneragala", true, Version),
        new("LK-91", "Ratnapura", true, Version),
        new("LK-92", "Kegalle", true, Version),
    ]);

    public static void Validate(string? code)
    {
        if (code is not null && !All.Any(district => district.IsActive && district.DistrictCode == code))
            throw new ArgumentException("Select a valid primary district code.", nameof(code));
    }
}
