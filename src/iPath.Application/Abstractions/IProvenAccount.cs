namespace iPath.Application.Abstractions;

// The account a confirm or reset token, or an external provider, has just proven in a request nobody is signed in to.
// From then on the unit of work's changes and audit entries are recorded as made by that account, not by "anonymous".
public interface IProvenAccount
{
    void Prove(Guid accountId);
}

// The request's abort signal, for code that cannot take a CancellationToken parameter (Identity's UserManager).
public interface IRequestCancellation
{
    CancellationToken Token { get; }
}
