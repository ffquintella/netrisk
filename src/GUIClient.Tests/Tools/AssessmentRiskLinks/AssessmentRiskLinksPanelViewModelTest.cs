using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.AssessmentRiskLinks;
using JetBrains.Annotations;
using Model.Assessments;
using Model.Exceptions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace GUIClient.Tests.Tools.AssessmentRiskLinks;

/// <summary>
/// M86 (T546, S72): the run viewer's risk-link panels — the run's and each answer's. Linking adds the row, unlinking
/// removes it, the hidden links are a count (D6), the buttons follow the permissions (D9), "Create risk" on an answer
/// sends the question's text as the subject (D4, D11), and a refused call shows its sentence and leaves the list as it
/// was. The service is a substitute: the HTTP half is <c>AssessmentsRestServiceRiskLinkWritesTest</c>.
/// </summary>
[TestSubject(typeof(AssessmentRiskLinksPanelViewModel))]
public class AssessmentRiskLinksPanelViewModelTest
{
    private const int RunId = 10;
    private const int AnswerId = 100;
    private const string Question = "Houveram achados críticos?";

    private static readonly AssessmentRiskLinkStrings Strings = new()
    {
        RunRisks = "Risks of this run", Risks = "Risks", None = "No linked risks.",
        HiddenOne = "1 more risk you cannot see.", HiddenManyFormat = "{0} more risks you cannot see.",
        LoadFailed = "LOAD FAILED", NotLinkable = "NOT LINKABLE", OutsideScope = "OUTSIDE SCOPE", NotFound = "NOT FOUND",
        Forbidden = "FORBIDDEN", InvalidCreate = "INVALID CREATE", Failed = "FAILED",
        CreatedNotLinkedFormat = "CREATED #{0} NOT LINKED"
    };

    private readonly IAssessmentsService _service = Substitute.For<IAssessmentsService>();

    private AssessmentRiskLinkContext Context(bool canLink = true, bool canCreate = true,
        Func<Task<int?>>? createForRun = null, Func<AssessmentRiskLinkRow, Task<bool>>? confirm = null,
        IReadOnlyList<AssessmentRiskCandidate>? catalogue = null, Action? riskCreated = null) => new()
    {
        RiskCreated = riskCreated,
        Service = _service,
        RunId = RunId,
        Strings = Strings,
        CanLink = canLink,
        CanCreateFromAnswer = canCreate,
        CanCreateForRun = canLink && canCreate,
        CreateForRun = createForRun,
        ConfirmUnlink = confirm ?? (_ => Task.FromResult(true)),
        RiskCatalogue = _ => Task.FromResult(catalogue ?? (IReadOnlyList<AssessmentRiskCandidate>)[]),
        Lookups = () => Task.FromResult(new AssessmentRiskLookups(
            [new AssessmentRiskChoice(3, "Technology")], [new AssessmentRiskChoice(4, "Pentest")]))
    };

    private AssessmentRiskLinksPanelViewModel RunPanel(AssessmentRiskLinkContext? context = null) =>
        new(context ?? Context(), AssessmentRiskLinkTarget.Run);

    private AssessmentRiskLinksPanelViewModel AnswerPanel(AssessmentRiskLinkContext? context = null, int? answerId = AnswerId) =>
        new(context ?? Context(), AssessmentRiskLinkTarget.Answer, answerId, 301, Question);

    private static AssessmentLinkedRisk Linked(int id, string subject = "VPN") => new() { RiskId = id, Subject = subject, Status = "New" };

    private static AssessmentRiskLinkList List(int hidden, params AssessmentLinkedRisk[] risks) =>
        new() { Risks = [.. risks], HiddenCount = hidden };

    // --- the list -----------------------------------------------------------------------------------------------

    [Fact]
    public void TestTheLinksLoadWithTheHiddenCountAsTextNeverAsRows()
    {
        var panel = RunPanel();

        panel.Load(List(2, Linked(500)));

        Assert.Equal("#500 · VPN", Assert.Single(panel.Risks).Label);
        Assert.Equal(2, panel.HiddenCount);
        Assert.True(panel.HasHidden);
        Assert.Equal("2 more risks you cannot see.", panel.HiddenText);
        Assert.False(panel.IsEmpty);
    }

