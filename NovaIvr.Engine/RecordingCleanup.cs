using NovaIvr.Telephony;

namespace NovaIvr.Engine;

/// <summary>Result of one recordings-retention pass.</summary>
public sealed class RecordingCleanupResult
{
    public int FilesDeleted;
    public int FoldersRemoved;
    public long BytesFreed;
    public int Errors;
    public int SkippedActive;
    public long TotalSizeBytes;
}

/// <summary>
/// Deletes old recordings under the recordings root. Safe by construction: full paths are
/// resolved and checked for containment, reparse points are skipped, and only .wav/.part
/// files and empty call folders are ever removed.
/// </summary>
public static class RecordingCleanup
{
    public static string ResolveRecordingsRoot(string recordingsFolder)
    {
        if (Path.IsPathRooted(recordingsFolder))
        {
            return Path.GetFullPath(recordingsFolder);
        }

        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, recordingsFolder));
    }

    public static RecordingCleanupResult RunPass(
        string root,
        IRecordingActivityTracker tracker,
        int retentionDays,
        DateTimeOffset now,
        bool dryRun,
        CancellationToken cancellationToken)
    {
        var result = new RecordingCleanupResult();
        var fullRoot = Path.GetFullPath(root);

        if (retentionDays <= 0)
        {
            return result;
        }

        if (!Directory.Exists(fullRoot))
        {
            return result;
        }

        var rootWithSeparator = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;

        bool IsInside(string path)
        {
            var full = Path.GetFullPath(path);
            return full.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase)
                   && !string.Equals(full, fullRoot, StringComparison.OrdinalIgnoreCase);
        }

        bool IsReparse(string path)
        {
            try
            {
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch
            {
                return true;
            }
        }

        var fileCutoff = now.UtcDateTime.AddDays(-retentionDays);
        var safetyCutoff = now.UtcDateTime.AddHours(-24);
        var folderCutoff = fileCutoff < safetyCutoff ? fileCutoff : safetyCutoff;

        // Collect directories, skipping reparse-point directories entirely.
        var allDirs = new List<string>();
        var initiallyEmpty = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>();
        stack.Push(fullRoot);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!string.Equals(current, fullRoot, StringComparison.OrdinalIgnoreCase)
                && IsReparse(current))
            {
                continue;
            }

            allDirs.Add(current);
            try
            {
                if (Directory.GetFiles(current).Length == 0 && Directory.GetDirectories(current).Length == 0)
                {
                    initiallyEmpty.Add(current);
                }
            }
            catch
            {
            }

            try
            {
                foreach (var sub in Directory.EnumerateDirectories(current))
                {
                    if (IsReparse(sub))
                    {
                        continue;
                    }

                    stack.Push(sub);
                }
            }
            catch
            {
            }
        }

        var dirsEmptiedThisPass = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Walk files.
        foreach (var dir in allDirs)
        {
            if (IsReparse(dir) && !string.Equals(dir, fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(dir);
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (IsReparse(file))
                {
                    continue;
                }

                var extension = Path.GetExtension(file);
                if (!string.Equals(extension, ".wav", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(extension, ".part", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!IsInside(file))
                {
                    continue;
                }

                FileInfo info;
                try
                {
                    info = new FileInfo(file);
                }
                catch
                {
                    result.Errors++;
                    continue;
                }

                if (info.LastWriteTimeUtc >= fileCutoff || info.LastWriteTimeUtc >= safetyCutoff)
                {
                    continue;
                }

                if (tracker.IsActive(file))
                {
                    result.SkippedActive++;
                    continue;
                }

                if (dryRun)
                {
                    result.FilesDeleted++;
                    result.TotalSizeBytes += info.Length;
                    continue;
                }

                // Check active again immediately before delete.
                if (tracker.IsActive(file))
                {
                    result.SkippedActive++;
                    continue;
                }

                try
                {
                    var length = info.Length;
                    File.Delete(file);
                    result.FilesDeleted++;
                    result.BytesFreed += length;
                    var parent = Path.GetDirectoryName(file);
                    if (!string.IsNullOrEmpty(parent))
                    {
                        dirsEmptiedThisPass.Add(parent!);
                    }
                }
                catch
                {
                    result.Errors++;
                }
            }
        }

        // Remove empty folders.
        // Case (i): folders that became empty this pass.
        var toProcess = new HashSet<string>(dirsEmptiedThisPass, StringComparer.OrdinalIgnoreCase);
        // Case (ii): folders already empty at start and old enough.
        foreach (var d in initiallyEmpty)
        {
            if (!string.Equals(d, fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var di = new DirectoryInfo(d);
                    if (di.LastWriteTimeUtc < folderCutoff)
                    {
                        toProcess.Add(d);
                    }
                }
                catch
                {
                }
            }
        }

        // Process deepest first.
        var ordered = toProcess
            .Where(d => !string.Equals(d, fullRoot, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(d => d.Length)
            .ToList();

        foreach (var dir in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = dir;
            while (!string.Equals(current, fullRoot, StringComparison.OrdinalIgnoreCase)
                   && Directory.Exists(current))
            {
                if (IsReparse(current))
                {
                    break;
                }

                if (!IsInside(current))
                {
                    break;
                }

                try
                {
                    Directory.Delete(current, false);
                    result.FoldersRemoved++;
                }
                catch
                {
                    break;
                }

                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                current = parent!;
            }
        }

        return result;
    }

    public static Task<RecordingCleanupResult> RunPassAsync(
        string root,
        IRecordingActivityTracker tracker,
        int retentionDays,
        DateTimeOffset now,
        bool dryRun,
        CancellationToken cancellationToken)
    {
        return Task.Run(() => RunPass(root, tracker, retentionDays, now, dryRun, cancellationToken), cancellationToken);
    }
}