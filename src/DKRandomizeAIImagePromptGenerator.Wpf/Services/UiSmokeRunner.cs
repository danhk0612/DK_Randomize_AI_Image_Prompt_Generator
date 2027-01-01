using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DKRandomizeAIImagePromptGenerator.Data;
using DKRandomizeAIImagePromptGenerator.Models;
using DKRandomizeAIImagePromptGenerator.Wpf.Views;

namespace DKRandomizeAIImagePromptGenerator.Wpf.Services;

public static class UiSmokeRunner
{
    public static async Task<bool> RunAsync(App app)
    {
        var root = Path.Combine(Path.GetTempPath(), $"dk-prompt-wpf-ui-smoke-{Guid.NewGuid():N}");
        MainWindow? window = null;

        try
        {
            var paths = AppDataPaths.Create(root);
            await app.InitializeServicesAsync(paths);
            await SeedAsync(app);

            // CI Windows sessions can report a very small virtual desktop.
            // Use the application's minimum supported size so placement restore
            // remains deterministic both interactively and in headless CI.
            app.Settings.Current.WindowWidth = 800;
            app.Settings.Current.WindowHeight = 640;

            window = new MainWindow();
            if (Math.Abs(window.Width - 800) > 0.5 ||
                Math.Abs(window.Height - 640) > 0.5)
            {
                return false;
            }

            window.Width = 1280;
            window.Height = 820;
            window.WindowStyle = WindowStyle.None;
            window.ShowInTaskbar = false;
            window.Opacity = 0.01;
            window.Left = -10000;
            window.Top = -10000;

            app.RegisterMainWindow(window);
            window.Show();
            await DrainUiAsync(window.Dispatcher);

            if (window.PageHost.Content is not MixerView mixer)
            {
                return false;
            }

            await DrainUiAsync(window.Dispatcher);
            if (mixer.ViewModel.CharacterItems.Count < 3 ||
                mixer.ViewModel.ArtistItems.Count == 0 ||
                mixer.ViewModel.AdditionalItems.Count == 0 ||
                mixer.CharacterSelectedList.Items.Count == 0 ||
                mixer.ArtistSelectedList.Items.Count == 0 ||
                mixer.AdditionalSelectedList.Items.Count == 0)
            {
                return false;
            }

            if (!await VerifyImportPreviewAsync(app, root)) return false;

            if (mixer.ForgePanel.Visibility != Visibility.Visible || mixer.ForgeTable.Items.Count != 1 ||
                !mixer.ForgeOutput.Text.Contains("additional positive")) return false;
            var forge = new ForgeDialog(mixer.ViewModel.SelectedAdditionals.Single().ForgeRegions, "scene");
            if (forge.Regions.Length != 1 || forge.Preview.Children.Count != 1 || !forge.ApplyButton.IsEnabled)
                return false;
            forge.Close();
            mixer.AdditionalDisabledRadio.IsChecked = true;
            await DrainUiAsync(window.Dispatcher);
            if (mixer.ForgePanel.Visibility != Visibility.Collapsed) return false;
            mixer.AdditionalRandomRadio.IsChecked = true;
            await DrainUiAsync(window.Dispatcher);
            if (mixer.ForgePanel.Visibility != Visibility.Visible) return false;

            if (mixer.CharacterRandomRadio.IsChecked != true ||
                mixer.CharacterDirectControls.IsEnabled ||
                !mixer.CharacterRandomControls.IsEnabled)
            {
                return false;
            }

            mixer.CharacterRandomCountCombo.SelectedItem = 2;
            await DrainUiAsync(window.Dispatcher);
            if (mixer.ViewModel.CharacterRandomCount != 2 ||
                mixer.CharacterSelectedList.Items.Count != 2)
            {
                return false;
            }

            mixer.CharacterDirectRadio.IsChecked = true;
            await DrainUiAsync(window.Dispatcher);
            if (mixer.ViewModel.CharacterMode != PromptSelectionMode.Fixed ||
                !mixer.CharacterDirectControls.IsEnabled ||
                mixer.CharacterRandomControls.IsEnabled)
            {
                return false;
            }

            var registered = mixer.ViewModel.SelectedCharacters.Select(item => item.Id).ToArray();
            mixer.CharacterDirectCount.SelectedItem = 1;
            mixer.CharacterDirectDraw.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var active = mixer.ViewModel.SelectedCharacters.Where(item => item.IsMixerEnabled).ToArray();
            if (active.Length != 1 ||
                !registered.SequenceEqual(mixer.ViewModel.SelectedCharacters.Select(item => item.Id)) ||
                mixer.CopySections.Items.Count != 2)
            {
                return false;
            }
            var update = (await app.Prompts.SearchAsync(PromptCategory.Character))
                .Single(item => item.Id == active[0].Id);
            update.PositivePrompt = "changed selection";
            window.NotifyPromptChanged(update);
            if (!mixer.PositiveOutput.Text.Contains(update.PositivePrompt)) return false;
            mixer.PositiveOutput.Text = "user edit";
            update.PositivePrompt = "next revision";
            window.NotifyPromptChanged(update);
            if (mixer.PositiveOutput.Text != "user edit" ||
                mixer.RecomposeButton.Visibility != Visibility.Visible) return false;
            mixer.RecomposeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!mixer.PositiveOutput.Text.Contains(update.PositivePrompt)) return false;

            var pickerSmoke = new PromptPickerDialog(
                PromptCategory.Character,
                mixer.ViewModel.GetAvailableItems(PromptCategory.Character),
                mixer.ViewModel.GetSelectedItems(PromptCategory.Character));
            pickerSmoke.SearchBox.Text = "second";
            if (pickerSmoke.SearchResultsList.Items.Count != 1)
            {
                pickerSmoke.Close();
                return false;
            }
            pickerSmoke.Close();

            mixer.PositiveOutput.Text = "manual session text";
            window.SettingsNavButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await DrainUiAsync(window.Dispatcher);
            if (window.PageHost.Content is not SettingsView)
            {
                return false;
            }

            window.MixerNavButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await DrainUiAsync(window.Dispatcher);
            if (!ReferenceEquals(window.PageHost.Content, mixer) ||
                mixer.PositiveOutput.Text != "manual session text")
            {
                return false;
            }

            if (!VerifyNavigationAccessibility(window))
            {
                return false;
            }

            if (!VerifyKeyboardTraversal(window))
            {
                return false;
            }

            window.Width = 850;
            await DrainUiAsync(window.Dispatcher);
            if (window.NavigationColumn.Width.Value != 64 ||
                window.BrandPanel.Visibility != Visibility.Collapsed)
            {
                return false;
            }

            window.Width = 1280;
            await DrainUiAsync(window.Dispatcher);
            if (window.NavigationColumn.Width.Value != 220 ||
                window.BrandPanel.Visibility != Visibility.Visible)
            {
                return false;
            }

            var missingCharacter = mixer.ViewModel.CharacterItems
                .FirstOrDefault(item =>
                    mixer.ViewModel.SelectedCharacters.All(selected => selected.Id != item.Id));
            if (missingCharacter is null)
            {
                return false;
            }

            window.LibraryNavButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await DrainUiAsync(window.Dispatcher);
            if (window.PageHost.Content is not PromptLibraryView library ||
                !await WaitUntilAsync(() => library.GalleryListBox.Items.Count == 3))
            {
                return false;
            }

            library.TagFilterBox.Text = "mok";
            if (!await WaitUntilAsync(() => library.ViewModel.TotalCount == 1) ||
                library.ViewModel.Items[0].Tags.Single() != "smoke") return false;
            if (!await WaitUntilAsync(() => HasThumbnail(library.GalleryListBox))) return false;
            library.ListViewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!await WaitUntilAsync(() => HasThumbnail(library.DetailListBox))) return false;
            library.GalleryViewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            library.FilterTagPicker.IsDropDownOpen = true;
            if (!await WaitUntilAsync(() => library.FilterTagPicker.Items.Count == 3)) return false;
            library.FilterTagPicker.SelectedIndex = 0;
            if (library.TagFilterBox.Text != "second" ||
                !await WaitUntilAsync(() => library.ViewModel.Items.Single().Tags.Contains("second"))) return false;
            library.TagFilterBox.Clear();
            if (!await WaitUntilAsync(() => library.GalleryListBox.Items.Count == 3)) return false;

