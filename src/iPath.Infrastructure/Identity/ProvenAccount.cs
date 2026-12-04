using iPath.Application.Abstractions;

namespace iPath.Infrastructure.Identity;

// Scoped: the handler proves the account, and AppDbContext of the same message scope records it as the actor.
public sealed class ProvenAccount : IProvenAccount
{
    public Guid? AccountId { get; private set; }

    public void Prove(Guid accountId) => AccountId = accountId;
}
