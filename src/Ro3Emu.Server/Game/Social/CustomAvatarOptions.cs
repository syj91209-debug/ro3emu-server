namespace Ro3Emu.Server.Game;

/// <summary>
/// Ro3Emu:CustomAvatars (docs/systems/custom-avatars.md): heads players give their roles, pictures of their own they
/// upload on the web panel or Codex monsters' heads. A fork addition and owner decision (2026-12-21), not original behavior; the client
/// shows them only through the client hooks. Off by default.
/// </summary>
public sealed class CustomAvatarOptions
{
    /// <summary>Takes uploads and choices on the panel and in game and shows them; while off, roles wear their usual heads.</summary>
    public bool Enabled { get; set; }

    /// <summary>Pictures one account may put in its slots a game day (one a slot already holds does not count).</summary>
    public int UploadsPerDay { get; set; } = 10;

    /// <summary>Kills of one Codex monster (DBLibraryInfo killCount) after which a role may wear its head.</summary>
    public int MonsterKills { get; set; } = 50_000;

    /// <summary>Picture fetches (77092) one player may make, "perSecond/burst".</summary>
    public string Fetches { get; set; } = "2/40";

    public void Validate()
    {
        if (UploadsPerDay is < 0 or > 1000)
            throw new ArgumentOutOfRangeException(nameof(UploadsPerDay), UploadsPerDay, "Ro3Emu:CustomAvatars:UploadsPerDay must be from 0 to 1000.");
        if (MonsterKills is < 1)
            throw new ArgumentOutOfRangeException(nameof(MonsterKills), MonsterKills, "Ro3Emu:CustomAvatars:MonsterKills must be at least 1.");
        if (RateBucket.Parse(Fetches) == null)
            throw new ArgumentOutOfRangeException(nameof(Fetches), Fetches, "Ro3Emu:CustomAvatars:Fetches must be \"perSecond/burst\".");
    }
}
