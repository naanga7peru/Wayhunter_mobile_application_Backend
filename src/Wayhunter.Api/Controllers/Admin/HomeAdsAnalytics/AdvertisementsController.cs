
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayhunter.Api.Services.HomeAdsAnalytics;

using Wayhunter.Api.Authorization;
using Wayhunter.Api.Contracts.HomeAdsAnalytics;

using Wayhunter.Application.Modules.HomeAdsAnalytics.Dtos;
using Wayhunter.Application.Modules.HomeAdsAnalytics.Interfaces;
using Wayhunter.Application.Modules.HomeAdsAnalytics.Validators;

namespace Wayhunter.Api.Controllers.Admin.HomeAdsAnalytics;

[ApiController]
[Authorize(Policy = AdvertisementAdministratorPolicy.Name)]
[Route(AdvertisementAdminEndpointContract.AdminBaseRoute)]
public sealed class AdvertisementsController : ControllerBase
{
    private readonly IAdvertisementRepository _reader;
    private readonly IAdvertisementWriteRepository _writer;
    private readonly IAdvertisementDraftImageRepository _draftImageWriter;
    private readonly IConfiguration _configuration;
    private readonly IAdvertisementImageStorage _imageStorage;

    public AdvertisementsController(
        IAdvertisementRepository reader,
        IAdvertisementWriteRepository writer,
        IConfiguration configuration,
        IAdvertisementImageStorage imageStorage,
        IAdvertisementDraftImageRepository draftImageWriter)
    {
        _reader = reader ??
            throw new ArgumentNullException(nameof(reader));

        _writer = writer ??
            throw new ArgumentNullException(nameof(writer));

        _configuration = configuration ??
            throw new ArgumentNullException(nameof(configuration));
        _imageStorage = imageStorage ??
            throw new ArgumentNullException(nameof(imageStorage));
        _draftImageWriter = draftImageWriter ?? throw new ArgumentNullException(nameof(draftImageWriter));
    }

    // ==========================================
    // M7 - Administrator Authorization
    // ==========================================

    // Defense-in-depth check.
    // The centralized authorization policy protects
    // HTTP requests before controller execution.
    //
    // This additional check preserves direct-controller
    // authorization behavior in existing unit tests.
    //
    // No Administrator privileges are generated here.
    // M1 must provide trusted server-side role claims.

    private bool IsAdministrator()
    {
        var adminRole = _configuration[
            "Identity:AdministratorRole"];

        return AdvertisementAdminPrincipalReadiness
            .HasAuthenticatedAdminRole(User, adminRole);
    }

    // ==========================================
    // GET - All advertisements
    // ==========================================

    [HttpGet]
    [AdminBrowserReadAttribute(AdminBrowserRead.Advertisements)]
    public async Task<IActionResult> GetAll(
        CancellationToken cancellationToken)
    {
        if (!IsAdministrator())
            return Forbid();

        var advertisements = await _reader.GetAllAsync(
            cancellationToken);

        return Ok(advertisements);
    }

    // ==========================================
    // GET - Advertisement by ID
    // ==========================================

    [HttpGet("{advertisementId:guid}")]
    [AdminBrowserReadAttribute(AdminBrowserRead.Advertisement)]
    public async Task<IActionResult> GetById(
        Guid advertisementId,
        CancellationToken cancellationToken)
    {
        if (!IsAdministrator())
            return Forbid();

        if (advertisementId == Guid.Empty)
            return BadRequest("Invalid advertisement ID.");

        var advertisement = await _reader.GetByIdAsync(
            advertisementId,
            cancellationToken);

        if (advertisement is null)
            return NotFound();

        return Ok(advertisement);
    }

    // ==========================================
    // POST - Create draft advertisement
    // ==========================================

    [HttpPost]
    public async Task<IActionResult> Create(
        [FromBody] AdvertisementCreateRequest request,
        CancellationToken cancellationToken)
    {
        if (!IsAdministrator())
            return Forbid();

        if (!AdvertisementCreateRequestValidator.IsValid(request))
        {
            return BadRequest(
                "Invalid advertisement create request.");
        }

        var created = await _writer.CreateAsync(
            request,
            cancellationToken);

        return CreatedAtAction(
            nameof(GetById),
            new { advertisementId = created.Id },
            created);
    }

    [HttpPost("drafts")]
    [AdminBrowserWrite("advertisements.draft.create")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(AdvertisementImageValidator.MaxBytes + 65536)]
    public async Task<IActionResult> CreateDraftWithImage(CancellationToken cancellationToken)
    {
        if (!IsAdministrator()) return Forbid();
        if (!_configuration.GetValue<bool>("Advertisements:ImageUpload:Enabled") ||
            !_configuration.GetValue<bool>("Advertisements:ImageUpload:LifecycleEnabled") ||
            _imageStorage is UnavailableAdvertisementImageStorage)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "Advertisement image storage is not available.");

