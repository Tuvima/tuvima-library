using System.Security.Cryptography;
using Dapper;
using MediaEngine.Api.Security;
using MediaEngine.Application.LocalAssets;
using MediaEngine.Application.LocalAssets.Intake;
using MediaEngine.Application.Security;
using MediaEngine.Application.View;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

public sealed partial class DeviceProfileSwitchTests
{
    private async Task<PhoneBackupChoiceService> BackupChoicesAsync()
    {
        _configuration.SaveLibraries(new LibrariesConfiguration
        {
            StorageLocations = [new ServerStorageLocationConfig { Id = "view", Label = "View", Path = _configPath, AllowWrite = true }],
            ViewStorage = new ViewStorageConfig { StorageLocationId = "view", RelativeRoot = "View" },
        });
        var storage = new ViewStorageService(_configuration, new ViewPersonalSpaceRepository(_database), new ViewSharedLibraryRepository(_database));
        using (var connection = _database.CreateConnection())
        {
            connection.Execute("UPDATE households SET is_default = 0 WHERE is_default = 1;");
            connection.Execute("UPDATE households SET is_default = 1 WHERE id = @household;", new { household = _mary.HouseholdId });
        }
        var choices = new PhoneBackupChoiceService(_service, _devices, _accounts,
            new ProfileRepository(_database), new ViewProfileRepository(_database), new ProfileAccessRepository(_database), _identity, storage, _clock);
        Assert.Equal(ViewOutcomeKind.Forbid, (await choices.ResolveAsync(PhoneAuthority(_mary.Id), null, default)).Kind);
        await new ApplicationRepository(_database).ReplacePermissionsAsync(
            BuiltInApplicationIds.NativeClient, new HashSet<ApplicationPermissionId>
            {
                ApplicationPermissionIds.ViewUpload, ApplicationPermissionIds.ViewPersonalRead,
            }, DateTimeOffset.UtcNow);
        _paired = await PairAnotherDeviceAsync(["view.upload", "view.personal.read"]);
        _phoneId = _paired.DeviceId;
        _access = _paired.AccessToken;
        return choices;
    }

