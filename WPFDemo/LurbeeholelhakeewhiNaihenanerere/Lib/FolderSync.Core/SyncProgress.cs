namespace FolderSync.Core;

public enum SyncStage { Verify, CreateFolder, Copy, Replace, Delete, RestoreTime, Completed }

public readonly record struct SyncProgress(SyncStage Stage, string Path, int Completed, int Total,
    long BytesCopied = 0, long FileSize = 0);
