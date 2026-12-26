using System.IO.Compression;
using Meitou.Content;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Saving;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Meitou.Game.Administration;

/// <summary>
/// Authenticated save archive download and upload endpoints for the dedicated server dashboard.
/// </summary>
sealed class AdminSaves(Func<bool> isBusy) : IDisposable
{
    #region Download

    /// <summary>
    /// Streams the requested save folder as a <c>.zip</c> archive using a delete-on-close temp file.
    /// </summary>
    internal async Task<IResult> Download(HttpRequest request)
    {
        string? rawName = request.Query["name"].FirstOrDefault();
        if (!TryResolveSlot(rawName, out string slotName, out string folder, out string error))
            return PlainError(StatusCodes.Status400BadRequest, error);

        if (!File.Exists(Path.Combine(folder, SaveFolder.QuickSaveName)))
            return PlainError(StatusCodes.Status404NotFound, "Save not found.");

        string zipPath = Path.Combine(Path.GetTempPath(), $"meitou-save-dl-{Guid.NewGuid():N}.zip");
        try
        {
            await Task.Run(() => ZipFile.CreateFromDirectory(folder, zipPath, CompressionLevel.Optimal, includeBaseDirectory: true));
            var stream = OpenDeleteOnClose(zipPath);
            string downloadName = slotName.Replace('/', '_') + ".zip";
            return Results.Stream(stream, "application/zip", downloadName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DeleteQuietly(zipPath, directory: false);
            return PlainError(StatusCodes.Status409Conflict, "Save is unavailable right now. Try again.");
        }
        catch
        {
            DeleteQuietly(zipPath, directory: false);
            throw;
        }
    }

    /// <summary>
    /// Opens <paramref name="path"/> for streaming reads and deletes it automatically when the response finishes or aborts.
    /// </summary>
    static FileStream OpenDeleteOnClose(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);

    #endregion

    #region Upload

    /// <summary>
    /// Maximum accepted compressed <c>.zip</c> upload size (512 MiB).
    /// </summary>
    internal const long MaxUploadBytes = 512L * 1024 * 1024;

    /// <summary>
    /// Maximum total uncompressed size accepted while extracting an uploaded save archive (2 GiB).
    /// </summary>
    const long MaxExtractedBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>
    /// Maximum number of files accepted inside an uploaded save archive.
    /// </summary>
    const int MaxEntries = 50_000;

    /// <summary>
    /// Claim marker matching <c>SaveWriter</c>'s staging folder convention so interrupted uploads are ignored and cleaned up.
    /// </summary>
    const string ClaimFile = ".meitou-claim";

    /// <summary>
    /// Copy buffer size used when streaming uploads and extracting archive entries.
    /// </summary>
    const int CopyBufferSize = 81920;

    /// <summary>
    /// Allows at most one save upload at a time to bound temp disk use and serialize target swaps.
    /// </summary>
    readonly SemaphoreSlim _uploadLock = new(1, 1);

    /// <summary>
    /// Accepts a raw <c>.zip</c> save archive, validates it, extracts to a staging folder, and atomically installs it into the save root.
    /// </summary>
    internal async Task<IResult> Upload(HttpRequest request)
    {
        if (request.Headers["X-Meitou"] != "admin")
            return PlainError(StatusCodes.Status400BadRequest, "Missing X-Meitou header.");

        if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = MaxUploadBytes;

        string? rawName = request.Query["name"].FirstOrDefault();
        if (!TryResolveSlot(rawName, out string slotName, out string target, out string error))
            return PlainError(StatusCodes.Status400BadRequest, error);

        bool overwrite = ParseOverwrite(request.Query["overwrite"].FirstOrDefault());
        if (request.ContentLength is > MaxUploadBytes)
            return PlainError(StatusCodes.Status413PayloadTooLarge, "Upload exceeds the 512 MB limit.");

        if (!await _uploadLock.WaitAsync(0))
            return PlainError(StatusCodes.Status409Conflict, "Another save upload is already in progress.");

        string? tempZip = null;
        string? stageDir = null;
        FileStream? claim = null;
        try
        {
            if (CheckTarget(target, overwrite) is { } preCheckError) return preCheckError;

            tempZip = Path.Combine(Path.GetTempPath(), $"meitou-save-ul-{Guid.NewGuid():N}.zip");
            if (!await CopyToTempZip(request, tempZip))
                return PlainError(StatusCodes.Status413PayloadTooLarge, "Upload exceeds the 512 MB limit.");

            string parent = Path.GetDirectoryName(target)!;
            Directory.CreateDirectory(parent);
            (stageDir, claim) = CreateStageFolder(parent);

            await Task.Run(() => ExtractAndValidate(tempZip, stageDir));

            File.Delete(Path.Combine(stageDir, ClaimFile));
            await claim.DisposeAsync();
            claim = null;

            if (CheckTarget(target, overwrite) is { } postCheckError) return postCheckError;

            InstallDirectory(stageDir, target);
            stageDir = null;
            return Results.Text($"uploaded {slotName}", "text/plain");
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return PlainError(StatusCodes.Status413PayloadTooLarge, "Upload exceeds the 512 MB limit.");
        }
        catch (InvalidDataException ex)
        {
            return PlainError(StatusCodes.Status400BadRequest, ex.Message);
        }
        catch (OperationCanceledException)
        {
            return PlainError(StatusCodes.Status400BadRequest, "Upload was cancelled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return PlainError(StatusCodes.Status500InternalServerError, $"Could not install save: {ex.Message}");
        }
        finally
        {
            if (claim is not null) await claim.DisposeAsync();
            if (stageDir is not null) DeleteQuietly(stageDir, directory: true);
            if (tempZip is not null) DeleteQuietly(tempZip, directory: false);
            _uploadLock.Release();
        }
    }

    /// <summary>
    /// Rejects conflicting targets or overwrites attempted while a save or load is running.
    /// </summary>
    IResult? CheckTarget(string target, bool overwrite)
    {
        if (!Directory.Exists(target)) return null;

        if (!File.Exists(Path.Combine(target, SaveFolder.QuickSaveName)))
            return PlainError(StatusCodes.Status409Conflict, "That folder already exists and is not a save slot.");

        if (!overwrite) return PlainError(StatusCodes.Status409Conflict, "A save with that name already exists.");

        if (isBusy()) return PlainError(StatusCodes.Status409Conflict, "A save or load is in progress. Try again in a moment.");

        return null;
    }

    /// <summary>
    /// Copies the request body to <paramref name="zipPath"/>, returning false when it exceeds <see cref="MaxUploadBytes"/>.
    /// </summary>
    static async Task<bool> CopyToTempZip(HttpRequest request, string zipPath)
    {
        var cancel = request.HttpContext.RequestAborted;
        var buffer = new byte[CopyBufferSize];
        long total = 0;

        await using var file = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true);
        int read;
        while ((read = await request.Body.ReadAsync(buffer, cancel)) > 0)
        {
            total += read;
            if (total > MaxUploadBytes) return false;

            await file.WriteAsync(buffer.AsMemory(0, read), cancel);
        }

        return true;
    }

    /// <summary>
    /// Extracts <paramref name="zipPath"/> safely into <paramref name="stageDir"/> and verifies its <c>quick.save</c> parses cleanly.
    /// </summary>
    static void ExtractAndValidate(string zipPath, string stageDir)
    {
        string fullStage = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stageDir)) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(zipPath);
        var entries = CollectEntries(archive);
        string prefix = FindRootPrefix(entries);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        string? quickSavePath = null;

