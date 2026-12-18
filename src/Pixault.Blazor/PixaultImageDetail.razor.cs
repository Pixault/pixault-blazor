using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Pixault.Client;

namespace Pixault.Blazor;

public partial class PixaultImageDetail : ComponentBase
{
    [Inject] private IPixaultAdminClient Admin { get; set; } = default!;
    [Inject] private PixaultImageService ImageService { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private Radzen.DialogService? Dialog { get; set; }

    [Parameter] public string Project { get; set; } = "";
    [Parameter] public string AccentColor { get; set; } = "#6366f1";
    [Parameter] public ImageMetadataDto? Image { get; set; }
    [Parameter] public EventCallback OnDeleted { get; set; }
    [Parameter] public EventCallback<ImageMetadataDto> OnUpdated { get; set; }

    // URL builder state
    private int? _urlWidth;
    private int? _urlHeight;
    private int? _urlQuality;
    private int? _urlBlur;
    private string? _urlTransform;
    private string? _urlWatermark;
    private string _urlWatermarkPosition = "br";
    private FitMode _urlFit = FitMode.Cover;
    private string _urlFormat = "webp";

    // Edit state
    private bool _editing;
    private bool _saving;
    private string? _editName;
    private string? _editDescription;
    private string? _editCaption;
    private string? _editCategory;
    private string? _editFolder;
    private string? _editAuthor;

    // Extended metadata edit state
    private List<string> _editKeywords = [];
    private string _newKeyword = "";
    private string? _editCopyrightHolder;
    private int? _editCopyrightYear;
    private string? _editLicense;
    private DateTimeOffset? _editDateCreated;
    private DateTimeOffset? _editDatePublished;
    private string? _editLocationName;
    private double? _editLocationLat;
    private double? _editLocationLng;
    private bool _editRepresentativeOfPage;
    private Dictionary<string, string> _editTags = new();
    private string _newTagKey = "";
    private string _newTagValue = "";

    // Delete state
    private bool _confirmDelete;
    private bool _deleting;

    // EXIF strip state
    private bool _strippingExif;

    // EPS state
    private List<DerivedAssetDto>? _derivedAssets;
    private List<NamedTransformDto> _availableTransforms = [];
    private EpsProcessingStatusDto? _epsStatus;
    private bool _loadingDerived;
    private bool _splitting;

    // RootStyle is now inlined in the razor markup

    private static readonly object[] _formatOptions =
    [
        new { Text = "WebP", Value = "webp" },
        new { Text = "JPEG", Value = "jpg" },
        new { Text = "PNG", Value = "png" },
        new { Text = "AVIF", Value = "avif" }
    ];
    private static readonly object[] _watermarkPositionOptions =
    [
        new { Text = "Top left", Value = "tl" },
        new { Text = "Top right", Value = "tr" },
        new { Text = "Center", Value = "c" },
        new { Text = "Bottom left", Value = "bl" },
        new { Text = "Bottom right", Value = "br" },
        new { Text = "Tile", Value = "tile" }
    ];

    private bool _savingCopy;
    private bool _savingLock;
    private string? _renditionMessage;
    private bool _deliveryLocked;

    private static readonly object[] _fitOptions =
    [
        new { Text = "Cover — crop", Value = FitMode.Cover },
        new { Text = "Contain — shrink", Value = FitMode.Contain },
        new { Text = "Pad — expand canvas", Value = FitMode.Pad },
        new { Text = "Fill — stretch", Value = FitMode.Fill }
    ];

    private string _fitDescription => _urlFit switch
    {
        FitMode.Cover => "Crop to fill the exact dimensions while preserving aspect ratio.",
        FitMode.Contain => "Shrink the full image to fit inside the dimensions.",
        FitMode.Pad => "Keep the full image and expand the canvas with white padding.",
        FitMode.Fill => "Stretch the image to the exact dimensions.",
        _ => "Crop to fill the exact dimensions while preserving aspect ratio."
    };

    private bool IsLandscape => Image is not null && Image.Width > Image.Height;
    private bool IsAnimated => Image?.ContentType is "image/gif";
    private bool IsEps => Image?.IsEps == true;
    private bool IsDeliveryLocked => _deliveryLocked;

    private string PreviewUrl
    {
        get
        {
            if (Image is null) return "";
            // For videos and EPS files, use the thumbnail as the preview image
            var previewId = (Image.IsVideo || Image.IsEps) && Image.ThumbnailId is not null
                ? Image.ThumbnailId
                : Image.ImageId;
            // Serve GIFs as original to preserve animation
            if (IsAnimated)
                return ImageService.For(Project, previewId).Format("gif").Build();
            return ImageService.For(Project, previewId)
                .Width(600)
                .Height(400)
                .Fit(FitMode.Contain)
                .Format(Image.IsSvg ? "svg" : "webp")
                .Build();
        }
    }

    private string VideoUrl =>
        Image is null ? "" :
        ImageService.VideoUrl(Project, Image.ImageId, Image.ContentType);

    private string ThumbnailUrl =>
        Image?.ThumbnailId is null ? "" :
        ImageService.For(Project, Image.ThumbnailId)
            .Width(640)
            .Format("webp")
            .Build();

    private string GeneratedUrl
    {
        get
        {
            if (Image is null) return "";
            var builder = ImageService.For(Project, Image.PublicId ?? Image.ImageId);
            if (!string.IsNullOrWhiteSpace(_urlTransform)) builder.Transform(_urlTransform);
            if (_urlWidth.HasValue) builder.Width(_urlWidth.Value);
            if (_urlHeight.HasValue) builder.Height(_urlHeight.Value);
            if (_urlWidth.HasValue || _urlHeight.HasValue) builder.Fit(_urlFit);
            if (_urlQuality.HasValue) builder.Quality(_urlQuality.Value);
            if (_urlBlur.HasValue) builder.Blur(_urlBlur.Value);
            if (!string.IsNullOrWhiteSpace(_urlWatermark))
                builder.Watermark(
                    _urlWatermark.Trim(),
                    ParseWatermarkPosition(_urlWatermarkPosition),
                    30);
            builder.Format(_urlFormat);
            return builder.Build();
        }
    }

    private string DownloadUrl
    {
        get
        {
            if (Image is null) return "";
            var separator = GeneratedUrl.Contains('?') ? '&' : '?';
            var fileName = Uri.EscapeDataString(
                $"{Path.GetFileNameWithoutExtension(Image.OriginalFileName)}.{_urlFormat}");
            return $"{GeneratedUrl}{separator}download={fileName}";
        }
    }

    protected override void OnParametersSet()
    {
        // Reset state when a different image is selected
        _editing = false;
        _confirmDelete = false;
        _urlWidth = null;
        _urlHeight = null;
        _urlQuality = null;
        _urlBlur = null;
        _urlTransform = null;
        _urlWatermark = null;
        _urlWatermarkPosition = "br";
        _urlFit = FitMode.Cover;
        _urlFormat = "webp";
        _derivedAssets = null;
        _epsStatus = null;
        _splitting = false;
        _renditionMessage = null;
        _deliveryLocked = Image?.Tags?.ContainsKey("__pixault_locked_transform") == true;
    }

    private void ApplyPreset(int width, int height, FitMode fit)
    {
        _urlWidth = width;
        _urlHeight = height;
        _urlFit = fit;
    }

    private void ResetResize()
    {
        _urlWidth = null;
        _urlHeight = null;
        _urlQuality = null;
        _urlTransform = null;
        _urlBlur = null;
        _urlWatermark = null;
        _urlWatermarkPosition = "br";
        _urlFit = FitMode.Cover;
    }

    private string CurrentTransformations
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(_urlTransform)) parts.Add($"t_{_urlTransform}");
            if (_urlWidth.HasValue) parts.Add($"w_{_urlWidth.Value}");
            if (_urlHeight.HasValue) parts.Add($"h_{_urlHeight.Value}");
            if (_urlWidth.HasValue || _urlHeight.HasValue)
                parts.Add($"fit_{_urlFit.ToString().ToLowerInvariant()}");
            if (_urlQuality.HasValue) parts.Add($"q_{_urlQuality.Value}");
            if (_urlBlur.HasValue) parts.Add($"blur_{_urlBlur.Value}");
            if (!string.IsNullOrWhiteSpace(_urlWatermark))
            {
                parts.Add($"wm_{_urlWatermark.Trim()}");
                parts.Add($"wm_pos_{_urlWatermarkPosition}");
            }
            return string.Join(',', parts);
        }
    }

    private async Task SaveRenderedCopyAsync()
    {
        if (Image is null) return;
        _savingCopy = true;
        _renditionMessage = null;
        try
        {
            var copy = await Admin.SaveRenditionAsync(
                Image.ImageId,
                new RenditionSave
                {
                    Transformations = CurrentTransformations,
                    Format = _urlFormat,
                    Name = $"{Path.GetFileNameWithoutExtension(Image.OriginalFileName)}-edited",
                    Folder = Image.Folder,
                    Lock = true
                },
                Project);
            _renditionMessage = $"Saved {copy.Name ?? copy.OriginalFileName} as a new image.";
            await OnUpdated.InvokeAsync(copy);
        }
        catch (Exception ex)
        {
            _renditionMessage = $"Could not save image copy: {ex.Message}";
        }
        finally
        {
            _savingCopy = false;
        }
    }

    private async Task SaveLockedPresetAsync()
    {
        if (Image is null) return;
        _savingLock = true;
        _renditionMessage = null;
        try
        {
            var name = $"lock-{(Image.PublicId ?? Image.ImageId).Replace("_", "").ToLowerInvariant()}";
            if (name.Length > 32) name = name[..32];
            await Admin.SaveTransformAsync(
                name,
                new NamedTransformSave
                {
                    Width = _urlWidth,
                    Height = _urlHeight,
                    FitMode = _urlWidth.HasValue || _urlHeight.HasValue
                        ? _urlFit.ToString()
                        : null,
                    Quality = _urlQuality,
                    Blur = _urlBlur,
                    WatermarkId = _urlWatermark,
                    WatermarkPosition = string.IsNullOrWhiteSpace(_urlWatermark)
                        ? null
                        : _urlWatermarkPosition,
                    LockedParameters = ["width", "height", "fitMode", "quality", "blur",
                        "watermarkId", "watermarkPosition", "watermarkOpacity"]
                },
                Project);
            await Admin.SetDeliveryLockAsync(Image.ImageId, name, Project);
            _deliveryLocked = true;
            _renditionMessage = $"Locked this image to {name}. URL overrides and original downloads are blocked.";
        }
        catch (Exception ex)
        {
            _renditionMessage = $"Could not lock image: {ex.Message}";
        }
        finally
        {
            _savingLock = false;
        }
    }

    private async Task ClearDeliveryLockAsync()
    {
        if (Image is null) return;
        _savingLock = true;
        try
        {
            await Admin.ClearDeliveryLockAsync(Image.ImageId, Project);
            _deliveryLocked = false;
            _renditionMessage = "Delivery lock removed. The original and transform overrides are available again.";
        }
        catch (Exception ex)
        {
            _renditionMessage = $"Could not remove lock: {ex.Message}";
        }
        finally
        {
            _savingLock = false;
        }
    }

    private static WmPosition ParseWatermarkPosition(string value) => value switch
    {
        "tl" => WmPosition.TopLeft,
        "tr" => WmPosition.TopRight,
        "c" => WmPosition.Center,
        "bl" => WmPosition.BottomLeft,
        "tile" => WmPosition.Tile,
        _ => WmPosition.BottomRight
    };

    protected override async Task OnParametersSetAsync()
    {
        _availableTransforms = await Admin.ListTransformsAsync(project: Project);
        if (Image?.IsEps == true)
        {
            await LoadEpsDataAsync();
        }
    }

    private async Task LoadEpsDataAsync()
    {
        if (Image is null) return;
        _loadingDerived = true;
        try
        {
            var derived = await Admin.GetDerivedAssetsAsync(Image.ImageId, project: Project);
            _derivedAssets = derived;

            var status = await Admin.GetEpsProcessingStatusAsync(Image.ImageId, project: Project);
            _epsStatus = status;
        }
        catch
        {
            _derivedAssets = [];
        }
        finally
        {
            _loadingDerived = false;
        }
    }

    private async Task SplitDesignsAsync()
    {
        if (Image is null) return;
        _splitting = true;
        try
        {
            await Admin.SplitEpsDesignsAsync(Image.ImageId, project: Project);
            // Reload to show new status
            await LoadEpsDataAsync();
        }
        catch
        {
            // Show error in UI via status reload
        }
        finally
        {
            _splitting = false;
        }
    }

    private void StartEdit()
    {
        _editName = Image?.Name;
        _editDescription = Image?.Description;
        _editCaption = Image?.Caption;
        _editCategory = Image?.Category;
        _editFolder = Image?.Folder;
        _editAuthor = Image?.Author;
        _editKeywords = Image?.Keywords?.ToList() ?? [];
        _newKeyword = "";
        _editCopyrightHolder = Image?.CopyrightHolder;
        _editCopyrightYear = Image?.CopyrightYear;
        _editLicense = Image?.License;
        _editDateCreated = Image?.DateCreated;
        _editDatePublished = Image?.DatePublished;
        _editLocationName = Image?.LocationName;
        _editLocationLat = Image?.LocationLatitude;
        _editLocationLng = Image?.LocationLongitude;
        _editRepresentativeOfPage = Image?.RepresentativeOfPage ?? false;
        _editTags = Image?.Tags?.ToDictionary(kv => kv.Key, kv => kv.Value) ?? new();
        _newTagKey = "";
        _newTagValue = "";
        _editing = true;
    }

    private void CancelEdit() => _editing = false;

    private async Task SaveMetadataAsync()
    {
        if (Image is null) return;
        _saving = true;

        var update = new MetadataUpdate
        {
            Name = _editName,
            Description = _editDescription,
            Caption = _editCaption,
            Category = _editCategory,
            Folder = _editFolder,
            Author = _editAuthor,
            Keywords = _editKeywords.Count > 0 ? _editKeywords : null,
            CopyrightHolder = _editCopyrightHolder,
            CopyrightYear = _editCopyrightYear,
            License = _editLicense,
            DateCreated = _editDateCreated,
            DatePublished = _editDatePublished,
            RepresentativeOfPage = _editRepresentativeOfPage,
            LocationName = _editLocationName,
            LocationLatitude = _editLocationLat,
            LocationLongitude = _editLocationLng,
            Tags = _editTags.Count > 0 ? _editTags : null
        };

        var updated = await Admin.UpdateMetadataAsync(Image.ImageId, update, project: Project);
        if (updated is not null)
        {
            await OnUpdated.InvokeAsync(updated);
        }

        _saving = false;
        _editing = false;
    }

    private void AddKeyword()
    {
        var kw = _newKeyword.Trim();
        if (!string.IsNullOrEmpty(kw) && !_editKeywords.Contains(kw, StringComparer.OrdinalIgnoreCase))
        {
            _editKeywords.Add(kw);
            _newKeyword = "";
        }
    }

    private void AddTag()
    {
        var key = _newTagKey.Trim();
        var value = _newTagValue.Trim();
        if (!string.IsNullOrEmpty(key) && !_editTags.ContainsKey(key))
        {
            _editTags[key] = value;
            _newTagKey = "";
            _newTagValue = "";
        }
    }

    private async Task ConfirmDeleteAsync()
    {
        if (Image is null) return;
        _deleting = true;

        await Admin.DeleteImageAsync(Image.ImageId, project: Project);
        await OnDeleted.InvokeAsync();
        Dialog?.Close("deleted");

        _deleting = false;
        _confirmDelete = false;
    }

    private async Task StripExifAsync()
    {
        if (Image is null) return;
        _strippingExif = true;

        var updated = await Admin.StripExifAsync(Image.ImageId, project: Project);
        if (updated is not null)
        {
            await OnUpdated.InvokeAsync(updated);
        }

        _strippingExif = false;
    }

    private async Task CopyToClipboard(string text)
    {
        await JS.InvokeVoidAsync("navigator.clipboard.writeText", text);
    }

    // Simple helper component rendered inline with inline styles
    private static RenderFragment MetaRow(string label, string? value) => builder =>
    {
        if (string.IsNullOrEmpty(value)) return;

        builder.OpenElement(0, "span");
        builder.AddAttribute(1, "style", "color: #6b7280; font-weight: 500; font-size: 0.75rem; text-transform: uppercase; letter-spacing: 0.03em;");
        builder.AddContent(2, label);
        builder.CloseElement();

        builder.OpenElement(3, "span");
        builder.AddAttribute(4, "style", "color: #1f2937;");
        builder.AddContent(5, value);
        builder.CloseElement();
    };
}
