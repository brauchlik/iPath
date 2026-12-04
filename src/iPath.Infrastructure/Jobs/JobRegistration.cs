using iPath.Application.Jobs;
using iPath.Domain.Jobs;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Infrastructure.Jobs;

public static class JobRegistration
{
    // Call after the DatabaseMigrator registration: hosted services start in registration order, and the worker reads
    // the job table as soon as it starts.
    public static IServiceCollection AddJobQueue<TJob, THandler>(
        this IServiceCollection services,
        JobQueueSettings settings,
        Action<UpdateSettersBuilder<TJob>>? clearInputs = null,
        bool runWorker = true,
        Func<IServiceProvider, CancellationToken, Task<bool>>? mayRun = null)
        where TJob : Job
        where THandler : class, IJobHandler<TJob>
    {
        var queue = new JobQueue<TJob>(settings, clearInputs, mayRun);
        services.AddSingleton(queue);
        services.AddSingleton<IJobQueue>(queue);
        services.AddScoped<IJobHandler<TJob>, THandler>();
        if (runWorker)
        {
            services.AddHostedService<JobWorker<TJob>>();
        }

        return services;
    }
}
