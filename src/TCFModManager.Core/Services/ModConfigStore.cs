using System.Text;
using System.Text.Json;

namespace TCFModManager.Core.Services;

// What happened to a save. Anything other than Saved left the file on disk exactly as it was.
public enum ModConfigSaveOutcome
{
    Saved,

    // The file changed on disk after it was loaded here. Refused rather than written, so an edit
    // made in a text editor (or by the game itself) isn't silently thrown away.
    ChangedOnDisk,

    // The text isn't valid for the file's format, so writing it would leave the mod unable to read
    // its own settings.
    Invalid,

    // The file as it stood couldn't be copied aside first, so it was not written (D20). Error carries
    // the operating system's reason.
    BackupFailed,

    Failed,
}

// A config file as it was read: its text, the write time it had at the time, and whether it carried
// a byte order mark, so a save can put back exactly the same shape of file.
public sealed record ModConfigDocument(string Text, DateTime LastWriteUtc, bool HasByteOrderMark);

// What makes a config's text unfit to write: Empty, or where it stopped being JSON (counted from 1,
// null when the parser didn't say) and the parser's message. Worded by the app's ConfigProblems.
public sealed record ModConfigFault(bool IsEmpty, long? Line = null, long? Position = null, string? Detail = null)
{
    public static ModConfigFault Empty { get; } = new(IsEmpty: true);
}

// Error is the operating system's message, for a save it refused.
public sealed record ModConfigSaveResult(
    ModConfigSaveOutcome Outcome,
    ModConfigDocument? Saved = null,
    string? BackupPath = null,
    string? Error = null,
    ModConfigFault? Fault = null)
{
    public bool Succeeded => Outcome == ModConfigSaveOutcome.Saved;
}

//
// Reads and writes mod config files.
//
// Three things stand between an edit and the file, in this order: the text has to be valid for its
// format, the file has to still be the one that was loaded, and the old contents have to be safely
// copied aside first. Only then is anything written. Nothing here ever deletes a file.
//
public static class ModConfigStore
{
    //
    // Folder holding a copy of every config file taken before it was overwritten.
    //
    // Kept in the app's own Data folder rather than in the SPT install: this is the app's working
    // data, not the game's, and scattering folders through someone's install is how a mod manager
    // makes a mess of it. Being outside the install is also why it is neither dot-prefixed nor
    // hidden the way ".tcfmm-work" and ".tcfmm-duplicates" are - those exist to stay out of SPT's
    // way, whereas the whole point of a backup is being able to find it.
    //
    public const string BackupFolderName = "configBackups";

    // Where the backups actually go: "<app>\Data\configBackups".
    public static string BackupDirectory => Path.Combine(AppPaths.DataDirectory, BackupFolderName);

    // How that folder is named to the user - short enough for a status line.
    public static string BackupDisplayPath => $"Data\\{BackupFolderName}";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    //
    // Reads a config file. Read as bytes rather than through File.ReadAllText so a byte order mark
    // can be noticed and put back on save - BepInEx writes its .cfg files without one, and rewriting
    // a file with one added is a change to a file the user didn't ask to change.
    //
    public static ModConfigDocument Load(string path)
    {
        var bytes = File.ReadAllBytes(path);

        var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var text = Utf8NoBom.GetString(hasBom ? bytes.AsSpan(3) : bytes);

        return new ModConfigDocument(text, File.GetLastWriteTimeUtc(path), hasBom);
    }

