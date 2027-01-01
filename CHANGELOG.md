# Changelog

## v1.6.1 — 2027-01-01

- Type a partial tag or pick one from the Prompt Library filter. Both the filter and editor list tags by usage across the entire category and show prompt counts.
- Add existing tags to a new or edited prompt without replacing typed tags or adding case-insensitive duplicates.
- Speed up page navigation and tag searches in large libraries by selecting page IDs before loading prompt bodies and looking up matching tag IDs first.
- Run library searches, thumbnail loading, and duplicate checks for new prompts in the background. Older searches can no longer overwrite newer results.
- Keep the v1.6.0 database format (schema v5).

## v1.5.0 — 2026-12-19

- Save optional Forge Couple Advanced regions with Additional prompts and preview overlapping areas.
- Import tables from the clipboard or TXT files and distinguish prompts with different region layouts.
- Read coordinates and weights in Forge input order, link rows to characters, and copy a separate Forge Positive prompt.
- Save the selected region table with Mixer history. Back up before upgrading to database schema v4.

## v1.4.0 — 2026-12-01

- Draw a random active subset from each Direct selection without losing its order or history state.
- Copy common and individual character Positive/Negative prompts from the Mixer.
- Refresh Mixer data after backup restore and update selected prompt text while preserving manually edited output.
- Confirm unsaved library edits, refresh pagination after changes, and search for literal underscores and percent signs.
- Run cancellable duplicate scans in the background and restrict image cleanup to managed files.

## v1.3.1 — 2026-12-01

- Validate and stage backup contents before restoring, and roll back file replacements if the restore fails.

## v1.3.0 — 2026-10-01

### Added

- Mixer Direct selections can stay registered while individual items are activated or deactivated.
- Random mode can be restricted by multiple tags using AND semantics.
- Mixer selected/result thumbnails can open a larger representative-image preview.

### Changed

- Each Mixer category remembers its Direct-picker search query while the application is running.
- History schema v3 preserves Direct item enabled state and Random tag filters for exact restore.

## v1.2.0 — 2026-09-27

### Added

- Prompt creation now prechecks Positive / Negative content for exact duplicates and 95%+ similar prompts.
- Bulk import now prechecks selected files against existing prompts and the selected batch, excluding exact duplicates and warning on 95%+ similarity.
- Prompt Library now includes a current-category duplicate / similarity scan with direct confirmed deletion of either detected item.

## v1.1.2 — 2026-09-26

### Fixed

- Prompt Library paging count and page buttons now refresh immediately after switching categories.

## v1.1.1 — 2026-09-26

### Changed

- Prompt Library now loads prompts in 60-item database pages instead of loading the full category at once.
- Tags for the visible page are loaded in one batch query instead of one query per prompt.
- Prompt thumbnails are decoded at display size, and text/tag filtering uses a 300 ms debounce.

## v1.1.0 — 2026-09-26

### Changed

- Prompt import duplicate handling is now an explicit three-mode choice: Basic, Force Merge, or Rename-and-add.
- Rename mode adds a numeric suffix such as `(2)`, `(3)` when the original title already exists.

## v1.0.1 — 2026-09-23

### Added

- Prompt Library bulk import from a selected folder or multiple UTF-8 TXT files
- `[Positive]`, `[Negative]`, `[Tags]`, and `[Memo]` import sections
- automatic same-basename representative image matching
- per-file import progress, success/failure results, and duplicate-title protection
- optional force merge mode that overwrites an existing prompt with the same title in the same category

## v1.0.0 — 2026-09-19

첫 정식 릴리스.

### 주요 기능

- Character / Artist · Style / Additional 프롬프트 라이브러리
- Positive / Negative 프롬프트 분리 저장
- Direct / Random / Disabled 조합 모드
- 카테고리별 다중 선택, 순서 변경, 랜덤 개수 지정
- 검색, 태그 필터, 갤러리/목록 보기, 대표 이미지
- 조합 결과 직접 편집 및 개별 복사
- 최근 기록 저장, 페이징, Mixer 복원, 전체 기록 삭제
- System / Light / Dark 테마
- 창 크기·위치·최대화 상태 기억
- LocalAppData / 실행 파일 폴더(Portable) 데이터 저장 방식 선택
- ZIP 백업 및 복원
- GitHub Releases 기반 업데이트 확인 및 자동 교체/재실행
- .NET 10 Desktop Runtime을 포함하지 않는 경량 2파일 배포

### 배포 구성

```text
DKRandomizeAIImagePromptGenerator.exe
DKRandomizeAIImagePromptGenerator.App.exe
```

첫 번째 파일은 .NET 10 Desktop Runtime x64를 확인하는 네이티브 런처이며,
두 번째 파일은 실제 WPF 애플리케이션입니다.
