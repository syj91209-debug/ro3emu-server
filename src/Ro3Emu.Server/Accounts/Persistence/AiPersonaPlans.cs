using System.Text;
using Microsoft.Data.Sqlite;

namespace Ro3Emu.Server.Accounts.Persistence;

/// <summary>
/// Gives the AI persona's role (Game/AiOps/AiPersona) the sex and name its options ask for (a fork addition). The name
/// stays when another role holds it in any letter case; true when the name changed. Declares the identity part, as
/// the panel's rename does, so cached identities of the role are refreshed.
/// </summary>
internal sealed class AiPersonaIdentityPlan(long role, string name, int sex) : DbPlan
{
    internal override int Bytes => 256 + Encoding.UTF8.GetByteCount(name);
    internal override string Label => "ai/persona-identity";
    internal override IReadOnlyList<RoleRevisionKey> RoleWrites => [RevisionStore.Role(role, RevisionStore.Identity)];
    internal override object Execute(SqliteConnection db, SqliteTransaction tx)
    {
        bool renamed = !PanelRoleNames.Taken(db, tx, name, role);
        using var update = DbSql.Command(db, tx, renamed
            ? "UPDATE role SET sex=$sex, name=$name WHERE id=$id AND deleted_time=0"
            : "UPDATE role SET sex=$sex WHERE id=$id AND deleted_time=0");
        update.Parameters.AddWithValue("$sex", sex);
        update.Parameters.AddWithValue("$id", role);
        if (renamed) update.Parameters.AddWithValue("$name", name);
        update.ExecuteNonQuery();
        return renamed;
    }
}
