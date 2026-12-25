using System.Collections;
using System.Data;
using System.Data.Common;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Tests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;

namespace Beacon.Tests.Unit.HostDocs;

/// <summary>
/// The "database" behind <see cref="DocsTestContext"/>: one list per entity type, outliving each context instance so
/// a test can run the synchronizer repeatedly. Any entity type a test does not seed is an empty list.
/// </summary>
internal sealed class DocsStore
{
    private readonly Dictionary<Type, object> _lists = [];
    private int _nextId = 1000;
    private readonly HashSet<object> _storedByOthers = new(ReferenceEqualityComparer.Instance);

    public int SaveCount { get; set; }

    /// <summary>When set, the next SaveChanges throws this (e.g. a unique violation from a lost race) and clears it.</summary>
    public Exception? FailNextSave { get; set; }

    /// <summary>What another caller stored just before that failed save.</summary>
    public Action? OnFailedSave { get; set; }

    public List<Project> Projects => ListFor<Project>();

    public List<ProjectImportedDocument> Documents => ListFor<ProjectImportedDocument>();

    public List<McpDocChunk> Chunks => ListFor<McpDocChunk>();

    public List<McpEmbedding> Embeddings => ListFor<McpEmbedding>();

    public List<T> ListFor<T>()
    {
        if (!_lists.TryGetValue(typeof(T), out var list))
        {
            list = new List<T>();
            _lists[typeof(T)] = list;
        }

        return (List<T>)list;
    }

    public int NextId() => _nextId++;

    /// <summary>
    /// The rows of every list as they are now, to put back when a transaction ends without a commit. Rows another caller
    /// stored meanwhile (<see cref="OnFailedSave"/>) are theirs and stay.
    /// </summary>
    public Action Snapshot()
    {
        var rows = _lists.ToDictionary(x => x.Key, x => ((IList)x.Value).Cast<object>().ToList());

        return () =>
        {
            foreach (var (type, list) in _lists)
            {
                var stored = (IList)list;
                var others = stored
                    .Cast<object>()
                    .Where(_storedByOthers.Contains)
                    .ToList();
                var kept = rows.GetValueOrDefault(type) ?? [];
                stored.Clear();
                foreach (var row in kept.Concat(others.Except(kept)))
                {
                    stored.Add(row);
                }
            }
        };
    }

    public void FailedSave()
    {
        var before = _lists.Values
            .SelectMany(x => ((IList)x).Cast<object>())
            .ToHashSet(ReferenceEqualityComparer.Instance);
        OnFailedSave?.Invoke();

        var after = _lists.Values
            .SelectMany(x => ((IList)x).Cast<object>())
            .ToList();
        foreach (var row in after.Where(x => !before.Contains(x)))
        {
            _storedByOthers.Add(row);
        }
    }

    public Mock<IDbContextFactory<BeaconContext>> Factory()
    {
        var factory = new Mock<IDbContextFactory<BeaconContext>>();
        factory
            .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new DocsTestContext(this));

        return factory;
    }
}

/// <summary>
/// BeaconContext over list-backed async doubles (no database, no UseInMemoryDatabase — §4.7). Add/AddRange append,
/// Remove/RemoveRange and a bulk delete delete, and SaveChanges assigns ids and fixes up the chunk → document foreign key the way EF
/// would. The global soft-delete filter is NOT applied in memory; tests filter archived rows explicitly.
/// </summary>
internal sealed class DocsTestContext(DocsStore store) : BeaconContext(Options, "beacon"), IObservableSaves
{
    private readonly DocsStore _store = store;

    // Offline: a transaction (the writer's knowledge-source write) is a stand-in and never opens a connection. One that
    // ends without a commit puts the store's rows back (which rows exist, not what a kept row's properties were).
    private static readonly DbContextOptions<DocsTestContext> Options =
        new DbContextOptionsBuilder<DocsTestContext>()
            .UseNpgsql("Host=localhost;Database=unused")
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(new SqlCapture().OfflineInterceptors())
            .AddInterceptors(new RollingBackTransactions())
            .Options;

    public override DbSet<TEntity> Set<TEntity>()
    {
        return ListSet(store.ListFor<TEntity>());
    }

    public event Action? Saving;

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        Saving?.Invoke();
        store.SaveCount++;

        if (store.FailNextSave != null)
        {
            var failure = store.FailNextSave;
            store.FailNextSave = null;
            store.ListFor<ProjectKnowledgeSource>().RemoveAll(x => x.Id == 0);
            store.FailedSave();
            throw failure;
        }

