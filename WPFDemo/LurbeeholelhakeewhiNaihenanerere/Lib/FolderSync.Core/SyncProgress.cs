using VirtualFileExplorer.Core;

namespace FolderSync.Core;

public enum SyncStage { Verify, CreateFolder, Copy, Replace, Delete, RestoreTime, Completed }

public readonly record struct SyncProgress(SyncStage Stage, VirtualPath Path, int Completed, int Total,
    long BytesCopied = 0, long? FileSize = null)
{
    public double FileFraction => FileSize is > 0 ? Math.Clamp((double)BytesCopied / FileSize.Value, 0, 1) : 0;
}
