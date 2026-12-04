using iPath.Domain.Jobs;

namespace iPath.Application.Jobs;

// Runs one attempt of a job, in a DI scope of its own. The handler may change the job and add or change other rows;
// those changes are saved together with a successful outcome and discarded when the attempt fails. It never saves.
//
// The lease: while the handler runs, the worker renews the job's claim every Lease / 3. If a renewal finds the job
// changed (released by another worker), or the attempt exceeds its timeout, or the host stops, the token is
// cancelled. A handler must pass the token to everything that can block and must not start side effects after it is
// cancelled; otherwise two workers may run the same job at the same time. Delivery is at least once: a crash between
// the side effect and the saved outcome repeats the attempt.
public interface IJobHandler<in TJob>
    where TJob : Job
{
    Task ExecuteAsync(TJob job, CancellationToken ct);
}

// A failure whose message is safe to store on the job row and show in the queue view: no personal data, no paths.
// Any other exception is stored by its type name only. Retried like any failure.
public class JobException(string message) : Exception(message);

// Retrying cannot help: the job is marked failed at once.
public class PermanentJobException(string message) : JobException(message);
