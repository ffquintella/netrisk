using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Model.Exceptions;
using Model.Findings;
using NSubstitute;
using ServerServices.Findings;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.Track3;

/// <summary>
/// T590 review (S77 D7): a rotation under concurrency, over the real token service and an in-memory store. The provider
/// enforces no unique index, so an interceptor stands in for the rotation MariaDB's <c>uq_api_tokens_replaces_token_id</c>
/// stops (the real index: <c>DAL.IntegrationTests/ApiTokenRotationRaceTests</c>); it does check concurrency tokens. A
/// policy that blocks until released holds a rotation between its checks and its save. [R]: seen failing before the fix.
/// </summary>
[TestSubject(typeof(ApiTokensService))]
public class ApiTokenRotationRaceTest
{
    private const int Owner = 1;
    private const string SuccessorIndex = "uq_api_tokens_replaces_token_id";

    private readonly InMemoryDatabaseRoot _root = new();
    private readonly string _name = Guid.NewGuid().ToString();
    private readonly SaveRacer _racer = new();
    private readonly PolicyGate _gate = new();
    private readonly ApiTokensService _tokens;

    public ApiTokenRotationRaceTest()
    {
        using (var db = Plain())
        {
            var hosts = new Permission { Id = 1, Key = "hosts", Name = "Hosts", Description = "Hosts", Order = 1 };
            var owner = new User
            {
                Value = Owner, Enabled = true, Lockout = 0, Login = "owner", Name = "owner", Email = "owner@example.invalid",
                Type = "local", Salt = "s", Password = Encoding.UTF8.GetBytes("p")
            };
            owner.Permissions.Add(hosts);
            db.Users.Add(owner);
            db.SaveChanges();
        }

        _tokens = Service();
    }

    private DbContextOptions<NRDbContext> Options(IInterceptor? interceptor = null)
    {
        var builder = new DbContextOptionsBuilder<NRDbContext>().UseInMemoryDatabase(_name, _root);
        if (interceptor is not null) builder.AddInterceptors(interceptor);
        return builder.Options;
    }

    /// <summary>A context with no racer: the concurrent writer's connection, and the test's eyes.</summary>
    private AuditableContext Plain() => new(Options());

    private ApiTokensService Service() => new(Substitute.For<Serilog.ILogger>(), new RacingDal(Options(_racer)),
        policySettings: _gate, messages: Substitute.For<IMessagesService>());

    private ApiToken Row(int id)
    {
        using var db = Plain();
        return db.ApiTokens.AsNoTracking().Single(t => t.Id == id);
    }

    private int TokenCount()
    {
        using var db = Plain();
        return db.ApiTokens.Count();
    }

    private static bool SavesASuccessor(DbContext context) =>
        context.ChangeTracker.Entries<ApiToken>().Any(e => e.State == EntityState.Added && e.Entity.ReplacesTokenId != null);

    private static void AssertNotRotatable(ApiTokenIssuanceRefusedException ex)
    {
        Assert.Equal(409, ex.StatusCode);
        Assert.Equal(ApiTokenIssuanceRefusedException.TokenNotRotatableError, ex.Error);
    }

    /// <summary>
    /// [R] Two rotations of one token both pass the "already rotated" read; the second one's insert then collides on the
    /// successor index, as MariaDB's 1062 does. That is the existing 409 <c>token_not_rotatable</c>, not a 500, and the
    /// loser leaves the old token as it was.
    /// </summary>
    [Fact]
    public async Task TestARotationThatLosesTheRaceForTheSuccessorIsRefusedAsAlreadyRotated()
    {
        var old = await _tokens.IssueOwnAsync(Owner, "inventory", ApiTokenScopes.HostsRead);
        var expiry = Row(old.Id).ExpiresAt;
        _racer.When = SavesASuccessor;
        _racer.Error = $"Duplicate entry '{old.Id}' for key '{SuccessorIndex}'";

        var ex = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() => _tokens.RotateAsync(old.Id, Owner, Owner));

