using Ro3Emu.Server.Accounts.Persistence;

namespace Ro3Emu.Server.Accounts;

public sealed partial class AccountStore
{
    /// <summary>Every account's picture slots and every role's custom avatar (docs/systems/custom-avatars.md).</summary>
    internal Task<CustomAvatarRows> ReadCustomAvatarRowsAsync() => ReadAsync<CustomAvatarRows>(new CustomAvatarRowsRead());

    /// <summary>A picture of the custom avatar library, or null.</summary>
    internal Task<byte[]?> ReadCustomAvatarImageAsync(long id) => ReadAsync<byte[]?>(new CustomAvatarImageRead(id));

    /// <summary>The pictures <paramref name="account"/> uploaded on the game day that starts at <paramref name="dayUtc"/>.</summary>
    internal Task<int> ReadCustomAvatarUploadsAsync(string account, long dayUtc) => ReadAsync<int>(new CustomAvatarUploadsRead(account, dayUtc));

    internal Task<CustomAvatarUploadResult> UploadCustomAvatarAsync(CustomAvatarUploadPlan plan) => WriteAsync<CustomAvatarUploadResult>(plan);

    /// <summary>False when the slot holds no picture.</summary>
    internal Task<bool> RenameCustomAvatarAsync(CustomAvatarRenamePlan plan) => WriteAsync<bool>(plan);

    internal Task<CustomAvatarRemoval> DeleteCustomAvatarSlotAsync(CustomAvatarDeleteSlotPlan plan) => WriteAsync<CustomAvatarRemoval>(plan);

    /// <summary>False when the slot worn holds no picture.</summary>
    internal Task<bool> WearCustomAvatarAsync(CustomAvatarWearPlan plan) => WriteAsync<bool>(plan);

    internal Task<CustomAvatarRemoval> TakeDownCustomAvatarAsync(CustomAvatarTakeDownPlan plan) => WriteAsync<CustomAvatarRemoval>(plan);
}
