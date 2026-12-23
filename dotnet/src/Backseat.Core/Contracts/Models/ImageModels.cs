namespace Backseat.Core.Contracts;

public static class ImageImportLimits
{
    /// <summary>Per-file drag-and-drop staging cap: 25 MiB.</summary>
    public const int MaxStageImageBytes = 25 * 1024 * 1024;

    /// <summary>Largest preview payload carried on StagedItemInfo or AttachmentSummary.</summary>
    public const int MaxPreviewBytes = 2 * 1024 * 1024;

    /// <summary>Largest accepted source dimension per axis to reject decompression bombs.</summary>
    public const int MaxSourceDimension = 16384;
}

/// <summary>
/// Immutable preview payload. Data is never mutated after construction; clones
/// copy the record reference so snapshot cloning stays O(1) in payload size.
/// </summary>
public sealed record ImagePreview(byte[] Data, string Mime, int Width, int Height)
{
    public static ImagePreview? FromCapturedImage(
        CapturedImage? image,
        int maxBytes = ImageImportLimits.MaxPreviewBytes)
    {
        if (image is null || image.Data is null || image.Data.Length == 0 || image.Data.Length > maxBytes)
        {
            return null;
        }

        string mime = string.IsNullOrWhiteSpace(image.Mime) ? "image/png" : image.Mime;
        return new ImagePreview(image.Data, mime, image.Width, image.Height);
    }
}
