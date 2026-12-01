using System.IO.Compression;
using System.IO.Hashing;
using System.Text.Json;
using DKRandomizeAIImagePromptGenerator.Models;
using DKRandomizeAIImagePromptGenerator.Data;
using Microsoft.Data.Sqlite;

namespace DKRandomizeAIImagePromptGenerator.Services;

public sealed class BackupService
{
    private readonly AppDataPaths _paths;

    public BackupService(AppDataPaths paths)
    {
        _paths = paths;
    }

    public Task CreateAsync(string destinationPath)
    {
        _paths.EnsureDirectories();
        SqliteConnection.ClearAllPools();

        using var stream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);

        AddFileIfExists(archive, _paths.DatabasePath, "data/prompts.db");
        AddFileIfExists(archive, _paths.SettingsPath, "settings.json");

        if (Directory.Exists(_paths.ImagesDirectory))
        {
            foreach (var imagePath in Directory.EnumerateFiles(_paths.ImagesDirectory))
            {
                archive.CreateEntryFromFile(
                    imagePath,
                    $"images/{Path.GetFileName(imagePath)}",
                    CompressionLevel.Optimal);
            }
        }

        return Task.CompletedTask;
    }

    public async Task RestoreAsync(string sourcePath)
    {
        _paths.EnsureDirectories();
        using var restoreLock = new FileStream(Path.Combine(_paths.RootDirectory, ".restore.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        var staged = AppDataPaths.Create(Path.Combine(_paths.RootDirectory, $".restore-{Guid.NewGuid():N}"));
        var previous = Path.Combine(staged.RootDirectory, "previous");
        var undo = new Stack<Action>();
        try
        {
            staged.EnsureDirectories();
            using (var archive = ZipFile.OpenRead(sourcePath))
            {
                ExtractBackup(archive, staged);
            }
            ValidateDatabase(staged.DatabasePath);
            await new DatabaseService(staged).InitializeAsync();
            SqliteConnection.ClearAllPools();

            // A live journal belongs to the old database and cannot accompany a replacement.
            if (new[] { "-journal", "-wal", "-shm" }.Any(suffix => File.Exists(_paths.DatabasePath + suffix)))
            {
                throw new IOException("사용 중인 데이터베이스를 복원할 수 없습니다. 다른 실행 창을 닫고 다시 시도하세요.");
            }

            Directory.CreateDirectory(previous);
            Replace(staged.DatabasePath, _paths.DatabasePath, File.Exists, File.Move);
            if (File.Exists(staged.SettingsPath))
            {
                Replace(staged.SettingsPath, _paths.SettingsPath, File.Exists, File.Move);
            }
            Replace(staged.ImagesDirectory, _paths.ImagesDirectory, Directory.Exists, Directory.Move);
            undo.Clear();
        }
        catch (Exception restoreError) when (undo.Count > 0)
        {
            var errors = new List<Exception> { restoreError };
            foreach (var reverseMove in undo)
            {
                try { reverseMove(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add(ex); }
            }
            if (errors.Count > 1)
            {
                throw new AggregateException($"복원을 되돌리지 못했습니다. 복구 파일 위치: {previous}", errors);
            }
            undo.Clear();
            throw;
        }
        finally
        {
            if (undo.Count == 0 && Directory.Exists(staged.RootDirectory))
            {
                // A cleanup error must not turn a committed restore into a reported failure.
                try { Directory.Delete(staged.RootDirectory, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        void Replace(string source, string target, Func<string, bool> exists, Action<string, string> move)
        {
            if (exists(target))
            {
                var original = Path.Combine(previous, Path.GetFileName(target));
                move(target, original);
                undo.Push(() => move(original, target));
            }
            move(source, target);
            undo.Push(() => move(target, source));
        }
    }

    private static void ExtractBackup(ZipArchive archive, AppDataPaths staged)
    {
        var database = archive.GetEntry("data/prompts.db")
            ?? throw new InvalidDataException("올바른 DK Prompt Generator 백업이 아닙니다: data/prompts.db가 없습니다.");
        if (database.Length == 0)
        {
            throw new InvalidDataException("백업의 데이터베이스 파일이 비어 있습니다.");
        }
        ExtractVerified(database, staged.DatabasePath);

        if (archive.GetEntry("settings.json") is { } settings)
        {
            ExtractVerified(settings, staged.SettingsPath);
            using var stream = File.OpenRead(staged.SettingsPath);
            JsonSerializer.Deserialize<AppSettings>(stream);
        }

        foreach (var entry in archive.Entries.Where(entry =>
                     entry.FullName.StartsWith("images/", StringComparison.Ordinal) &&
                     !string.IsNullOrWhiteSpace(entry.Name)))
        {
            var name = entry.FullName[(entry.FullName.LastIndexOfAny(['/', '\\']) + 1)..];
            if (name.Length == 0 || name.EndsWith('.') || name.EndsWith(' ') ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new InvalidDataException("백업에 사용할 수 없는 이미지 파일 이름이 있습니다.");
            }
            ExtractVerified(entry, Path.Combine(staged.ImagesDirectory, name));
        }
    }

    private static void ExtractVerified(ZipArchiveEntry entry, string destination)
    {
        entry.ExtractToFile(destination, overwrite: true);
        using var file = File.OpenRead(destination);
        var crc = new Crc32();
        crc.Append(file);
        if (file.Length != entry.Length || crc.GetCurrentHashAsUInt32() != entry.Crc32)
        {
            throw new InvalidDataException($"손상된 백업 항목입니다: {entry.FullName}");
        }
    }

    private static void ValidateDatabase(string path)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA quick_check";
        if (!Equals(command.ExecuteScalar(), "ok"))
        {
            throw new InvalidDataException("백업 데이터베이스가 손상되었습니다.");
        }
        command.CommandText = "SELECT Id, Title FROM PromptItems LIMIT 0";
        command.ExecuteNonQuery();
    }

    private static void AddFileIfExists(
        ZipArchive archive,
        string sourcePath,
        string entryName)
    {
        if (File.Exists(sourcePath))
        {
            archive.CreateEntryFromFile(sourcePath, entryName, CompressionLevel.Optimal);
        }
    }
}