            var libraryItem = library.ViewModel.Items
                .FirstOrDefault(item => item.Id == missingCharacter.Id);
            if (libraryItem is null)
            {
                return false;
            }

            library.GalleryListBox.SelectedItem = libraryItem;
            await DrainUiAsync(window.Dispatcher);
            if (library.AddToMixerButton.Visibility != Visibility.Visible)
            {
                return false;
            }

            library.MemoBox.Text += " edit";
            if (!library.HasPendingEdits) return false;
            library.MemoBox.Text = libraryItem.Memo;
            if (library.HasPendingEdits) return false;
            var initialTags = library.TagsBox.Text;
            library.TagsBox.Text = "직접 입력, SMOKE, ";
            library.TagsBox.BringIntoView();
            library.EditorTagPicker.IsDropDownOpen = true;
            if (!await WaitUntilAsync(() => library.EditorTagPicker.Items.Count == 3)) return false;
            library.EditorTagPicker.SelectedIndex = 0;
            if (library.TagsBox.Text != "직접 입력, SMOKE, second" || !library.HasPendingEdits) return false;
            library.EditorTagPicker.IsDropDownOpen = true;
            if (!await WaitUntilAsync(() => library.EditorTagPicker.Items.Count == 3)) return false;
            library.EditorTagPicker.SelectedIndex = 1;
            if (library.TagsBox.Text != "직접 입력, SMOKE, second") return false;
            library.TagsBox.Text = initialTags;
            if (library.HasPendingEdits) return false;
            library.AddToMixerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await DrainUiAsync(window.Dispatcher);
            if (mixer.ViewModel.CharacterMode != PromptSelectionMode.Fixed ||
                mixer.ViewModel.SelectedCharacters.Count != 3)
            {
                return false;
            }

