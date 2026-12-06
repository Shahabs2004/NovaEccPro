using System.Data.Common;
using System.Text;
using NovaCdr.Core.Cdr;
using NovaCdr.Core.Data;

namespace NovaCdr.Core.Import;

public sealed record ImportFolders(string Incoming, string Archive, string Failed);

public sealed record ScanResult(int Imported, int Failed, int Waiting);

/// <summary>
/// Moves files from the incoming folder into storage. A file leaves the folder only after it has
/// been stored (to the archive) or proven bad (to the failed folder). Not safe for concurrent scans.
/// </summary>
public sealed class FolderImporter
{
    private enum Outcome { Imported, Archived, Failed, Waiting, StorageDown }

    private sealed record Sighting(long Length, DateTime LastWriteUtc, DateTimeOffset Since);

    private readonly ImportFolders _folders;
    private readonly Func<string, IReadOnlyList<CdrRecord>, CancellationToken, Task<ImportResult>> _save;
    private readonly TimeSpan _settle;
    private readonly TimeProvider _clock;
    private readonly Dictionary<string, Sighting> _seen = new(StringComparer.Ordinal);

    // Files already stored whose move to the archive failed: only the move is retried.
    private readonly Dictionary<string, Sighting> _stored = new(StringComparer.Ordinal);

    public FolderImporter(
        ImportFolders folders,
        Func<string, IReadOnlyList<CdrRecord>, CancellationToken, Task<ImportResult>> save,
        TimeSpan settle,
        TimeProvider clock)
    {
        _folders = folders;
        _save = save;
        _settle = settle;
        _clock = clock;
    }

    public async Task<ScanResult> ScanOnceAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(_folders.Incoming);
        Directory.CreateDirectory(_folders.Archive);
        Directory.CreateDirectory(_folders.Failed);

        var files = Directory.GetFiles(_folders.Incoming).OrderBy(f => f, StringComparer.Ordinal).ToList();
        foreach (var gone in _seen.Keys.Except(files).ToList())
            _seen.Remove(gone);
        foreach (var gone in _stored.Keys.Except(files).ToList())
            _stored.Remove(gone);

        int imported = 0, failed = 0, waiting = 0;
        var storageDown = false;

        foreach (var path in files)
        {
            ct.ThrowIfCancellationRequested();

            if (!IsSettled(path) || storageDown)
            {
                waiting++;
                continue;
            }

            switch (await ProcessAsync(path, ct))
            {
                case Outcome.Imported: imported++; break;
                case Outcome.Failed: failed++; break;
                case Outcome.Waiting: waiting++; break;
                case Outcome.StorageDown: waiting++; storageDown = true; break;
            }
        }

        return new ScanResult(imported, failed, waiting);
    }

    private bool IsSettled(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return false;

        var now = _clock.GetUtcNow();
        if (!_seen.TryGetValue(path, out var last)
            || last.Length != info.Length
            || last.LastWriteUtc != info.LastWriteTimeUtc)
        {
            last = new Sighting(info.Length, info.LastWriteTimeUtc, now);
            _seen[path] = last;
        }

        return now - last.Since >= _settle;
    }

    private async Task<Outcome> ProcessAsync(string path, CancellationToken ct)
    {
        if (_stored.TryGetValue(path, out var stored) && stored == _seen[path])
            return TryArchive(path) ? Outcome.Imported : Outcome.Waiting;

        var name = Path.GetFileName(path);
        var isCmr = name.StartsWith("cmr_", StringComparison.OrdinalIgnoreCase);
        string text = string.Empty;

        try
        {
            // Exclusive access fails while the sender still has the file open.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            if (!isCmr)
            {
                using var reader = new StreamReader(stream, new UTF8Encoding(false, throwOnInvalidBytes: true), true);
                text = reader.ReadToEnd();
            }
        }
        catch (DecoderFallbackException)
        {
            return Reject(path, "The file is not valid UTF-8 text.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Outcome.Waiting;
        }

        if (isCmr)
            return TryArchive(path) ? Outcome.Archived : Outcome.Waiting;

        try
        {
            var records = CdrParser.Parse(new StringReader(text));
            await _save(name, records, ct);
        }
        catch (Exception ex) when (ex is CdrFormatException or InvalidDataException)
        {
            return Reject(path, ex.Message);
        }
        catch (Exception ex) when (ex is DbException or TimeoutException)
        {
            return Outcome.StorageDown;
        }

        var sighting = _seen[path];
        if (TryArchive(path))
            return Outcome.Imported;

        _stored[path] = sighting;
        return Outcome.Waiting;
    }

    private bool TryArchive(string path)
    {
        var day = _clock.GetUtcNow().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return TryMove(path, Path.Combine(_folders.Archive, day), out _);
    }

    private Outcome Reject(string path, string reason)
    {
        if (!TryMove(path, _folders.Failed, out var target))
            return Outcome.Waiting;

        try
        {
            File.WriteAllText(target + ".error.txt", reason);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file is already set aside; a missing note must not stop the scan.
        }

        return Outcome.Failed;
    }

    /// <summary>Moves without ever overwriting: a taken name gets a number added.</summary>
    private bool TryMove(string path, string folder, out string target)
    {
        target = string.Empty;
        try
        {
            Directory.CreateDirectory(folder);
            var name = Path.GetFileName(path);
            target = Path.Combine(folder, name);
            for (var n = 1; File.Exists(target); n++)
                target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)}.{n}{Path.GetExtension(name)}");

            File.Move(path, target);
            _seen.Remove(path);
            _stored.Remove(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