    [Theory]
    [InlineData(0, "", false)]
    [InlineData(1, "1 more risk you cannot see.", true)]
    [InlineData(5, "5 more risks you cannot see.", true)]
    public void TestTheHiddenCountReadsAsACount(int hidden, string text, bool hasHidden)
    {
        var panel = AnswerPanel();

        panel.Load(List(hidden));

        Assert.Equal(text, panel.HiddenText);
        Assert.Equal(hasHidden, panel.HasHidden);
        Assert.Empty(panel.Risks);
        Assert.Equal(hidden == 0, panel.IsEmpty);
    }

    [Fact]
    public void TestAFailedReadIsSaidRatherThanShownAsNoLinks()
    {
        var panel = RunPanel();

        panel.Load(null);

        Assert.Equal(Strings.LoadFailed, panel.ErrorText);
        Assert.True(panel.HasError);
        Assert.True(panel.IsShown);
    }

    // --- link and unlink ------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestLinkingARiskToTheRunAddsItsRow()
    {
        _service.LinkRunRiskAsync(RunId, 500).Returns(Linked(500));
        var panel = RunPanel();
        panel.Load(List(0));

        Assert.True(await panel.LinkAsync(500));

        Assert.Equal(500, Assert.Single(panel.Risks).RiskId);
        Assert.False(panel.IsEmpty);
        Assert.False(panel.HasError);
        await _service.Received(1).LinkRunRiskAsync(RunId, 500);
        await _service.DidNotReceiveWithAnyArgs().LinkAnswerRiskAsync(default, default, default);
    }

    [Fact]
    public async Task TestLinkingARiskToAnAnswerWritesTheAnswerNotTheRun()
    {
        _service.LinkAnswerRiskAsync(RunId, AnswerId, 501).Returns(Linked(501, "Exposed RDP"));
        var panel = AnswerPanel();
        panel.Load(List(0));

        Assert.True(await panel.LinkAsync(501));

        Assert.Equal("#501 · Exposed RDP", Assert.Single(panel.Risks).Label);
        await _service.DidNotReceiveWithAnyArgs().LinkRunRiskAsync(default, default);
    }

    /// <summary>The server's link is idempotent (D10): linking a listed risk again refreshes its row, never doubles it.</summary>
    [Fact]
    public async Task TestLinkingAListedRiskAgainKeepsOneRow()
    {
        _service.LinkRunRiskAsync(RunId, 500).Returns(Linked(500, "VPN (renamed)"));
        var panel = RunPanel();
        panel.Load(List(0, Linked(500)));

        await panel.LinkAsync(500);

        Assert.Equal("#500 · VPN (renamed)", Assert.Single(panel.Risks).Label);
    }

    [Fact]
    public async Task TestTheChosenSuggestionIsLinkedAndTheSearchCloses()
    {
        _service.LinkRunRiskAsync(RunId, 500).Returns(Linked(500));
        var panel = RunPanel();
        panel.Load(List(0));
        panel.BtLinkClicked.Execute().Subscribe();
        Assert.True(panel.IsLinking);

        panel.SelectedCandidate = new AssessmentRiskCandidate(500, "VPN");
        Assert.True(panel.IsConfirmLinkEnabled);
        Assert.True(await panel.LinkSelectedAsync());

        Assert.False(panel.IsLinking);
        Assert.Null(panel.SelectedCandidate);
        Assert.Single(panel.Risks);
    }

    [Fact]
    public async Task TestUnlinkingRemovesTheRowAfterTheConfirmation()
    {
        var panel = AnswerPanel();
        panel.Load(List(1, Linked(500), Linked(501)));

        Assert.True(await panel.UnlinkAsync(panel.Risks[0]));

        Assert.Equal(501, Assert.Single(panel.Risks).RiskId);
        Assert.Equal(1, panel.HiddenCount);
        await _service.Received(1).UnlinkAnswerRiskAsync(RunId, AnswerId, 500);
    }

    [Fact]
    public async Task TestADeclinedConfirmationSendsNothing()
    {
        var panel = RunPanel(Context(confirm: _ => Task.FromResult(false)));
        panel.Load(List(0, Linked(500)));

        Assert.False(await panel.UnlinkAsync(panel.Risks[0]));

        Assert.Single(panel.Risks);
        await _service.DidNotReceiveWithAnyArgs().UnlinkRunRiskAsync(default, default);
    }

