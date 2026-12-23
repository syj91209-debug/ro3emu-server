using Ro3Emu.Server.Game;

namespace Ro3Emu.Server.Http;

/// <summary>The Kafra services the panel shows (docs/systems/kafra-points.md, docs/systems/kafra-journey.md), as one dependency.</summary>
public sealed record PanelKafra(KafraPointsService Points, KafraShopService Shop, KafraCheckInService CheckIn, KafraJourneyService Journey);