        if (!Request.HasFormContentType) return BadRequest("Multipart image request is required.");
        var form = await Request.ReadFormAsync(cancellationToken);
        AdvertisementValidatedImage image;
        try
        {
            var allowedFields = new HashSet<string>(StringComparer.Ordinal)
            {
                "title",
                "imageUrl",
                "destinationUrl",
                "startAtUtc",
                "endAtUtc",
                "placement"
            };

            if (form.Keys.Any(key =>
                    !allowedFields.Contains(key) ||
                    form[key].Count != 1) ||
                form.Files.Count != 1)
            {
                return BadRequest("Invalid advertisement draft fields.");
            }

            var selectedFile = form.Files[0];

            if (!string.Equals(selectedFile.Name, "image",
                    StringComparison.Ordinal) ||
                selectedFile.Length <= 0 ||
                selectedFile.Length > AdvertisementImageValidator.MaxBytes)
            {
                return BadRequest("Invalid advertisement image.");
            }

            await using var selectedStream = selectedFile.OpenReadStream();

            var normalizedFile = new FormFile(
                selectedStream,
                0,
                selectedFile.Length,
                "file",
                "advertisement-image")
            {
                Headers = new HeaderDictionary(),
                ContentType = selectedFile.ContentType
            };

            var imageFiles = new FormFileCollection
            {
                normalizedFile
            };

            var imageOnlyForm = new FormCollection(
                new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>(),
                imageFiles);

            image = await AdvertisementMultipartImageValidator.ValidateAsync(
                imageOnlyForm, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is BadHttpRequestException)
        { return BadRequest("Invalid advertisement image."); }

        if (!DateTimeOffset.TryParse(form["startAtUtc"], out var start) ||
            !DateTimeOffset.TryParse(form["endAtUtc"], out var end) ||
            !Enum.TryParse<Wayhunter.Domain.Modules.HomeAdsAnalytics.Enums.AdvertisementPlacement>(form["placement"], true, out var placement))
            return BadRequest("Invalid advertisement dates or placement.");

        var id = Guid.NewGuid();
        var stored = await _imageStorage.UploadAsync(id, image, cancellationToken);
        try
        {
            var created = await _draftImageWriter.CreateAsync(id, new AdvertisementCreateRequest {
                Title = form["title"].ToString(), ImageUrl = stored.HttpsUrl,
                DestinationUrl = string.IsNullOrWhiteSpace(form["destinationUrl"]) ? null : form["destinationUrl"].ToString(),
                StartAtUtc = start.ToUniversalTime(), EndAtUtc = end.ToUniversalTime(), Placement = placement
            }, cancellationToken);
            return CreatedAtAction(nameof(GetById), new { advertisementId = created.Id }, created);
        }
        catch
        {
            await _imageStorage.TryDeleteOwnedAssetAsync(stored.AssetId, CancellationToken.None);
            throw;
        }
    }

    // ==========================================
    // PUT - Update advertisement
    // ==========================================

    [HttpPut("{advertisementId:guid}")]
    public async Task<IActionResult> Update(
        Guid advertisementId,
        [FromBody] AdvertisementUpdateRequest request,
        CancellationToken cancellationToken)
    {
        if (!IsAdministrator())
            return Forbid();

        if (advertisementId == Guid.Empty ||
            !AdvertisementUpdateRequestValidator.IsValid(request))
        {
            return BadRequest(
                "Invalid advertisement update request.");
        }

        try
        {
            var updated = await _writer.UpdateAsync(
                advertisementId,
                request,
                cancellationToken);

            if (updated is null)
                return NotFound();

            return Ok(updated);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ex.Message);
        }
    }

    // ==========================================
    // PATCH - Change advertisement status
    // ==========================================

    [HttpPatch("{advertisementId:guid}/status")]
    [AdminBrowserWrite("advertisements.status.write")]
    public async Task<IActionResult> ChangeStatus(
        Guid advertisementId,
        [FromBody] AdvertisementStatusUpdateRequest request,
        CancellationToken cancellationToken)
    {
        if (!IsAdministrator())
            return Forbid();

        if (advertisementId == Guid.Empty ||
            !AdvertisementStatusUpdateRequestValidator.IsValid(request))
        {
            return BadRequest(
                "Invalid advertisement status request.");
        }

        try
        {
            var updated = await _writer.ChangeStatusAsync(
                advertisementId,
                request,
                cancellationToken);

            if (updated is null)
                return NotFound();

            return Ok(updated);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ex.Message);
        }
    }
}
