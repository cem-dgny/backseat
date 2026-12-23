using Backseat.Core.Contracts;

namespace Backseat.Core.Poe2;

public static class Poe2ProfileHelper
{
    public static bool IsPoe2Profile(GameProfile? profile) =>
        profile is not null
        && string.Equals(profile.MemorySchema, "poe2", StringComparison.OrdinalIgnoreCase);
}
