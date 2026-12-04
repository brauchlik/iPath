using iPath.Application.Abstractions;
using iPath.Domain.Common;
using iPath.Infrastructure.Persistence;
using JasperFx;
using JasperFx.CodeGeneration;
using JasperFx.CodeGeneration.Frames;
using JasperFx.Core.Reflection;
using Wolverine.Attributes;
using Wolverine.Configuration;
using Wolverine.Runtime.Handlers;

namespace iPath.Infrastructure.Messaging;

// Every request except an IQuery<T> gets the EF Core transaction middleware, which saves once after the handler; that
// one SaveChanges is the transaction (AppDbContext adds the audit entries to it). In those chains a failure Result
// discards all pending changes right before the save, so a handler that returns a failure never commits anything,
// whatever it changed before.
internal sealed class TransactionPolicy : IHandlerPolicy
{
    public void Apply(IReadOnlyList<HandlerChain> chains, GenerationRules rules, IServiceContainer container)
    {
        foreach (var chain in chains.Where(c => !IsQuery(c.MessageType)))
        {
            new TransactionalAttribute().Modify(chain, rules, container);
            AddDiscardChangesOnFailure(chain);
        }
    }

    private static bool IsQuery(Type messageType) => messageType.Closes(typeof(IQuery<>));

    private static void AddDiscardChangesOnFailure(HandlerChain chain)
    {
        var result = chain.Handlers.LastOrDefault()?.ReturnVariable;
        var saveChanges = chain.Postprocessors.OfType<MethodCall>()
            .FirstOrDefault(m => m.Method.Name == nameof(AppDbContext.SaveChangesAsync));
        if (result is null || saveChanges is null || !result.VariableType.CanBeCastTo<IResultStatus>())
        {
            return;
        }

        var discard = new MethodCall(typeof(ResultTransactionGuard), nameof(ResultTransactionGuard.DiscardChangesOnFailure));
        discard.Arguments[0] = result;
        chain.Postprocessors.Insert(chain.Postprocessors.IndexOf(saveChanges), discard);
    }
}

public static class ResultTransactionGuard
{
    public static void DiscardChangesOnFailure(IResultStatus result, AppDbContext db)
    {
        if (result.IsFailure)
        {
            db.ChangeTracker.Clear();
        }
    }
}
