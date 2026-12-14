using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Entities;
using Model.Exceptions;
using Model.File;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track8;

/// <summary>
/// T504 — a business process's documents on the generic files path: who may download one (anyone whose scope holds
/// the process), that no generic route may create, rename or re-parent one, and that the files service stamps the
/// process as the document's scope. Asserted from the refusing side, with the allowed cases next to them.
/// </summary>
[TestSubject(typeof(FileAccessAuthorizer))]
public class EntityDocumentFileAccessInMemoryTest : InMemoryServiceTestBase
{
    private const int Process = 3;
    private const int OtherProcess = 4;

    private static readonly User Uploader = NewUser(1, "alice");
    private static readonly User Reader = NewUser(2, "bob");
    private static readonly User Root = NewUser(9, "root", admin: true);

    private IFileAccessAuthorizer Authorizer => GetService<IFileAccessAuthorizer>();

    private FilesService Files() => new(Serilog.Log.Logger, GetService<IDalService>());

    public EntityDocumentFileAccessInMemoryTest()
    {
        Seed(ctx =>
        {
            ctx.FileTypes.Add(new FileType { Value = 19, Name = "application/pdf" });
            ctx.Users.Add(NewUser(1, "alice"));
            ctx.Users.Add(NewUser(2, "bob"));
            ctx.Users.Add(NewUser(9, "root", admin: true));
            ctx.Entities.Add(NewEntity(Process));
            ctx.Entities.Add(NewEntity(OtherProcess));
        });
    }

    private static User NewUser(int id, string name, bool admin = false) => new()
    {
        Value = id, Name = name, Login = name, Enabled = true, Admin = admin, Type = "local", Salt = "s",
        Password = Encoding.UTF8.GetBytes("p"), Email = $"{name}@example.invalid"
    };

    private static Entity NewEntity(int id) => new()
    {
        Id = id, DefinitionName = EntityDocumentPolicy.BusinessProcessDefinition, DefinitionVersion = "1",
        Status = "active", Created = new DateTime(2026, 1, 1), Updated = new DateTime(2026, 1, 1)
    };

    private static NrFile Document(int entityId, int uploader = 1) => new()
    {
        Id = 50, Name = "flow.pdf", UniqueName = "u-50", Type = "19", Content = [1], User = uploader,
        ViewType = (int)FileCollectionType.EntityDocumentFile, DocumentedEntityId = entityId, EntityId = entityId
    };

    // --- read ---------------------------------------------------------------------------------------

    /// <summary>Anybody who can see the process reads its documentation; no module permission is asked.</summary>
    [Fact]
    public async Task TestAUserWhoseScopeHoldsTheProcessMayDownloadItsDocument()
    {
        ScopeTo(Process);

        await Authorizer.EnsureCanReadAsync(Document(Process), Reader);
    }

    /// <summary>
    /// Without the branch for this parent the file had no recognised parent, so only its uploader could read it:
    /// the documentation would have been invisible to the people it is for.
    /// </summary>
    [Fact]
    public async Task TestADocumentIsNotReadableOnlyByItsUploader()
    {
        await Authorizer.EnsureCanReadAsync(Document(Process), Reader);
    }

    [Fact]
    public async Task TestAUserWhoseScopeDoesNotHoldTheProcessIsRefused()
    {
        ScopeTo(OtherProcess);

        await Assert.ThrowsAsync<UserNotAuthorizedException>(() =>
            Authorizer.EnsureCanReadAsync(Document(Process), Reader));
    }

    [Fact]
    public async Task TestADocumentOfAMissingProcessIsRefused()
    {
        await Assert.ThrowsAsync<UserNotAuthorizedException>(() =>
            Authorizer.EnsureCanReadAsync(Document(404), Reader));
    }

    [Fact]
    public async Task TestTheUploaderAndAnAdministratorStillRead()
    {
        ScopeTo(OtherProcess);

        await Authorizer.EnsureCanReadAsync(Document(Process, uploader: 1), Uploader);
        await Authorizer.EnsureCanReadAsync(Document(Process), Root);
    }

    // --- the generic write path ----------------------------------------------------------------------

    /// <summary>The generic attach would skip the type, the scope, entities_manage and the limits.</summary>
    [Fact]
    public async Task TestTheGenericAttachRefusesADocumentEvenForAnAdministrator()
    {
        var upload = new NrFile { Name = "flow.pdf", Type = "19", Content = [1], UniqueName = "", DocumentedEntityId = Process };

        await Assert.ThrowsAsync<InvalidParameterException>(() => Authorizer.EnsureCanAttachAsync(upload, Root));
    }

    [Fact]
    public void TestCreateStampsTheProcessAsTheDocumentsScope()
    {
        var listing = Files().Create(new NrFile
        {
            Name = "flow.pdf", Type = "19", Content = [1, 2], UniqueName = "",
            ViewType = (int)FileCollectionType.EntityDocumentFile, DocumentedEntityId = Process, EntityId = OtherProcess
        }, Uploader);

        using var db = OpenContext();
        var stored = db.NrFiles.IgnoreQueryFilters().AsNoTracking().Single(f => f.UniqueName == listing.UniqueName);
        Assert.Equal(Process, stored.DocumentedEntityId);
        Assert.Equal(Process, stored.EntityId);
    }

    /// <summary>A document names exactly one parent, like every attachment.</summary>
    [Fact]
    public void TestCreateRefusesADocumentThatAlsoNamesAnotherParent()
    {
        Assert.Throws<InvalidParameterException>(() => Files().Create(new NrFile
        {
            Name = "flow.pdf", Type = "19", Content = [1], UniqueName = "", DocumentedEntityId = Process, RiskId = 5
        }, Uploader));
    }

    /// <summary>A rename follows the uploader rule, not the process's write rule, so it is refused for documents.</summary>
    [Fact]
    public void TestTheGenericSaveRefusesADocument()
    {
        SeedUnscoped(ctx => ctx.NrFiles.Add(new NrFile
        {
            Name = "flow.pdf", UniqueName = "u-60", Type = "19", Content = [1], User = 1,
            Timestamp = DateTime.UtcNow, DocumentedEntityId = Process, EntityId = Process
        }));
        int id;
        using (var db = OpenContext()) id = db.NrFiles.IgnoreQueryFilters().Single(f => f.UniqueName == "u-60").Id;

        Assert.Throws<InvalidOperationException>(() =>
            Files().Save(new NrFile { Id = id, UniqueName = "u-60", Name = "renamed.pdf", Content = [] }, Uploader));
    }
}
