namespace iPath.Infrastructure.Files;

// The memory an original may take while it is buffered for a thumbnail, counted in MiB units. A render reserves what its
// original declares before it reads it and gives it back after the decode, so the bound stays at what the decode slots
// allowed (every slot holding an original of MaxOriginalBytes), but a slow store holds only the size of what it is reading
// and not a decode slot. Reservations are made one at a time, so two requests never each hold part of what the other needs.
public sealed class OriginalBufferBudget(int capacityUnits)
{
    public const long UnitBytes = 1024 * 1024;

    private readonly SemaphoreSlim _units = new(capacityUnits, capacityUnits);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public static int UnitsFor(long bytes) => (int)Math.Max(1, (bytes + UnitBytes - 1) / UnitBytes);

    public async Task<int> ReserveAsync(long bytes, CancellationToken ct)
    {
        var wanted = Math.Min(UnitsFor(bytes), capacityUnits);
        await _gate.WaitAsync(ct);
        var taken = 0;
        try
        {
            for (; taken < wanted; taken++)
            {
                await _units.WaitAsync(ct);
            }

            return wanted;
        }
        catch
        {
            if (taken > 0)
            {
                _units.Release(taken);
            }

            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Release(int units) => _units.Release(units);
}
