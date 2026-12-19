using System.Text;
using DKRandomizeAIImagePromptGenerator.Data;
using DKRandomizeAIImagePromptGenerator.Models;

namespace DKRandomizeAIImagePromptGenerator.Services;

public enum PromptImportConflictMode
{
    Fail,
    Overwrite,
    Rename
}

public sealed record PromptImportPreview(
    string SourcePath,
    string Title,
    string? ImageSourcePath);

public sealed record PromptImportContentPreview(
    string SourcePath,
    string Title,
    string? ImageSourcePath,
    string PositivePrompt,
    string NegativePrompt,
    ForgeRegion[] ForgeRegions);

public sealed record PromptImportPlan(
    string SourcePath,
    string RelativePath,
    string? Project,
    string Title,
    string? ImagePath,
    bool AutoNumber,
    PromptDuplicateMatch? Match = null,
    string? Error = null)
{
    public bool CanImport => Error is null && Match is not { IsExact: true };
}

public sealed class PromptImportService
{
    private static readonly string[] SupportedImageExtensions =
    [
        ".png",
        ".webp",
        ".jpg",
        ".jpeg",
        ".bmp"
    ];

    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly PromptRepository _prompts;
    private readonly ImageStorageService _images;

    public PromptImportService(
        PromptRepository prompts,
        ImageStorageService images)
    {
        _prompts = prompts;
        _images = images;
    }

