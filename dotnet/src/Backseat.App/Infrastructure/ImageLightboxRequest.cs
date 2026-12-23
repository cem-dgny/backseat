using Backseat.Core.Contracts;

namespace Backseat.App.Infrastructure;

public sealed record ImageLightboxRequest(ImagePreview Preview, string Caption);

public sealed record ImageLightboxSaveRequest(ImagePreview Preview, string Caption);