            library.AddToMixerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (mixer.ViewModel.SelectedCharacters.Count != 3)
            {
                return false;
            }

            window.HistoryNavButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await DrainUiAsync(window.Dispatcher);
            if (window.PageHost.Content is not HistoryView history ||
                history.HistoryListBox.Items.Count != 20 ||
                history.ViewModel.TotalCount != 21 ||
                history.ViewModel.TotalPages != 2 ||
                !history.NextPageButton.IsEnabled)
            {
                return false;
            }

            history.HistoryListBox.SelectedIndex = 0;
            await DrainUiAsync(window.Dispatcher);
            if (history.DetailPane.Visibility != Visibility.Visible ||
                history.PreviewItems.Count != 3)
            {
                return false;
            }

            history.NextPageButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await DrainUiAsync(window.Dispatcher);
            if (history.ViewModel.CurrentPage != 2 ||
                history.HistoryListBox.Items.Count != 1 ||
                !history.PreviousPageButton.IsEnabled ||
                history.NextPageButton.IsEnabled)
            {
                return false;
            }

            history.PreviousPageButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await DrainUiAsync(window.Dispatcher);
            if (history.ViewModel.CurrentPage != 1 ||
                history.HistoryListBox.Items.Count != 20)
            {
                return false;
            }

            window.SettingsNavButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await DrainUiAsync(window.Dispatcher);
            if (window.PageHost.Content is not SettingsView settings ||
                settings.ThemeComboBox.Items.Count != 3 ||
                settings.StorageLocationComboBox.Items.Count != 2 ||
                settings.UpdateButton.Content?.ToString() != "업데이트 확인" ||
                !settings.UpdateButton.IsEnabled)
            {
                return false;
            }

            window.MixerNavButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await DrainUiAsync(window.Dispatcher);
            if (!ReferenceEquals(window.PageHost.Content, mixer) ||
                mixer.ViewModel.SelectedCharacters.Count != 3) return false;

            window.SettingsNavButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await DrainUiAsync(window.Dispatcher);
            var backupPath = Path.Combine(root, "smoke-backup.zip");
            await app.Backup.CreateAsync(backupPath);
            var outsideBackup = new PromptItem { Category = PromptCategory.Character,
                Title = "After backup", PositivePrompt = "temporary" };
            await app.Prompts.CreateAsync(outsideBackup);
            mixer.AddPromptFromLibrary(outsideBackup);
            await ((SettingsView)window.PageHost.Content).RestoreBackupAsync(backupPath);
            window.NavigateToMixer();
            await DrainUiAsync(window.Dispatcher);
            var restored = (MixerView)window.PageHost.Content;
            if (ReferenceEquals(restored, mixer) || restored.ViewModel.CharacterItems.Count != 3 ||
                restored.ViewModel.CharacterItems.Any(item => item.Id == outsideBackup.Id)) return false;
            await restored.ViewModel.SaveHistoryAsync(restored.PositiveOutput.Text, restored.NegativeOutput.Text);

