using Ro3Emu.Server.Game;

namespace Ro3Emu.Server.Http;

/// <summary>The server's own schedules the panel's event calendar answers from (PanelBackend.Live.cs).</summary>
public sealed record PanelClocks(TimedTodoSchedule Todo, ActivityClock Activities, SeasonService Seasons, TestingSwitches Testing);