    public Task<IReadOnlyList<PromptImportPlan>> PreviewFolderAsync(
        string root, bool recursive, PromptCategory category)
    {
        var files = Directory.EnumerateFiles(root, "*", new EnumerationOptions
        {
            RecurseSubdirectories = recursive,
            AttributesToSkip = recursive ? FileAttributes.ReparsePoint : 0,
            IgnoreInaccessible = false
        }).Where(path => Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase));
        return PreviewAsync(files, category, root, recursive);
    }

    public async Task<IReadOnlyList<PromptImportPlan>> PreviewAsync(
        IEnumerable<string> files, PromptCategory category, string? root = null, bool recursive = false)
    {
        var pool = (await _prompts.SearchAsync(category)).ToList();
        var duplicates = new PromptDuplicateService();
        var result = new List<PromptImportPlan>();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = files.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => (Path: path, Relative: root is null ? Path.GetFileName(path) : Path.GetRelativePath(root, path)))
            .OrderBy(file => file.Relative, recursive ? StringComparer.OrdinalIgnoreCase : StringComparer.CurrentCultureIgnoreCase);
        foreach (var (path, relative) in paths)
        {
            var separator = relative.IndexOf(Path.DirectorySeparatorChar);
            var project = recursive && separator > 0 ? relative[..separator].Trim() : null;
            try
            {
                if (Path.GetFileName(path).Equals("review.txt", StringComparison.OrdinalIgnoreCase))
                {
                    using var reader = File.OpenText(path);
                    var first = await reader.ReadLineAsync();
                    if (first is not null && (first.StartsWith("# 검토 목록 (선택 해제 항목 포함)", StringComparison.Ordinal)
                        || first.StartsWith("# 검토 필요 목록 (", StringComparison.Ordinal))) continue;
                }

                var preview = await InspectContentAsync(path);
                var candidate = new PromptItem
                {
                    Title = preview.Title,
                    Category = category,
                    SourceProject = project,
                    PositivePrompt = preview.PositivePrompt,
                    NegativePrompt = preview.NegativePrompt,
                    ForgeRegions = category == PromptCategory.Additional ? preview.ForgeRegions : []
                };

                // Exclusion is scoped to the source project, never to an editable tag.
                var scope = project is null ? pool.AsEnumerable() : pool.Where(item =>
                    string.Equals(item.SourceProject, project, StringComparison.OrdinalIgnoreCase));
                var match = duplicates.FindBestMatch(candidate.PositivePrompt, candidate.NegativePrompt,
                    scope, regions: candidate.ForgeRegions);
                if (match is not { IsExact: true })
                {
                    if (recursive)
                    {
                        candidate.Title = await FindAvailableTitleAsync(category, preview.Title, default, reserved);
                        reserved.Add(candidate.Title);
                    }
                    pool.Add(candidate);
                }
                result.Add(new(path, relative, project, candidate.Title, preview.ImageSourcePath, recursive, match));
            }
            catch (Exception ex)
            {
                result.Add(new(path, relative, project, Path.GetFileNameWithoutExtension(path), null,
                    recursive, Error: ex.Message));
            }
        }
        return result;
    }

    public PromptImportPreview Inspect(string sourcePath)
    {
        ValidateSourcePath(sourcePath);

        var title = Path.GetFileNameWithoutExtension(sourcePath).Trim();
        if (title.Length == 0)
        {
            throw new InvalidDataException("파일 이름에서 제목을 가져올 수 없습니다.");
        }

        return new PromptImportPreview(
            sourcePath,
            title,
            FindMatchingImage(sourcePath));
    }

    public async Task<PromptImportContentPreview> InspectContentAsync(
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        var preview = Inspect(sourcePath);
        var parsed = await ParseAsync(sourcePath, cancellationToken);

        return new PromptImportContentPreview(
            preview.SourcePath,
            preview.Title,
            preview.ImageSourcePath,
            parsed.PositivePrompt,
            parsed.NegativePrompt, parsed.ForgeRegions);
    }

    public Task<PromptItem> ImportAsync(
        string sourcePath,
        PromptCategory category,
        CancellationToken cancellationToken = default) =>
        ImportAsync(
            sourcePath,
            category,
            PromptImportConflictMode.Fail,
            cancellationToken);

    public Task<PromptItem> ImportAsync(
        string sourcePath,
        PromptCategory category,
        bool overwriteExisting,
        CancellationToken cancellationToken = default) =>
        ImportAsync(
            sourcePath,
            category,
            overwriteExisting
                ? PromptImportConflictMode.Overwrite
                : PromptImportConflictMode.Fail,
            cancellationToken);

    public Task<PromptItem> ImportAsync(
        string sourcePath,
        PromptCategory category,
        PromptImportConflictMode conflictMode,
        CancellationToken cancellationToken = default) =>
        ImportCoreAsync(sourcePath, category, conflictMode, null, null, cancellationToken);

    public Task<PromptItem> ImportAsync(PromptImportPlan plan, PromptCategory category,
        PromptImportConflictMode conflictMode, CancellationToken cancellationToken = default)
    {
        if (!plan.CanImport) throw new InvalidOperationException("제외된 항목은 가져올 수 없습니다.");
        // Never overwrite a title claimed after the recursive preview.
        return ImportCoreAsync(plan.SourcePath, category,
            plan.AutoNumber ? PromptImportConflictMode.Fail : conflictMode,
            plan.AutoNumber ? plan.Title : null, plan.Project, cancellationToken);
    }

    private async Task<PromptItem> ImportCoreAsync(string sourcePath, PromptCategory category,
        PromptImportConflictMode conflictMode, string? plannedTitle, string? project,
        CancellationToken cancellationToken)
    {
        var preview = Inspect(sourcePath);
        var parsed = await ParseAsync(sourcePath, cancellationToken);
        var targetTitle = plannedTitle ?? preview.Title;
        var existing = await _prompts.GetByTitleAsync(
            category,
            targetTitle,
            cancellationToken);

        if (existing is not null)
        {
            switch (conflictMode)
            {
                case PromptImportConflictMode.Fail:
                    throw new InvalidOperationException(
                        "같은 분류에 동일한 제목의 프롬프트가 이미 존재합니다.");

                case PromptImportConflictMode.Overwrite:
                    break;

                case PromptImportConflictMode.Rename:
                    targetTitle = await FindAvailableTitleAsync(
                        category,
                        preview.Title,
                        cancellationToken);
                    existing = null;
                    break;

                default:
                    throw new ArgumentOutOfRangeException(
                        nameof(conflictMode),
                        conflictMode,
                        "지원하지 않는 가져오기 충돌 처리 방식입니다.");
            }
        }

        string? storedImagePath = null;
        var previousImagePath = existing?.ImagePath;
        PromptItem item;

        try
        {
            if (preview.ImageSourcePath is not null)
            {
                storedImagePath = await _images.ImportAsync(
                    preview.ImageSourcePath,
                    cancellationToken);
            }

            item = existing ?? new PromptItem
            {
                Category = category,
                Title = targetTitle
            };
            item.Title = targetTitle;
            item.PositivePrompt = parsed.PositivePrompt;
            item.NegativePrompt = parsed.NegativePrompt;
            item.ForgeRegions = category == PromptCategory.Additional ? parsed.ForgeRegions : [];
            item.Memo = parsed.Memo;
            item.ImagePath = storedImagePath;
            item.Tags.Clear();
            item.SourceProject = project;
            item.Tags.AddRange(parsed.Tags);
            if (project is not null && !item.Tags.Contains(project, StringComparer.OrdinalIgnoreCase))
                item.Tags.Add(project);

            if (existing is null)
            {
                await _prompts.CreateAsync(item, cancellationToken);
            }
            else
            {
                await _prompts.UpdateAsync(item, cancellationToken);
            }
        }
        catch
        {
            if (storedImagePath is not null)
            {
                try
                {
                    await _images.DeleteIfUnreferencedAsync(
                        storedImagePath,
                        cancellationToken);
                }
                catch
                {
                    // Preserve the original import failure.
                }
            }

            throw;
        }

        if (existing is not null &&
            previousImagePath is not null &&
            !string.Equals(
                previousImagePath,
                storedImagePath,
                StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await _images.DeleteIfUnreferencedAsync(
                    previousImagePath,
                    cancellationToken);
            }
            catch
            {
                // The prompt update succeeded; orphan cleanup can be retried later.
            }
        }

        return item;
    }

    private async Task<string> FindAvailableTitleAsync(
        PromptCategory category,
        string baseTitle,
        CancellationToken cancellationToken,
        HashSet<string>? reserved = null)
    {
        for (var suffix = reserved is null ? 2 : 1; ; suffix++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidate = suffix == 1 ? baseTitle : $"{baseTitle} ({suffix})";
            if (reserved?.Contains(candidate) == true) continue;

            if (!await _prompts.ExistsByTitleAsync(
                    category,
                    candidate,
                    cancellationToken))
            {
                return candidate;
            }
        }
    }

    private static async Task<ParsedPromptFile> ParseAsync(
        string sourcePath,
        CancellationToken cancellationToken)
    {
        string text;

        try
        {
            text = await File.ReadAllTextAsync(
                sourcePath,
                StrictUtf8,
                cancellationToken);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException(
                "텍스트 파일이 UTF-8 형식이 아닙니다.",
                ex);
        }

        var sections = new Dictionary<string, List<string>>(
            StringComparer.OrdinalIgnoreCase)
        {
            ["Positive"] = [],
            ["Negative"] = [],
            ["Forge Couple Advanced"] = [],
            ["Tags"] = [],
            ["Memo"] = []
        };

        string? currentSection = null;
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');

        foreach (var line in normalized.Split('\n'))
        {
            var trimmed = line.Trim();

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                var sectionName = trimmed[1..^1].Trim();
                if (!sections.ContainsKey(sectionName))
                {
                    throw new InvalidDataException(
                        $"지원하지 않는 섹션입니다: [{sectionName}]");
                }

                currentSection = sectionName;
                continue;
            }

            if (currentSection is null)
            {
                if (trimmed.Length == 0)
                {
                    continue;
                }

                throw new InvalidDataException(
                    "내용은 [Positive], [Negative], [Forge Couple Advanced], [Tags], [Memo] 섹션 안에 있어야 합니다.");
            }

            sections[currentSection].Add(line);
        }

        var positive = JoinBlock(sections["Positive"]);
        var negative = JoinBlock(sections["Negative"]);

        if (string.IsNullOrWhiteSpace(positive) &&
            string.IsNullOrWhiteSpace(negative))
        {
            throw new InvalidDataException(
                "Positive 또는 Negative 프롬프트 중 하나는 반드시 있어야 합니다.");
        }

        var tags = sections["Tags"]
            .SelectMany(line => line.Split(
                ',',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(tag => tag.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new ParsedPromptFile(
            positive,
            negative,
            ForgeRegion.Parse(JoinBlock(sections["Forge Couple Advanced"])),
            JoinBlock(sections["Memo"]),
            tags);
    }

    private static string JoinBlock(IEnumerable<string> lines) =>
        string.Join(Environment.NewLine, lines).Trim();

    private static string? FindMatchingImage(string sourcePath)
    {
        var directory = Path.GetDirectoryName(sourcePath);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return null;
        }

        var baseName = Path.GetFileNameWithoutExtension(sourcePath);
        var files = Directory.EnumerateFiles(directory).ToArray();

        foreach (var extension in SupportedImageExtensions)
        {
            var match = files.FirstOrDefault(path =>
                string.Equals(
                    Path.GetFileNameWithoutExtension(path),
                    baseName,
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(
                    Path.GetExtension(path),
                    extension,
                    StringComparison.OrdinalIgnoreCase));

            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private static void ValidateSourcePath(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            throw new FileNotFoundException("텍스트 파일을 찾을 수 없습니다.", sourcePath);
        }

        if (!string.Equals(
                Path.GetExtension(sourcePath),
                ".txt",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("TXT 파일만 가져올 수 있습니다.");
        }
    }

    private sealed record ParsedPromptFile(
        string PositivePrompt,
        string NegativePrompt,
        ForgeRegion[] ForgeRegions,
        string Memo,
        IReadOnlyList<string> Tags);
}
