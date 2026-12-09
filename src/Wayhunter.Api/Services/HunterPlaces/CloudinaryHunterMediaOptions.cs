using System.Text.RegularExpressions;

namespace Wayhunter.Api.Services.HunterPlaces;

public sealed class CloudinaryHunterMediaOptions
{
    public const string SectionName = "HunterMedia:Cloudinary";
    public bool Enabled { get; set; }
    public string? CloudName { get; set; }
    public string? ApiKey { get; set; }
    public string? ApiSecret { get; set; }

    public bool IsValid => !Enabled ||
        (Regex.IsMatch(CloudName ?? string.Empty, @"\A[a-zA-Z0-9_-]+\z") &&
         !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(ApiSecret));
}