        AssertNotRotatable(ex);
        Assert.Equal(1, TokenCount());
        Assert.Equal(expiry, Row(old.Id).ExpiresAt);
    }

    /// <summary>A duplicate on any other index is not the rotation race: it stays the store's error.</summary>
    [Fact]
    public async Task TestADuplicateOnAnotherIndexIsNotTakenForTheRace()
    {
        var old = await _tokens.IssueOwnAsync(Owner, "inventory", ApiTokenScopes.HostsRead);
        _racer.When = SavesASuccessor;
        _racer.Error = "Duplicate entry 'x' for key 'uq_api_tokens_key_id'";

        await Assert.ThrowsAsync<DbUpdateException>(() => _tokens.RotateAsync(old.Id, Owner, Owner));
    }

    /// <summary>
    /// [R] A revocation committing after the rotation read the token and before it saved wins: 409, and the reason stays
    /// <c>Manual</c> (a zero overlap used to overwrite it with <c>Rotated</c>). The third case is a token ending before the
    /// overlap would, whose expiry the rotation leaves alone: ending it is still conditional.
    /// </summary>
    [Theory]
    [InlineData(24, false)]
    [InlineData(0, false)]
    [InlineData(24, true)]
    public async Task TestARevocationThatCommitsDuringARotationIsNotOverwritten(int overlapHours, bool endsSoon)
    {
        _gate.OverlapHours = overlapHours;
        var old = await _tokens.IssueOwnAsync(Owner, "inventory", ApiTokenScopes.HostsRead,
            endsSoon ? DateTime.UtcNow.AddHours(2) : null);

        var held = _gate.Hold(parties: 1);
        var rotation = _tokens.RotateAsync(old.Id, Owner, Owner);
        await held;
        await Service().RevokeAsync(old.Id, Owner);
        _gate.Release();

        AssertNotRotatable(await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() => rotation));
        var row = Row(old.Id);
        Assert.Equal(ApiTokenRevocationReason.Manual, row.RevocationReason);
        Assert.Equal(Owner, row.RevokedById);
        // No successor count here: this store writes the insert before the failed update, with no transaction to undo it.
        // On MariaDB the one save is atomic; ApiTokenRotationRaceTests asserts that no successor exists.
    }

    /// <summary>
    /// [R] Two revocations of one token: the one that saves second meets the first's row and answers it, instead of
    /// overwriting who revoked it and why.
    /// </summary>
    [Fact]
    public async Task TestARevocationThatLosesTheRaceAnswersTheWinnersRow()
    {
        var token = await _tokens.IssueOwnAsync(Owner, "inventory", ApiTokenScopes.HostsRead);
        _racer.When = context => context.ChangeTracker.Entries<ApiToken>()
            .Any(e => e.State == EntityState.Modified && e.Entity.RevokedAt != null);
        _racer.Winner = () =>
        {
            using var db = Plain();
            var row = db.ApiTokens.Single(t => t.Id == token.Id);
            row.RevokedAt = DateTime.UtcNow;
            row.RevocationReason = ApiTokenRevocationReason.Policy;
            db.SaveChanges();
        };

        var answered = await _tokens.RevokeAsync(token.Id, Owner);

        Assert.Equal(ApiTokenRevocationReason.Policy, answered.RevocationReason);
        var row = Row(token.Id);
        Assert.Equal(ApiTokenRevocationReason.Policy, row.RevocationReason);
        Assert.Null(row.RevokedById);
    }

    private sealed class RacingDal(DbContextOptions<NRDbContext> options) : IDalService
    {
        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) =>
            new(options) { EntityScope = EntityScope.Unrestricted };

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    /// <summary>
    /// On the first save matching <see cref="When"/>: lets <see cref="Winner"/> write first, then fails the save as
    /// MariaDB's 1062 does when <see cref="Error"/> is set, or lets it go on to meet the winner's row.
    /// </summary>
    private sealed class SaveRacer : SaveChangesInterceptor
    {
        public Func<DbContext, bool>? When { get; set; }

        public Action? Winner { get; set; }

        public string? Error { get; set; }

        private int _fired;

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Race(eventData.Context);
            return base.SavingChanges(eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Race(eventData.Context);
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }

        private void Race(DbContext? context)
        {
            if (context is null || When is null || !When(context) || Interlocked.Exchange(ref _fired, 1) == 1) return;

            Winner?.Invoke();
            if (Error is not null)
                throw new DbUpdateException("An error occurred while saving the entity changes.",
                    new InvalidOperationException(Error));
        }
    }

    /// <summary>The token policy, held at <see cref="GetAsync"/> once armed: a rotation reads it after its checks.</summary>
    private sealed class PolicyGate : IApiTokenPolicySettings
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _expected = int.MaxValue;
        private int _arrived;
        private volatile bool _armed;

        public int OverlapHours { get; set; } = 24;

        /// <summary>Holds every later read until <see cref="Release"/>; completes once <paramref name="parties"/> wait.</summary>
        public Task Hold(int parties)
        {
            _expected = parties;
            _armed = true;
            return _reached.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }

        public void Release() => _released.TrySetResult();

        public async Task<ApiTokenPolicy> GetAsync(CancellationToken cancellationToken = default)
        {
            if (_armed)
            {
                if (Interlocked.Increment(ref _arrived) >= _expected) _reached.TrySetResult();
                await _released.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }

            return new ApiTokenPolicy { RotationOverlapHours = OverlapHours };
        }
    }
}