        foreach (var (entry, normalizedPath) in entries)
        {
            if (prefix.Length > 0 && !normalizedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Zip archive must contain quick.save at the root or inside a single top-level folder.");

            string relative = normalizedPath[prefix.Length..];
            if (relative.Length == 0 || IsIgnoredEntry(relative)) continue;

            if (relative.Equals(SaveFolder.QuickSaveName, StringComparison.OrdinalIgnoreCase))
                relative = SaveFolder.QuickSaveName;

            if (relative.Equals(ClaimFile, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Zip archive contains a reserved file name.");

            if (!seen.Add(relative))
                throw new InvalidDataException($"Zip archive contains a duplicate entry: {relative}.");

            string destination = Path.GetFullPath(Path.Combine(fullStage, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!destination.StartsWith(fullStage, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Zip archive contains an invalid path.");

            ExtractEntry(entry, destination, ref totalBytes);
            if (relative.Equals(SaveFolder.QuickSaveName, StringComparison.Ordinal)) quickSavePath = destination;
        }

        if (quickSavePath is null || !File.Exists(quickSavePath))
            throw new InvalidDataException("Zip archive must contain quick.save.");

        ValidateQuickSave(quickSavePath);
    }

    /// <summary>
    /// Collects non-directory, non-metadata entries with validated normalized paths.
    /// </summary>
    static List<(ZipArchiveEntry Entry, string RelativePath)> CollectEntries(ZipArchive archive)
    {
        var entries = new List<(ZipArchiveEntry Entry, string RelativePath)>();
        foreach (var entry in archive.Entries)
        {
            if (IsSymlink(entry))
                throw new InvalidDataException("Zip archive must not contain symbolic links.");

            string normalized = NormalizeEntryPath(entry.FullName);
            if (normalized.Length == 0 || normalized.EndsWith('/') || IsIgnoredEntry(normalized)) continue;

            entries.Add((entry, normalized));
            if (entries.Count > MaxEntries)
                throw new InvalidDataException($"Zip archive contains more than {MaxEntries} files.");
        }

        if (entries.Count == 0)
            throw new InvalidDataException("Zip archive is empty.");

        return entries;
    }

    /// <summary>
    /// Detects whether <c>quick.save</c> sits at the archive root or inside a single wrapping directory.
    /// </summary>
    static string FindRootPrefix(List<(ZipArchiveEntry Entry, string RelativePath)> entries)
    {
        if (entries.Any(e => e.RelativePath.Equals(SaveFolder.QuickSaveName, StringComparison.OrdinalIgnoreCase)))
            return "";

        string? topFolder = null;
        bool hasQuickSave = false;
        foreach (var (_, path) in entries)
        {
            int slash = path.IndexOf('/');
            if (slash <= 0)
                throw new InvalidDataException("Zip archive must contain quick.save at the root or inside a single top-level folder.");

            string folder = path[..slash];
            if (topFolder is null) topFolder = folder;
            else if (!topFolder.Equals(folder, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Zip archive must contain quick.save at the root or inside a single top-level folder.");

            string rest = path[(slash + 1)..];
            if (rest.Equals(SaveFolder.QuickSaveName, StringComparison.OrdinalIgnoreCase)) hasQuickSave = true;
        }

        if (!hasQuickSave || topFolder is null)
            throw new InvalidDataException("Zip archive must contain quick.save at the root or inside a single top-level folder.");

        return topFolder + "/";
    }

    /// <summary>
    /// Normalizes archive separators and rejects absolute paths, drive letters, parent segments, and control characters.
    /// </summary>
    static string NormalizeEntryPath(string raw)
    {
        string path = raw.Replace('\\', '/');
        if (path.StartsWith('/') || path.Contains(':') || path.Any(char.IsControl))
            throw new InvalidDataException($"Zip archive contains an invalid path: {raw}.");

        foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part is "." or "..")
                throw new InvalidDataException($"Zip archive contains an invalid path: {raw}.");
        }

        return path;
    }

    /// <summary>
    /// Whether <paramref name="path"/> is macOS or Windows Explorer metadata that should be skipped.
    /// </summary>
    static bool IsIgnoredEntry(string path)
    {
        if (path.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)) return true;

        string fileName = path[(path.LastIndexOf('/') + 1)..];
        return fileName.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether <paramref name="entry"/> declares a POSIX symbolic link mode.
    /// </summary>
    static bool IsSymlink(ZipArchiveEntry entry)
    {
        uint unixMode = ((uint)entry.ExternalAttributes >> 16) & 0xF000u;
        return unixMode == 0xA000u;
    }

    /// <summary>
    /// Extracts one archive entry to <paramref name="destination"/> while enforcing <see cref="MaxExtractedBytes"/> on actual written bytes.
    /// </summary>
    static void ExtractEntry(ZipArchiveEntry entry, string destination, ref long totalBytes)
    {
        string? directory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var buffer = new byte[CopyBufferSize];
        using var input = entry.Open();
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize);
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            totalBytes += read;
            if (totalBytes > MaxExtractedBytes)
                throw new InvalidDataException("Extracted save exceeds the 2 GB limit.");

            output.Write(buffer, 0, read);
        }
    }

    /// <summary>
    /// Ensures the uploaded <c>quick.save</c> is a valid Kenshi/Meitou save file before committing it.
    /// </summary>
    static void ValidateQuickSave(string quickSavePath)
    {
        try
        {
            _ = SaveFile.ReadFile(quickSavePath);
        }
        catch (Exception ex) when (ex is FcsFormatException or IOException or InvalidDataException)
        {
            throw new InvalidDataException($"Invalid quick.save: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Atomically replaces <paramref name="target"/> with <paramref name="work"/>, rolling back if the move fails.
    /// </summary>
    static void InstallDirectory(string work, string target)
    {
        string? old = null;
        try
        {
            if (Directory.Exists(target))
            {
                old = target + ".old";
                if (Directory.Exists(old)) Directory.Delete(old, recursive: true);
                Directory.Move(target, old);
            }

            Directory.Move(work, target);
        }
        catch
        {
            if (old is not null && !Directory.Exists(target) && Directory.Exists(old)) Directory.Move(old, target);
            throw;
        }

        if (old is not null) DeleteQuietly(old, directory: true);
    }

    /// <summary>
    /// Creates a claimed staging folder named <c>_current-upload-*</c> beside the destination slot.
    /// </summary>
    static (string Work, FileStream Claim) CreateStageFolder(string parent)
    {
        string work = Path.Combine(parent, $"_current-upload-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        var claim = new FileStream(Path.Combine(work, ClaimFile), FileMode.CreateNew, FileAccess.Write, FileShare.Delete);
        return (work, claim);
    }

    /// <summary>
    /// Parses the <c>overwrite</c> query parameter (<c>1</c> or <c>true</c>).
    /// </summary>
    static bool ParseOverwrite(string? value) =>
        string.Equals(value, "1", StringComparison.Ordinal)
        || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Removes a temp file or directory without masking the primary error.
    /// </summary>
    static void DeleteQuietly(string path, bool directory)
    {
        try
        {
            if (directory && Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else if (!directory && File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _uploadLock.Dispose();

    #endregion

    #region Slot validation

    /// <summary>
    /// Resolves and validates a relative save slot name under <see cref="QuickSave.DefaultRoot"/>.
    /// </summary>
    static bool TryResolveSlot(string? rawName, out string slotName, out string folder, out string error)
    {
        slotName = "";
        folder = "";
        error = "";

        if (string.IsNullOrWhiteSpace(rawName))
        {
            error = "Save name cannot be empty.";
            return false;
        }

        string normalized = rawName.Replace('\\', '/');
        string[] parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Length > SaveModList.MaxGroupDepth + 1)
        {
            error = "Save name is invalid or nested too deeply.";
            return false;
        }

        foreach (string part in parts)
        {
            if (part.StartsWith('.') || SaveCatalog.IsTempDirectory(part))
            {
                error = "Save name cannot start with a dot or use a temporary folder name.";
                return false;
            }
        }

        try
        {
            string root = Path.GetFullPath(QuickSave.DefaultRoot);
            folder = SaveCatalog.SlotFolder(root, normalized);
            if (HasSaveAncestor(root, folder))
            {
                error = "Save name cannot be placed inside another save slot.";
                return false;
            }

            slotName = string.Join('/', parts);
            return true;
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Whether any parent directory strictly between <paramref name="root"/> and <paramref name="target"/> already holds <c>quick.save</c>.
    /// </summary>
    static bool HasSaveAncestor(string root, string target)
    {
        string normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(target)));
        while (!string.IsNullOrEmpty(parent) && !string.Equals(parent, normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            if (!SaveCatalog.IsUnder(normalizedRoot, parent)) break;
            if (File.Exists(Path.Combine(parent, SaveFolder.QuickSaveName))) return true;

            parent = Path.GetDirectoryName(parent);
        }

        return false;
    }

    /// <summary>
    /// Returns a plain-text HTTP error response without JSON quoting.
    /// </summary>
    static IResult PlainError(int statusCode, string message) => Results.Text(message, "text/plain", statusCode: statusCode);

    #endregion
}