            for (int i = 3; i < 60; i++)
            {
                await app.Prompts.CreateAsync(new PromptItem {
                    Category = PromptCategory.Character, Title = $"Page {i}", PositivePrompt = $"p{i}" });
            }
            window.LibraryNavButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await DrainUiAsync(window.Dispatcher);
            var pagedLibrary = (PromptLibraryView)window.PageHost.Content;
            if (!await WaitUntilAsync(() => pagedLibrary.GalleryListBox.Items.Count == 60) ||
                pagedLibrary.NextPageButton.IsEnabled) return false;
            pagedLibrary.GalleryListBox.SelectedIndex = 0;
            pagedLibrary.DuplicateButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await DrainUiAsync(window.Dispatcher);
            if (!await WaitUntilAsync(() => pagedLibrary.NextPageButton.IsEnabled) ||
                !pagedLibrary.PageRangeText.Text.Contains("61") ||
                pagedLibrary.PageNumberPanel.Children.Count != 2) return false;

            pagedLibrary.NewPromptButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            pagedLibrary.TitleBox.Text = "Mixed tags";
            pagedLibrary.PositiveBox.Text = "new unique prompt";
            pagedLibrary.TagsBox.Text = "직접 입력";
            pagedLibrary.EditorTagPicker.IsDropDownOpen = true;
            if (!await WaitUntilAsync(() => pagedLibrary.EditorTagPicker.Items.Count == 3)) return false;
            pagedLibrary.EditorTagPicker.SelectedIndex = 2;
            pagedLibrary.SavePromptButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!await WaitUntilAsync(() => pagedLibrary.ViewModel.TotalCount == 62)) return false;
            var saved = await app.Prompts.GetByTitleAsync(PromptCategory.Character, "Mixed tags");
            if (saved is null || !saved.Tags.SequenceEqual(["third", "직접 입력"])) return false;
            pagedLibrary.FilterTagPicker.IsDropDownOpen = true;
            if (!await WaitUntilAsync(() => pagedLibrary.FilterTagPicker.Items.Count == 4)) return false;
            var topTag = pagedLibrary.FilterTagPicker.Items[0];
            pagedLibrary.FilterTagPicker.IsDropDownOpen = false;
            return topTag is TagUsage { Name: "third", Count: 2 };
        }
        catch
        {
            return false;
        }
        finally
        {
            if (window is not null)
            {
                window.Hide();
                window.Content = null;
            }

            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch
            {
                // The smoke result should reflect UI behavior, not best-effort temp cleanup.
            }
        }
    }

    private static async Task<bool> VerifyImportPreviewAsync(App app, string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "preview")).FullName;
        var dialog = new PromptImportDialog(PromptCategory.Additional, app.PromptImport);
        try
        {
            const string suffix = "\n[Negative]\nblur\n[Forge Couple Advanced]\n" +
                "공통|0|1|0|1|0.8\nA|0|0.55|0|1|1\nB|0.45|1|0|1|1";
            var one = "[Positive]\nscene\nred, hat\ncoat" + suffix;
            File.WriteAllText(Path.Combine(folder, "one.txt"), one);
            File.WriteAllText(Path.Combine(folder, "two.txt"), "[Positive]\nscene\nred\nhat, coat" + suffix);
            await dialog.LoadFilesAsync([], folder);
            if (dialog.ImportGrid.Items.Count != 2 || !dialog.StartImportButton.IsEnabled ||
                !dialog.Rows.All(row => row.CanImport) || !dialog.Rows[1].IsSimilarMatch) return false;

            foreach (var project in new[] { "A", "B" })
            {
                var dir = Directory.CreateDirectory(Path.Combine(folder, project));
                File.WriteAllText(Path.Combine(dir.FullName, "scene.txt"), one);
            }
            await dialog.LoadFilesAsync([], folder, recursive: true);
            return dialog.Rows[0].CanImport && dialog.Rows[1].CanImport &&
                dialog.Rows[0].Project == "A" && dialog.Rows[1].Project == "B" &&
                dialog.Rows[0].Title == "scene" && dialog.Rows[1].Title == "scene (2)" &&
                dialog.ConflictModePanel.Visibility == Visibility.Collapsed;
        }
        finally
        {
            dialog.Close();
        }
    }

    private static async Task SeedAsync(App app)
    {
        var character = new PromptItem
        {
            Category = PromptCategory.Character,
            Title = "UI Smoke Character",
            PositivePrompt = "character positive",
            NegativePrompt = "character negative",
            Memo = "character memo"
        };
        character.Tags.Add("smoke");
        character.ImagePath = Path.Combine("images", "smoke.png");
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(
            BitmapSource.Create(2, 1, 96, 96, PixelFormats.Rgb24, null,
                new byte[] { 15, 60, 150, 50, 210, 100 }, 6)));
        using (var output = File.Create(app.Images.ResolvePath(character.ImagePath))) png.Save(output);

        var characterSecond = new PromptItem
        {
            Category = PromptCategory.Character,
            Title = "UI Smoke Character Second",
            PositivePrompt = "character second positive",
            NegativePrompt = "character second negative",
            Memo = "second character memo"
        };
        characterSecond.Tags.Add("second");

        var characterThird = new PromptItem
        {
            Category = PromptCategory.Character,
            Title = "UI Smoke Character Third",
            PositivePrompt = "character third positive",
            NegativePrompt = "character third negative",
            Memo = "third character memo"
        };
        characterThird.Tags.Add("third");

        var artist = new PromptItem
        {
            Category = PromptCategory.Artist,
            Title = "UI Smoke Artist",
            PositivePrompt = "artist positive",
            NegativePrompt = "artist negative",
            Memo = "artist memo"
        };
        artist.Tags.Add("style");

        var additional = new PromptItem
        {
            Category = PromptCategory.Additional,
            Title = "UI Smoke Additional",
            PositivePrompt = "additional positive",
            NegativePrompt = "additional negative",
            ForgeRegions = [new ForgeRegion("공통", 0, 1, 0, 1, 0.8m)],
            Memo = "additional memo"
        };
        additional.Tags.Add("extra");

        await app.Prompts.CreateAsync(character);
        await app.Prompts.CreateAsync(characterSecond);
        await app.Prompts.CreateAsync(characterThird);
        await app.Prompts.CreateAsync(artist);
        await app.Prompts.CreateAsync(additional);

        var baseTime = DateTimeOffset.UtcNow.AddHours(-1);
        for (var index = 0; index < 20; index++)
        {
            await app.History.SaveAsync(new CombinationHistory
            {
                PositiveText = $"paged positive {index}",
                NegativeText = $"paged negative {index}",
                CreatedAt = baseTime.AddMinutes(index)
            });
        }

        var history = new CombinationHistory
        {
            CharacterPromptId = character.Id,
            CharacterTitleSnapshot = character.Title,
            ArtistPromptId = artist.Id,
            ArtistTitleSnapshot = artist.Title,
            CharacterMode = PromptSelectionMode.Fixed,
            ArtistMode = PromptSelectionMode.Random,
            AdditionalMode = PromptSelectionMode.Fixed,
            ArtistRandomCount = 1,
            PositiveText = "smoke positive",
            NegativeText = "smoke negative",
            CreatedAt = DateTimeOffset.UtcNow
        };
        history.AdditionalItems.Add(new CombinationHistoryAdditional(additional.Id, additional.Title));
        await app.History.SaveAsync(history);
    }

    private static bool VerifyNavigationAccessibility(MainWindow window)
    {
        var buttons = new[]
        {
            window.MixerNavButton,
            window.LibraryNavButton,
            window.HistoryNavButton,
            window.SettingsNavButton
        };

        return buttons.All(button =>
            button.Focusable &&
            !string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)) &&
            button.ToolTip is not null);
    }

    private static bool VerifyKeyboardTraversal(MainWindow window)
    {
        window.Activate();
        if (!window.MixerNavButton.Focus())
        {
            return false;
        }

        var before = Keyboard.FocusedElement;
        var moved = window.MixerNavButton.MoveFocus(
            new TraversalRequest(FocusNavigationDirection.Next));
        var after = Keyboard.FocusedElement;

        return moved && before is not null && after is not null && !ReferenceEquals(before, after);
    }

    private static bool HasThumbnail(DependencyObject parent)
    {
        if (parent is Image { Source: BitmapSource { IsFrozen: true }, IsVisible: true }) return true;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            if (HasThumbnail(VisualTreeHelper.GetChild(parent, index))) return true;
        }
        return false;
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> ready)
    {
        var deadline = Environment.TickCount64 + 5000;
        while (!ready())
        {
            if (Environment.TickCount64 >= deadline) return false;
            await Task.Delay(20);
        }
        return true;
    }

    private static async Task DrainUiAsync(Dispatcher dispatcher)
    {
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        await Task.Delay(40);
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }
}
