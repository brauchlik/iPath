namespace iPath.Application.Abstractions;

// How long an imported account can still be taken over with its legacy password: until the go-live date plus the
// takeover window (open while no go-live date is configured). The daily cleanup expires the accounts afterwards; login
// checks the window itself, so the legacy password stops working at once, not at the next cleanup.
public interface ILegacyTakeoverWindow
{
    bool IsOpen(DateTimeOffset now);
}
