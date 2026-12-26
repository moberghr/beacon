using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Handlers.McpSettings;
using Beacon.Core.Models;
using Beacon.Core.Services;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit;

/// <summary>
/// SC4 (handler half) and SC5 of spec <c>mcp-project-settings</c>: the per-project update handler upserts one row,
/// keeps null overrides null, refuses writes that contradict a deployment lock with <see cref="SettingLockedException"/>,
/// validates custom PII regexes and unknown projects, and invalidates the provider cache once per write. The read
/// handler composes overrides, effective values and lock/clamp names. Async-queryable doubles, no DB (§4.7).
/// </summary>
[TestFixture]
public class McpProjectSettingsHandlerTests
{
    private const int ProjectId = 42;

    private List<Project> _projects = null!;
    private List<McpProjectSettings> _rows = null!;
    private List<McpSettings> _global = null!;
    private List<AppSettingHistory> _history = null!;
    private Mock<IMcpSettingsProvider> _provider = null!;
    private int _saveCalls;

    [SetUp]
    public void SetUp()
    {
        _projects = [new Project { Id = ProjectId, Name = "warehouse" }];
        _rows = [];
        _global = [];
        _history = [];
        _provider = SettingsProviderMock.Create(new McpSettingsData { MaxRowLimit = 500 });
        _saveCalls = 0;
    }

    [Test]
    public async Task Update_FirstWrite_CreatesRow_NullsStayNull_AndInvalidates()
    {
        var data = new McpProjectSettingsData { MaxRowLimit = 50, RetainQueryContent = false, CustomPiiPatterns = ["iban"] };

        await CreateUpdateHandler().HandleAsync(new UpdateMcpProjectSettingsCommand(ProjectId, data), CancellationToken.None);

        _rows.Should().ContainSingle();
        _rows[0].ProjectId.Should().Be(ProjectId);
        _rows[0].MaxRowLimit.Should().Be(50);
        _rows[0].RetainQueryContent.Should().BeFalse();
        _rows[0].CustomPiiPatterns.Should().Be("[\"iban\"]");
        _rows[0].EnforceReadOnly.Should().BeNull("not overridden → inherit");
        _rows[0].StatementTimeoutSeconds.Should().BeNull();
        _saveCalls.Should().Be(1);
        _provider.Verify(x => x.InvalidateCache(), Times.Once);
    }

