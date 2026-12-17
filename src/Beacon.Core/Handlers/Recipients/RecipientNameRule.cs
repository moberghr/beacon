using System.Data;
using Beacon.Core.Data;
using Beacon.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Beacon.Core.Handlers.Recipients;

/// <summary>
/// A live recipient's name is its own, shared by the REST handlers and the host-facing <c>RecipientService</c>: the name
/// check and the write run in one serializable transaction, so two concurrent saves of one name cannot both commit (there
/// is no unique index behind the rule). The save that loses the race is a 409 to retry.
/// </summary>
internal static class RecipientNameRule
{
    public const string ConcurrentChangeMessage = "Another recipient was saved at the same time; reload and retry.";

    public static string TakenMessage(string name) => $"A recipient named '{name}' already exists.";

    /// <summary>Whether a live recipient other than <paramref name="exceptId"/> is named <paramref name="name"/>.</summary>
    public static Task<bool> IsTakenAsync(BeaconContext context, string name, int? exceptId, CancellationToken cancellationToken)
    {
        return context.Recipients
            .Where(x => x.Id != (exceptId ?? 0))
            .Where(x => x.Name == name)
            .AnyAsync(cancellationToken);
    }

    /// <summary>
    /// Runs <paramref name="change"/> (the name check, the write, and its commit) in one serializable transaction, through
    /// the execution strategy: a host that enables retry-on-failure gets a retried unit, and a retry starts from a clean
    /// tracker. A conflict with a concurrent transaction is a <see cref="BeaconConflictException"/> (409).
    /// </summary>
    public static async Task<T> InSerializableTransactionAsync<T>(
        BeaconContext context,
        Func<IDbContextTransaction, Task<T>> change,
        CancellationToken cancellationToken)
    {
        var strategy = context.Database.CreateExecutionStrategy();
        try
        {
            return await strategy.ExecuteAsync(async () =>
            {
                context.ChangeTracker.Clear();
                await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

                return await change(transaction);
            });
        }
        catch (Exception ex) when (DbSerializationConflict.IsSerializationConflict(ex))
        {
            throw new BeaconConflictException(ConcurrentChangeMessage);
        }
    }
}
