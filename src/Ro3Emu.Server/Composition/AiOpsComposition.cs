using Ro3Emu.Server.Game.AiOps;

namespace Ro3Emu.Server;

/// <summary>The AI operator's persona and channel (Ro3Emu:AiOps, docs/systems/ai-ops.md; a fork addition). Registered on
/// every host: its login step is part of the lifecycle order, and it and the endpoints do nothing while the feature is off.</summary>
internal static class AiOpsComposition
{
    internal static void AddAiOps(IServiceCollection services)
    {
        services.AddSingleton<AiPersona>();
        services.AddSingleton<Game.IRoleLifecycle>(sp => sp.GetRequiredService<AiPersona>());
        services.AddHostedService(sp => sp.GetRequiredService<AiPersona>());
    }

    internal static void MapAiOps(WebApplication app) => AiOpsEndpoints.Map(app);
}