    [Test]
    public async Task Update_SecondWrite_UpdatesTheExistingRow()
    {
        _rows.Add(new McpProjectSettings { Id = 7, ProjectId = ProjectId, MaxRowLimit = 50, EnablePiiDetection = false });

        // Unlocked: under a lock the stored override of the locked field would be kept (see the lock tests below).
        await CreateUpdateHandler(Unlocked()).HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { MaxRowLimit = 75 }),
            CancellationToken.None);

        _rows.Should().ContainSingle("upsert, never a second row");
        _rows[0].MaxRowLimit.Should().Be(75);
        _rows[0].EnablePiiDetection.Should().BeNull("a null in the request clears the override back to inherit");
    }

    [Test]
    public async Task Update_LockedField_ThrowsSettingLocked_AndWritesNothing()
    {
        var handler = CreateUpdateHandler(new McpDeploymentOptions { ForceReadOnly = true });

        var act = () => handler.HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { EnforceReadOnly = false, MaxRowLimit = 10 }),
            CancellationToken.None);

        var ex = await act.Should().ThrowAsync<SettingLockedException>();
        ex.Which.FieldName.Should().Be("EnforceReadOnly");
        _rows.Should().BeEmpty("no field of a refused request is persisted");
        _saveCalls.Should().Be(0);
        _provider.Verify(x => x.InvalidateCache(), Times.Never);
    }

    [Test]
    public async Task Update_NullOverrideOnLockedField_IsAllowed()
    {
        // null = inherit; the inherited value is pinned by the lock, so there is nothing to refuse.
        var handler = CreateUpdateHandler(new McpDeploymentOptions { ForceNoContentRetention = true });

        await handler.HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { RetainQueryContent = null, MaxRowLimit = 10 }),
            CancellationToken.None);

        _rows.Should().ContainSingle();
    }

    // The page never sends a locked field: an unrelated save under the row-data lock keeps the overrides the project stored
    // before the lock (the lock overrides them until it is lifted), and writes the rest.
    [Test]
    public async Task AnUnrelatedProjectSave_UnderTheLock_KeepsTheStoredRowDataOverrides()
    {
        _rows.Add(new McpProjectSettings { Id = 7, ProjectId = ProjectId, EnableSampleValueCollection = true, EnableValueGrounding = false, EnableEvalJudge = true, MaxRowLimit = 50 });

        await CreateUpdateHandler(new McpDeploymentOptions { ForbidRowDataToLlm = true }).HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { MaxRowLimit = 75 }),
            CancellationToken.None);

        _rows.Should().ContainSingle();
        _rows[0].EnableSampleValueCollection.Should().BeTrue();
        _rows[0].EnableValueGrounding.Should().BeFalse();
        _rows[0].EnableEvalJudge.Should().BeTrue();
        _rows[0].MaxRowLimit.Should().Be(75);
        _history.Should().ContainSingle().Which.SettingKey.Should().Be($"Mcp.Project.{ProjectId}.MaxRowLimit", "a kept override is no change");
    }

    // The same holds for the safety locks: a stored read-only override survives, and keeping it loosens nothing.
    [Test]
    public async Task AnUnrelatedProjectSave_UnderTheReadOnlyLock_KeepsTheStoredOverride_WithoutAnAdmin()
    {
        _rows.Add(new McpProjectSettings { Id = 7, ProjectId = ProjectId, EnforceReadOnly = true });
        _global.Add(new McpSettings { EnforceReadOnly = false });

        await CreateUpdateHandler(new McpDeploymentOptions { ForceReadOnly = true, ForcePiiDetection = false }, TestPermissions.Holding(BeaconPermissions.SecurityAdmin)).HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { MaxRowLimit = 75 }),
            CancellationToken.None);

        _rows[0].EnforceReadOnly.Should().BeTrue();
        _rows[0].MaxRowLimit.Should().Be(75);
    }

    [Test]
    public async Task Update_RetainQueryContentTrue_UnderNoRetentionLock_Throws()
    {
        var handler = CreateUpdateHandler(new McpDeploymentOptions { ForceNoContentRetention = true });

        var act = () => handler.HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { RetainQueryContent = true }),
            CancellationToken.None);

        (await act.Should().ThrowAsync<SettingLockedException>()).Which.FieldName.Should().Be("RetainQueryContent");
    }

    [Test]
    public async Task Update_EmptyPiiPatternList_IsStoredAsEmptyArray_NotAsInherit()
    {
        // Review finding F009: null = inherit; a non-null EMPTY list is a real override ("no custom patterns for
        // this project") and must round-trip as "[]", or the UI toggle turns itself off on the next GET.
        await CreateUpdateHandler().HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { CustomPiiPatterns = [] }),
            CancellationToken.None);

        _rows.Should().ContainSingle();
        _rows[0].CustomPiiPatterns.Should().Be("[]");
    }

    [Test]
    public async Task Update_AgreeingOverrideOnLockedField_IsStillRefused()
    {
        // Review finding F005 / spec "Unwanted behaviours": ANY override of a locked field is refused, even one
        // that agrees with the lock today — it would silently take effect the day the lock is lifted.
        var handler = CreateUpdateHandler(new McpDeploymentOptions { ForceReadOnly = true });

        var act = () => handler.HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { EnforceReadOnly = true }),
            CancellationToken.None);

        (await act.Should().ThrowAsync<SettingLockedException>()).Which.FieldName.Should().Be("EnforceReadOnly");
        _rows.Should().BeEmpty();
        _saveCalls.Should().Be(0);
    }

    [Test]
    public async Task Update_InvalidPiiRegex_IsRejectedBeforeAnyWrite()
    {
        var act = () => CreateUpdateHandler().HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { CustomPiiPatterns = ["(unclosed"] }),
            CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not a valid regular expression*");
        _rows.Should().BeEmpty();
    }

    [TestCase(0)]
    [TestCase(-1)]
    public async Task Update_MaxRowLimitBelowOne_IsRejectedBeforeAnyWrite(int maxRowLimit)
    {
        var act = () => CreateUpdateHandler().HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { MaxRowLimit = maxRowLimit }),
            CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("MaxRowLimit must be between 1 and 10000000.");
        _rows.Should().BeEmpty();
        _saveCalls.Should().Be(0);
    }

    [TestCase(0)]
    [TestCase(-1)]
    public async Task Update_LearningSignalRetentionDaysBelowOne_IsRejectedBeforeAnyWrite(int retentionDays)
    {
        var act = () => CreateUpdateHandler().HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { LearningSignalRetentionDays = retentionDays }),
            CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("LearningSignalRetentionDays must be between 1 and 36500.");
        _rows.Should().BeEmpty();
        _saveCalls.Should().Be(0);
    }

    // A project's override outside its range is refused before any write, as the global value would be: every case of the
    // global handler's table whose field a project can override.
    [TestCaseSource(nameof(OutOfRangeOverrides))]
    public async Task Update_AnOverrideOutsideItsRange_IsRejectedBeforeAnyWrite(string field, object value, string range)
    {
        var data = new McpProjectSettingsData();
        typeof(McpProjectSettingsData).GetProperty(field)!.SetValue(data, value);

        var act = () => CreateUpdateHandler().HandleAsync(new UpdateMcpProjectSettingsCommand(ProjectId, data), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage($"{field} must be {range}.");
        _rows.Should().BeEmpty();
        _saveCalls.Should().Be(0);
    }

    [Test]
    public async Task Update_OverridesWithinTheirRanges_AreWritten()
    {
        await CreateUpdateHandler().HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { StatementTimeoutSeconds = 1, MaxConcurrentQueriesPerKey = 2, ValueGroundingMaxProbes = 0 }),
            CancellationToken.None);

        _rows.Should().ContainSingle();
        _rows[0].StatementTimeoutSeconds.Should().Be(1);
        _rows[0].MaxConcurrentQueriesPerKey.Should().Be(2);
        _rows[0].ValueGroundingMaxProbes.Should().Be(0);
    }

    [Test]
    public async Task Update_OneRowAndOneDay_AreWritten()
    {
        await CreateUpdateHandler().HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { MaxRowLimit = 1, LearningSignalRetentionDays = 1 }),
            CancellationToken.None);

        _rows.Should().ContainSingle();
        _rows[0].MaxRowLimit.Should().Be(1);
        _rows[0].LearningSignalRetentionDays.Should().Be(1);
        _saveCalls.Should().Be(1);
    }

    [Test]
    public async Task Update_NullRowCapAndRetention_KeepTheGlobalValues()
    {
        await CreateUpdateHandler().HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { MaxRowLimit = null, LearningSignalRetentionDays = null }),
            CancellationToken.None);

        _rows.Should().ContainSingle();
        _rows[0].MaxRowLimit.Should().BeNull("null inherits the global row cap");
        _rows[0].LearningSignalRetentionDays.Should().BeNull("null inherits the global retention window");
        _saveCalls.Should().Be(1);
    }

    [Test]
    public async Task Update_UnknownProject_Throws()
    {
        var act = () => CreateUpdateHandler().HandleAsync(
            new UpdateMcpProjectSettingsCommand(999, new McpProjectSettingsData { MaxRowLimit = 1 }),
            CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Project 999 not found.");
    }

    [Test]
    public async Task Get_ComposesOverridesEffectiveAndLockNames()
    {
        var provider = SettingsProviderMock.Create(
            new McpSettingsData { MaxRowLimit = 1000, EnforceReadOnly = true },
            overrides: new McpProjectSettingsData { MaxRowLimit = 5000 },
            lockedFields: ["EnforceReadOnly"],
            clampedFields: ["MaxRowLimit"]);

        var result = await new GetMcpProjectSettingsHandler(CreateFactory(), provider.Object)
            .HandleAsync(new GetMcpProjectSettingsQuery(ProjectId), CancellationToken.None);

        result.ProjectId.Should().Be(ProjectId);
        result.Overrides.MaxRowLimit.Should().Be(5000);
        result.Effective.MaxRowLimit.Should().Be(1000);
        result.LockedFields.Should().Equal("EnforceReadOnly");
        result.ClampedFields.Should().Equal("MaxRowLimit");
        provider.Verify(x => x.GetEffectiveSettingsDetailAsync(ProjectId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task Get_NoRow_ReturnsEmptyOverrides()
    {
        var result = await new GetMcpProjectSettingsHandler(CreateFactory(), _provider.Object)
            .HandleAsync(new GetMcpProjectSettingsQuery(ProjectId), CancellationToken.None);

        result.Overrides.Should().NotBeNull();
        result.Overrides.MaxRowLimit.Should().BeNull();
    }

    [Test]
    public async Task Get_UnknownProject_Throws()
    {
        var act = () => new GetMcpProjectSettingsHandler(CreateFactory(), _provider.Object)
            .HandleAsync(new GetMcpProjectSettingsQuery(999), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Project 999 not found.");
    }

    [TestCase(null, false, true)]
    [TestCase(true, false, true)]
    public async Task ASecurityAdmin_TurningReadOnlyEnforcementOffForAProject_IsForbidden(bool? stored, bool requested, bool globalOn)
    {
        _global.Add(new McpSettings { EnforceReadOnly = globalOn });
        if (stored != null)
        {
            _rows.Add(new McpProjectSettings { ProjectId = ProjectId, EnforceReadOnly = stored, MaxRowLimit = 10 });
        }

        var act = () => CreateUpdateHandler(Unlocked(), TestPermissions.Holding(BeaconPermissions.SecurityAdmin))
            .HandleAsync(new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { EnforceReadOnly = requested, MaxRowLimit = 99 }), CancellationToken.None);

        await act.Should().ThrowAsync<BeaconForbiddenException>().WithMessage(McpSafetySettings.AdminOnlyMessage);
        _rows.Where(x => x.MaxRowLimit == 99).Should().BeEmpty("nothing of a refused change is written");
        _saveCalls.Should().Be(0);
    }

    [TestCase(false, true)]
    [TestCase(true, false)]
    public async Task ASecurityAdmin_StoppingAProjectFromPinningPiiDetectionOn_IsForbiddenOnlyWhileTheGlobalValueIsOff(bool globalOn, bool forbidden)
    {
        _global.Add(new McpSettings { EnablePiiDetection = globalOn });
        _rows.Add(new McpProjectSettings { ProjectId = ProjectId, EnablePiiDetection = true });

        var act = () => CreateUpdateHandler(Unlocked(), TestPermissions.Holding(BeaconPermissions.SecurityAdmin))
            .HandleAsync(new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { EnablePiiDetection = null }), CancellationToken.None);

        if (forbidden)
        {
            await act.Should().ThrowAsync<BeaconForbiddenException>();
            _rows[0].EnablePiiDetection.Should().BeTrue();
            return;
        }

        await act.Should().NotThrowAsync();
        _rows[0].EnablePiiDetection.Should().BeNull("the project inherits the global value, which is on");
    }

    [Test]
    public async Task ASecurityAdmin_PinsThemOn_AndAnAdminTurnsThemOff()
    {
        await CreateUpdateHandler(Unlocked(), TestPermissions.Holding(BeaconPermissions.SecurityAdmin))
            .HandleAsync(new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { EnforceReadOnly = true, EnablePiiDetection = true }), CancellationToken.None);
        var pinnedOn = (_rows[0].EnforceReadOnly, _rows[0].EnablePiiDetection);

        await CreateUpdateHandler(Unlocked())
            .HandleAsync(new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { EnforceReadOnly = false, EnablePiiDetection = false }), CancellationToken.None);

        pinnedOn.Should().Be((true, true));
        _rows[0].EnforceReadOnly.Should().BeFalse();
        _rows[0].EnablePiiDetection.Should().BeFalse();
    }

    // The default deployment locks read-only enforcement and PII detection on: no project may override them, an Admin's
    // request included.
    [TestCase(false, null, "EnforceReadOnly")]
    [TestCase(null, false, "EnablePiiDetection")]
    public async Task UnderTheDefaultLocks_AnAdminOverridingReadOnlyEnforcementOrPiiDetectionForAProject_IsRefused(bool? readOnly, bool? pii, string field)
    {
        var act = () => CreateUpdateHandler(new McpDeploymentOptions(), TestPermissions.Admin)
            .HandleAsync(new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { EnforceReadOnly = readOnly, EnablePiiDetection = pii, MaxRowLimit = 99 }), CancellationToken.None);

        (await act.Should().ThrowAsync<SettingLockedException>()).Which.FieldName.Should().Be(field);
        _rows.Should().BeEmpty();
        _saveCalls.Should().Be(0);
        _history.Should().BeEmpty();
    }

    [Test]
    public async Task AProjectSettingsChange_IsRecordedInTheSettingsHistory_WithWhoAndBeforeAndAfter()
    {
        _rows.Add(new McpProjectSettings { Id = 7, ProjectId = ProjectId, MaxRowLimit = 50, EnablePiiDetection = false });

        await CreateUpdateHandler(Unlocked()).HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { MaxRowLimit = 75 }),
            CancellationToken.None);

        _history.Select(x => (x.SettingKey, x.OldValue, x.NewValue)).Should().BeEquivalentTo(
        [
            ("Mcp.Project.42.EnablePiiDetection", "false", (string?)null),
            ("Mcp.Project.42.MaxRowLimit", "50", "75")
        ]);
        _history.Should().OnlyContain(x => x.ChangedByUserId == "3");
    }

    // SC11: a project's instruction override is in the settings history like any other override, and the instruction column
    // holds 4000 characters: a longer override is refused with its reason before any write, one of exactly 4000 is written.
    [Test]
    public async Task AProjectInstructionChange_IsRecordedInTheSettingsHistory()
    {
        _rows.Add(new McpProjectSettings { Id = 7, ProjectId = ProjectId, GlobalInstruction = "Answer briefly." });

        await CreateUpdateHandler(Unlocked()).HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { GlobalInstruction = "Answer with the table names." }),
            CancellationToken.None);

        _history.Select(x => (x.SettingKey, x.OldValue, x.NewValue)).Should().ContainSingle()
            .Which.Should().Be(("Mcp.Project.42.GlobalInstruction", "Answer briefly.", "Answer with the table names."));
        _history.Should().OnlyContain(x => x.ChangedByUserId == "3");
    }

    [Test]
    public async Task Update_AProjectInstructionOverItsLength_IsRejectedBeforeAnyWrite()
    {
        var act = () => CreateUpdateHandler().HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { GlobalInstruction = new string('a', 4001) }),
            CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("GlobalInstruction must be at most 4000 characters.");
        _rows.Should().BeEmpty();
        _saveCalls.Should().Be(0);
        _history.Should().BeEmpty();
    }

    [Test]
    public async Task Update_AProjectInstructionOfTheMaximumLength_IsWritten()
    {
        var instruction = new string('a', 4000);

        await CreateUpdateHandler().HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { GlobalInstruction = instruction }),
            CancellationToken.None);

        _rows.Should().ContainSingle().Which.GlobalInstruction.Should().Be(instruction);
        _saveCalls.Should().Be(1);
    }

    // A new pattern the linear-time engine cannot run is refused; one the project or the global settings already store is
    // not checked again, so it does not block the save.
    [Test]
    public async Task Update_ANewLookaroundPattern_IsRefused_ButAStoredOneIsKept()
    {
        _global.Add(new McpSettings { CustomPiiPatterns = "[\"(?<!x)iban\"]" });
        _rows.Add(new McpProjectSettings { Id = 7, ProjectId = ProjectId, CustomPiiPatterns = "[\"(?=x)secret\"]" });

        var added = () => CreateUpdateHandler(Unlocked()).HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { CustomPiiPatterns = ["(?=x)secret", "(?=y)card"] }),
            CancellationToken.None);

        await added.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Custom PII patterns cannot use lookarounds, backreferences or atomic groups.");
        _saveCalls.Should().Be(0);

        await CreateUpdateHandler(Unlocked()).HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { MaxRowLimit = 20, CustomPiiPatterns = ["(?=x)secret", "(?<!x)iban"] }),
            CancellationToken.None);

        _saveCalls.Should().Be(1);
        _rows[0].MaxRowLimit.Should().Be(20);
    }

    [TestCase(nameof(McpProjectSettingsData.DocChunkWindowSentences), 51, "between 1 and 50")]
    [TestCase(nameof(McpProjectSettingsData.DocChunkOverlapSentences), 50, "between 0 and 49")]
    [TestCase(nameof(McpProjectSettingsData.DocChunkTopK), 51, "between 1 and 50")]
    public async Task Update_ADocumentChunkOverrideAboveItsMaximum_IsRejected_AndWritesNothing(string field, int value, string range)
    {
        var data = new McpProjectSettingsData();
        typeof(McpProjectSettingsData).GetProperty(field)!.SetValue(data, value);

        var act = () => CreateUpdateHandler().HandleAsync(new UpdateMcpProjectSettingsCommand(ProjectId, data), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage($"{field} must be {range}.");
        _rows.Should().BeEmpty();
        _saveCalls.Should().Be(0);
    }

    // As globally: an override stored above its maximum before the maximum existed is sent back by the page and does not
    // block a save of another override; another value above the maximum is refused.
    [Test]
    public async Task Update_ADocumentChunkOverrideStoredAboveItsMaximum_DoesNotBlockAnUnrelatedSave_AndCannotBeChangedToAnotherSuchValue()
    {
        var stored = new McpProjectSettings { Id = 7, ProjectId = ProjectId, MaxRowLimit = 50, DocChunkWindowSentences = 1000, DocChunkTopK = 400 };
        _rows.Add(stored);

        await CreateUpdateHandler(Unlocked()).HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { MaxRowLimit = 20, DocChunkWindowSentences = 1000, DocChunkTopK = 400 }),
            CancellationToken.None);

        _saveCalls.Should().Be(1);
        stored.MaxRowLimit.Should().Be(20);
        stored.DocChunkWindowSentences.Should().Be(1000);
        stored.DocChunkTopK.Should().Be(400);

        var act = () => CreateUpdateHandler(Unlocked()).HandleAsync(
            new UpdateMcpProjectSettingsCommand(ProjectId, new McpProjectSettingsData { MaxRowLimit = 20, DocChunkWindowSentences = 1000, DocChunkTopK = 401 }),
            CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("DocChunkTopK must be between 1 and 50.");
        _saveCalls.Should().Be(1);
        stored.DocChunkTopK.Should().Be(400);
    }

    private static IEnumerable<TestCaseData> OutOfRangeOverrides()
    {
        foreach (var globalCase in UpdateMcpSettingsHandlerTests.OutOfRangeGlobalValues())
        {
            var field = (string)globalCase.Arguments[0]!;
            var set = (Action<McpSettingsData>)globalCase.Arguments[1]!;
            var range = (string)globalCase.Arguments[2]!;
            if (typeof(McpProjectSettingsData).GetProperty(field) == null)
            {
                continue;
            }

            var data = new McpSettingsData();
            set(data);
            var value = typeof(McpSettingsData).GetProperty(field)!.GetValue(data)!;

            yield return new TestCaseData(field, value, range).SetArgDisplayNames(field, value.ToString()!, range);
        }
    }

    private static McpDeploymentOptions Unlocked() => new() { ForceReadOnly = false, ForcePiiDetection = false };

    private UpdateMcpProjectSettingsHandler CreateUpdateHandler(McpDeploymentOptions? options = null, IBeaconPermissionAccessor? permissions = null)
    {
        return new UpdateMcpProjectSettingsHandler(CreateFactory(), _provider.Object, Options.Create(options ?? new McpDeploymentOptions()), permissions ?? TestPermissions.Admin, TestProjectAccess.Actors(), new RecordingSecurityAudit(), NullLogger<UpdateMcpProjectSettingsHandler>.Instance);
    }

    private IDbContextFactory<BeaconContext> CreateFactory()
    {
        var factory = new Mock<IDbContextFactory<BeaconContext>>();
        factory
            .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new ProjectSettingsTestContext(_projects, _rows, _global, _history, () => _saveCalls++));

        return factory.Object;
    }

    /// <summary>Projects + McpProjectSettings over async-queryable doubles; Add captures into the row list.</summary>
    private sealed class ProjectSettingsTestContext : BeaconContext
    {
        private static readonly DbContextOptions<ProjectSettingsTestContext> Options =
            new DbContextOptionsBuilder<ProjectSettingsTestContext>()
                .UseNpgsql("Host=localhost;Database=unused")
                .UseSnakeCaseNamingConvention()
                .Options;

        private readonly List<Project> _projects;
        private readonly List<McpProjectSettings> _rows;
        private readonly List<McpSettings> _global;
        private readonly List<AppSettingHistory> _history;
        private readonly Action _onSave;

        public ProjectSettingsTestContext(List<Project> projects, List<McpProjectSettings> rows, List<McpSettings> global, List<AppSettingHistory> history, Action onSave) : base(Options, "beacon")
        {
            _projects = projects;
            _rows = rows;
            _global = global;
            _history = history;
            _onSave = onSave;
        }

        public override DbSet<TEntity> Set<TEntity>() where TEntity : class
        {
            if (typeof(TEntity) == typeof(Project))
            {
                return (DbSet<TEntity>)(object)BuildSet(_projects, null);
            }

            if (typeof(TEntity) == typeof(McpProjectSettings))
            {
                return (DbSet<TEntity>)(object)BuildSet(_rows, x => _rows.Add(x));
            }

            if (typeof(TEntity) == typeof(McpSettings))
            {
                return (DbSet<TEntity>)(object)BuildSet(_global, null);
            }

            if (typeof(TEntity) == typeof(AppSettingHistory))
            {
                return (DbSet<TEntity>)(object)BuildSet(_history, x => _history.Add(x));
            }

            return base.Set<TEntity>();
        }

        public override int SaveChanges()
        {
            _onSave();
            return 0;
        }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            _onSave();
            return Task.FromResult(0);
        }

        private static DbSet<T> BuildSet<T>(List<T> data, Action<T>? onAdd) where T : class
        {
            var queryable = data.AsQueryable();
            var set = new Mock<DbSet<T>>();
            set.As<IAsyncEnumerable<T>>()
                .Setup(x => x.GetAsyncEnumerator(It.IsAny<CancellationToken>()))
                .Returns(() => new TestAsyncEnumerator<T>(queryable.GetEnumerator()));
            set.As<IQueryable<T>>()
                .Setup(x => x.Provider)
                .Returns(new TestAsyncQueryProvider<T>(queryable.Provider));
            set.As<IQueryable<T>>().Setup(x => x.Expression).Returns(queryable.Expression);
            set.As<IQueryable<T>>().Setup(x => x.ElementType).Returns(queryable.ElementType);
            set.As<IQueryable<T>>().Setup(x => x.GetEnumerator()).Returns(() => queryable.GetEnumerator());
            if (onAdd != null)
            {
                set.Setup(x => x.Add(It.IsAny<T>())).Callback<T>(onAdd);
            }

            return set.Object;
        }
    }
}