        foreach (var project in store.Projects.Where(x => x.Id == 0))
        {
            project.Id = store.NextId();
        }

        var knowledgeSources = store.ListFor<ProjectKnowledgeSource>();
        foreach (var source in knowledgeSources.Where(x => x.Id == 0))
        {
            source.Id = store.NextId();
        }

        foreach (var upload in store.ListFor<ProjectDocumentUpload>().Where(x => x.Id == 0))
        {
            upload.Id = store.NextId();
        }

        foreach (var suggestion in store.ListFor<ProjectKnowledgeSuggestion>().Where(x => x.Id == 0))
        {
            suggestion.Id = store.NextId();
        }

        foreach (var document in store.Documents.Where(x => x.Id == 0))
        {
            document.Id = store.NextId();
        }

        foreach (var document in store.Documents.Where(x => x.KnowledgeSourceId != null))
        {
            document.KnowledgeSource ??= knowledgeSources.Find(x => x.Id == document.KnowledgeSourceId);
        }

        foreach (var chunk in store.Chunks)
        {
            if (chunk.Id == 0)
            {
                chunk.Id = store.NextId();
            }

            chunk.ImportedDocumentId = chunk.ImportedDocument?.Id ?? chunk.ImportedDocumentId;
        }

        foreach (var embedding in store.Embeddings.Where(x => x.Id == 0))
        {
            embedding.Id = store.NextId();
        }

        return Task.FromResult(1);
    }

    public override ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private sealed class RollingBackTransactions : DbTransactionInterceptor
    {
        public override InterceptionResult<DbTransaction> TransactionStarting(
            DbConnection connection,
            TransactionStartingEventData eventData,
            InterceptionResult<DbTransaction> result)
        {
            var store = ((DocsTestContext)eventData.Context!)._store;

            return InterceptionResult<DbTransaction>.SuppressWithResult(new StoreTransaction(connection, eventData.IsolationLevel, store.Snapshot()));
        }

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection,
            TransactionStartingEventData eventData,
            InterceptionResult<DbTransaction> result,
            CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult(TransactionStarting(connection, eventData, result));
        }
    }

    private sealed class StoreTransaction(DbConnection connection, IsolationLevel isolationLevel, Action restore) : DbTransaction
    {
        private Action? _restore = restore;

        public override IsolationLevel IsolationLevel => isolationLevel;

        protected override DbConnection DbConnection => connection;

        public override void Commit()
        {
            _restore = null;
        }

        public override void Rollback()
        {
            _restore?.Invoke();
            _restore = null;
        }

        protected override void Dispose(bool disposing)
        {
            Rollback();
            base.Dispose(disposing);
        }
    }

    private static DbSet<T> ListSet<T>(List<T> data) where T : class
    {
        var queryable = data.AsQueryable();
        var set = new Mock<DbSet<T>>();
        set.As<IAsyncEnumerable<T>>()
            .Setup(x => x.GetAsyncEnumerator(It.IsAny<CancellationToken>()))
            .Returns(() => new TestAsyncEnumerator<T>(data.ToList().GetEnumerator()));
        set.As<IQueryable<T>>()
            .Setup(x => x.Provider)
            .Returns(new TestAsyncQueryProvider<T>(queryable.Provider, x =>
            {
                foreach (var item in x)
                {
                    data.Remove(item);
                }

                return x.Count;
            }));
        set.As<IQueryable<T>>()
            .Setup(x => x.Expression)
            .Returns(queryable.Expression);
        set.As<IQueryable<T>>()
            .Setup(x => x.ElementType)
            .Returns(queryable.ElementType);
        set.As<IQueryable<T>>()
            .Setup(x => x.GetEnumerator())
            .Returns(() => data.ToList().GetEnumerator());
        set.Setup(x => x.Add(It.IsAny<T>()))
            .Callback<T>(data.Add)
            .Returns((Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<T>)null!);
        set.Setup(x => x.AddRange(It.IsAny<IEnumerable<T>>()))
            .Callback<IEnumerable<T>>(data.AddRange);
        set.Setup(x => x.AddRangeAsync(It.IsAny<IEnumerable<T>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<T>, CancellationToken>((x, _) => data.AddRange(x))
            .Returns(Task.CompletedTask);
        set.Setup(x => x.RemoveRange(It.IsAny<IEnumerable<T>>()))
            .Callback<IEnumerable<T>>(x =>
            {
                foreach (var item in x.ToList())
                {
                    data.Remove(item);
                }
            });

        return set.Object;
    }
}
