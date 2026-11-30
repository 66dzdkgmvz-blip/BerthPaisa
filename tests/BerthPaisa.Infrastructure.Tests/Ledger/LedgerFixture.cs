// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Workspaces;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Infrastructure.Persistence.Repositories;
using BerthPaisa.Infrastructure.Workspaces;

namespace BerthPaisa.Infrastructure.Tests.Ledger;

/// <summary>An unlocked workspace with a ledger service, for integration tests.</summary>
public sealed class LedgerFixture : IAsyncDisposable
{
    public const string Password = "correct horse battery staple";
    public static readonly DateOnly Today = new(2026, 6, 15);

    private LedgerFixture(TempDataRoot root, WorkspaceSession session)
    {
        Root = root;
        Session = session;
        Store = new SqliteLedgerStore(session);
        Ledger = new LedgerService(Store, () => Today);
    }

    public TempDataRoot Root { get; }
    public WorkspaceSession Session { get; }
    public SqliteLedgerStore Store { get; }
    public LedgerService Ledger { get; }

    public static async Task<LedgerFixture> CreateAsync()
    {
        var root = new TempDataRoot();
        var created = root.Store().Create("Test", Password);
        var session = await root.Store().UnlockAsync(created.Workspace.Id, UnlockMethod.Password, Password);
        return new LedgerFixture(root, session);
    }

    public async Task<(Profile Me, Account Checking, Account Card)> BasicAsync()
    {
        var me = await Ledger.EnsurePrimaryProfileAsync();
        var checking = await Ledger.CreateAccountAsync(me.Id, "Everyday Checking", AccountType.Checking, 2000m, new DateOnly(2026, 1, 1));
        var card = await Ledger.CreateAccountAsync(me.Id, "Rewards Card", AccountType.CreditCard, 0m, new DateOnly(2026, 1, 1), creditLimit: 5000m);
        return (me, checking, card);
    }

    public async Task<Guid> CategoryIdAsync(Guid profileId, string name) =>
        (await Store.CategoriesAsync(ProfileScope.Single(profileId))).First(c => c.Name == name).Id;

    public ValueTask DisposeAsync()
    {
        Session.Dispose();
        Root.Dispose();
        return ValueTask.CompletedTask;
    }
}