    // --- refusals -----------------------------------------------------------------------------------------------

    public static TheoryData<Exception, string> Refusals => new()
    {
        { new InvalidParameterException("riskId", AssessmentRiskLinkRules.RiskNotLinkableMessage), Strings.NotLinkable },
        { new RuleBrokenException(AssessmentRiskLinkRules.RiskOutsideScopeMessage, AssessmentRiskLinkRules.RiskOutsideScopeRule), Strings.OutsideScope },
        { new DataNotFoundException("assessment_risk_link", "/x"), Strings.NotFound },
        { new InvalidHttpRequestException("refused", "/x", "POST") { StatusCode = HttpStatusCode.Forbidden }, Strings.Forbidden },
        { new InvalidParameterException("categoryId", "No such category."), Strings.InvalidCreate },
        { new RestComunicationException("down"), Strings.Failed },
        { new RuleBrokenException("other", "some_other_rule"), Strings.Failed }
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task TestARefusedLinkShowsItsSentenceAndLeavesTheListUnchanged(Exception refusal, string sentence)
    {
        _service.LinkRunRiskAsync(RunId, 999).ThrowsAsync(refusal);
        var panel = RunPanel();
        panel.Load(List(1, Linked(500)));

        Assert.False(await panel.LinkAsync(999));

        Assert.Equal(sentence, panel.ErrorText);
        Assert.Equal(500, Assert.Single(panel.Risks).RiskId);
        Assert.Equal(1, panel.HiddenCount);
        Assert.False(panel.IsBusy);
    }

    [Fact]
    public async Task TestARefusedUnlinkKeepsTheRow()
    {
        _service.UnlinkRunRiskAsync(RunId, 500).ThrowsAsync(
            new RuleBrokenException(AssessmentRiskLinkRules.RiskOutsideScopeMessage, AssessmentRiskLinkRules.RiskOutsideScopeRule));
        var panel = RunPanel();
        panel.Load(List(0, Linked(500)));

        Assert.False(await panel.UnlinkAsync(panel.Risks[0]));

        Assert.Single(panel.Risks);
        Assert.Equal(Strings.OutsideScope, panel.ErrorText);
    }

    [Fact]
    public async Task TestASuccessClearsAnEarlierRefusal()
    {
        _service.LinkRunRiskAsync(RunId, 999).ThrowsAsync(new RestComunicationException("down"));
        _service.LinkRunRiskAsync(RunId, 500).Returns(Linked(500));
        var panel = RunPanel();
        panel.Load(List(0));

        await panel.LinkAsync(999);
        Assert.True(panel.HasError);
        await panel.LinkAsync(500);

        Assert.False(panel.HasError);
    }

    // --- permissions and target --------------------------------------------------------------------------------

    [Fact]
    public async Task TestWithoutTheLinkPermissionNoLinkOrUnlinkIsOfferedOrSent()
    {
        var panel = RunPanel(Context(canLink: false, canCreate: false, createForRun: () => Task.FromResult<int?>(7)));
        panel.Load(List(0, Linked(500)));

        Assert.False(panel.CanLink);
        Assert.False(panel.CanUnlink);
        Assert.False(panel.CanCreate);
        Assert.False(panel.HasActions);
        Assert.False(await panel.LinkAsync(501));
        Assert.False(await panel.UnlinkAsync(panel.Risks[0]));
        Assert.Single(panel.Risks);
        Assert.Empty(_service.ReceivedCalls());
    }

    [Fact]
    public void TestAReaderWithoutPermissionsSeesNothingUnderAnAnswerWithoutLinks()
    {
        var panel = AnswerPanel(Context(canLink: false, canCreate: false));
        panel.Load(List(0));

        Assert.False(panel.IsShown);

        panel.Load(List(1));
        Assert.True(panel.IsShown);
    }

    [Fact]
    public void TestCreateOnAnAnswerFollowsTheSubmitPermissionOnly()
    {
        var submitter = AnswerPanel(Context(canLink: false, canCreate: true));
        Assert.True(submitter.CanCreate);
        Assert.False(submitter.CanLink);

        var linker = AnswerPanel(Context(canLink: true, canCreate: false));
        Assert.False(linker.CanCreate);
        Assert.True(linker.CanLink);
    }

    [Fact]
    public async Task TestAnAnswerWithoutASavedRowCannotBeWrittenUntilOneExists()
    {
        _service.LinkAnswerRiskAsync(RunId, 123, 500).Returns(Linked(500));
        var panel = AnswerPanel(answerId: null);
        panel.Load(List(0));

        Assert.True(panel.NeedsAnswer);
        Assert.False(panel.CanLink);
        Assert.False(panel.CanCreate);
        Assert.True(panel.IsShown);
        Assert.False(await panel.LinkAsync(500));

        panel.SetAnswerId(123);

        Assert.False(panel.NeedsAnswer);
        Assert.True(panel.CanLink);
        Assert.True(await panel.LinkAsync(500));
        await _service.Received(1).LinkAnswerRiskAsync(RunId, 123, 500);
    }

    [Fact]
    public void TestTheTitleNamesTheRunOrTheAnswer()
    {
        Assert.Equal(Strings.RunRisks, RunPanel().StrTitle);
        Assert.Equal(Strings.Risks, AnswerPanel().StrTitle);
    }

    // --- create -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestCreatingFromAnAnswerSendsTheQuestionAsTheSubjectAndListsTheRisk()
    {
        AssessmentRiskFromAnswerRequest? sent = null;
        _service.CreateRiskFromAnswerAsync(RunId, AnswerId, Arg.Do<AssessmentRiskFromAnswerRequest>(r => sent = r))
            .Returns(Linked(777, Question));
        var panel = AnswerPanel();
        panel.Load(List(0));

        await panel.StartCreateAsync();
        Assert.True(panel.IsCreating);
        Assert.Equal(Question, panel.CreateSubject);
        Assert.False(panel.IsConfirmCreateEnabled);

        panel.SelectedCategory = panel.Categories.Single();
        panel.SelectedSource = panel.Sources.Single();
        Assert.True(await panel.CreateAsync());

        Assert.NotNull(sent);
        Assert.Equal((Question, 3, 4), (sent.Subject, sent.CategoryId, sent.SourceId));
        Assert.Equal(777, Assert.Single(panel.Risks).RiskId);
        Assert.False(panel.IsCreating);
    }

    [Fact]
    public void TestAnEmptySubjectLetsTheServerTakeTheQuestion()
    {
        var panel = AnswerPanel();
        panel.CreateSubject = "   ";
        panel.SelectedCategory = new AssessmentRiskChoice(3, "Technology");
        panel.SelectedSource = new AssessmentRiskChoice(4, "Pentest");

        var request = panel.BuildCreateRequest();

        Assert.Null(request.Subject);
        Assert.Equal((3, 4), (request.CategoryId, request.SourceId));
    }

    [Fact]
    public void TestALongQuestionIsCutToTheSubjectLimit()
    {
        var subject = AssessmentRiskLinksPanelViewModel.DefaultSubject(new string('x', AssessmentRiskLinkRules.MaxSubjectLength + 50));

        Assert.Equal(AssessmentRiskLinkRules.MaxSubjectLength, subject.Length);
    }

    [Fact]
    public async Task TestARefusedCreateKeepsTheFormAndTheList()
    {
        _service.CreateRiskFromAnswerAsync(RunId, AnswerId, Arg.Any<AssessmentRiskFromAnswerRequest>())
            .ThrowsAsync(new RuleBrokenException(AssessmentRiskLinkRules.RiskOutsideScopeMessage,
                AssessmentRiskLinkRules.RiskOutsideScopeRule));
        var panel = AnswerPanel();
        panel.Load(List(0));
        await panel.StartCreateAsync();
        panel.SelectedCategory = panel.Categories.Single();
        panel.SelectedSource = panel.Sources.Single();

        Assert.False(await panel.CreateAsync());

        Assert.True(panel.IsCreating);
        Assert.Empty(panel.Risks);
        Assert.Equal(Strings.OutsideScope, panel.ErrorText);
    }

    /// <summary>
    /// S72 D11: the risk was created but not linked. The panel says so, naming the risk — not the generic failure, which
    /// invites a second create — closes the form so the same create is not sent again, re-reads the answer's links from
    /// the server, and tells the viewer a risk now exists (so "Link risk" can find it).
    /// </summary>
    [Fact]
    public async Task TestACreatedRiskThatCouldNotBeLinkedSaysSoClosesTheFormAndRereadsTheList()
    {
        _service.CreateRiskFromAnswerAsync(RunId, AnswerId, Arg.Any<AssessmentRiskFromAnswerRequest>())
            .ThrowsAsync(new AssessmentRiskCreatedNotLinkedException(701));
        _service.GetAnswerRisksAsync(RunId, AnswerId).Returns(List(1, Linked(500)));
        var created = 0;
        var panel = AnswerPanel(Context(riskCreated: () => created++));
        panel.Load(List(0));
        await panel.StartCreateAsync();
        panel.SelectedCategory = panel.Categories.Single();
        panel.SelectedSource = panel.Sources.Single();

        Assert.False(await panel.CreateAsync());

        Assert.Equal("CREATED #701 NOT LINKED", panel.ErrorText);
        Assert.False(panel.IsCreating);
        await _service.Received(1).GetAnswerRisksAsync(RunId, AnswerId);
        Assert.Equal(500, Assert.Single(panel.Risks).RiskId);
        Assert.Equal(1, panel.HiddenCount);
        Assert.Equal(1, created);
        await _service.Received(1).CreateRiskFromAnswerAsync(RunId, AnswerId, Arg.Any<AssessmentRiskFromAnswerRequest>());
    }

    /// <summary>The sentence a created-not-linked refusal reads as names the new risk wherever it is raised.</summary>
    [Fact]
    public void TestTheCreatedNotLinkedSentenceNamesTheRisk()
    {
        Assert.Equal("CREATED #701 NOT LINKED", Strings.Refusal(new AssessmentRiskCreatedNotLinkedException(701)));
    }

    [Fact]
    public async Task TestTheRunsCreateOpensTheEditorAndLinksWhatItSaved()
    {
        _service.LinkRunRiskAsync(RunId, 888).Returns(Linked(888, "New risk"));
        var panel = RunPanel(Context(createForRun: () => Task.FromResult<int?>(888)));
        panel.Load(List(0));

        Assert.True(panel.CanCreate);
        await panel.StartCreateAsync();

        Assert.Equal(888, Assert.Single(panel.Risks).RiskId);
        await _service.DidNotReceiveWithAnyArgs().CreateRiskFromAnswerAsync(default, default, default!);
    }

    [Fact]
    public async Task TestACancelledEditorLinksNothing()
    {
        var panel = RunPanel(Context(createForRun: () => Task.FromResult<int?>(null)));
        panel.Load(List(0));

        await panel.StartCreateAsync();

        Assert.Empty(panel.Risks);
        Assert.Empty(_service.ReceivedCalls());
    }

    [Fact]
    public void TestTheRunOffersNoCreateWithoutAnEditor()
    {
        Assert.False(RunPanel(Context(createForRun: null)).CanCreate);
    }

    // --- search -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheSearchMatchesSubjectOrIdAndLeavesOutLinkedRisks()
    {
        var panel = RunPanel(Context(catalogue:
        [
            new AssessmentRiskCandidate(500, "VPN exposed"),
            new AssessmentRiskCandidate(501, "VPN weak cipher"),
            new AssessmentRiskCandidate(612, "Phishing")
        ]));
        panel.Load(List(0, Linked(500)));

        var byText = (await panel.SearchAsync("vpn", CancellationToken.None)).Cast<AssessmentRiskCandidate>().ToList();
        var byId = (await panel.SearchAsync("#612", CancellationToken.None)).Cast<AssessmentRiskCandidate>().ToList();

        Assert.Equal([501], byText.Select(c => c.Id));
        Assert.Equal([612], byId.Select(c => c.Id));
    }

    [Fact]
    public async Task TestAFailedSearchIsAnEmptyList()
    {
        var context = new AssessmentRiskLinkContext
        {
            Service = _service, RunId = RunId, Strings = Strings, CanLink = true,
            RiskCatalogue = _ => throw new RestComunicationException("down")
        };

        Assert.Empty(await RunPanel(context).SearchAsync("vpn", CancellationToken.None));
    }
}