    [Fact]
    public async Task CameraBackup_RequiresExplicitChoiceAndPin_AndStaysWithTheChosenPerson()
    {
        var choices = await BackupChoicesAsync();
        await _identity.SetProfilePinAsync(_jim.Id, Pin);
        var actor = PhoneAuthority(_mary.Id);
        var state = Assert.IsType<BackupChoiceDto>((await choices.ResolveAsync(actor, null, default)).Value);
        Assert.Null(state.DefaultProfileId);
        Assert.Null(state.ProfileId);
        Assert.Equal(ViewOutcomeKind.Forbid, (await choices.ResolveAsync(actor, new(_bea.Id, 0, null), default)).Kind);
        Assert.Equal(ViewOutcomeKind.Forbid, (await choices.ResolveAsync(actor, new(_jim.Id, 0, "0550"), default)).Kind);
        var changes = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            choices.ResolveAsync(actor, new(_jim.Id, 0, Pin), default)));
        Assert.Single(changes, result => result.IsOk);
        Assert.Single(changes, result => result.Kind == ViewOutcomeKind.Conflict);
        var device = (await _devices.GetDeviceAsync(_phoneId))!;
        Assert.Equal(_jim.Id, device.BackupProfileId);
        Assert.True(device.BackupConfirmed);
        Assert.Equal(1, device.BackupRevision);

        await SwitchAsAsync(_mary.Id, _sam.Id, null);
        device = (await _devices.GetDeviceAsync(_phoneId))!;
        Assert.Equal(_sam.Id, device.ProfileId);
        Assert.Equal(_jim.Id, device.BackupProfileId);
        Assert.True(await _devices.SetBackupProfileAsync(_phoneId, _mary.Id));
        await _devices.RecordBackupProgressAsync(_phoneId, 1, _clock.GetUtcNow(), true, default);
        device = (await _devices.GetDeviceAsync(_phoneId))!;
        Assert.False(device.BackupConfirmed);
        Assert.Equal(2, device.BackupRevision);
        Assert.Null(device.BackupLastVerifiedAt);
    }

    [Fact]
    public async Task CameraBackup_OnlyDefaultsForASolePerson_AndNeverAfterClearing()
    {
        var choices = await BackupChoicesAsync();
        using var connection = _database.CreateConnection();
        connection.Execute("UPDATE profiles SET household_id = (SELECT household_id FROM profiles WHERE id = @bea) WHERE id IN (@jim, @sam);",
            new { bea = _bea.Id, jim = _jim.Id, sam = _sam.Id });
        var actor = PhoneAuthority(_mary.Id);
        var state = Assert.IsType<BackupChoiceDto>((await choices.ResolveAsync(actor, null, default)).Value);
        Assert.Equal(_mary.Id, state.DefaultProfileId);
        Assert.False(state.Confirmed);
        Assert.True(await _devices.SetBackupProfileAsync(_phoneId, null));
        state = Assert.IsType<BackupChoiceDto>((await choices.ResolveAsync(actor, null, default)).Value);
        Assert.Null(state.DefaultProfileId);
    }

    [Fact]
    public async Task BackupReports_AreRevisionBound_AndCannotCertifyAFile()
    {
        var choices = await BackupChoicesAsync();
        var actor = PhoneAuthority(_mary.Id);
        var report = new BackupProgressRequest(_jim.Id, 1, 90, 3, 2, 5, "wifi");
        Assert.Equal(ViewOutcomeKind.Forbid, (await choices.ReportAsync(actor, report, default)).Kind);
        Assert.True((await choices.ResolveAsync(actor, new(_jim.Id, 0, null), default)).IsOk);
        Assert.False((await choices.ReportAsync(actor, report with { Failed = -1 }, default)).IsOk);
        Assert.False((await choices.ReportAsync(actor, report with { State = "photo.jpg" }, default)).IsOk);
        Assert.False((await choices.ReportAsync(actor, report with { ProfileId = _mary.Id }, default)).IsOk);
        Assert.True((await choices.ReportAsync(actor, report, default)).IsOk);
        var device = (await _devices.GetDeviceAsync(_phoneId))!;
        Assert.Equal(5, device.BackupQueue!.Skipped);
        Assert.Equal("wifi", device.BackupQueue.State);
        Assert.Null(device.BackupLastVerifiedAt);
        Assert.True(await _devices.SetBackupProfileAsync(_phoneId, _mary.Id));
        Assert.False((await choices.ReportAsync(actor, report, default)).IsOk);
        Assert.Null((await _devices.GetDeviceAsync(_phoneId))!.BackupQueue);
    }

    private sealed class CameraIdentity(RequestAuthority actor) : IViewRequestProfileContext
    {
        public ValueTask<RequestAuthority> ResolveAuthorityAsync(CancellationToken ct = default) => ValueTask.FromResult(actor);
    }

    [Fact]
    public async Task CameraBackup_FilesIntoTheConfirmedSpaceAndRejectsAnInterruptedOldAssignment()
    {
        var choices = await BackupChoicesAsync();
        var actor = PhoneAuthority(_mary.Id);
        var selected = await choices.ResolveAsync(actor, new(_jim.Id, 0, null), default);
        Assert.True(selected.IsOk);
        var identity = new CameraIdentity(actor);
        var spaces = new ViewPersonalSpaceRepository(_database);
        var shared = new ViewSharedLibraryRepository(_database);
        var storage = new ViewStorageService(_configuration, spaces, shared);
        var profiles = new ProfileRepository(_database);
        var policies = new ViewProfileRepository(_database);
        var assets = new LocalAssetRepository(_database);
        var resources = new ViewResourcePersistenceService(assets, new ViewGalleryRepository(_database), spaces, _database);
        var scope = new ViewScopeResolver(new ViewScopePersistenceService(profiles, policies, spaces, shared, _database));
        var evaluator = new AllowEvaluator();
        var authorization = new ViewResourceAuthorizationService(scope, resources, evaluator);
        var library = new ViewLibraryService(assets, _configuration, spaces, storage, NullLogger<ViewLibraryService>.Instance);
        var filer = new ViewIntakeFiler(new ViewIntakeAreas(_configuration, profiles), new ViewIntakeRepository(_database),
            library, storage, assets, _configuration, _clock, NullLogger<ViewIntakeFiler>.Instance);
        var backup = new PhoneBackupProfileService(_devices, _accounts, profiles, new RealAdministratorDecisions(), new NoOpAudit(), _clock);
        var upload = new ViewUploadRequestService(identity, authorization, library, storage, filer, backup, policies);
        var service = new ViewTransferService(identity, authorization, _devices, _accounts, evaluator, new ProfileAccessRepository(_database),
            spaces, resources, policies, upload, new ViewTransferStagingService(new TuvimaDataPaths(_configPath), _clock, _configuration), _clock);

        byte[] bytes = [0xFF, 0xD8, 0xFF, 0xE0, .. Enumerable.Range(0, 32).Select(i => (byte)(i + 2)), 0xFF, 0xD9];
        var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var request = new ViewTransferRequest("camera.jpg", bytes.Length, digest, selected.Value!.Revision, _jim.Id);
        Assert.False((await service.RunAsync(true, default, input: request with
        {
            FileName = "shot.jpg.tvpart-0123456789abcdef.mov",
        })).IsOk);
        var forged = await service.RunAsync(true, default, input: request with { ProfileId = _mary.Id });
        Assert.Equal(ViewOutcomeKind.Forbid, forged.Kind);
        var started = await service.RunAsync(true, default, input: request);
        var id = Assert.IsType<ViewTransferDto>(started.Value).Id;
        Assert.True((await service.RunAsync(true, default, id, body: new MemoryStream(bytes))).IsOk);
        var result = await service.RunAsync(true, default, id, commit: true);
        Assert.True(result.IsOk, result.Detail);
        Assert.Equal(digest, result.Value!.Sha256);
        using var connection = _database.CreateConnection();
        Assert.Equal(_jim.Id, connection.QuerySingle<Guid>("SELECT owner_profile_id FROM local_items WHERE id = @id;", new { id = result.Value.Result!.ItemId }));
        Assert.NotNull((await _devices.GetDeviceAsync(_phoneId))!.BackupLastVerifiedAt);

        var editBytes = "<xmp>edit</xmp>"u8.ToArray();
        var edit = new ViewTransferRequest("camera.XMP", editBytes.Length, Convert.ToHexStringLower(SHA256.HashData(editBytes)),
            request.Revision, request.ProfileId, digest);
        Assert.False((await service.RunAsync(true, default, input: edit with { CompanionOf = null })).IsOk);
        var orphan = await service.RunAsync(true, default, input: edit with { CompanionOf = new string('a', 64) });
        var orphanId = Assert.IsType<ViewTransferDto>(orphan.Value).Id;
        Assert.True((await service.RunAsync(true, default, orphanId, body: new MemoryStream(editBytes))).IsOk);
        Assert.Equal(ViewOutcomeKind.Conflict, (await service.RunAsync(true, default, orphanId, commit: true)).Kind);
        Assert.Equal(ViewOutcomeKind.Missing, (await service.RunAsync(true, default, orphanId)).Kind);
        var sidecar = await service.RunAsync(true, default, input: edit);
        var editId = Assert.IsType<ViewTransferDto>(sidecar.Value).Id;
        Assert.True((await service.RunAsync(true, default, editId, body: new MemoryStream(editBytes))).IsOk);
        var receipt = await service.RunAsync(true, default, editId, commit: true);
        Assert.True(receipt.IsOk, receipt.Detail);
        Assert.Equal(result.Value.Result.ItemId, receipt.Value!.Result!.ItemId);
        Assert.Equal(edit.Sha256, receipt.Value.Sha256);
        var personal = (await spaces.GetByOwnerAsync(_jim.Id))!;
        await library.ScanAsync(personal.LibraryId);
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM local_item_files WHERE role='sidecar';"));
        var another = await service.RunAsync(true, default, input: request with { FileName = "second.jpg" });
        var second = another.Value!.Id;
        Assert.True((await service.RunAsync(true, default, second, body: new MemoryStream(bytes))).IsOk);
        Assert.True(await _devices.SetBackupProfileAsync(_phoneId, _mary.Id));
        Assert.Equal(ViewOutcomeKind.Forbid, (await service.RunAsync(true, default, second, commit: true)).Kind);
        Assert.True((await choices.ResolveAsync(actor, new(_mary.Id, 2, null), default)).IsOk);
        Assert.Equal(ViewOutcomeKind.Missing, (await service.RunAsync(true, default, second, commit: true)).Kind);
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM local_items;"));
    }
}
