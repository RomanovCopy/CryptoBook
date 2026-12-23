using CryptoBook.DTO;
using CryptoBook.Infrastructure;
using CryptoBook.Interfaces;
using CryptoBook.Services;

using System.IO;

using Xunit;

namespace CryptoBook.Tests;

public sealed class DeviceFileReplacementTests: IDisposable
{
    private const string Device = "test-phone";
    private const string Name = "report.txt";
    private const string Target = "/Download/" + Name;
    private const string AdbTarget = AndroidStorageProvider.SharedStorageRoot + "/" + Name;
    private static readonly string Folder = Mtp("/Download");
    private readonly BatchRenameTests.TestDirectory local = new();
    private readonly WpdStorageProviderTests.BridgeStub bridge = new();
    private readonly AndroidStorageProviderTests.BridgeStub android = new()
    {
        Metadata = new(AdbTarget, Name, false, 3, DateTime.UtcNow),
        PulledContent = "new"u8.ToArray()
    };
    private readonly Conflicts conflicts = new();
    private readonly FileOperationCoordinatorTests.ProgressDialogStub progress = new();
    private readonly FileOperationCoordinator coordinator;

    public DeviceFileReplacementTests()
    {
        var storage = new StorageFacade([new LocalStorageProvider(), new WpdStorageProvider(bridge),
            new AndroidStorageProvider(android)]);
        coordinator = new(new FileManagerService([], storage), progress, conflicts, storage);
        Put(Target, "old");
    }

    public void Dispose() => local.Dispose();

    [Theory]
    [InlineData(FileTransferKind.Copy)]
    [InlineData(FileTransferKind.Move)]
    public async Task LocalToMtp_OnlyDeletesBackupAfterVerifiedPublication(FileTransferKind operation)
    {
        string source = local.File(Name, "new");
        var events = new List<string>();
        bridge.AfterCopy = path =>
        {
            events.Add("stage");
            Assert.EndsWith(".tmp", path);
            Assert.Equal("old", Read(Target));
        };
        bridge.BeforeRename = (from, to) => events.Add(from == Target ? "backup" : "publish");
        bridge.BeforeDelete = path =>
        {
            events.Add("cleanup");
            Assert.EndsWith(".bak", path);
            Assert.Equal("new", Read(Target));
            Assert.Equal("old", Read(path));
            Assert.True(File.Exists(source));
        };

        var result = await coordinator.TransferAsync([source], Folder, operation);

        Assert.True(result.Success, result.Failure?.ErrorMessage);
        Assert.Equal(1, result.CompletedCount);
        Assert.Equal(["stage", "backup", "publish", "cleanup"], events);
        Assert.Equal(operation == FileTransferKind.Copy, File.Exists(source));
        AssertOnlyTarget("new");
    }

