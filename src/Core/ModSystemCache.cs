using Vintagestory.API.Common;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Looks a mod system up once and keeps it.
    ///
    /// ModLoader.GetModSystem&lt;T&gt;() is Systems.OfType&lt;T&gt;().FirstOrDefault()
    /// (decompiled, 1.22.7): a LINQ walk over every loaded mod system, the game's own
    /// included, with an enumerator allocated per call. Ours are loaded after the game's,
    /// so the walk is close to the whole list every time. That is fine once at startup
    /// and wasteful per tick, which is where several of these calls were.
    ///
    /// The cache lives in a field on the caller rather than in a static, so it dies with
    /// the entity or task that holds it and cannot carry one world's systems into the
    /// next world a single player loads. A miss (null) is not cached, so a caller asking
    /// for a system that is not there pays what it paid before and no more.
    /// </summary>
    public static class ModSystemCache
    {
        public static T Get<T>(ICoreAPI api, ref T field) where T : ModSystem
            => field ??= api?.ModLoader?.GetModSystem<T>();
    }
}