    //
    // Writes <paramref name="text"/> over the file <paramref name="loaded"/> came from, backing up
    // what was there first.
    //
    // <param name="loaded">What Load returned. Carries the write time the save is checked against
    // and the byte order mark to reproduce.</param>
    // <param name="overwriteChangesOnDisk">Set once the user has been told the file changed
    // underneath them and has chosen to overwrite it anyway.</param>
    //
    public static ModConfigSaveResult Save(
        string installPath,
        string path,
        string text,
        ModConfigDocument loaded,
        DateTimeOffset timestamp,
        bool overwriteChangesOnDisk = false)
    {
        if (ValidateFor(path, text) is { } fault)
            return new ModConfigSaveResult(ModConfigSaveOutcome.Invalid, Fault: fault);

        try
        {
            if (!overwriteChangesOnDisk && File.Exists(path) && File.GetLastWriteTimeUtc(path) != loaded.LastWriteUtc)
                return new ModConfigSaveResult(ModConfigSaveOutcome.ChangedOnDisk);

            //
            // No copy, no write: the backup is what makes a save undoable, so a save that can't make one
            // is refused rather than made without it (D20 - reverses the earlier rule that a failed
            // backup never stopped the save).
            //
            if (!TryBackup(installPath, path, timestamp, out var backup, out var backupError))
            {
                return new ModConfigSaveResult(ModConfigSaveOutcome.BackupFailed, null, null, backupError);
            }

            // Written beside the file and renamed over it, so an interrupted save leaves the old file whole.
            SafeFile.WriteText(path, text, encoding: loaded.HasByteOrderMark ? Utf8WithBom : Utf8NoBom);

            AppLog.Info("Configs", $"saved {Path.GetFileName(path)}{(backup is null ? "" : $" (backup: {backup})")}");

            return new ModConfigSaveResult(
                ModConfigSaveOutcome.Saved,
                loaded with { Text = text, LastWriteUtc = File.GetLastWriteTimeUtc(path) },
                backup,
                null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            AppLog.Warn("Configs", $"couldn't save {path}: {ex.Message}");
            return new ModConfigSaveResult(ModConfigSaveOutcome.Failed, null, null, ex.Message);
        }
    }

    //
    // Copies the file as it currently stands into the backup folder, keeping its path relative to
    // the install so a whole timestamped folder can be copied back over an SPT install to undo a
    // round of edits. Returns null when there was nothing to copy.
    //
    // Save refuses to write when this fails (D20); the reload path uses it as a courtesy and carries on.
    //
    public static string? Backup(string installPath, string path, DateTimeOffset timestamp) =>
        TryBackup(installPath, path, timestamp, out var destination, out _) ? destination : null;

    //
    // True when the file was copied aside, or when there is no file yet and so nothing to keep.
    // A backup taken in the same second as an earlier one gets its own name rather than replacing it.
    //
    public static bool TryBackup(
        string installPath, string path, DateTimeOffset timestamp, out string? destination, out string? error)
    {
        destination = null;
        error = null;

        if (!File.Exists(path)) return true;

        try
        {
            // The path inside the backup stays relative to the SPT install even though the backup
            // itself lives with the app, so a timestamped folder can still be copied straight back
            // over an install to undo a round of edits.
            var relative = RelativeForBackup(installPath, path);
            var stamp = $"{timestamp.ToLocalTime():yyyyMMdd-HHmmss}";
            var target = Path.Combine(BackupDirectory, stamp, relative);

            for (var n = 2; File.Exists(target); n++)
                target = Path.Combine(BackupDirectory, $"{stamp}-{n}", relative);

            var directory = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            File.Copy(path, target, overwrite: false);

            destination = target;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            AppLog.Warn("Configs", $"couldn't back up {path}: {ex.Message}");
            error = ex.Message;
            return false;
        }
    }

    //
    // Null when the text is fine to write, otherwise why it isn't. A .json5 file is not checked:
    // JSON5 allows unquoted keys and single-quoted strings, which no JSON reader here accepts, so a
    // check would refuse every file the mod itself reads happily.
    //
    public static ModConfigFault? ValidateFor(string path, string text) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".cfg" => null,
            ".json5" => string.IsNullOrWhiteSpace(text) ? ModConfigFault.Empty : null,
            _ => ValidateJson(text),
        };

    //
    // Null when the text parses as JSON, otherwise where it stopped making sense.
    //
    // Comments and trailing commas are accepted, because a large share of SPT server mods ship
    // JSON5/JSONC configs full of both - rejecting a file the mod itself reads happily would be this
    // editor being wrong about the file rather than the file being wrong.
    //
    public static ModConfigFault? ValidateJson(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return ModConfigFault.Empty;

        try
        {
            using var _ = JsonDocument.Parse(
                text,
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

            return null;
        }
        catch (JsonException ex)
        {
            return new ModConfigFault(
                IsEmpty: false,
                ex.LineNumber + 1,
                ex.LineNumber is null ? null : (ex.BytePositionInLine ?? 0) + 1,
                Shorten(ex.Message));
        }
    }

    // System.Text.Json appends its own position record to the message, which is already being said
    // more readably by the caller above.
    private static string Shorten(string message)
    {
        var index = message.IndexOf(" LineNumber:", StringComparison.Ordinal);
        return index < 0 ? message : message[..index].Trim();
    }

    // The config file's path relative to the install, or just its name when it sits outside one.
    private static string RelativeForBackup(string installPath, string path)
    {
        var relative = Path.GetRelativePath(installPath, path);

        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)
            ? Path.GetFileName(path)
            : relative;
    }

}