    [Theory]
    [InlineData("copy")]
    [InlineData("corrupt")]
    [InlineData("short")]
    [InlineData("unsupported")]
    [InlineData("publish")]
    [InlineData("backup-lost-ack")]
    [InlineData("publish-lost-ack")]
    [InlineData("cancel-copy")]
    [InlineData("cancel-backup")]
    [InlineData("cancel-publish")]
    public async Task MtpFailure_RestoresOriginalAndKeepsMoveSource(string fault)
    {
        string source = local.File(Name, "new");
        bridge.CorruptCopiedFiles = fault == "corrupt";
        bridge.AfterCopy = path =>
        {
            if(fault == "copy") throw new IOException("No space");
            if(fault == "short") bridge.Content[(Device, path)] = [1];
            if(fault == "cancel-copy") progress.Cancel();
        };
        int renames = 0;
        bridge.BeforeRename = (from, to) =>
        {
            renames++;
            if(fault == "unsupported") throw new NotSupportedException();
            if(fault == "publish" && from.EndsWith(".tmp")) throw new IOException("Publish failed");
        };
        bridge.AfterRename = (from, to) =>
        {
            if(fault == "cancel-backup" && to.EndsWith(".bak") ||
               fault == "cancel-publish" && from.EndsWith(".tmp")) progress.Cancel();
            if(fault == "backup-lost-ack" && to.EndsWith(".bak") ||
               fault == "publish-lost-ack" && from.EndsWith(".tmp")) throw new IOException("Lost acknowledgement");
        };

        var result = await coordinator.TransferAsync([source], Folder, FileTransferKind.Move);

        Assert.False(result.Success);
        Assert.Equal(fault.StartsWith("cancel"), result.Canceled);
        Assert.False(result.HasPartialChanges, result.Failure?.ErrorMessage);
        Assert.Equal(0, result.CompletedCount);
        if(fault is "copy" or "short" or "corrupt" or "cancel-copy") Assert.Equal(0, renames);
        Assert.Equal("new", File.ReadAllText(source));
        AssertOnlyTarget("old");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedRollback_IdentifiesBackupAndPreservesCompetingFile(bool disconnect)
    {
        string source = local.File(Name, "new");
        bridge.AfterRename = (_, to) =>
        {
            if(!to.EndsWith(".bak")) return;
            if(disconnect) bridge.Disconnected = true;
            else Put(Target, "unrelated");
        };

        var result = await coordinator.TransferAsync([source], Folder, FileTransferKind.Move,
            synchronizeViewAsync: () => throw new IOException("Refresh failed"));

        Assert.False(result.Success);
        Assert.True(result.HasPartialChanges);
        var backup = Assert.Single(bridge.Content.Keys, key => key.Path.EndsWith(".bak"));
        Assert.Equal("old", Read(backup.Path));
        Assert.Contains(backup.Path, result.Failure!.ErrorMessage);
        Assert.Contains(Target, result.Failure.ErrorMessage);
        Assert.DoesNotContain("mtp://", result.Failure.ErrorMessage);
        Assert.Equal("new", File.ReadAllText(source));
        if(!disconnect) Assert.Equal("unrelated", Read(Target));
    }

    [Fact]
    public async Task ChangedAfterPublication_LeavesNewWriterAndReportsPreviousVersion()
    {
        string source = local.File(Name, "new");
        bridge.AfterRename = (from, to) =>
        {
            if(to == Target && from.EndsWith(".tmp")) Put(Target, "alt");
        };
        var result = await coordinator.TransferAsync([source], Folder, FileTransferKind.Move);

        Assert.False(result.Success);
        Assert.True(result.HasPartialChanges);
        Assert.Equal("alt", Read(Target));
        var backup = Assert.Single(bridge.Content.Keys, key => key.Path.EndsWith(".bak"));
        Assert.Equal("old", Read(backup.Path));
        Assert.Contains(backup.Path, result.Failure!.ErrorMessage);
        Assert.Equal("new", File.ReadAllText(source));
    }

    [Fact]
    public async Task BackupCleanupFailure_ReportsBothVersionsWithoutDeletingSource()
    {
        string source = local.File(Name, "new");
        bridge.BeforeDelete = _ => throw new IOException("Busy");
        var result = await coordinator.TransferAsync([source], Folder, FileTransferKind.Move);
        Assert.False(result.Success);
        Assert.True(result.HasPartialChanges);
        Assert.Equal("new", Read(Target));
        var backup = Assert.Single(bridge.Content.Keys, key => key.Path.EndsWith(".bak"));
        Assert.Equal("old", Read(backup.Path));
        Assert.Contains(backup.Path, result.Failure!.ErrorMessage);
        Assert.Equal("new", File.ReadAllText(source));
    }

    [Fact]
    public async Task RemoteFolderConflict_RefusesReplacementEvenIfResolverForcesIt()
    {
        string source = Directory.CreateDirectory(Path.Combine(local.Path, Name)).FullName;
        bridge.Entries[(Device, Target)] = bridge.Entries[(Device, Target)] with { IsContainer = true };
        var result = await coordinator.TransferAsync([source], Folder, FileTransferKind.Move);
        Assert.False(result.Success);
        Assert.Equal([false], conflicts.Allowed);
        Assert.False(bridge.CopyFromLocalCalled);
        Assert.True(bridge.Entries[(Device, Target)].IsContainer);
        Assert.True(Directory.Exists(source));
    }

    [Fact]
    public async Task MtpTargetChangedDuringUpload_SameLengthAndTimestamp_PreservesChangedFile()
    {
        string source = local.File(Name, "new");
        bridge.AfterCopy = _ => bridge.Content[(Device, Target)] = "alt"u8.ToArray();
        var result = await coordinator.TransferAsync([source], Folder, FileTransferKind.Move);
        Assert.False(result.Success);
        AssertOnlyTarget("alt");
        Assert.Equal("new", File.ReadAllText(source));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeviceMove_DeletesSourceOnlyAfterSuccess(bool sameDevice)
    {
        const string path = "/Source/" + Name;
        string device = sameDevice ? Device : "other-phone";
        Put(path, "new", device);
        bridge.BeforeDelete = deleted =>
        {
            if(deleted == path) AssertOnlyPublishedFile();
        };
        var result = await coordinator.TransferAsync([Mtp(path, device)], Folder, FileTransferKind.Move);
        Assert.True(result.Success, result.Failure?.ErrorMessage);
        AssertOnlyTarget("new");

        void AssertOnlyPublishedFile()
        {
            Assert.Equal("new", Read(Target));
            Assert.DoesNotContain(bridge.Content.Keys, key => key.Path.EndsWith(".tmp") || key.Path.EndsWith(".bak"));
        }
    }

    [Theory]
    [InlineData("success")]
    [InlineData("cancel")]
    [InlineData("corrupt")]
    [InlineData("changed")]
    [InlineData("delete-error")]
    public async Task MtpToLocal_JournalsReplacementBeforeDeletingRemoteSource(string scenario)
    {
        string target = local.File(Name, "local");
        bridge.AfterCopy = path =>
        {
            Assert.Equal("local", File.ReadAllText(target));
            Assert.Contains(LocalOperationJournal.Prefix, path);
            if(scenario == "cancel") progress.Cancel();
            if(scenario == "corrupt") File.WriteAllText(path, "bad");
            if(scenario == "changed")
            {
                File.Move(target, target + ".saved");
                File.WriteAllText(target, "other");
            }
        };
        bridge.BeforeDelete = _ =>
        {
            Assert.Equal("old", File.ReadAllText(target));
            Assert.Empty(Directory.GetDirectories(local.Path));
            if(scenario == "delete-error") throw new IOException("Delete failed");
        };
        var result = await coordinator.TransferAsync([Mtp(Target)], local.Path, FileTransferKind.Move);
        Assert.Equal(scenario == "success", result.Success);
        Assert.Equal(scenario == "cancel", result.Canceled);
        Assert.Equal(scenario is "success" or "delete-error", result.HasPartialChanges);
        Assert.Equal(scenario switch { "success" or "delete-error" => "old", "changed" => "other", _ => "local" },
            File.ReadAllText(target));
        if(scenario == "success") Assert.Empty(bridge.Content);
        else AssertOnlyTarget("old");
        Assert.Empty(Directory.GetDirectories(local.Path));
    }

    [Fact]
    public async Task AndroidToLocal_CanReplaceThroughJournal()
    {
        string target = local.File(Name, "old");
        var result = await coordinator.TransferAsync([AndroidLocatorCodec.Encode(Device, AdbTarget).ToString()],
            local.Path, FileTransferKind.Move);
        Assert.True(result.Success, result.Failure?.ErrorMessage);
        Assert.Equal("new", File.ReadAllText(target));
        Assert.Equal(AdbTarget, android.DeletedObjectId);
        Assert.Empty(Directory.GetDirectories(local.Path));
    }

    [Fact]
    public async Task AdbDestination_RejectsForcedReplaceWithoutNoClobberRename()
    {
        string source = local.File(Name, "new");
        string folder = AndroidLocatorCodec.Encode(Device, AndroidStorageProvider.SharedStorageRoot).ToString();
        var result = await coordinator.TransferAsync([source], folder, FileTransferKind.Move);
        Assert.Equal([false], conflicts.Allowed);
        Assert.False(result.Success);
        Assert.Equal(LocalizationManager.GetString("Explorer.UnsafeReplacement"), result.Failure!.ErrorMessage);
        Assert.Null(android.LastPushedLocalPath);
        Assert.Null(android.DeletedObjectId);
        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task ApplyToAll_RequestsAnotherChoiceForUnsafeConflict()
    {
        string source = local.File(Name, "new"), next = local.File("next.txt", "second");
        Put("/Download/next.txt", "unchanged");
        var key = (Device, "/Download/next.txt");
        bridge.Entries[key] = bridge.Entries[key] with { IsReadOnly = true };
        conflicts.SkipUnsafe = true;
        var result = await coordinator.TransferAsync([source, next], Folder, FileTransferKind.Copy);
        Assert.True(result.Success, result.Failure?.ErrorMessage);
        Assert.Equal([true, false], conflicts.Allowed);
        Assert.Equal(1, result.SkippedCount);
        Assert.Equal("unchanged", Read(key.Item2));
        Assert.Equal("new", Read(Target));
    }

    private static string Mtp(string path, string device = Device) => WpdLocatorCodec.Encode(device, path).ToString();
    private string Read(string path) => System.Text.Encoding.UTF8.GetString(bridge.Content[(Device, path)]);
    private void Put(string path, string text, string device = Device)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);
        bridge.Entries[(device, path)] = new(path, path.Split('/').Last(), false, bytes.Length, DateTime.UtcNow);
        bridge.Content[(device, path)] = bytes;
    }

    private void AssertOnlyTarget(string value)
    {
        Assert.Single(bridge.Entries);
        Assert.Single(bridge.Content);
        Assert.Equal(value, Read(Target));
    }

    private sealed class Conflicts: IFileConflictResolver
    {
        public List<bool> Allowed { get; } = [];
        public bool SkipUnsafe { get; set; }
        public Task<FileConflictDecision> ResolveAsync(string sourcePath, string destinationPath, bool isDirectory,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<FileConflictDecision> ResolveAsync(string sourcePath, string destinationPath, bool isDirectory,
            bool canReplace, CancellationToken cancellationToken)
        {
            Allowed.Add(canReplace);
            return Task.FromResult(new FileConflictDecision(!canReplace && SkipUnsafe
                ? FileConflictAction.Skip : FileConflictAction.Replace, ApplyToAll: true));
        }
    }
}
