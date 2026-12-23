using System;
using System.Linq;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ServerServices.Tests.ContextTests;

[TestSubject(typeof(AuditableContext))]
public class AuditableContextTest
{
    private static AuditableContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<NRDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new AuditableContext(options) { UserId = 42 };
    }

    private static Comment CreateComment() => new()
    {
        Text = "Test",
        Date = new DateTime(2026, 1, 1),
        IsAnonymous = false,
        CommenterName = "Tester"
    };

    [Fact]
    public async Task TestSaveChangesAsyncCreatesCreateAudit()
    {
        // Arrange
        await using var context = CreateContext();
        var comment = CreateComment();
        await context.Comments.AddAsync(comment);

        // Act
        await context.SaveChangesAsync();

        // Assert
        var audit = Assert.Single(context.Audits.ToList());
        Assert.Equal("Create", audit.Type);
        Assert.Equal(nameof(Comment), audit.TableName);
        Assert.Equal(42, audit.UserId);
        Assert.NotNull(audit.NewValues);
        Assert.Contains("Test", audit.NewValues);
        Assert.Null(audit.OldValues);
        Assert.NotNull(audit.PrimaryKey);
        Assert.Contains("Id", audit.PrimaryKey);
    }

    [Fact]
    public async Task TestSaveChangesAsyncCreatesUpdateAudit()
    {
        // Arrange
        await using var context = CreateContext();
        var comment = CreateComment();
        await context.Comments.AddAsync(comment);
        await context.SaveChangesAsync();

        // Act
        comment.Text = "Changed";
        await context.SaveChangesAsync();

        // Assert
        var audit = Assert.Single(context.Audits.Where(a => a.Type == "Update").ToList());
        Assert.Equal(nameof(Comment), audit.TableName);
        Assert.Contains(nameof(Comment.Text), audit.AffectedColumns);
        Assert.NotNull(audit.OldValues);
        Assert.Contains("Test", audit.OldValues);
        Assert.NotNull(audit.NewValues);
        Assert.Contains("Changed", audit.NewValues);
    }

    [Fact]
    public async Task TestSaveChangesAsyncCreatesDeleteAudit()
    {
        // Arrange
        await using var context = CreateContext();
        var comment = CreateComment();
        await context.Comments.AddAsync(comment);
        await context.SaveChangesAsync();

        // Act
        context.Comments.Remove(comment);
        await context.SaveChangesAsync();

        // Assert
        var audit = Assert.Single(context.Audits.Where(a => a.Type == "Delete").ToList());
        Assert.Equal(nameof(Comment), audit.TableName);
        Assert.NotNull(audit.OldValues);
        Assert.Contains("Test", audit.OldValues);
        Assert.Null(audit.NewValues);
    }

    [Fact]
    public async Task TestUnchangedEntityProducesNoAudit()
    {
        // Arrange
        await using var context = CreateContext();
        await context.Comments.AddAsync(CreateComment());
        await context.SaveChangesAsync();
        var auditsAfterCreate = context.Audits.Count();

        // Act
        await context.SaveChangesAsync();

        // Assert
        Assert.Equal(auditsAfterCreate, context.Audits.Count());
    }

    [Fact]
    public async Task TestAuditEntityIsNotAudited()
    {
        // Arrange
        await using var context = CreateContext();
        await context.Audits.AddAsync(new Audit
        {
            UserId = 1,
            Type = "Create",
            TableName = "Manual",
            DateTime = new DateTime(2026, 1, 1),
            AffectedColumns = ""
        });

        // Act
        await context.SaveChangesAsync();

        // Assert
        var audit = Assert.Single(context.Audits.ToList());
        Assert.Equal("Manual", audit.TableName);
    }

    [Fact]
    public void TestSaveChangesCreatesAudit()
    {
        // Arrange
        using var context = CreateContext();
        context.Comments.Add(CreateComment());

        // Act
        var result = context.SaveChanges();

        // Assert
        Assert.True(result > 0);
        var audit = Assert.Single(context.Audits.ToList());
        Assert.Equal("Create", audit.Type);
        Assert.Equal(nameof(Comment), audit.TableName);
    }

    [Fact]
    public async Task TestAuditUserIdDefaultsToZero()
    {
        // Arrange
        var options = new DbContextOptionsBuilder<NRDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        await using var context = new AuditableContext(options);
        await context.Comments.AddAsync(CreateComment());

        // Act
        await context.SaveChangesAsync();

        // Assert
        var audit = Assert.Single(context.Audits.ToList());
        Assert.Equal(0, audit.UserId);
    }

    [Fact]
    public async Task TestMultipleEntitiesProduceOneAuditEach()
    {
        // Arrange
        await using var context = CreateContext();
        await context.Comments.AddAsync(CreateComment());
        await context.Comments.AddAsync(CreateComment());

        // Act
        await context.SaveChangesAsync();

        // Assert
        Assert.Equal(2, context.Audits.Count(a => a.Type == "Create"));
    }

    // --- S60 D6: the password hash never reaches the trail's values --------------------------------------------------

    private const string OldHash = "$2a$15$OLDOLDOLDOLDOLDOLDOLDOuJ1lcbDj6uKk3fSJbX1V3ZcOmB0hT0Pa";
    private const string NewHash = "$2a$15$NEWNEWNEWNEWNEWNEWNEWOuJ1lcbDj6uKk3fSJbX1V3ZcOmB0hT0Pa";

    private static User CreateUser() => new()
    {
        Value = 7, Login = "pat", Name = "Pat", Email = "pat@x.test", Type = "local", Enabled = true,
        Password = System.Text.Encoding.UTF8.GetBytes(OldHash), Salt = "s"
    };

    private static void AssertNoHash(Audit audit)
    {
        foreach (var values in new[] { audit.OldValues, audit.NewValues })
        {
            if (values is null) continue;
            Assert.DoesNotContain("\"Password\"", values);
            Assert.DoesNotContain("OLDOLD", values);
            Assert.DoesNotContain("NEWNEW", values);
            // A byte[] serializes as base64: the hash must not be there in that form either.
            Assert.DoesNotContain(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(OldHash))[..20], values);
            Assert.DoesNotContain(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(NewHash))[..20], values);
        }
    }

    /// <summary>[R] A new user's audit row records the account, never its password hash.</summary>
    [Fact]
    public async Task TestTheCreateAuditOfAUserOmitsThePasswordHash()
    {
        await using var context = CreateContext();
        await context.Users.AddAsync(CreateUser());

        await context.SaveChangesAsync();

        var audit = Assert.Single(context.Audits.Where(a => a.TableName == nameof(User)).ToList());
        Assert.Equal("Create", audit.Type);
        Assert.Contains("pat@x.test", audit.NewValues);
        AssertNoHash(audit);
    }

    /// <summary>
    /// [R] A password change is recorded as a change of the Password column, with neither the old nor the new hash: the old
    /// one used to outlive the change in <c>old_values</c>, so a destroyed password could be revived from the trail.
    /// </summary>
    [Fact]
    public void TestAPasswordChangeIsAuditedWithoutEitherHash()
    {
        using var context = CreateContext();
        var user = CreateUser();
        context.Users.Add(user);
        context.SaveChanges();

        user.Password = System.Text.Encoding.UTF8.GetBytes(NewHash);
        user.LastPasswordChangeDate = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);
        context.SaveChanges();

        var audit = Assert.Single(context.Audits.Where(a => a.TableName == nameof(User) && a.Type == "Update").ToList());
        Assert.Contains(nameof(User.Password), audit.AffectedColumns);
        Assert.Contains(nameof(User.LastPasswordChangeDate), audit.AffectedColumns);
        AssertNoHash(audit);
    }

    /// <summary>A change of the password alone still leaves an Update row naming the column.</summary>
    [Fact]
    public async Task TestAChangeOfThePasswordAloneIsStillAnUpdate()
    {
        await using var context = CreateContext();
        var user = CreateUser();
        await context.Users.AddAsync(user);
        await context.SaveChangesAsync();

        user.Password = System.Text.Encoding.UTF8.GetBytes(NewHash);
        await context.SaveChangesAsync();

        var audit = Assert.Single(context.Audits.Where(a => a.TableName == nameof(User) && a.Type == "Update").ToList());
        Assert.Contains(nameof(User.Password), audit.AffectedColumns);
        AssertNoHash(audit);
    }

    /// <summary>
    /// [R] S77 G7 (issuance part): an API token's create audit records the token, never its secret hash. The hash of a
    /// 256-bit secret is not reversible, so this is hygiene: the trail is read by more people than the token table.
    /// </summary>
    [Fact]
    public async Task TestTheTokenHashNeverReachesTheTrail()
    {
        const string hash = "feedfacefeedfacefeedfacefeedfacefeedfacefeedfacefeedfacefeedface";
        await using var context = CreateContext();
        await context.ApiTokens.AddAsync(new ApiToken
        {
            Name = "pipeline", KeyId = "0011223344556677", SecretHash = hash, Scopes = "vulnerabilities:read",
            UserId = 7, CreatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
        });

        await context.SaveChangesAsync();

        var audit = Assert.Single(context.Audits.Where(a => a.TableName == nameof(ApiToken)).ToList());
        Assert.Equal("Create", audit.Type);
        Assert.Contains("0011223344556677", audit.NewValues);
        Assert.DoesNotContain(hash, audit.NewValues);
        Assert.DoesNotContain(nameof(ApiToken.SecretHash), audit.NewValues);
    }

    private static ApiToken NewToken() => new()
    {
        Name = "pipeline", KeyId = "8899aabbccddeeff", SecretHash = "h", Scopes = "vulnerabilities:read", UserId = 7,
        CreatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
    };

    /// <summary>
    /// [R] S77 G7 (per-request part, T586): recording a token's last use and address writes no audit row. It happens on
    /// authenticated requests, so auditing it wrote one row per minute of use per token, burying the rows that matter.
    /// </summary>
    [Fact]
    public async Task TestATokensLastUseIsNotAudited()
    {
        await using var context = CreateContext();
        var token = NewToken();
        await context.ApiTokens.AddAsync(token);
        await context.SaveChangesAsync();

        token.LastUsedAt = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);
        token.LastUsedIp = "192.0.2.10";
        await context.SaveChangesAsync();

        Assert.Empty(context.Audits.Where(a => a.TableName == nameof(ApiToken) && a.Type == "Update").ToList());
    }

    /// <summary>Only the last-use columns are neutral: a change that also touches another column is audited whole.</summary>
    [Fact]
    public async Task TestAnyOtherChangeToATokenIsStillAudited()
    {
        await using var context = CreateContext();
        var token = NewToken();
        await context.ApiTokens.AddAsync(token);
        await context.SaveChangesAsync();

        token.LastUsedAt = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);
        token.RevokedAt = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);
        await context.SaveChangesAsync();

        var audit = Assert.Single(context.Audits.Where(a => a.TableName == nameof(ApiToken) && a.Type == "Update").ToList());
        Assert.Contains(nameof(ApiToken.RevokedAt), audit.AffectedColumns);
        Assert.Contains(nameof(ApiToken.LastUsedAt), audit.AffectedColumns);
    }

    private static HostApplicationLink NewLink() => new()
    {
        HostId = 41, EntityId = 42, Source = AssetContextSources.SystemicApi,
        CreatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), LastSeenAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
    };

    /// <summary>
    /// T688 (S82 D5): a register confirming a host's application link moves only its last-seen stamp, on every daily sync;
    /// that writes no audit row (the governance trail already treats the stamp as churn), so a repeated upsert stays
    /// idempotent.
    /// </summary>
    [Fact]
    public async Task TestALinksLastSeenStampAloneIsNotAudited()
    {
        await using var context = CreateContext();
        var link = NewLink();
        await context.HostApplicationLinks.AddAsync(link);
        await context.SaveChangesAsync();

        link.LastSeenAt = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);
        await context.SaveChangesAsync();

        Assert.Empty(context.Audits.Where(a => a.TableName == nameof(HostApplicationLink) && a.Type == "Update").ToList());
    }

    /// <summary>Who wrote a link is audited whole, the stamp included, when it changes with it.</summary>
    [Fact]
    public async Task TestALinksChangeOfWriterIsStillAudited()
    {
        await using var context = CreateContext();
        var link = NewLink();
        link.Source = AssetContextSources.Cmdb;
        await context.HostApplicationLinks.AddAsync(link);
        await context.SaveChangesAsync();

        link.Source = AssetContextSources.SystemicApi;
        link.LastSeenAt = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);
        await context.SaveChangesAsync();

        var audit = Assert.Single(context.Audits.Where(a => a.TableName == nameof(HostApplicationLink) && a.Type == "Update").ToList());
        Assert.Contains(nameof(HostApplicationLink.Source), audit.AffectedColumns);
        Assert.Contains(nameof(HostApplicationLink.LastSeenAt), audit.AffectedColumns);
    }

    /// <summary>The exclusion is that one column: the user's other columns are audited, values and all, as before.</summary>
    [Fact]
    public async Task TestOtherColumnsOfTheUserAreStillAudited()
    {
        await using var context = CreateContext();
        var user = CreateUser();
        await context.Users.AddAsync(user);
        await context.SaveChangesAsync();

        user.Name = "Patricia";
        await context.SaveChangesAsync();

        var audit = Assert.Single(context.Audits.Where(a => a.TableName == nameof(User) && a.Type == "Update").ToList());
        Assert.Contains("Pat", audit.OldValues);
        Assert.Contains("Patricia", audit.NewValues);
        Assert.DoesNotContain(nameof(User.Password), audit.AffectedColumns ?? "");
    }
}
