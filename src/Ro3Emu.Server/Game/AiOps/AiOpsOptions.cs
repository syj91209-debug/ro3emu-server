namespace Ro3Emu.Server.Game.AiOps;

/// <summary>
/// Ro3Emu:AiOps: the AI operator's in-game persona (docs/systems/ai-ops.md). A fork addition, not original behavior:
/// players whisper the persona and its answers come back as whispers, items as mail, all through the operator's
/// loopback endpoints (<see cref="AiOpsEndpoints"/>).
/// </summary>
public sealed class AiOpsOptions
{
    /// <summary>Creates the persona at start and makes it every role's friend at login; while off the endpoints answer 404.</summary>
    public bool Enabled { get; set; }

    /// <summary>The persona's role name, 2 to 16 characters as a player's: the Kafra clerk of ro3-ops' persona pack. A
    /// persona that exists takes it at the next start, unless another role holds it.</summary>
    public string PersonaName { get; set; } = "卡普拉·米娅";

    /// <summary>The longest whisper the persona sends, in characters.</summary>
    public int MaxReplyLength { get; set; } = 500;

    /// <summary>The most attachment rows one grant mail carries.</summary>
    public int MaxMailItems { get; set; } = 5;

    /// <summary>The highest count of one attachment row (Base EXP, item 100, has its own cap: <see cref="MaxExpPercent"/>).</summary>
    public int MaxItemCount { get; set; } = 999;

    /// <summary>The most Base EXP one grant mail gives, as a percentage of the EXP the role's current base level needs
    /// (BaseLvConfig._iBaseExp). Owner policy for the persona's gifts.</summary>
    public int MaxExpPercent { get; set; } = 70;
}
